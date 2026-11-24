using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace VRLicensing
{
    /// <summary>Where a campaign message is shown (spec 08 §6, contract §9).</summary>
    public static class CampaignPlacement
    {
        /// <summary>Once the licence modal of this launch has closed (demo started, licence or
        /// subscription confirmed). Never on top of the welcome or an expired panel.</summary>
        public const string AppStart = "app_start";
        /// <summary>Before the demo-expired panel.</summary>
        public const string DemoExpired = "demo_expired";
        /// <summary>When the game's pause menu is used (<c>LicenseManager.NotifyPauseMenuOpened</c>,
        /// or on closing the feedback / plans panel opened from it).</summary>
        public const string PauseMenu = "pause_menu";

        public static bool IsKnown(string placement) =>
            placement == AppStart || placement == DemoExpired || placement == PauseMenu;
    }

    /// <summary>What the message's button does. A message can only lead to Meta's checkout (the
    /// plans panel), the feedback panel, the exit survey, or close — never a link.</summary>
    public static class CampaignAction
    {
        public const string Dismiss = "dismiss";
        public const string OpenPlans = "open_plans";
        public const string OpenFeedback = "open_feedback";
        public const string OpenExitSurvey = "open_exit_survey";

        /// <summary>
        /// The action the button really performs here. Anything that cannot be done on this
        /// headset right now becomes <see cref="Dismiss"/>:
        /// <list type="bullet">
        /// <item><c>open_plans</c> needs a store subscription SKU (a free app has no plans) and a
        /// state in which plans can be shown;</item>
        /// <item><c>open_feedback</c> needs the feedback panel;</item>
        /// <item><c>open_exit_survey</c> needs an expired demo whose survey was not answered;</item>
        /// <item>an action this version does not know is a dismiss.</item>
        /// </list>
        /// </summary>
        public static string Effective(string action, bool plansAvailable, bool feedbackAvailable, bool exitSurveyAvailable)
        {
            switch (action)
            {
                case OpenPlans: return plansAvailable ? OpenPlans : Dismiss;
                case OpenFeedback: return feedbackAvailable ? OpenFeedback : Dismiss;
                case OpenExitSurvey: return exitSurveyAvailable ? OpenExitSurvey : Dismiss;
                default: return Dismiss;
            }
        }
    }

    /// <summary>Event names of a campaign (through <c>report_device_session.p_events</c>).</summary>
    public static class CampaignEvent
    {
        public const string Shown = "campaign_shown";
        /// <summary>The message's button was pressed and it does something (plans, feedback, survey).</summary>
        public const string Clicked = "campaign_clicked";
        /// <summary>The message was closed without that: the close button, or a button that only closes.</summary>
        public const string Dismissed = "campaign_dismissed";

        /// <summary>The event of pressing the message's own button.</summary>
        public static string ForButton(string effectiveAction) =>
            effectiveAction == CampaignAction.Dismiss ? Dismissed : Clicked;
    }

    /// <summary>One message of <c>get_device_messages</c>: four texts and an action, nothing else.</summary>
    [Serializable]
    public class CampaignMessage
    {
        public string campaign_id;
        public string placement;
        public string action;
        public int priority;
        public string locale;
        public string title;
        public string body;
        public string button_label;
        public string ends_at;          // ISO, or null / "" for no end
        public int impressions_left;
        public int min_hours_between;

        public bool IsWellFormed =>
            !string.IsNullOrEmpty(campaign_id) && CampaignPlacement.IsKnown(placement) &&
            !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(body) &&
            !string.IsNullOrWhiteSpace(button_label);
    }

    /// <summary>Answer of <c>get_device_messages</c> (contract §9).</summary>
    [Serializable]
    public class DeviceMessagesAnswer
    {
        public bool ok;
        public string error;            // invalid_device | invalid_product | rate_limited
        public string server_time;
        public int cache_ttl_seconds;
        public int global_min_hours_between;
        public CampaignMessage[] messages;

        public const string ErrorRateLimited = "rate_limited";
    }

    /// <summary>
    /// v1.13 — the campaign messages this headset may show, kept across restarts, and the rules
    /// the client must respect by itself while it cannot ask the server (contract §9):
    /// <list type="bullet">
    /// <item>an answer is used until <c>min(ends_at, fetch + cache_ttl_seconds)</c>;</item>
    /// <item>a message is shown at most <c>impressions_left</c> times, counting the times shown
    /// since the answer and those the server had not been told about when it answered;</item>
    /// <item>the same campaign not more often than every <c>min_hours_between</c> hours;</item>
    /// <item>any campaign not more often than every <c>global_min_hours_between</c> hours.</item>
    /// </list>
    /// A clock set back never makes a message available sooner. "One message per placement and
    /// session" is the manager's rule: it is not persisted. Pure logic: the time is a parameter
    /// and the storage is the injected <c>load</c>/<c>save</c> pair (PlayerPrefs in the player).
    /// </summary>
    public sealed class CampaignCache
    {
        [Serializable]
        private class ShownRecord
        {
            public string id;
            public int sinceAnswer;     // times shown that the current answer's impressions_left does not include
            public int undelivered;     // campaign_shown events not yet confirmed by the server
            public string lastAt;       // device clock, ISO
        }

        [Serializable]
        private class State
        {
            public string fetchedAt;            // device clock, ISO; "" = no answer stored
            public double serverOffsetSeconds;  // server_time minus device clock at the answer
            public int ttlSeconds;
            public int globalHours;
            public string requestedLocale;      // p_locale of the answer
            public List<CampaignMessage> messages = new List<CampaignMessage>();
            public List<ShownRecord> shown = new List<ShownRecord>();
            public string lastShownAt;          // any campaign, device clock
        }

        /// <summary>A device clock this far behind the answer's time means it was set back.</summary>
        private const double ClockBackToleranceSeconds = 300;
        private const double ForgetShownAfterDays = 31; // min_hours_between is at most 720 h

        private readonly Action<string> save;
        private State state;

        public CampaignCache(Func<string> load, Action<string> save)
        {
            this.save = save;
            string stored = load != null ? load() : null;
            if (!string.IsNullOrEmpty(stored))
            {
                try { state = JsonUtility.FromJson<State>(stored); }
                catch (Exception) { state = null; }
            }
            if (state == null) state = new State();
            if (state.messages == null) state.messages = new List<CampaignMessage>();
            if (state.shown == null) state.shown = new List<ShownRecord>();
        }

        /// <summary>Messages stored, whatever their state (diagnostics / tests).</summary>
        public int Count => state.messages.Count;

        /// <summary><c>p_locale</c> of the stored answer ("" when there is none).</summary>
        public string RequestedLocale => state.requestedLocale ?? "";

        /// <summary>True when an answer is stored (even an empty one).</summary>
        public bool HasAnswer => !string.IsNullOrEmpty(state.fetchedAt);

        /// <summary>
        /// Replaces the stored answer with a new one (only <c>ok</c> answers: on an error or
        /// offline the caller keeps what it has). What was shown is kept; the count against
        /// <c>impressions_left</c> restarts from the shows the server did not know yet.
        /// </summary>
        public void Store(DeviceMessagesAnswer answer, string requestedLocale, DateTime utcNow)
        {
            if (answer == null || !answer.ok) return;

            state.fetchedAt = Iso(utcNow);
            state.ttlSeconds = Math.Max(0, answer.cache_ttl_seconds);
            state.globalHours = Math.Max(0, answer.global_min_hours_between);
            state.requestedLocale = requestedLocale ?? "";
            state.serverOffsetSeconds = TryParse(answer.server_time, out DateTime serverNow)
                ? (serverNow - utcNow).TotalSeconds : 0;

            state.messages.Clear();
            if (answer.messages != null)
                foreach (var m in answer.messages)
                    if (m != null && m.IsWellFormed) state.messages.Add(m);

            for (int i = state.shown.Count - 1; i >= 0; i--)
            {
                var record = state.shown[i];
                record.sinceAnswer = record.undelivered;
                bool old = !TryParse(record.lastAt, out DateTime last) || (utcNow - last).TotalDays > ForgetShownAfterDays;
                if (old && record.undelivered == 0) state.shown.RemoveAt(i);
            }
            Persist();
        }

        /// <summary>The message to show at a placement now, or null. Lowest <c>priority</c> first, as the server orders them.</summary>
        public CampaignMessage Next(string placement, DateTime utcNow)
        {
            CampaignMessage best = null;
            foreach (var m in state.messages)
            {
                if (m.placement != placement || !IsEligible(m, utcNow, out _)) continue;
                if (best == null || m.priority < best.priority) best = m;
            }
            return best;
        }

        /// <summary>Whether a stored message may be shown now; <paramref name="why"/> names the rule that says no.</summary>
        public bool IsEligible(CampaignMessage m, DateTime utcNow, out string why)
        {
            why = null;
            if (m == null || !m.IsWellFormed) { why = "malformed"; return false; }
            if (!TryParse(state.fetchedAt, out DateTime fetched)) { why = "no answer"; return false; }

            if ((fetched - utcNow).TotalSeconds > ClockBackToleranceSeconds) { why = "clock set back"; return false; }
            if ((utcNow - fetched).TotalSeconds >= state.ttlSeconds) { why = "cache expired"; return false; }
            if (TryParse(m.ends_at, out DateTime ends) && utcNow.AddSeconds(state.serverOffsetSeconds) >= ends)
            { why = "campaign ended"; return false; }

            ShownRecord record = Find(m.campaign_id);
            if (m.impressions_left - (record != null ? record.sinceAnswer : 0) <= 0) { why = "no impressions left"; return false; }

            if (record != null && TryParse(record.lastAt, out DateTime last) && m.min_hours_between > 0 &&
                HoursSince(last, utcNow) < m.min_hours_between)
            { why = "min_hours_between"; return false; }

            if (state.globalHours > 0 && TryParse(state.lastShownAt, out DateTime lastAny) &&
                HoursSince(lastAny, utcNow) < state.globalHours)
            { why = "global_min_hours_between"; return false; }

            return true;
        }

        /// <summary>The message was put on screen: counts against every cap from now on.</summary>
        public void RecordShown(CampaignMessage m, DateTime utcNow)
        {
            if (m == null || string.IsNullOrEmpty(m.campaign_id)) return;
            ShownRecord record = Find(m.campaign_id);
            if (record == null)
            {
                record = new ShownRecord { id = m.campaign_id };
                state.shown.Add(record);
            }
            record.sinceAnswer++;
            record.undelivered++;
            record.lastAt = Iso(utcNow);
            state.lastShownAt = record.lastAt;
            Persist();
        }

        /// <summary>
        /// A report carrying these events reached the server: its <c>campaign_shown</c> events are
        /// in the server's counts from now on, so the next answer's <c>impressions_left</c>
        /// already includes them.
        /// </summary>
        public void EventsDelivered(string deliveredEventsJsonArray)
        {
            if (string.IsNullOrEmpty(deliveredEventsJsonArray)) return;
            bool changed = false;
            foreach (string e in StoreEventQueue.SplitArray(deliveredEventsJsonArray))
            {
                if (e.IndexOf("\"name\":\"" + CampaignEvent.Shown + "\"", StringComparison.Ordinal) < 0) continue;
                ShownRecord record = Find(StoreEventQueue.CampaignIdOf(e));
                if (record == null || record.undelivered <= 0) continue;
                record.undelivered--;
                changed = true;
            }
            if (changed) Persist();
        }

        /// <summary>Forgets the stored answer and everything shown (tests, editor tools).</summary>
        public void Clear()
        {
            state = new State();
            Persist();
        }

        // A clock set back (now before the last show) counts as "just shown".
        private static double HoursSince(DateTime then, DateTime now) => Math.Max(0, (now - then).TotalHours);

        private ShownRecord Find(string campaignId)
        {
            if (string.IsNullOrEmpty(campaignId)) return null;
            foreach (var r in state.shown)
                if (string.Equals(r.id, campaignId, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        private void Persist() => save?.Invoke(JsonUtility.ToJson(state));

        private static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        private static bool TryParse(string iso, out DateTime utc)
        {
            utc = default(DateTime);
            return !string.IsNullOrEmpty(iso) && DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }
    }
}
