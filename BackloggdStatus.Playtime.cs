using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BackloggdSync
{
    /// <summary>
    /// Playtime sync: sets the Time Played of each linked game's CURRENT Backloggd log to exactly
    /// the playtime Playnite recorded. Total log time only — journal days are never written, and
    /// logs with "Sync sessions" on are skipped (their time is the sum of their journal days).
    /// </summary>
    public partial class BackloggdStatus
    {
        // ── After a game closes ──────────────────────────────────────────────

        private const ulong MinSessionSeconds = 60;

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            var mode = Settings.Settings.PlaytimeAfterGame;
            logger.Info($"OnGameStopped: '{args?.Game?.Name}' after {args?.ElapsedSeconds}s, playtime setting '{mode}'.");
            if (args?.Game == null) return;
            if (mode == PlaytimeAutoSync.Off) { logger.Info("OnGameStopped: playtime sync after games is Off — skipping."); return; }

            // Games started through a launcher hand-off (Steam → Ubisoft Connect → game, etc.) can make
            // Playnite report "stopped" seconds after starting, while the game is still running.
            // No real session is that short, so don't prompt for it.
            if (args.ElapsedSeconds < MinSessionSeconds)
            {
                logger.Info($"OnGameStopped: '{args.Game.Name}' ran only {args.ElapsedSeconds}s — treated as a launcher hand-off, not a play session. Skipping.");
                return;
            }

            var bg = Settings.Settings.BackloggdGamesList.FirstOrDefault(x => x.GameId == args.Game.Id);
            if (bg == null) { logger.Info($"OnGameStopped: '{args.Game.Name}' is not linked to Backloggd — skipping."); return; }

            // No check of the startup sign-in flag here: it's only set once when Playnite starts and
            // can be stale. If you really aren't signed in, the push itself reports it.

            if (mode == PlaytimeAutoSync.Ask)
            {
                bool yes = false, remember = false;
                try
                {
                    Application.Current.Dispatcher.Invoke(() => yes = AskToSyncPlaytime(args.Game, out remember));
                }
                catch (Exception ex)
                {
                    // Fall back to Playnite's standard Yes/No box rather than silently doing nothing.
                    logger.Error($"OnGameStopped: playtime prompt failed, using a plain Yes/No box instead: {ex}");
                    yes = PlayniteApi.Dialogs.ShowMessage(
                        $"Do you want to sync your new playtime for \"{args.Game.Name}\" to Backloggd?",
                        "BackloggdSync", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                }
                logger.Info($"OnGameStopped: prompt answered {(yes ? "Yes" : "No")}{(remember ? " (remember)" : "")}.");
                if (remember)
                {
                    Settings.Settings.PlaytimeAfterGame = yes ? PlaytimeAutoSync.Always : PlaytimeAutoSync.Off;
                    SavePluginSettings(Settings.Settings);
                    logger.Info($"Playtime after game: remembered '{Settings.Settings.PlaytimeAfterGame}'.");
                }
                if (!yes) return;
            }

            // Background, so closing a game never freezes Playnite; result shown as a notification.
            var gameId = args.Game.Id;
            Task.Run(() =>
            {
                try
                {
                    // Read the game fresh from the database so the just-finished session is included.
                    var game = PlayniteApi.Database.Games.Get(gameId);
                    var link = Settings.Settings.BackloggdGamesList.FirstOrDefault(x => x.GameId == gameId);
                    if (game == null || link == null) return;

                    var result = PushPlaytime(game, link, dryRun: false);
                    if (result.NeedsNewLog)
                    {
                        bool create = false;
                        Application.Current.Dispatcher.Invoke(() => create = AskToCreateLog(game, result));
                        if (!create) return;
                        result = PushPlaytime(game, link, dryRun: false, createIfMissing: true);
                    }
                    NotifyPlaytimeResult(game, result);
                }
                catch (Exception ex)
                {
                    logger.Error($"OnGameStopped: playtime push failed: {ex}");
                }
            });
        }

        private bool AskToSyncPlaytime(Game game, out bool remember)
        {
            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });
            window.Title = "BackloggdSync";
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.ResizeMode = ResizeMode.NoResize;
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var text = new TextBlock
            {
                Text = $"Do you want to sync your new playtime for \"{game.Name}\" " +
                       $"({PlaytimeResult.FormatMinutes(ToMinutes(game.Playtime))}) to Backloggd?",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420,
                Margin = new Thickness(0, 0, 0, 12)
            };
            var neverAsk = new CheckBox { Content = "Never ask again (remember my answer)", Margin = new Thickness(0, 0, 0, 16) };
            var yesButton = new Button { Content = "Yes", MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var noButton = new Button { Content = "No", MinWidth = 80, IsCancel = true };
            yesButton.Click += (s, e) => window.DialogResult = true;
            noButton.Click += (s, e) => window.DialogResult = false;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(yesButton);
            buttons.Children.Add(noButton);

            // Use the Playnite theme's text style and font (plain WPF text falls back to Segoe UI).
            // DynamicResource-style references: if a theme lacks a key, the default stays.
            text.SetResourceReference(FrameworkElement.StyleProperty, "BaseTextBlockStyle");
            window.SetResourceReference(Control.FontFamilyProperty, "FontFamily");
            window.SetResourceReference(Control.FontSizeProperty, "FontSize");

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(text);
            panel.Children.Add(neverAsk);
            panel.Children.Add(buttons);
            window.Content = panel;

            bool answer = window.ShowDialog() == true;
            remember = neverAsk.IsChecked == true;
            return answer;
        }

        // ── Menu: one game ───────────────────────────────────────────────────

        private void PushPlaytimeFromMenu(Game game, BackloggdGame bg)
        {
            PlaytimeResult result = null;
            PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                progress.IsIndeterminate = true;
                var fresh = PlayniteApi.Database.Games.Get(game.Id) ?? game;
                result = PushPlaytime(fresh, bg, dryRun: false);
            }, new GlobalProgressOptions($"Pushing playtime for {game.Name}…", cancelable: false));

            if (result != null && result.NeedsNewLog)
            {
                if (!AskToCreateLog(game, result)) return;
                PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
                {
                    progress.IsIndeterminate = true;
                    var fresh = PlayniteApi.Database.Games.Get(game.Id) ?? game;
                    result = PushPlaytime(fresh, bg, dryRun: false, createIfMissing: true);
                }, new GlobalProgressOptions($"Creating a log for {game.Name}…", cancelable: false));
            }

            if (result != null)
                PlayniteApi.Dialogs.ShowMessage(DescribeResult(game, result), "BackloggdSync",
                    MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        /// <summary>Asks before creating a game's first Backloggd log. Call on the UI thread.</summary>
        private bool AskToCreateLog(Game game, PlaytimeResult r)
        {
            string status = StatusRuleFor(game) != null
                ? $"Its Backloggd status will be set by your Sync to Backloggd rule for \"{CompletionStatusName(game)}\"."
                : "Its Backloggd status stays as it is (no Sync to Backloggd rule for its Completion Status).";
            return PlayniteApi.Dialogs.ShowMessage(
                $"\"{game.Name}\" has no log on Backloggd yet.\n\n" +
                $"Create one (\"Playnite\", started today) with {PlaytimeResult.FormatMinutes(r.NewMinutes)}? {status}",
                "BackloggdSync", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        /// <summary>The game's Sync to Backloggd rule, or null if it has none (or it changes nothing).</summary>
        private CompletionStatusMapping StatusRuleFor(Game game)
        {
            var rule = Settings.Settings.StatusMappings.FirstOrDefault(m => m.CompletionStatusId == game.CompletionStatusId);
            return rule == null || StatusMappingResolver.IsNoOpMapping(rule) ? null : rule;
        }

        private string CompletionStatusName(Game game) =>
            PlayniteApi.Database.CompletionStatuses.Get(game.CompletionStatusId)?.Name ?? "no Completion Status";

        // ── Menu: all linked games ───────────────────────────────────────────

        private class PlaytimeRow
        {
            public Game Game;
            public BackloggdGame Link;
            public PlaytimeResult Result;
        }

        private void PushPlaytimeForAll()
        {
            var linked = Settings.Settings.BackloggdGamesList.ToList();
            var rows = new List<PlaytimeRow>();

            // 1) Preview: read every log, change nothing.
            var preview = PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                progress.ProgressMaxValue = linked.Count;
                for (int i = 0; i < linked.Count; i++)
                {
                    if (progress.CancelToken.IsCancellationRequested) return;
                    var link = linked[i];
                    var game = PlayniteApi.Database.Games.Get(link.GameId);
                    progress.CurrentProgressValue = i + 1;
                    progress.Text = $"Checking playtime on Backloggd… {i + 1}/{linked.Count}\n{game?.Name}";
                    if (game == null) continue;
                    rows.Add(new PlaytimeRow { Game = game, Link = link, Result = PushPlaytime(game, link, dryRun: true) });
                }
            }, new GlobalProgressOptions("Checking playtime on Backloggd…", cancelable: true) { IsIndeterminate = false });
            if (preview.Canceled) return;

            var toUpdate = rows.Where(r => r.Result.WouldChange).ToList();
            var toCreate = rows.Where(r => r.Result.NeedsNewLog).ToList();
            var toPush = toUpdate.Concat(toCreate).ToList();
            var lower = toUpdate.Where(r => r.Result.IsLower).ToList();

            if (!ShowPlaytimePreview(rows, toUpdate, toCreate, lower))
                return;

            // 2) Push only the previewed changes.
            int saved = 0;
            var failed = new List<string>();
            PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                progress.ProgressMaxValue = toPush.Count;
                for (int i = 0; i < toPush.Count; i++)
                {
                    if (progress.CancelToken.IsCancellationRequested) return;
                    var row = toPush[i];
                    progress.CurrentProgressValue = i + 1;
                    progress.Text = $"Pushing playtime… {i + 1}/{toPush.Count}\n{row.Game.Name}";
                    var result = PushPlaytime(row.Game, row.Link, dryRun: false, createIfMissing: row.Result.NeedsNewLog);
                    if (result.Ok) saved++;
                    else failed.Add($"{row.Game.Name}: {DescribeReason(result)}");
                }
            }, new GlobalProgressOptions("Pushing playtime…", cancelable: true) { IsIndeterminate = false });

            var done = new StringBuilder($"Playtime pushed for {saved} game(s).");
            if (failed.Count > 0)
            {
                done.AppendLine().AppendLine().AppendLine($"{failed.Count} failed:");
                foreach (var f in failed.Take(15)) done.AppendLine("  • " + f);
                if (failed.Count > 15) done.AppendLine($"  …and {failed.Count - 15} more (see extensions.log)");
            }
            PlayniteApi.Dialogs.ShowMessage(done.ToString(), "BackloggdSync");
        }

        // ── Push all: preview window with expandable groups ─────────────────

        private static string Games(int n) => n == 1 ? "1 game" : $"{n} games";
        private static string Time(long minutes) => PlaytimeResult.FormatMinutes(minutes);

        /// <summary>
        /// Shows what Push all would do, grouped into sections you can open to see every game.
        /// Returns true when the user chooses to push. Call on the UI thread.
        /// </summary>
        private bool ShowPlaytimePreview(List<PlaytimeRow> rows, List<PlaytimeRow> toUpdate,
            List<PlaytimeRow> toCreate, List<PlaytimeRow> lower)
        {
            var higher    = toUpdate.Except(lower).ToList();
            var unchanged = rows.Where(r => r.Result.Reason == "unchanged").ToList();
            var noTime    = rows.Where(r => r.Result.Reason == "no-playtime").ToList();
            var journal   = rows.Where(r => r.Result.Reason == "sync-sessions").ToList();
            var failed    = rows.Where(r => !r.Result.Ok && !new[] { "no-playtime", "sync-sessions", "no-log" }.Contains(r.Result.Reason)).ToList();
            bool anything = toUpdate.Count + toCreate.Count > 0;

            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false, ShowMaximizeButton = false, ShowCloseButton = true
            });
            window.Title = "BackloggdSync — Push playtime";
            window.Width = 620;
            window.SizeToContent = SizeToContent.Height;
            window.MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 120);
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.SetResourceReference(Control.FontFamilyProperty, "FontFamily");
            window.SetResourceReference(Control.FontSizeProperty, "FontSize");

            var list = new StackPanel();
            TextBlock Line(string text, double opacity = 1, Thickness? margin = null)
            {
                var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity, Margin = margin ?? new Thickness(0, 0, 0, 2) };
                t.SetResourceReference(FrameworkElement.StyleProperty, "BaseTextBlockStyle");
                return t;
            }
            // One section: a clickable header ("26 games will go DOWN") that opens the full list.
            void Section(string header, List<PlaytimeRow> items, Func<PlaytimeRow, string> line, bool open = false, string note = null)
            {
                if (items.Count == 0) return;
                var body = new StackPanel { Margin = new Thickness(20, 4, 0, 8) };
                if (note != null) body.Children.Add(Line(note, 0.65, new Thickness(0, 0, 0, 6)));
                foreach (var r in items.OrderBy(r => r.Game.Name, StringComparer.CurrentCultureIgnoreCase))
                    body.Children.Add(Line(line(r)));
                list.Children.Add(new Expander { Header = header, IsExpanded = open, Content = body, Margin = new Thickness(0, 0, 0, 6) });
            }

            list.Children.Add(Line(anything ? "Click a section to see its games." : "Nothing to push: every linked game already matches or was skipped.",
                                   0.65, new Thickness(0, 0, 0, 10)));
            Section($"{Games(lower.Count)} will go DOWN", lower,
                    r => $"{r.Game.Name}: {Time(r.Result.OldMinutes)} → {Time(r.Result.NewMinutes)}", open: true,
                    note: "Playnite has less time than the CURRENT Backloggd log.");
            Section($"{Games(higher.Count)} will get more time", higher,
                    r => $"{r.Game.Name}: {Time(r.Result.OldMinutes)} → {Time(r.Result.NewMinutes)}");
            Section($"{Games(toCreate.Count)} will get a new log", toCreate,
                    r => $"{r.Game.Name}: {Time(r.Result.NewMinutes)}",
                    note: "New log \"Playnite\", started today; status set by your Sync to Backloggd rules.");
            Section($"{Games(failed.Count)} could not be checked", failed,
                    r => $"{r.Game.Name}: {DescribeReason(r.Result)}", open: true);
            Section($"Skipped: {Games(unchanged.Count)} already match", unchanged,
                    r => $"{r.Game.Name}: {Time(r.Result.NewMinutes)}");
            Section($"Skipped: {Games(journal.Count)} with \"Sync sessions\" on", journal,
                    r => r.Game.Name, note: "Their time is the sum of their journal days, which BackloggdSync doesn't write.");
            Section($"Skipped: {Games(noTime.Count)} with no Playnite playtime", noTime, r => r.Game.Name);

            var push = new Button { Content = $"Push {Games(toUpdate.Count + toCreate.Count)}", Padding = new Thickness(12, 4, 12, 4),
                                    Margin = new Thickness(0, 0, 8, 0), IsDefault = true, Visibility = anything ? Visibility.Visible : Visibility.Collapsed };
            var cancel = new Button { Content = anything ? "Cancel" : "Close", Padding = new Thickness(12, 4, 12, 4), MinWidth = 80, IsCancel = true };
            push.Click += (s, e) => window.DialogResult = true;
            cancel.Click += (s, e) => window.DialogResult = false;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(push);
            buttons.Children.Add(cancel);

            var layout = new DockPanel { Margin = new Thickness(20) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);
            layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            window.Content = layout;

            return window.ShowDialog() == true && anything;
        }

        // ── Core ─────────────────────────────────────────────────────────────

        /// <summary>Pushes (or previews) one game's playtime. Safe to call from a background thread.</summary>
        private PlaytimeResult PushPlaytime(Game game, BackloggdGame link, bool dryRun, bool createIfMissing = false)
        {
            long minutes = ToMinutes(game.Playtime);
            if (minutes <= 0)
                return PlaytimeResult.Fail("no-playtime", "Playnite has no playtime for this game.");

            try
            {
                return backloggdAPI.Exclusive(() =>
                {
                    if (!link.BackloggdGameId.HasValue)
                    {
                        link.BackloggdGameId = backloggdAPI.GetBackloggdGameId(link.BackloggdUrl);
                        if (!link.BackloggdGameId.HasValue)
                            return PlaytimeResult.Fail("no-game-id", "Could not read the game's id from its Backloggd page.");
                        SavePluginSettings(Settings.Settings);
                    }
                    var result = backloggdAPI.SyncPlaytime(link.BackloggdGameId.Value, minutes, dryRun,
                        createIfMissing, link.BackloggdUrl, PlatformHints(game));

                    // New log → give the game the Backloggd status from the Sync to Backloggd rule
                    // for its Playnite Completion Status (no rule → status left as it was).
                    var rule = StatusRuleFor(game);
                    if (result.Created && result.Ok && rule != null)
                    {
                        var after = ApplyStatusMapping(link, rule);
                        result.StatusSummary = BackloggdStatusSettingsViewModel.BuildStatusSummary(after);
                    }
                    return result;
                });
            }
            catch (Exception ex)
            {
                logger.Error($"Playtime push failed for '{game.Name}': {ex}");
                return PlaytimeResult.Fail("error", ex.Message);
            }
        }

        private static long ToMinutes(ulong playtimeSeconds) => (long)(playtimeSeconds / 60);

        // Playnite platform specification id → Backloggd platform code (as in its platform list).
        private static readonly Dictionary<string, string> BackloggdPlatformBySpecId =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "pc_windows", "win" }, { "pc_linux", "linux" }, { "macintosh", "mac" }, { "pc_dos", "dos" },
            { "sony_playstation", "ps" }, { "sony_playstation2", "ps2" }, { "sony_playstation3", "ps3" },
            { "sony_playstation4", "ps4--1" }, { "sony_playstation5", "ps5" }, { "sony_psp", "psp" }, { "sony_vita", "psvita" },
            { "xbox", "xbox" }, { "xbox360", "xbox360" }, { "xbox_one", "xboxone" }, { "xbox_series", "series-x-s" },
            { "nintendo_switch", "switch" }, { "nintendo_switch2", "switch-2" }, { "nintendo_3ds", "3ds" }, { "nintendo_ds", "nds" },
            { "nintendo_wii", "wii" }, { "nintendo_wiiu", "wiiu" }, { "nintendo_gamecube", "ngc" }, { "nintendo_64", "n64" },
            { "nintendo_nes", "nes" }, { "nintendo_super_nes", "snes" }, { "nintendo_gameboy", "gb" },
            { "nintendo_gameboycolor", "gbc" }, { "nintendo_gameboyadvance", "gba" }, { "nintendo_virtualboy", "virtualboy" },
            { "sega_genesis", "genesis-slash-megadrive" }, { "sega_saturn", "saturn" }, { "sega_dreamcast", "dc" },
            { "sega_mastersystem", "sms" }, { "sega_gamegear", "gamegear" }, { "sega_cd", "sega-cd" }, { "sega_32x", "sega32" },
            { "android", "android" }, { "apple_ios", "ios" }, { "atari_2600", "atari2600" }, { "atari_jaguar", "jaguar" },
            { "atari_lynx", "lynx" }, { "commodore_64", "c64" }, { "commodore_amiga", "amiga" }, { "nec_turbografx_16", "turbografx16--1" }
        };

        /// <summary>
        /// The game's Playnite platforms as Backloggd platform codes or names, most likely first.
        /// Used only when creating a new log; unknown platforms are left out.
        /// </summary>
        private static List<string> PlatformHints(Game game)
        {
            var hints = new List<string>();
            foreach (var platform in game.Platforms ?? new List<Platform>())
            {
                if (!string.IsNullOrEmpty(platform.SpecificationId) &&
                    BackloggdPlatformBySpecId.TryGetValue(platform.SpecificationId, out string code))
                    hints.Add(code);
                if (string.IsNullOrEmpty(platform.Name)) continue;
                // Names as a fallback: Backloggd says "PlayStation 4", Playnite "Sony PlayStation 4".
                string name = platform.Name.Trim();
                hints.Add(name);
                foreach (var prefix in new[] { "Sony ", "Microsoft " })
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) hints.Add(name.Substring(prefix.Length));
                if (name.Equals("PC (Windows)", StringComparison.OrdinalIgnoreCase)) hints.Add("win");
            }
            return hints.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private void NotifyPlaytimeResult(Game game, PlaytimeResult result)
        {
            if (result.Reason == "unchanged") return; // nothing happened, nothing to say
            if (result.Ok && !Settings.Settings.PlaytimeNotifyOnSuccess)
            {
                logger.Info($"Playtime synced for '{game.Name}' (success notification turned off).");
                return; // failures below are always shown, so nothing fails silently
            }
            PlayniteApi.Notifications.Add(new NotificationMessage(
                $"BackloggdSync_playtime_{game.Id}",
                DescribeResult(game, result),
                result.Ok ? NotificationType.Info : NotificationType.Error));
        }

        private static string DescribeResult(Game game, PlaytimeResult r)
        {
            string log = string.IsNullOrEmpty(r.LogTitle) ? "current log" : $"log \"{r.LogTitle}\"";
            switch (r.Reason)
            {
                case "created":
                    return $"BackloggdSync: {game.Name} — created a log with {PlaytimeResult.FormatMinutes(r.NewMinutes)}" +
                           (string.IsNullOrEmpty(r.PlatformName) ? "." : $" ({r.PlatformName}).") +
                           (string.IsNullOrEmpty(r.StatusSummary) ? "" : $" Status: {r.StatusSummary}.");
                case "saved":
                    return $"BackloggdSync: {game.Name} — {log} set to {PlaytimeResult.FormatMinutes(r.NewMinutes)} " +
                           $"(was {PlaytimeResult.FormatMinutes(r.OldMinutes)}).";
                case "unchanged":
                    return $"BackloggdSync: {game.Name} — {log} already has {PlaytimeResult.FormatMinutes(r.NewMinutes)}.";
                default:
                    return $"BackloggdSync: {game.Name} — playtime not synced: {DescribeReason(r)}";
            }
        }

        private static string DescribeReason(PlaytimeResult r)
        {
            switch (r.Reason)
            {
                case "no-playtime":   return "Playnite has no playtime for this game.";
                case "sync-sessions": return "this log has \"Sync sessions\" on, so its time is the sum of its journal days. " +
                                             "Turn off Sync sessions for this log on Backloggd if you want BackloggdSync to manage it.";
                case "no-log":        return "the game has no log on Backloggd yet.";
                case "fetch-failed":  return $"Backloggd didn't return the game's logs (HTTP {r.Status}). Are you signed in?";
                case "no-game-id":    return "could not read the game's id from its Backloggd page.";
                case "no-user-id":    return "could not find your Backloggd user id — are you signed in?";
                case "save-failed":   return $"Backloggd rejected the change (HTTP {r.Status}).";
                case "not-verified":  return $"Backloggd accepted the change but reports {PlaytimeResult.FormatMinutes(r.VerifiedMinutes)} afterwards.";
                default:              return string.IsNullOrEmpty(r.Message) ? "unexpected error (see extensions.log)." : r.Message;
            }
        }
    }
}
