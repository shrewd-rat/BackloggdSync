using Playnite.SDK.Data;
using System;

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
        public int Status { get; set; }

        public bool WouldChange => Reason == "preview";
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
            NavigateIfNeeded(gameUrl);
            if (!WaitForCondition("document.querySelector('[game_id]') !== null", maxAttempts: 30, delayMs: 300))
                return null;
            var value = EvaluateString("document.querySelector('[game_id]').getAttribute('game_id')");
            return int.TryParse(value, out int id) ? id : (int?)null;
        }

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
        public PlaytimeResult SyncPlaytime(int backloggdGameId, long playtimeMinutes, bool dryRun)
        {
            string body = PlaytimeScript
                .Replace("__GID__", backloggdGameId.ToString())
                .Replace("__NEWMIN__", Math.Max(0, playtimeMinutes).ToString())
                .Replace("__DRY__", dryRun ? "true" : "false");

            string json = RunPageFetch(body, timeoutMs: 30000);
            if (json == null)
                return PlaytimeResult.Fail("error", "No answer from Backloggd within 30 s.");

            try
            {
                var result = Serialization.FromJson<PlaytimeResult>(json);
                logger.Info($"Playtime {(dryRun ? "preview" : "push")} for Backloggd game {backloggdGameId}: " +
                            $"{result.Reason} ({PlaytimeResult.FormatMinutes(result.OldMinutes)} → {PlaytimeResult.FormatMinutes(result.NewMinutes)})" +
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
                webView.NavigateAndWait("https://backloggd.com/");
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

            try { webView.EvaluateScriptAsync(script).GetAwaiter().GetResult(); }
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
                var r = webView.EvaluateScriptAsync(jsExpression).GetAwaiter().GetResult();
                return r?.Result as string;
            }
            catch (Exception ex)
            {
                logger.Warn($"EvaluateString failed: {ex.Message}");
                return null;
            }
        }

        // Placeholders: __GID__ (int), __NEWMIN__ (int), __DRY__ (true/false). Returns a JSON string.
        private const string PlaytimeScript = @"
const gid = __GID__, newMin = __NEWMIN__, dry = __DRY__;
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

const first = await readLog();
if (!first.json) return out({ ok: false, reason: 'no-log', status: first.status });
const log = first.json.game_log, pts = first.json.playthroughs || {};
const ids = Object.keys(pts);
if (!log || !log.id || ids.length === 0) return out({ ok: false, reason: 'no-log' });

const curId = String(first.json.most_recent_playthrough_id || ids[ids.length - 1]);
const cur = pts[curId];
if (!cur) return out({ ok: false, reason: 'no-log' });

const res = { ok: true, logTitle: cur.title || '', logCount: ids.length,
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
const val = (x) => (x === null || x === undefined) ? '' : String(x);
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
