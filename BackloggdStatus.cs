using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BackloggdSync
{
    public partial class BackloggdStatus : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        public BackloggdStatusSettingsViewModel Settings { get; set; }
        public override Guid Id { get; } = Guid.Parse("bd710fba-7145-4a4a-b36c-247bf6f646b7");
        public BackloggdAPI backloggdAPI;

        internal static bool loggedIn;

        // Games whose CompletionStatusId was just written by a pull operation — the resulting
        // ItemUpdated event must be ignored by the automatic push handler, or a pull would
        // immediately trigger a push back to Backloggd (possibly undoing the pull if the push
        // and pull mappings for that status aren't exact inverses).
        private readonly HashSet<Guid> pullSuppressedGameIds = new HashSet<Guid>();
        private readonly object pullSuppressLock = new object();

        public BackloggdStatus(IPlayniteAPI api) : base(api)
        {
            logger.Debug("BackloggdSync constructor called.");

            PlayniteApiProvider.Api = api;

            Settings = new BackloggdStatusSettingsViewModel(this, api);
            Properties = new GenericPluginProperties { HasSettings = true };

            var backgroundView = api.WebViews.CreateOffscreenView();
            backloggdAPI = new BackloggdAPI(backgroundView);
            backloggdAPI.OnUsernameResolved = name => Settings.UpdateUsername(name);
            RemoveDuplicateLinks();
            ResetUnreliableGameIds();

            // Never use the hidden browser on Playnite's main thread: while Playnite starts, the
            // browser may not be ready, and waiting for it there froze Playnite completely.
            CheckSignInInBackground();

            api.Database.Games.ItemUpdated += Games_ItemUpdated;

            logger.Info("BackloggdSync initialized.");
        }

        // ────────────────────────────────────────────────────────────────────
        // Lifecycle
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Same as PlayniteApi.Dialogs.ActivateGlobalProgress, but keeps the progress window out of
        /// the taskbar and Alt+Tab (its title is the progress text, so it showed up there as e.g.
        /// "Checking playti… La Tale").
        /// </summary>
        private GlobalProgressResult RunWithProgress(Action<GlobalProgressActionArgs> action, GlobalProgressOptions options)
        {
            // The progress window is whichever window of Playnite's appears after this point.
            // Found through Windows itself: Playnite may create it on another thread, where
            // Application.Current.Windows doesn't list it.
            var before = new HashSet<IntPtr>(ProcessWindows());
            IntPtr main = Process.GetCurrentProcess().MainWindowHandle;

            return PlayniteApi.Dialogs.ActivateGlobalProgress(args =>
            {
                KeepNewWindowOutOfAltTab(before, main);
                action(args);
            }, options);
        }

        private static void KeepNewWindowOutOfAltTab(HashSet<IntPtr> existing, IntPtr main)
        {
            Task.Run(async () =>
            {
                for (int attempt = 0; attempt < 15; attempt++)   // it may appear a moment after the work starts
                {
                    try
                    {
                        var found = ProcessWindows().Where(h => !existing.Contains(h) && h != main && IsWindowVisible(h)).ToList();
                        foreach (var h in found)
                        {
                            // Owned tool windows aren't listed in Alt+Tab or the taskbar. Windows only
                            // re-reads that when the window is shown, hence the quick hide/show.
                            if (main != IntPtr.Zero) SetWindowLongAuto(h, GWLP_HWNDPARENT, main);
                            long style = GetWindowLongAuto(h, GWL_EXSTYLE).ToInt64();
                            SetWindowLongAuto(h, GWL_EXSTYLE, new IntPtr((style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));
                            ShowWindow(h, SW_HIDE);
                            ShowWindow(h, SW_SHOWNA);
                            logger.Info($"Progress window '{WindowTitle(h)}' kept out of Alt+Tab.");
                        }
                        if (found.Count > 0) return;
                    }
                    catch (Exception ex) { logger.Warn($"Could not keep the progress window out of Alt+Tab: {ex.Message}"); return; }
                    await Task.Delay(200).ConfigureAwait(false);
                }
                logger.Info("Progress window not found to keep it out of Alt+Tab (it may have closed already).");
            });
        }

        // ── Win32 helpers for the above ──────────────────────────────────────
        private static List<IntPtr> ProcessWindows()
        {
            var result = new List<IntPtr>();
            uint pid = (uint)Process.GetCurrentProcess().Id;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint windowPid);
                if (windowPid == pid) result.Add(h);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static string WindowTitle(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private const int GWL_EXSTYLE = -20, GWLP_HWNDPARENT = -8, SW_HIDE = 0, SW_SHOWNA = 8;
        private const long WS_EX_TOOLWINDOW = 0x00000080, WS_EX_APPWINDOW = 0x00040000;
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] private static extern IntPtr GetWindowLong32(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLong64(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] private static extern IntPtr SetWindowLong32(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] private static extern IntPtr SetWindowLong64(IntPtr hWnd, int index, IntPtr value);
        // 32-bit Windows processes only have GetWindowLong/SetWindowLong; 64-bit ones the *Ptr versions.
        private static IntPtr GetWindowLongAuto(IntPtr h, int i) => IntPtr.Size == 8 ? GetWindowLong64(h, i) : GetWindowLong32(h, i);
        private static IntPtr SetWindowLongAuto(IntPtr h, int i, IntPtr v) => IntPtr.Size == 8 ? SetWindowLong64(h, i, v) : SetWindowLong32(h, i, v);

        /// <summary>Checks the Backloggd sign-in off the main thread (updates the menus' login state).</summary>
        private void CheckSignInInBackground()
        {
            Task.Run(() =>
            {
                try { backloggdAPI.Exclusive(() => backloggdAPI.IsUserLoggedIn()); }
                catch (Exception ex) { logger.Error($"Sign-in check failed: {ex}"); }
            });
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            WarnIfOriginalPluginActive();
            OfferImportFromOriginal();

            if (Settings.Settings.SyncOnStartup)
                Task.Run(() => SyncAll());
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            PlayniteApi.Database.Games.ItemUpdated -= Games_ItemUpdated;
        }

        // NOTE: links used to be deleted in OnGameUninstalled, which silently dropped finished
        // (and then uninstalled) games out of sync. Links now survive uninstalls; entries for
        // games removed from the Playnite library entirely are cleaned up by SyncAll.

        // ────────────────────────────────────────────────────────────────────
        // Migration from the original "Backloggd Status" add-on (reubensinha)
        // ────────────────────────────────────────────────────────────────────

        internal static readonly Guid OriginalPluginId = Guid.Parse("228e1135-a326-4a8d-8ee9-edc1c61c0982");

        private void WarnIfOriginalPluginActive()
        {
            try
            {
                if (PlayniteApi.Addons.Plugins.Any(p => p.Id == OriginalPluginId))
                    PlayniteApi.Notifications.Add(new NotificationMessage(
                        "BackloggdSync_original_active",
                        "BackloggdSync: the original \"Backloggd Status\" add-on is also enabled. Both will push changes to Backloggd — disable one of them in Add-ons.",
                        NotificationType.Info));
            }
            catch (Exception ex) { logger.Warn($"Could not check for the original add-on: {ex.Message}"); }
        }

        private void OfferImportFromOriginal()
        {
            if (Settings.Settings.OriginalImportOffered) return;

            // Playnite stores each plugin's settings at <ExtensionsData>/<plugin id>/config.json
            string path = Path.Combine(PlayniteApi.Paths.ExtensionsDataPath, OriginalPluginId.ToString(), "config.json");
            if (!File.Exists(path)) return; // original never used — check again next start (cheap)

            BackloggdStatusSettings original;
            try
            {
                original = Playnite.SDK.Data.Serialization.FromJsonFile<BackloggdStatusSettings>(path);
            }
            catch (Exception ex)
            {
                logger.Warn($"Could not read the original add-on's settings at {path}: {ex.Message}");
                return;
            }

            var toImport = (original?.BackloggdGamesList ?? new List<BackloggdGame>())
                .Where(o => !string.IsNullOrEmpty(o.BackloggdUrl)
                         && PlayniteApi.Database.Games.Get(o.GameId) != null
                         && !Settings.Settings.BackloggdGamesList.Any(x => x.GameId == o.GameId))
                .ToList();

            Settings.Settings.OriginalImportOffered = true;
            SavePluginSettings(Settings.Settings);
            if (toImport.Count == 0) return;

            bool importMappings = Settings.Settings.StatusMappings.Count == 0 && (original.StatusMappings?.Count ?? 0) > 0;
            var answer = PlayniteApi.Dialogs.ShowMessage(
                $"Found {toImport.Count} game(s) linked in the \"Backloggd Status\" add-on.\n\n" +
                "Import those links into BackloggdSync so you don't have to link them again?" +
                (importMappings ? "\n\nYour status mappings will be imported too." : ""),
                "BackloggdSync", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            Settings.Settings.BackloggdGamesList.AddRange(toImport);
            if (importMappings)
            {
                Settings.Settings.StatusMappings = original.StatusMappings;
                if ((original.PullStatusMappings?.Count ?? 0) > 0)
                    Settings.Settings.PullStatusMappings = original.PullStatusMappings;
                Settings.Settings.AutoApplyStatusMappings = original.AutoApplyStatusMappings;
            }
            SavePluginSettings(Settings.Settings);
            logger.Info($"Imported {toImport.Count} link(s){(importMappings ? " and status mappings" : "")} from the original Backloggd Status add-on.");

            PlayniteApi.Dialogs.ShowMessage(
                $"Imported {toImport.Count} game link(s). If the original add-on is still installed, disable it so the two don't both update Backloggd.",
                "BackloggdSync");
        }

        private void Games_ItemUpdated(object sender, ItemUpdatedEventArgs<Game> e)
        {
            if (!loggedIn || !Settings.Settings.AutoApplyStatusMappings) return;

            var pending = new List<PendingMapping>();
            foreach (var u in e.UpdatedItems)
            {
                if (u.OldData.CompletionStatusId == u.NewData.CompletionStatusId)
                    continue; // ItemUpdateEvent<Game> has no changed-field list — diff Old/New directly

                lock (pullSuppressLock)
                {
                    if (pullSuppressedGameIds.Contains(u.NewData.Id))
                        continue; // this change came from our own pull — don't push it back
                }

                var bg = Settings.Settings.BackloggdGamesList.FirstOrDefault(x => x.GameId == u.NewData.Id);
                if (bg == null || string.IsNullOrEmpty(bg.BackloggdUrl))
                    continue; // only linked games

                var mapping = Settings.Settings.StatusMappings
                    .FirstOrDefault(m => m.CompletionStatusId == u.NewData.CompletionStatusId);
                if (mapping == null || StatusMappingResolver.IsNoOpMapping(mapping))
                    continue; // unmapped — opt-in only

                pending.Add(new PendingMapping { Game = bg, Mapping = mapping });
            }
            if (pending.Count == 0) return;

            Task.Run(() =>
            {
                foreach (var p in pending)
                    backloggdAPI.Exclusive(() => ApplyStatusMapping(p.Game, p.Mapping));
            });
        }

        private class PendingMapping
        {
            public BackloggdGame Game;
            public CompletionStatusMapping Mapping;
        }

        // ────────────────────────────────────────────────────────────────────
        // Settings
        // ────────────────────────────────────────────────────────────────────

        public override ISettings GetSettings(bool firstRunSettings) => Settings;

        public override UserControl GetSettingsView(bool firstRunSettings)
        {
            Settings.OnSignInRequested = () =>
            {
                using (var v = PlayniteApi.WebViews.CreateView(500, 500))
                    backloggdAPI.Login(v);
                CheckSignInInBackground();
            };

            Settings.OnSignOutRequested = () =>
            {
                backloggdAPI.Logout();
                Settings.UpdateUsername("Not signed in");
            };

            Settings.OnUnlinkRequested = id =>
            {
                Settings.Settings.BackloggdGamesList.RemoveAll(x => x.GameId == id);
                SavePluginSettings(Settings.Settings);
                Settings.RefreshMappedGames(PlayniteApi);
            };

            Settings.OnPushPlaytimeAllRequested = PushPlaytimeForAll;

            Settings.OnSyncAllRequested = () => RunWithProgress(
                args => SyncAll(args),
                new GlobalProgressOptions("Refreshing statuses from Backloggd…", cancelable: true));

            Settings.OnApplyStatusMappingsRequested = () =>
            {
                var candidates = BuildPushCandidates();

                var confirm = new Views.StatusMappingConfirmDialog(
                    "Apply Status Mappings",
                    "Playnite Game", "Current Backloggd Status", "New Backloggd Status",
                    candidates.Select(c => new Views.StatusMappingPreviewRow
                    {
                        GameName      = c.Game.BackloggdName,
                        CurrentStatus = BackloggdStatusSettingsViewModel.BuildStatusSummary(c.Game),
                        NewStatus     = BackloggdStatusSettingsViewModel.BuildStatusSummary(SimulateApply(c.Game, c.Mapping))
                    }).ToList())
                { Owner = Application.Current.MainWindow };

                if (confirm.ShowDialog() != true) return;

                List<Views.StatusMappingReportRow> report = null;
                RunWithProgress(
                    args => report = ApplyPushCandidates(candidates, args),
                    new GlobalProgressOptions("Applying status mappings…", cancelable: true));

                if (Settings.Settings.IsDebugMode && report != null && report.Count > 0)
                {
                    new Views.StatusMappingReportDialog(
                        "Status Mapping Report — Push",
                        "Backloggd Game", "Old Status", "New Status", report)
                    { Owner = Application.Current.MainWindow }.ShowDialog();
                }
            };

            Settings.OnPullFromBackloggdRequested = () =>
            {
                List<PullCandidate> candidates = null;
                RunWithProgress(
                    args => candidates = BuildPullCandidates(args),
                    new GlobalProgressOptions("Checking Backloggd status…", cancelable: true));

                if (candidates == null || candidates.Count == 0)
                {
                    PlayniteApi.Dialogs.ShowMessage("No status changes to pull.", "BackloggdSync");
                    return;
                }

                var confirm = new Views.StatusMappingConfirmDialog(
                    "Pull From Backloggd",
                    "Backloggd Game", "Current Playnite Status", "New Playnite Status",
                    candidates.Select(c => new Views.StatusMappingPreviewRow
                    {
                        GameName      = c.RefreshedBg.BackloggdName,
                        CurrentStatus = c.OldCompletionStatusName,
                        NewStatus     = c.NewCompletionStatusName
                    }).ToList())
                { Owner = Application.Current.MainWindow };

                if (confirm.ShowDialog() != true) return;

                var report = ApplyPullCandidates(candidates);

                if (Settings.Settings.IsDebugMode && report.Count > 0)
                {
                    new Views.StatusMappingReportDialog(
                        "Status Mapping Report — Pull",
                        "Backloggd Game", "Old Playnite Status", "New Playnite Status", report)
                    { Owner = Application.Current.MainWindow }.ShowDialog();
                }
            };

            Settings.OnOpenLogRequested = () =>
            {
                try { System.Diagnostics.Process.Start(GetPluginUserDataPath()); }
                catch (Exception ex) { logger.Error($"Could not open log folder: {ex.Message}"); }
            };

#if DEBUG
            string dataPath = GetPluginUserDataPath();
            Settings.OnRunTestsRequested = () =>
            {
                List<TestResult> results = null;
                RunWithProgress(progress =>
                {
                    progress.IsIndeterminate = true;
                    progress.Text = "Running integration tests…";
                    results = new BackloggdTestRunner(backloggdAPI, dataPath).RunAll();
                }, new GlobalProgressOptions("Integration Tests", cancelable: false));

                if (results != null)
                    new Views.TestResultsDialog(results) { Owner = Application.Current.MainWindow }.ShowDialog();
            };
#endif

            Settings.OnCollectDiagnosticsRequested = () =>
            {
                string report = null;
                RunWithProgress(args =>
                {
                    args.IsIndeterminate = true;
                    var sb = new StringBuilder();
                    sb.AppendLine("BackloggdSync Diagnostics");
                    sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    sb.AppendLine();
                    sb.AppendLine("=== Plugin ===");
                    sb.AppendLine($"Version:       {typeof(BackloggdStatus).Assembly.GetName().Version}");
                    sb.AppendLine($"SyncOnStartup: {Settings.Settings.SyncOnStartup}");
                    sb.AppendLine($"IsDebugMode:   {Settings.Settings.IsDebugMode}");
                    sb.AppendLine($"Mapped games:  {Settings.Settings.BackloggdGamesList.Count}");
                    sb.AppendLine();
                    sb.AppendLine("=== Playnite ===");
                    sb.AppendLine($"Version: {PlayniteApi.ApplicationInfo.ApplicationVersion}");
                    sb.AppendLine();
                    sb.AppendLine("=== System ===");
                    sb.AppendLine($"OS:         {Environment.OSVersion}");
                    sb.AppendLine($".NET:       {Environment.Version}");
                    sb.AppendLine($"64-bit OS:  {Environment.Is64BitOperatingSystem}");
                    sb.AppendLine($"Processors: {Environment.ProcessorCount}");
                    sb.AppendLine();
                    sb.AppendLine("=== Log File ===");
                    var logPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Playnite", "extensions.log");
                    sb.AppendLine($"Expected path: {logPath}");
                    sb.AppendLine($"Exists:        {File.Exists(logPath)}");
                    sb.AppendLine();
                    sb.AppendLine("=== Backloggd Connectivity ===");
                    sb.AppendLine(backloggdAPI.Exclusive(() => backloggdAPI.RunConnectivityDiagnostics()));
                    report = sb.ToString();
                }, new GlobalProgressOptions("Collecting diagnostics…", cancelable: false));

                if (report != null)
                {
                    var outPath = Path.Combine(GetPluginUserDataPath(), $"diagnostics_{DateTime.Now:yyyy-MM-dd_HH-mm}.txt");
                    File.WriteAllText(outPath, report);
                    PlayniteApi.Dialogs.ShowMessage($"Diagnostics saved to:\n{outPath}", "BackloggdSync");
                    try { System.Diagnostics.Process.Start(GetPluginUserDataPath()); } catch { }
                }
            };

            Settings.LogFilePath = GetPluginUserDataPath();
            Settings.RefreshMappedGames(PlayniteApi);
            Settings.RefreshStatusMappings(PlayniteApi);
            Settings.RefreshPullStatusMappings(PlayniteApi);

            var view = new BackloggdStatusSettingsView();
            view.DataContext = Settings;
            return view;
        }

        // ────────────────────────────────────────────────────────────────────
        // Main menu
        // ────────────────────────────────────────────────────────────────────

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            if (!loggedIn)
            {
                yield return new MainMenuItem
                {
                    MenuSection = "@BackloggdSync",
                    Description = "Sign In",
                    Action = _ =>
                    {
                        using (var v = PlayniteApi.WebViews.CreateView(500, 500))
                            backloggdAPI.Login(v);
                        CheckSignInInBackground();
                    }
                };
            }
            else
            {
                yield return new MainMenuItem
                {
                    MenuSection = "@BackloggdSync",
                    Description = "Sign Out",
                    Action = _ =>
                    {
                        backloggdAPI.Logout();
                        Settings.UpdateUsername("Not signed in");
                    }
                };

                yield return new MainMenuItem
                {
                    MenuSection = "@BackloggdSync",
                    Description = "Refresh All Statuses",
                    Action = _ => RunWithProgress(
                        progress => SyncAll(progress),
                        new GlobalProgressOptions("Refreshing statuses from Backloggd…", cancelable: true))
                };

                yield return new MainMenuItem
                {
                    MenuSection = "@BackloggdSync",
                    Description = "Push playtime for all linked games",
                    Action = _ => PushPlaytimeForAll()
                };
            }

            yield return new MainMenuItem
            {
                MenuSection = "@BackloggdSync",
                Description = "Clear Extension Data",
                Action = _ =>
                {
                    Settings.Settings.BackloggdGamesList.Clear();
                    SavePluginSettings(Settings.Settings);
                }
            };
        }

        // ────────────────────────────────────────────────────────────────────
        // Game context menu
        // ────────────────────────────────────────────────────────────────────

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            var playniteGame = args.Games.First();
            var bg = Settings.Settings.BackloggdGamesList
                .FirstOrDefault(x => x.GameId == playniteGame.Id);

            if (!loggedIn)
            {
                yield return new GameMenuItem
                {
                    MenuSection = "BackloggdSync",
                    Description = "Sign In",
                    Action = _ =>
                    {
                        using (var v = PlayniteApi.WebViews.CreateView(500, 500))
                            backloggdAPI.Login(v);
                        CheckSignInInBackground();
                    }
                };
                yield break;
            }

            if (bg == null || string.IsNullOrEmpty(bg.BackloggdUrl))
            {
                yield return new GameMenuItem
                {
                    MenuSection = "BackloggdSync",
                    Description = "Link to Backloggd…",
                    Action = _ => LinkGame(playniteGame)
                };
                yield break;
            }

            // ── Linked game menu ─────────────────────────────────────────
            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = "Refresh Status",
                Action = _ =>
                {
                    BackloggdGame updated = null;
                    var r = RunWithProgress(progress =>
                    {
                        progress.IsIndeterminate = true;
                        updated = backloggdAPI.Exclusive(() => backloggdAPI.RefreshStatus(bg));
                    }, new GlobalProgressOptions("Refreshing status…", cancelable: true));
                    if (!r.Canceled)
                        ReplaceGame(bg, updated);
                }
            };

            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = bg.BackloggdName   // label — no action
            };

            yield return new GameMenuItem { MenuSection = "BackloggdSync", Description = "-" };

            yield return StatusToggle(bg, "Playing", bg.Playing);
            yield return StatusToggle(bg, "Backlog",  bg.Backlog);
            yield return StatusToggle(bg, "Wishlist", bg.Wishlist);

            yield return new GameMenuItem { MenuSection = "BackloggdSync", Description = "-" };

            // ── Played-status submenu ────────────────────────────────────
            if (bg.Played.HasValue)
            {
                yield return new GameMenuItem
                {
                    MenuSection = "BackloggdSync | Played Status",
                    Description = "Remove Played Status",
                    // Opens the played-type modal, then clicks #unset-played-btn ("Mark as unplayed")
                    Action = _ => ChangeStatusFromMenu(bg, "Removing played status…", fresh =>
                        fresh.Played.HasValue
                            ? new[] { new StatusMappingOperation { Status = "unset-played-btn", PlayedAlreadySet = true } }
                            : new StatusMappingOperation[0])
                };
            }

            foreach (PlayedStatus ps in Enum.GetValues(typeof(PlayedStatus)))
            {
                bool isActive = bg.Played == ps;
                string psName = ps.ToString();
                yield return new GameMenuItem
                {
                    MenuSection = "BackloggdSync | Played Status",
                    Description = Check(isActive) + psName,
                    Action = _ => ChangeStatusFromMenu(bg, $"Setting {psName}…", fresh =>
                        fresh.Played == ps
                            ? new StatusMappingOperation[0]
                            : new[] { new StatusMappingOperation { Status = psName.ToLower(), PlayedAlreadySet = fresh.Played.HasValue } })
                };
            }

            yield return new GameMenuItem { MenuSection = "BackloggdSync", Description = "-" };

            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = "Push playtime to Backloggd",
                Action = _ => PushPlaytimeFromMenu(playniteGame, bg)
            };

            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = "Open on Backloggd",
                Action = _ =>
                {
                    try { System.Diagnostics.Process.Start(bg.BackloggdUrl); }
                    catch (Exception ex) { logger.Error($"Could not open URL: {ex.Message}"); }
                }
            };

            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = "Link to Backloggd…",
                Action = _ => LinkGame(playniteGame)
            };

            yield return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = "Unlink from Backloggd",
                Action = _ =>
                {
                    Settings.Settings.BackloggdGamesList.RemoveAll(x => x.GameId == playniteGame.Id);
                    SavePluginSettings(Settings.Settings);
                }
            };
        }

        // ────────────────────────────────────────────────────────────────────
        // Helpers
        // ────────────────────────────────────────────────────────────────────

        private GameMenuItem StatusToggle(BackloggdGame bg, string statusName, bool isActive)
        {
            return new GameMenuItem
            {
                MenuSection = "BackloggdSync",
                Description = Check(isActive) + statusName,
                // The menu shows a checkmark from the saved state, so clicking means "make it the
                // opposite of what you see". Decide against the live state, not the saved one —
                // otherwise a stale cache makes the click toggle the wrong way.
                Action = _ => ChangeStatusFromMenu(bg, $"Setting {statusName}…", fresh =>
                    GetQuickStatus(fresh, statusName) == !isActive
                        ? new StatusMappingOperation[0]
                        : new[] { new StatusMappingOperation { Status = statusName } })
            };
        }

        private static bool GetQuickStatus(BackloggdGame g, string statusName)
        {
            switch (statusName)
            {
                case "Playing":  return g.Playing;
                case "Backlog":  return g.Backlog;
                case "Wishlist": return g.Wishlist;
                default: throw new ArgumentException($"Not a quick-toggle status: {statusName}");
            }
        }

        /// <summary>
        /// Runs a user-initiated status change: re-reads the live Backloggd state, decides which
        /// clicks are needed against that state, applies them, and stores the result — all while
        /// holding exclusive use of the hidden browser.
        /// </summary>
        private void ChangeStatusFromMenu(BackloggdGame bg, string progressText,
            Func<BackloggdGame, IList<StatusMappingOperation>> plan)
        {
            BackloggdGame updated = null;
            var r = RunWithProgress(progress =>
            {
                progress.IsIndeterminate = true;
                updated = backloggdAPI.Exclusive(() =>
                {
                    var fresh = backloggdAPI.RefreshStatus(bg);
                    if (fresh == null) return null;

                    var ops = plan(fresh);
                    if (ops.Count == 0)
                    {
                        logger.Debug($"'{bg.BackloggdName}': already in the requested state on Backloggd — nothing to click.");
                        return fresh;
                    }
                    foreach (var op in ops)
                        backloggdAPI.SetStatus(bg.BackloggdUrl, op.Status, op.PlayedAlreadySet);
                    return backloggdAPI.RefreshStatus(bg);
                });
            }, new GlobalProgressOptions(progressText, cancelable: true));

            if (r.Canceled)
                return;
            if (updated == null)
                PlayniteApi.Notifications.Add(new NotificationMessage(
                    $"BackloggdSync_fail_{bg.GameId}",
                    $"Backloggd: couldn't update \"{bg.BackloggdName}\". Check that you're signed in; details are in extensions.log.",
                    NotificationType.Error));
            else
                ReplaceGame(bg, updated);
        }

        private void ReplaceGame(BackloggdGame old, BackloggdGame updated)
        {
            if (updated == null) return;
            updated.LastSynced = DateTime.Now;

            // Match by GameId, not by object reference. The stored objects get swapped out from
            // under us (e.g. closing the Add-ons/settings window restores a cloned copy of the
            // settings), so a reference lookup could miss and append a duplicate entry — the
            // context menu then kept showing the old, first entry until a manual refresh.
            var list = Settings.Settings.BackloggdGamesList;
            int idx = list.FindIndex(x => x.GameId == updated.GameId);
            if (idx >= 0)
            {
                list[idx] = updated;
                list.RemoveAll(x => x.GameId == updated.GameId && !ReferenceEquals(x, updated));
            }
            else
                list.Add(updated);

            SavePluginSettings(Settings.Settings);
        }

        /// <summary>
        /// Clears Backloggd game ids stored by 0.5.0-dev builds, which could read the id from the
        /// previous page (e.g. the home page) instead of the game's page. They are re-read
        /// correctly on the next push or status refresh.
        /// </summary>
        private void ResetUnreliableGameIds()
        {
            if (Settings.Settings.GameIdVersion >= 2) return;
            int cleared = 0;
            foreach (var link in Settings.Settings.BackloggdGamesList.Where(l => l.BackloggdGameId.HasValue))
            {
                link.BackloggdGameId = null;
                cleared++;
            }
            Settings.Settings.GameIdVersion = 2;
            SavePluginSettings(Settings.Settings);
            if (cleared > 0) logger.Info($"Cleared {cleared} stored Backloggd game id(s) to re-read them reliably.");
        }

        /// <summary>
        /// Repairs duplicate links (same Playnite game stored more than once) left behind by
        /// earlier versions, keeping the most recently synced entry for each game.
        /// </summary>
        private void RemoveDuplicateLinks()
        {
            var list = Settings.Settings.BackloggdGamesList;
            var deduped = list
                .GroupBy(x => x.GameId)
                .Select(g => g.OrderByDescending(x => x.LastSynced ?? DateTime.MinValue).First())
                .ToList();
            if (deduped.Count == list.Count) return;

            logger.Info($"Removed {list.Count - deduped.Count} duplicate Backloggd link(s).");
            list.Clear();
            list.AddRange(deduped);
            SavePluginSettings(Settings.Settings);
        }

        private void SyncAll(GlobalProgressActionArgs args = null)
        {
            logger.Info("SyncAll started.");
            var games = Settings.Settings.BackloggdGamesList.ToList();
            if (args != null) args.ProgressMaxValue = games.Count;

            for (int i = 0; i < games.Count; i++)
            {
                if (args?.CancelToken.IsCancellationRequested == true) break;
                var bg = games[i];
                if (args != null)
                {
                    args.Text = $"Syncing {bg.BackloggdName} ({i + 1}/{games.Count})";
                    args.CurrentProgressValue = i + 1;
                }
                if (PlayniteApi.Database.Games.FirstOrDefault(g => g.Id == bg.GameId) == null)
                {
                    Settings.Settings.BackloggdGamesList.Remove(bg);
                    logger.Info($"Removed stale entry for game ID {bg.GameId}.");
                    continue;
                }
                // Lock per game (not for the whole loop) so menu actions can slip in between games
                ReplaceGame(bg, backloggdAPI.Exclusive(() => backloggdAPI.RefreshStatus(bg)));
            }
            SavePluginSettings(Settings.Settings);
            logger.Info("SyncAll complete.");
        }

        private void LinkGame(Game playniteGame)
        {
            List<BackloggdSearchResult> results = null;
            var searchResult = RunWithProgress(args =>
            {
                args.IsIndeterminate = true;
                results = backloggdAPI.Exclusive(() => backloggdAPI.SearchGames(playniteGame.Name));
            }, new GlobalProgressOptions($"Searching for \"{playniteGame.Name}\"…", cancelable: true));

            if (searchResult.Canceled) return;

            if (results == null || results.Count == 0)
            {
                PlayniteApi.Dialogs.ShowMessage(
                    $"No Backloggd results found for \"{playniteGame.Name}\".",
                    "BackloggdSync");
                return;
            }

            var dialog = new Views.GameSearchDialog(playniteGame.Name, results)
            {
                Owner = Application.Current.MainWindow
            };

            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                BackloggdGame linked = null;
                RunWithProgress(args =>
                {
                    args.IsIndeterminate = true;
                    linked = backloggdAPI.Exclusive(() => backloggdAPI.GetGameFromURL(dialog.Result.Url, playniteGame.Id));
                }, new GlobalProgressOptions($"Fetching \"{dialog.Result.Title}\"…"));

                if (linked != null)
                {
                    linked.LastSynced = DateTime.Now;
                    Settings.Settings.BackloggdGamesList.RemoveAll(x => x.GameId == playniteGame.Id);
                    Settings.Settings.BackloggdGamesList.Add(linked);
                    SavePluginSettings(Settings.Settings);
                }
            }
        }

        /// <summary>
        /// Pushes one mapping to Backloggd. Caller must hold backloggdAPI.Exclusive().
        /// Returns the game's state after the push (or the input if it failed).
        /// </summary>
        private BackloggdGame ApplyStatusMapping(BackloggdGame bg, CompletionStatusMapping mapping)
        {
            try
            {
                // Status buttons are toggles: compute clicks from the LIVE state, not the saved
                // copy, or a change made on the website since the last sync gets flipped back.
                var fresh = backloggdAPI.RefreshStatus(bg);
                if (fresh == null)
                {
                    logger.Warn($"Status mapping push for '{bg.BackloggdName}' skipped — could not read its current Backloggd state.");
                    return bg;
                }

                var ops = StatusMappingResolver.ComputeOperations(fresh, mapping);
                if (ops.Count == 0)
                {
                    logger.Debug($"Skipping status mapping push for '{bg.BackloggdName}' — already matches the mapped state.");
                    ReplaceGame(bg, fresh);
                    return fresh;
                }

                foreach (var op in ops)
                    backloggdAPI.SetStatus(bg.BackloggdUrl, op.Status, op.PlayedAlreadySet);

                var updated = backloggdAPI.RefreshStatus(bg);
                ReplaceGame(bg, updated);
                logger.Info($"Synced completion status change for '{bg.BackloggdName}' -> {ops.Count} operation(s) applied.");
                return updated ?? bg;
            }
            catch (Exception ex)
            {
                logger.Error($"Status mapping push failed for GameId={bg.GameId}: {ex.Message}");
                return bg;
            }
        }

        // Returns a copy of bg with Playing/Backlog/Wishlist/Played updated per mapping's
        // non-Unchanged dimensions — used to preview the resulting state without touching the network.
        private static BackloggdGame SimulateApply(BackloggdGame bg, CompletionStatusMapping mapping)
        {
            var simulated = new BackloggdGame
            {
                GameId = bg.GameId,
                BackloggdName = bg.BackloggdName,
                BackloggdUrl = bg.BackloggdUrl,
                Playing = mapping.Playing == TriState.Unchanged ? bg.Playing : mapping.Playing == TriState.On,
                Backlog = mapping.Backlog == TriState.Unchanged ? bg.Backlog : mapping.Backlog == TriState.On,
                Wishlist = mapping.Wishlist == TriState.Unchanged ? bg.Wishlist : mapping.Wishlist == TriState.On,
                Played = bg.Played
            };

            switch (mapping.Played)
            {
                case PlayedTargetState.Unchanged: break;
                case PlayedTargetState.Clear: simulated.Played = null; break;
                default: simulated.Played = (PlayedStatus)Enum.Parse(typeof(PlayedStatus), mapping.Played.ToString()); break;
            }

            return simulated;
        }

        // ── Push: "Apply Status Mappings Now" — build candidates, then apply on confirmation ──

        private List<PendingMapping> BuildPushCandidates()
        {
            var candidates = new List<PendingMapping>();
            foreach (var bg in Settings.Settings.BackloggdGamesList)
            {
                var playniteGame = PlayniteApi.Database.Games.FirstOrDefault(g => g.Id == bg.GameId);
                if (playniteGame == null) continue;

                var mapping = Settings.Settings.StatusMappings
                    .FirstOrDefault(m => m.CompletionStatusId == playniteGame.CompletionStatusId);
                if (mapping == null || StatusMappingResolver.IsNoOpMapping(mapping)) continue;
                if (StatusMappingResolver.ComputeOperations(bg, mapping).Count == 0) continue;

                candidates.Add(new PendingMapping { Game = bg, Mapping = mapping });
            }
            return candidates;
        }

        private List<Views.StatusMappingReportRow> ApplyPushCandidates(List<PendingMapping> candidates, GlobalProgressActionArgs args)
        {
            var report = new List<Views.StatusMappingReportRow>();

            {
                args.ProgressMaxValue = candidates.Count;
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (args.CancelToken.IsCancellationRequested) break;
                    var bg = candidates[i].Game;
                    var mapping = candidates[i].Mapping;
                    args.CurrentProgressValue = i + 1;
                    args.Text = $"Applying mapping to {bg.BackloggdName} ({i + 1}/{candidates.Count})…";

                    string oldSummary = BackloggdStatusSettingsViewModel.BuildStatusSummary(bg);
                    // Previously the summary was read from the old object, so the report never showed a change
                    var after = backloggdAPI.Exclusive(() => ApplyStatusMapping(bg, mapping));
                    string newSummary = BackloggdStatusSettingsViewModel.BuildStatusSummary(after);

                    report.Add(new Views.StatusMappingReportRow
                    {
                        GameName  = bg.BackloggdName,
                        OldStatus = oldSummary,
                        NewStatus = newSummary,
                        Changed   = oldSummary != newSummary
                    });
                }
                logger.Info($"Apply Status Mappings complete — {report.Count} game(s) processed.");
            }

            return report;
        }

        // ── Pull: "Pull from Backloggd Now" — build candidates, then apply on confirmation ──

        private class PullCandidate
        {
            public BackloggdGame OriginalBg;  // the object currently stored in BackloggdGamesList — needed by ReplaceGame to find it
            public BackloggdGame RefreshedBg; // freshly re-scraped state from backloggdAPI.RefreshStatus
            public Game PlayniteGame;
            public Guid TargetCompletionStatusId;
            public string OldCompletionStatusName;
            public string NewCompletionStatusName;
        }

        private List<PullCandidate> BuildPullCandidates(GlobalProgressActionArgs args)
        {
            var candidates = new List<PullCandidate>();
            var games = Settings.Settings.BackloggdGamesList.ToList();
            args.ProgressMaxValue = games.Count;

            for (int i = 0; i < games.Count; i++)
            {
                if (args.CancelToken.IsCancellationRequested) break;
                var bg = games[i];
                args.CurrentProgressValue = i + 1;
                args.Text = $"Checking {bg.BackloggdName} ({i + 1}/{games.Count})…";

                var playniteGame = PlayniteApi.Database.Games.FirstOrDefault(g => g.Id == bg.GameId);
                if (playniteGame == null || string.IsNullOrEmpty(bg.BackloggdUrl)) continue;

                var refreshed = backloggdAPI.Exclusive(() => backloggdAPI.RefreshStatus(bg));
                if (refreshed == null) continue;

                var sourceStatus = StatusMappingResolver.ResolvePullSourceStatus(refreshed);
                if (sourceStatus == null) continue;

                var mapping = Settings.Settings.PullStatusMappings
                    .FirstOrDefault(m => m.BackloggdSourceStatus == sourceStatus.Value);
                if (mapping == null || mapping.TargetCompletionStatusId == null) continue;
                if (mapping.TargetCompletionStatusId.Value == playniteGame.CompletionStatusId) continue;

                string oldName = PlayniteApi.Database.CompletionStatuses
                    .FirstOrDefault(s => s.Id == playniteGame.CompletionStatusId)?.Name ?? "(none)";
                string newName = PlayniteApi.Database.CompletionStatuses
                    .FirstOrDefault(s => s.Id == mapping.TargetCompletionStatusId.Value)?.Name ?? "(unknown)";

                candidates.Add(new PullCandidate
                {
                    OriginalBg = bg,
                    RefreshedBg = refreshed,
                    PlayniteGame = playniteGame,
                    TargetCompletionStatusId = mapping.TargetCompletionStatusId.Value,
                    OldCompletionStatusName = oldName,
                    NewCompletionStatusName = newName
                });
            }
            return candidates;
        }

        private List<Views.StatusMappingReportRow> ApplyPullCandidates(List<PullCandidate> candidates)
        {
            var report = new List<Views.StatusMappingReportRow>();

            foreach (var candidate in candidates)
            {
                lock (pullSuppressLock) { pullSuppressedGameIds.Add(candidate.PlayniteGame.Id); }
                try
                {
                    candidate.PlayniteGame.CompletionStatusId = candidate.TargetCompletionStatusId;
                    PlayniteApi.Database.Games.Update(candidate.PlayniteGame);
                    ReplaceGame(candidate.OriginalBg, candidate.RefreshedBg);
                }
                finally
                {
                    lock (pullSuppressLock) { pullSuppressedGameIds.Remove(candidate.PlayniteGame.Id); }
                }

                report.Add(new Views.StatusMappingReportRow
                {
                    GameName  = candidate.RefreshedBg.BackloggdName,
                    OldStatus = candidate.OldCompletionStatusName,
                    NewStatus = candidate.NewCompletionStatusName,
                    Changed   = true
                });
            }

            logger.Info($"Pull From Backloggd complete — {report.Count} game(s) updated.");
            return report;
        }

        private static string Check(bool active) => active ? "✓ " : "  ";
    }

    public static class PlayniteApiProvider
    {
        public static IPlayniteAPI Api { get; set; }
    }
}
