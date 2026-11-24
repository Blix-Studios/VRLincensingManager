using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace VRLicensing
{
    // v1.13 — in-app campaigns (spec 08 §6, contract §9). The server decides which messages this
    // headset may see (product, segment, dates, test mode, frequency caps); the client asks for
    // them after the licence check without waiting for the answer, keeps the answer for offline
    // launches, shows at most one message per placement and session, and reports what happened.
    // A message is a title, a body and one button — never a link, an image or a price — and its
    // button can only close it or open the plans panel (Meta's checkout), the feedback panel or
    // the exit survey. Nothing personal is sent: device id, product, UI language, app version.
    public partial class LicenseManager
    {
        private CampaignCache campaigns;
        private readonly HashSet<string> campaignPlacementsShown = new HashSet<string>();
        private CampaignMessage openCampaign;
        private string openCampaignPlacement;
        private bool campaignPausedDemo;
        private bool campaignFetchInFlight;
        private bool campaignFetchQueued;
        private bool campaignRetryScheduled;
        private bool appStartOffered;             // the licence modal of this launch has closed
        private float appStartOfferedAt;
        private float demoExpiredPanelAt;         // when the demo-expired panel was last put up

        /// <summary>An answer that arrives this long after the demo-expired panel went up is still shown on it (untouched).</summary>
        private const float CAMPAIGN_LATE_ANSWER_SECONDS = 20f;
        /// <summary>Same for app_start, shorter: the user is already in the simulator.</summary>
        private const float CAMPAIGN_LATE_APP_START_SECONDS = 10f;
        /// <summary>The server takes one call per headset and product every 30 s.</summary>
        private const float CAMPAIGN_RATE_LIMIT_SECONDS = 31f;
        private const string CAMPAIGN_KEY_PREFIX = "vrl_campaigns_";

        /// <summary>Clock of the campaign rules; tests replace it.</summary>
        public static Func<DateTime> CampaignClock;
        private static DateTime CampaignNow => CampaignClock != null ? CampaignClock() : DateTime.UtcNow;

        /// <summary>True while a campaign message is on screen.</summary>
        public bool IsCampaignMessageOpen => openCampaign != null;

        /// <summary>Raised when a campaign message is put on screen (placement).</summary>
        public event Action<string> OnCampaignMessageShown;

        private void InitCampaigns()
        {
            string key = CAMPAIGN_KEY_PREFIX + config.productId;
            campaigns = new CampaignCache(
                () => PlayerPrefs.GetString(key, ""),
                saved => { PlayerPrefs.SetString(key, saved); PlayerPrefs.Save(); });
            LicenseStrings.LanguageChanged -= OnCampaignLanguageChanged;
            LicenseStrings.LanguageChanged += OnCampaignLanguageChanged;
        }

        /// <summary>Editor/test helper: forget the stored campaign answers of every product.</summary>
        public static void ClearCampaignCache()
        {
            for (int productId = 0; productId < 100; productId++)
                PlayerPrefs.DeleteKey(CAMPAIGN_KEY_PREFIX + productId);
            PlayerPrefs.Save();
        }

        // ─────────────────────────── fetching ───────────────────────────

        /// <summary>
        /// Asks the server for this headset's messages. Never blocks: the licence flow goes on
        /// and the answer is used when it arrives. Called after the licence / entitlement check
        /// of every launch and whenever the headset changes segment (demo expired, key redeemed,
        /// subscription) or the UI language changes.
        /// </summary>
        private void FetchCampaignMessages()
        {
            if (campaigns == null || supabaseClient == null || config == null || !isActiveAndEnabled) return;
            if (CurrentState == LicenseState.ClockTampered || entitlementBlocked) return;
            if (campaignFetchInFlight) { campaignFetchQueued = true; return; }
            StartCoroutine(FetchCampaignMessagesRoutine());
        }

        private IEnumerator FetchCampaignMessagesRoutine()
        {
            campaignFetchInFlight = true;

            // A report in flight goes first: it carries campaign events the server has not
            // counted yet and, at the end of a demo, the time that changes the segment.
            yield return null;
            float giveUpAt = Time.realtimeSinceStartup + 12f;
            while (reportInFlight && Time.realtimeSinceStartup < giveUpAt) yield return null;

            string locale = LicenseStrings.CurrentLanguage;
            DeviceMessagesAnswer answer = null;
            string error = null;
            yield return supabaseClient.GetDeviceMessages(config.productId, locale, EffectiveAppVersion,
                a => answer = a, e => error = e);
            campaignFetchInFlight = false;

            bool again = campaignFetchQueued;
            campaignFetchQueued = false;

            if (answer != null && answer.ok)
            {
                campaigns.Store(answer, locale, CampaignNow);
                Debug.Log($"[VR Licensing] Campaign messages: {campaigns.Count} for this headset ({locale}).");
                OnCampaignAnswer();
                if (again && locale != LicenseStrings.CurrentLanguage) ScheduleCampaignRetry();
            }
            else if (answer != null && answer.error == DeviceMessagesAnswer.ErrorRateLimited)
            {
                // Asked twice within 30 s (a key redeemed or a demo ended right after launch).
                Debug.Log("[VR Licensing] Campaign messages: asked too soon, the stored answer is kept; asking again in a moment.");
                ScheduleCampaignRetry();
            }
            else
            {
                Debug.Log("[VR Licensing] Campaign messages not updated (" +
                          (answer != null ? answer.error : error) + "); the stored answer is kept.");
                if (again) ScheduleCampaignRetry();
            }
        }

        private void ScheduleCampaignRetry()
        {
            if (campaignRetryScheduled || !isActiveAndEnabled) return;
            campaignRetryScheduled = true;
            StartCoroutine(CampaignRetryRoutine());
        }

        private IEnumerator CampaignRetryRoutine()
        {
            yield return new WaitForSecondsRealtime(CAMPAIGN_RATE_LIMIT_SECONDS);
            campaignRetryScheduled = false;
            FetchCampaignMessages();
        }

        private void OnCampaignLanguageChanged()
        {
            // The stored answer is in the language it was asked in.
            if (campaigns != null && campaigns.HasAnswer && campaigns.RequestedLocale != LicenseStrings.CurrentLanguage)
                FetchCampaignMessages();
        }

        /// <summary>An answer has just arrived: use it where its moment has only just passed.</summary>
        private void OnCampaignAnswer()
        {
            if (openCampaign != null || uiBuilder == null) return;

            if (CurrentState == LicenseState.Expired && !isLicenseExpiry)
            {
                // The expired panel is already up (a launch with nothing stored, or the demo
                // ended a moment ago): only while the user has not started anything on it.
                if (uiBuilder.IsDemoExpiredIdle &&
                    Time.realtimeSinceStartup - demoExpiredPanelAt <= CAMPAIGN_LATE_ANSWER_SECONDS)
                    TryShowCampaign(CampaignPlacement.DemoExpired);
            }
            else if (appStartOffered && Time.realtimeSinceStartup - appStartOfferedAt <= CAMPAIGN_LATE_APP_START_SECONDS)
            {
                TryShowCampaign(CampaignPlacement.AppStart);
            }
        }

        // ─────────────────────────── placements ───────────────────────────

        /// <summary>
        /// app_start: the first moment of this launch at which the licence modal is closed and
        /// the user is in the simulator — the demo has been started, or the licence /
        /// subscription notice has gone. Never over the welcome or an expired panel.
        /// </summary>
        private void TickCampaigns()
        {
            if (appStartOffered || campaigns == null || uiBuilder == null) return;
            if (CurrentState != LicenseState.Demo && CurrentState != LicenseState.Licensed &&
                CurrentState != LicenseState.SubscribedViaStore) return;
            if (uiBuilder.IsModalOpen) return;

            appStartOffered = true;
            appStartOfferedAt = Time.realtimeSinceStartup;
            TryShowCampaign(CampaignPlacement.AppStart);
        }

        /// <summary>
        /// Tell the package that the game's pause menu has just been opened: a campaign message
        /// for the <c>pause_menu</c> placement is shown, if this headset has one (at most once
        /// per session). Safe to call always, in any build. Projects that do not call it still
        /// get the message when the user closes the feedback or plans panel opened from the game.
        /// </summary>
        public void NotifyPauseMenuOpened()
        {
            TryShowCampaign(CampaignPlacement.PauseMenu);
        }

        private bool TryShowCampaign(string placement, string exceptAction = null)
        {
            if (campaigns == null || uiBuilder == null || openCampaign != null) return false;
            if (campaignPlacementsShown.Contains(placement)) return false;
            if (feedbackOpen || plansPausedDemo || entitlementBlocked) return false;

            bool demoExpired = CurrentState == LicenseState.Expired && !isLicenseExpiry;
            bool inSimulator = CurrentState == LicenseState.Demo || CurrentState == LicenseState.Licensed ||
                               CurrentState == LicenseState.SubscribedViaStore;
            if (placement == CampaignPlacement.DemoExpired ? !demoExpired : !inSimulator) return false;
            if (placement != CampaignPlacement.DemoExpired && uiBuilder.IsModalOpen) return false; // never over a licence panel

            if (campaigns.HasAnswer && campaigns.RequestedLocale != LicenseStrings.CurrentLanguage)
            {
                FetchCampaignMessages(); // the stored texts are in another language
                return false;
            }

            DateTime now = CampaignNow;
            CampaignMessage message = campaigns.Next(placement, now);
            if (message == null) return false;
            if (exceptAction != null && message.action == exceptAction) return false;
            if (!uiBuilder.CanShowMessage(message))
            {
                Debug.Log($"[VR Licensing] Campaign message not shown: the UI font cannot draw its text ({message.locale}).");
                return false;
            }

            campaignPlacementsShown.Add(placement);
            campaigns.RecordShown(message, now);
            openCampaign = message;
            openCampaignPlacement = placement;

            bool fromDemo = CurrentState == LicenseState.Demo;
            if (fromDemo && demoManager != null && demoManager.IsRunning)
            {
                demoManager.StopDemo(); // the message is not demo time
                campaignPausedDemo = true;
            }

            string action = EffectiveCampaignAction(message);
            Debug.Log($"[VR Licensing] Campaign message shown at {placement} (action {message.action}" +
                      (action != message.action ? " → " + action : "") + ").");
            uiBuilder.ShowMessage(message, showClose: action != CampaignAction.Dismiss, fromDemo: fromDemo);
            QueueCampaignEvent(CampaignEvent.Shown, message);
            OnCampaignMessageShown?.Invoke(placement);
            return true;
        }

        /// <summary>What the open message's button does on this headset right now.</summary>
        private string EffectiveCampaignAction(CampaignMessage message)
        {
            bool demoExpired = CurrentState == LicenseState.Expired && !isLicenseExpiry;
            bool plans = StoreOffersEnabled &&
                         (CurrentState == LicenseState.Unlicensed || CurrentState == LicenseState.Demo || demoExpired);
            bool feedback = uiBuilder != null && uiBuilder.HasFeedbackPanel && CurrentState != LicenseState.ClockTampered;
            bool survey = demoExpired && ShouldAskExitSurvey();
            return CampaignAction.Effective(message.action, plans, feedback, survey);
        }

        // ─────────────────────────── the open message ───────────────────────────

        /// <summary>The message's own button (called by the UI).</summary>
        public void OnCampaignButton()
        {
            if (openCampaign == null) return;
            string action = EffectiveCampaignAction(openCampaign);
            QueueCampaignEvent(CampaignEvent.ForButton(action), openCampaign);
            CloseCampaignMessage(action);
        }

        /// <summary>The message's close button (called by the UI).</summary>
        public void OnCampaignClose()
        {
            if (openCampaign == null) return;
            QueueCampaignEvent(CampaignEvent.Dismissed, openCampaign);
            CloseCampaignMessage(CampaignAction.Dismiss);
        }

        private void CloseCampaignMessage(string action)
        {
            bool resumeDemo = campaignPausedDemo;
            openCampaign = null;
            openCampaignPlacement = null;
            campaignPausedDemo = false;
            if (uiBuilder == null) return;
            uiBuilder.HideMessage();

            if (CurrentState == LicenseState.Expired && !isLicenseExpiry)
            {
                // Back to the demo-expired panel, which is where plans and the survey live.
                if (action == CampaignAction.OpenFeedback) ShowFeedback(fromCampaign: true);
                if (!feedbackOpen) uiBuilder.ShowDemoExpired(skipSurvey: action == CampaignAction.OpenPlans);
                return;
            }

            if (action == CampaignAction.OpenPlans && CurrentState == LicenseState.Demo)
            {
                ShowPlans(); // keeps the demo paused until the plans panel is closed
                return;
            }
            if (action == CampaignAction.OpenFeedback)
            {
                ShowFeedback(fromCampaign: true); // idem
                if (feedbackOpen) return;
            }

            if (CurrentState == LicenseState.Demo && demoManager != null)
            {
                if (resumeDemo) Debug.Log("[VR Licensing] Campaign message closed — demo resumed.");
                SetState(LicenseState.Demo, forceUpdate: true);       // modal hidden, HUD back
                if (!demoManager.IsRunning) demoManager.StartDemo(EffectiveDemoLimitSeconds);
            }
            else if (CurrentState == LicenseState.Licensed || CurrentState == LicenseState.SubscribedViaStore)
            {
                uiBuilder.HideAll();
            }
            else
            {
                UpdateUI(CurrentState);
            }
        }

        /// <summary>
        /// The state changed under an open message (the demo was reset, a licence ran out…): the
        /// message goes away without an event and the panel of the new state takes its place.
        /// </summary>
        private void AbandonCampaignMessage()
        {
            if (openCampaign == null) return;
            openCampaign = null;
            openCampaignPlacement = null;
            campaignPausedDemo = false;
            if (uiBuilder != null) uiBuilder.HideMessage();
        }

        private void QueueCampaignEvent(string name, CampaignMessage message)
        {
            if (storeEvents == null || message == null) return;
            storeEvents.EnqueueCampaign(name, message.campaign_id, DateTime.UtcNow);
            FlushStoreEvents(); // immediate, like plans_opened; kept across launches until it gets through
        }
    }
}
