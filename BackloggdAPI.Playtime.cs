using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BackloggdSync
{
    /// <summary>
    /// Outcome of one playtime push (or preview) for one game, as reported by the page script.
    /// </summary>
    public class PlaytimeResult
    {
        /// <summary>True when the log now has the requested time (or already had it).</summary>
        public bool Ok { get; set; }

        /// <summary>
        /// saved · unchanged · preview · sync-sessions · no-log · no-user-id ·
        /// save-failed · not-verified · no-game-id · error
        /// </summary>
        public string Reason { get; set; }

        public string Message { get; set; }
        public string LogTitle { get; set; }
        public int LogCount { get; set; }
        public bool SyncSessions { get; set; }
        public long OldMinutes { get; set; }
        public long NewMinutes { get; set; }
        public long VerifiedMinutes { get; set; } = -1;
        /// <summary>A new log was created (the game had none).</summary>
        public bool Created { get; set; }
        /// <summary>Platform put on a newly created log, if any (e.g. "Windows PC").</summary>
        public string PlatformName { get; set; }
        /// <summary>Backloggd status set on a newly created log from the Sync to Backloggd rules, if any.</summary>
        public string StatusSummary { get; set; }
        public int Status { get; set; }

        public bool WouldChange => Reason == "preview";
        public bool NeedsNewLog => Reason == "no-log";
        public bool IsLower => NewMinutes < OldMinutes;

        public static PlaytimeResult Fail(string reason, string message = null) =>
            new PlaytimeResult { Ok = false, Reason = reason, Message = message };

        public static string FormatMinutes(long minutes) =>
            minutes < 60 ? $"{minutes}m" : $"{minutes / 60}h {minutes % 60:00}m";
    }

    public partial class BackloggdAPI
    {
        /// <summary>
        /// Looks up Backloggd's numeric game id by opening the game page.
        /// Caller must hold Exclusive().
        /// </summary>
        public int? GetBackloggdGameId(string gameUrl)
        {
            NavigateTo(gameUrl, GamePageIdSelector, forceReload: false);

            // NavigateAndWait can return before the new page has replaced the old one. Reading
            // [game_id] too early picked an id from the PREVIOUS page (e.g. the home page, which
            // lists many games). So wait until the browser is really on this game's page and its
            // own controls exist, and only read the id from those controls.
            string expected = Serialization.ToJson(gameUrl.TrimEnd('/').ToLowerInvariant());
            string onGamePage =
                $"location.href.split('?')[0].split('#')[0].replace(/\\/$/, '').toLowerCase() === {expected}" +
                $" && document.querySelector('{SelGamePageAwaiter}') !== null" +
                $" && document.querySelector('{GamePageIdSelector}') !== null";
            if (!WaitForCondition(onGamePage, maxAttempts: 40, delayMs: 250))
            {
                logger.Warn($"GetBackloggdGameId: game page {gameUrl} did not load (now on '{webView.GetCurrentAddress()}').");
                return null;
            }
            var value = EvaluateString($"document.querySelector('{GamePageIdSelector}').getAttribute('game_id')");
            logger.Debug($"GetBackloggdGameId: {gameUrl} → {value}");
            return int.TryParse(value, out int id) ? id : (int?)null;
        }

        /// <summary>
        /// Elements on a game page that belong to THAT game (the "Like" and "add to list" buttons
        /// next to the title). Deliberately not a bare [game_id]: pages also list other games.
        /// </summary>
        internal const string GamePageIdSelector = ".like-game-btn[game_id], [data-micromodal-trigger=\"list-modal\"][game_id]";

        /// <summary>
        /// Sets the Time Played of the game's CURRENT log to exactly <paramref name="playtimeMinutes"/>.
        /// With <paramref name="dryRun"/> it only reads the log and reports what would change.
        /// Caller must hold Exclusive().
        ///
        /// How Backloggd stores it (seen in the site's own log editor):
        ///   GET  /log/edit/{gameId}?is_native=false   → JSON: game_log + playthroughs ("logs" in the UI)
        ///   POST /api/user/{userId}/log/{gameId}      → form with the WHOLE log + every log entry
        /// The POST replaces everything, so the script re-sends every field exactly as read and only
        /// changes hours_played / mins_played on the current entry. Journal days (play_dates) are not
        /// sent, same as the site's quick editor.
        /// </summary>
        public PlaytimeResult SyncPlaytime(int backloggdGameId, long playtimeMinutes, bool dryRun,
            bool createIfMissing = false, string gameUrl = null, IEnumerable<string> platformHints = null)
        {
            string body = PlaytimeScript
                .Replace("__GID__", backloggdGameId.ToString())
                .Replace("__NEWMIN__", Math.Max(0, playtimeMinutes).ToString())
                .Replace("__DRY__", dryRun ? "true" : "false")
                .Replace("__CREATE__", createIfMissing ? "true" : "false")
                .Replace("__GAMEURL__", Serialization.ToJson(gameUrl ?? ""))
                .Replace("__HINTS__", Serialization.ToJson((platformHints ?? Enumerable.Empty<string>()).ToList()))
                .Replace("__TODAY__", Serialization.ToJson(DateTime.Now.ToString("yyyy-MM-dd")));   // local date, Backloggd's format

            string json = RunPageFetch(body, timeoutMs: 30000);
            if (json == null)
                return PlaytimeResult.Fail("error", "No answer from Backloggd within 30 s.");

            try
            {
                var result = Serialization.FromJson<PlaytimeResult>(json);
                logger.Info($"Playtime {(dryRun ? "preview" : "push")} for Backloggd game {backloggdGameId}: " +
                            $"{result.Reason} ({PlaytimeResult.FormatMinutes(result.OldMinutes)} → {PlaytimeResult.FormatMinutes(result.NewMinutes)})" +
                            $", log \"{result.LogTitle}\" of {result.LogCount}, HTTP {result.Status}" +
                            (string.IsNullOrEmpty(result.Message) ? "" : $" — {result.Message}"));
                return result;
            }
            catch (Exception ex)
            {
                logger.Error($"Could not read playtime result: {ex.Message}. Raw: {json}");
                return PlaytimeResult.Fail("error", ex.Message);
            }
        }

        // ── In-page fetch helper ─────────────────────────────────────────────
        // Requests run inside the signed-in hidden browser, so Backloggd's cookies are sent
        // automatically; the CSRF token comes from the page's <meta name="csrf-token">.
        // The async result is parked in window.__bsync[key] and polled, which works no matter
        // whether the embedded browser can await promises from EvaluateScriptAsync.

        private string RunPageFetch(string asyncFunctionBody, int timeoutMs)
        {
            var current = webView.GetCurrentAddress() ?? "";
            if (!current.StartsWith("https://backloggd.com", StringComparison.OrdinalIgnoreCase))
                NavigateTo("https://backloggd.com/", "meta[name=\"csrf-token\"]");
            else
                WaitForCondition("document.querySelector('meta[name=\"csrf-token\"]') !== null", maxAttempts: 20, delayMs: 250);

            string key = Guid.NewGuid().ToString("N");
            string script =
                "window.__bsync = window.__bsync || {};" +
                "(async () => {" +
                "  try { const v = await (async () => {" + asyncFunctionBody + "})();" +
                $"        window.__bsync['{key}'] = {{ d: 1, v: v }}; }}" +
                "  catch (e) {" +
                $"        window.__bsync['{key}'] = {{ d: 1, v: JSON.stringify({{ ok: false, reason: 'error', message: String(e) }}) }}; }}" +
                "})(); true;";

            try
            {
                if (!webView.EvaluateScriptAsync(script).Wait(ScriptTimeout))
                {
                    logger.Error("RunPageFetch: the browser didn't start the script within the time limit.");
                    return null;
                }
            }
            catch (Exception ex)
            {
                logger.Error($"RunPageFetch: could not start script: {ex.Message}");
                return null;
            }

            const int delayMs = 200;
            if (!WaitForCondition($"!!(window.__bsync && window.__bsync['{key}'] && window.__bsync['{key}'].d === 1)",
                                  maxAttempts: Math.Max(1, timeoutMs / delayMs), delayMs: delayMs))
                return null;

            var value = EvaluateString($"window.__bsync['{key}'].v");
            EvaluateString($"delete window.__bsync['{key}']; ''");
            return value;
        }

        private string EvaluateString(string jsExpression)
        {
            try
            {
                var task = webView.EvaluateScriptAsync(jsExpression);
                if (!task.Wait(ScriptTimeout))
                {
                    logger.Warn($"EvaluateString: no answer from the browser within {ScriptTimeout.TotalSeconds:0} s.");
                    return null;
                }
                return task.Result?.Result as string;
            }
            catch (Exception ex)
            {
                logger.Warn($"EvaluateString failed: {ex.Message}");
                return null;
            }
        }

        // Placeholders: __GID__ (int), __NEWMIN__ (int), __DRY__ / __CREATE__ (true/false),
        // __GAMEURL__ (JSON string), __HINTS__ (JSON array: Backloggd platform slugs or names,
        // most likely first), __TODAY__ (JSON string, yyyy-MM-dd). Returns a JSON string.
        private const string PlaytimeScript = @"
const gid = __GID__, newMin = __NEWMIN__, dry = __DRY__, create = __CREATE__;
const gameUrl = __GAMEURL__, hints = __HINTS__, today = __TODAY__;
const NEW_LOG_TITLE = 'Playnite';
const token = document.querySelector('meta[name=""csrf-token""]').content;
const H = { 'X-CSRF-Token': token, 'X-Requested-With': 'XMLHttpRequest' };
const out = (o) => JSON.stringify(o);
const minutesOf = (pt) => Math.round((Number(pt.hours_played) || 0) * 60 + (Number(pt.mins_played) || 0));
const readLog = async () => {
  const r = await fetch('/log/edit/' + gid + '?is_native=false',
                        { headers: Object.assign({ 'Accept': '*/*' }, H), credentials: 'same-origin' });
  if (!r.ok) return { status: r.status };
  return { status: r.status, json: await r.json() };
};

const val = (x) => (x === null || x === undefined) ? '' : String(x);
const editorHtml = async () => {
  const ed = await fetch('/render-editor/' + gid, { method: 'POST', credentials: 'same-origin',
    headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8', 'Accept': '*/*' }, H),
    body: 'editor_type=quick' });
  return await ed.text();
};

// Creates the game's first log ('Playnite', started today) with the given time, the way the site's
// quick editor does.
// The game's status (Playing/Backlog/Wishlist/Played) is sent back unchanged.
const createLog = async (existing) => {
  const html = await editorHtml();
  const m = html.match(/\/api\/user\/(\d+)\/log\//);
  if (!m) return { ok: false, reason: 'no-user-id' };

  // Platform: Backloggd's own platform list (id, short code, name) from the editor...
  const byKey = {}, nameById = {};
  for (const o of html.matchAll(/<option value=(-?\d+) slug=([^ >]+)>([^<]*)<\/option>/g)) {
    byKey[o[2].toLowerCase()] = o[1]; byKey[o[3].toLowerCase()] = o[1]; nameById[o[1]] = o[3];
  }
  // ...and the platforms this game was released on, from its page.
  let released = [];
  try {
    const gp = await (await fetch(gameUrl, { credentials: 'same-origin' })).text();
    released = [...gp.matchAll(/release_platform:([^\/""'<>\s]+)/g)].map(x => byKey[x[1].toLowerCase()]).filter(Boolean);
  } catch (e) { }
  const wanted = hints.map(h => byKey[String(h).toLowerCase()]).filter(Boolean);
  // Released on it → the log's Platform. Otherwise (e.g. emulated) → 'Played on'.
  const platform = wanted.find(id => released.includes(id)) || '';
  const played = platform ? '' : (wanted[0] || '');

  const p = new URLSearchParams();
  p.append('game_id', String(gid));
  [['id', '-1'], ['title', NEW_LOG_TITLE], ['rating', existing ? val(existing.rating) : 'NaN'], ['sync_sessions', 'false'],
   ['review', ''], ['review_spoilers', 'false'], ['platform', platform],
   ['hours_played', String(Math.floor(newMin / 60))], ['mins_played', String(newMin % 60)],
   ['is_master', 'false'], ['is_replay', 'false'], ['start_date', today], ['finish_date', ''],
   ['edition_id', ''], ['edition_type', ''], ['medium_id', ''], ['played_platform', played], ['storefront_id', '']]
    .forEach(([k, v]) => p.append('playthroughs[0][' + k + ']', v));
  if (existing) {
    for (const [k, x] of Object.entries(existing))
      if (x === null || typeof x !== 'object') p.append('log[' + k + ']', val(x));
  } else {
    [['game_liked', 'false'], ['id', ''], ['last_edited_at', ''], ['override_cover_id', ''],
     ['is_play', 'false'], ['is_playing', 'false'], ['is_backlog', 'false'], ['is_wishlist', 'false'], ['status', 'completed']]
      .forEach(([k, v]) => p.append('log[' + k + ']', v));
  }
  p.append('modal_type', 'quick');

  const s = await fetch('/api/user/' + m[1] + '/log/' + gid, { method: 'POST', credentials: 'same-origin',
    headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8',
                             'Accept': 'application/json, text/javascript, */*; q=0.01' }, H),
    body: p.toString() });
  const res = { ok: false, created: true, status: s.status, logTitle: NEW_LOG_TITLE, oldMinutes: 0, newMinutes: newMin,
                platformName: nameById[platform || played] || '' };
  if (!s.ok) { res.reason = 'save-failed'; res.message = (await s.text()).slice(0, 300); return res; }

  const after = await readLog();
  const made = Object.values((after.json && after.json.playthroughs) || {}).find(pt => minutesOf(pt) === newMin);
  res.logCount = Object.keys((after.json && after.json.playthroughs) || {}).length;
  res.verifiedMinutes = made ? newMin : -1;
  res.ok = !!made;
  res.reason = res.ok ? 'created' : 'not-verified';
  return res;
};

const first = await readLog();
if (!first.json) return out({ ok: false, reason: first.status === 404 ? 'no-log' : 'fetch-failed', status: first.status });
const log = first.json.game_log, pts = first.json.playthroughs || {};
const ids = Object.keys(pts);
if (ids.length === 0) {
  const hasEntry = !!(log && log.id);
  if (!create || dry)
    return out({ ok: false, reason: 'no-log', status: first.status, logCount: 0, oldMinutes: 0, newMinutes: newMin,
                 message: hasEntry ? 'game has a status but no logs' : 'nothing on Backloggd for this game yet' });
  return out(await createLog(hasEntry ? log : null));
}

// CURRENT log = the one the editor opens (most_recent_playthrough_id). If that id doesn't
// match any log (deleted log, old data), fall back to the newest log rather than giving up.
let curId = String(first.json.most_recent_playthrough_id || '');
if (!pts[curId]) curId = ids[ids.length - 1];
const cur = pts[curId];

const res = { ok: true, status: first.status, logTitle: cur.title || '', logCount: ids.length,
              syncSessions: !!cur.sync_sessions, oldMinutes: minutesOf(cur), newMinutes: newMin };
if (res.syncSessions) { res.ok = false; res.reason = 'sync-sessions'; return out(res); }
if (res.oldMinutes === newMin) { res.reason = 'unchanged'; return out(res); }
if (dry) { res.reason = 'preview'; return out(res); }

cur.hours_played = Math.floor(newMin / 60);
cur.mins_played = newMin % 60;

// The save address contains the user id; the site's quick editor form shows it.
const ed = await fetch('/render-editor/' + gid, { method: 'POST', credentials: 'same-origin',
  headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8', 'Accept': '*/*' }, H),
  body: 'editor_type=quick' });
const m = (await ed.text()).match(/\/api\/user\/(\d+)\/log\//);
if (!m) { res.ok = false; res.reason = 'no-user-id'; return out(res); }

// Re-send the whole log exactly as read (plain values only — arrays/objects such as
// play_dates and time_entries_editions are not part of the quick editor's form either).
const p = new URLSearchParams();
p.append('game_id', String(gid));
ids.forEach((id, i) => {
  for (const [k, x] of Object.entries(pts[id]))
    if (x === null || typeof x !== 'object') p.append('playthroughs[' + i + '][' + k + ']', val(x));
});
for (const [k, x] of Object.entries(log))
  if (x === null || typeof x !== 'object') p.append('log[' + k + ']', val(x));
p.append('modal_type', 'quick');

const s = await fetch('/api/user/' + m[1] + '/log/' + gid, { method: 'POST', credentials: 'same-origin',
  headers: Object.assign({ 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8',
                           'Accept': 'application/json, text/javascript, */*; q=0.01' }, H),
  body: p.toString() });
res.status = s.status;
if (!s.ok) { res.ok = false; res.reason = 'save-failed'; res.message = (await s.text()).slice(0, 300); return out(res); }

// Read it back to make sure Backloggd stored what we sent.
const after = await readLog();
const c2 = after.json && (after.json.playthroughs || {})[curId];
res.verifiedMinutes = c2 ? minutesOf(c2) : -1;
res.ok = res.verifiedMinutes === newMin;
res.reason = res.ok ? 'saved' : 'not-verified';
return out(res);
";
    }
}
