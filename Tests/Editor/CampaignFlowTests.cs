using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using VRLicensing;

namespace VRLicensing.Tests
{
    /// <summary>
    /// v1.13 — campaign messages in the manager and the panel: where each placement shows, that
    /// it never covers a licence panel, one message per placement and session, what each button
    /// does (and what it does in a free app), and the events queued. Also the demo-limit fix of
    /// this version: a status check that got no answer at launch is asked again, and the running
    /// demo gets the server's limit without stopping.
    /// No request leaves these tests: reports are held and the status call is a fake.
    /// </summary>
    public class CampaignFlowTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int ProductId = 97; // no real product
        private const string Id1 = "11111111-1111-4111-8111-111111111111";
        private const string Id2 = "22222222-2222-4222-8222-222222222222";
        private static readonly DateTime T0 = new DateTime(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc);

        private LicenseConfig config;
        private GameObject managerGo, root;
        private LicenseManager manager;
        private LicenseUIBuilder builder;
        private DemoModeManager demo;
        private StoreEventQueue queue;
        private CampaignCache cache;
        private string savedEvents, savedCache, languageBefore;
        private float demoUsedBefore, demoLimitBefore;
        private DateTime now;

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = true; // the manager logs what it does
            languageBefore = LicenseStrings.LanguageOverride;
            LicenseStrings.LanguageOverride = "en";
            demoUsedBefore = SecureLicenseStorage.GetDemoUsedSeconds();
            demoLimitBefore = SecureLicenseStorage.GetDemoLimitSeconds();
            SecureLicenseStorage.SetDemoUsedSeconds(0f);
            savedEvents = savedCache = null;
            now = T0;
            LicenseManager.CampaignClock = () => now;
            PlayerPrefs.DeleteKey("vrl_exit_survey_" + ProductId);
        }

        [TearDown]
        public void TearDown()
        {
            LicenseManager.CampaignClock = null;
            if (root != null) UnityEngine.Object.DestroyImmediate(root);
            if (managerGo != null) UnityEngine.Object.DestroyImmediate(managerGo);
            if (config != null) UnityEngine.Object.DestroyImmediate(config);
            LicenseStrings.LanguageOverride = languageBefore;
            SecureLicenseStorage.SetDemoUsedSeconds(demoUsedBefore);
            SecureLicenseStorage.SetDemoLimitSeconds(demoLimitBefore);
            PlayerPrefs.DeleteKey("vrl_exit_survey_" + ProductId);
            LogAssert.ignoreFailingMessages = false;
        }

        // ───────────── fixture ─────────────

        private static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, Private).SetValue(target, value);

        private static T Get<T>(object target, string field) =>
            (T)target.GetType().GetField(field, Private).GetValue(target);

        private static object Call(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, Private).Invoke(target, args);

        private void Create(StorePlatform effective, string sku)
        {
            config = ScriptableObject.CreateInstance<LicenseConfig>();
            config.productId = ProductId;
            config.storePlatform = effective;
            config.storeSubscriptionSku = sku;
            config.demoDurationSeconds = 900f;
            config.appDisplayName = "Test VR Instructor";

            managerGo = new GameObject("CampaignFlowTests Manager");
            manager = managerGo.AddComponent<LicenseManager>();
            demo = managerGo.AddComponent<DemoModeManager>();
            demo.UserPresenceProvider = () => true;
            Set(manager, "config", config);
            Set(manager, "effectiveStorePlatform", effective);
            Set(manager, "demoManager", demo);
            Set(manager, "sessionTracker", managerGo.AddComponent<SessionTimeTracker>());

            queue = new StoreEventQueue(() => savedEvents, s => savedEvents = s);
            cache = new CampaignCache(() => savedCache, s => savedCache = s);
            Set(manager, "storeEvents", queue);
            Set(manager, "campaigns", cache);
            Set(manager, "reportInFlight", true); // reports are held: the events stay in the queue to be read

            root = new GameObject("CampaignFlowTests UI");
            builder = root.AddComponent<LicenseUIBuilder>();
            Set(builder, "config", config);
            Set(builder, "manager", manager);
            Call(builder, "ApplyStoreSettings", effective);
            Call(builder, "BuildUI");
            Set(builder, "isPositioned", true); // no camera in these tests
            Set(manager, "uiBuilder", builder);
        }

        private void State(LicenseState state) => Call(manager, "SetState", state, true);

        private void Serve(params CampaignMessage[] messages)
        {
            cache.Store(new DeviceMessagesAnswer
            {
                ok = true, server_time = now.ToString("yyyy-MM-ddTHH:mm:ssZ"), cache_ttl_seconds = 21600,
                global_min_hours_between = 24, messages = messages,
            }, "en", now);
        }

        private static CampaignMessage Message(string id, string placement, string action = CampaignAction.Dismiss)
        {
            return new CampaignMessage
            {
                campaign_id = id, placement = placement, action = action, priority = 100, locale = "en",
                title = "The demo is now 30 minutes", body = "You have more time to try every exercise.",
                button_label = "OK", impressions_left = 3, min_hours_between = 0,
            };
        }

        private bool Active(string name) =>
            root.GetComponentsInChildren<Transform>(true).First(t => t.name == name).gameObject.activeInHierarchy;

        private bool Exists(string name) => root.GetComponentsInChildren<Transform>(true).Any(t => t.name == name);

        private string Text(string name) =>
            root.GetComponentsInChildren<TextMeshProUGUI>(true).First(t => t.name == name).text;

        private List<string> Events()
        {
            string json = queue.PeekJson();
            var names = new List<string>();
            if (json == null) return names;
            foreach (string e in StoreEventQueue.SplitArray(json))
            {
                int start = e.IndexOf("\"name\":\"", StringComparison.Ordinal) + 8;
                names.Add(e.Substring(start, e.IndexOf('"', start) - start) + ":" + StoreEventQueue.CampaignIdOf(e));
            }
            return names;
        }

        // ───────────── app_start ─────────────

        [Test]
        public void AppStart_WaitsForTheLicenceModal_ThenPausesTheDemo_AndReportsWhatHappened()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.AppStart));

            State(LicenseState.Unlicensed); // the welcome panel
            Call(manager, "TickCampaigns");
            Assert.IsFalse(manager.IsCampaignMessageOpen, "never over the welcome panel");
            Assert.IsTrue(Active("WelcomePanel"));

            manager.StartDemoMode();        // the user starts the demo: the modal closes
            Assert.IsTrue(demo.IsRunning);
            Call(manager, "TickCampaigns");

            Assert.IsTrue(manager.IsCampaignMessageOpen);
            Assert.IsTrue(Active("MessagePanel"));
            Assert.AreEqual("The demo is now 30 minutes", Text("MsgTitle"));
            Assert.AreEqual("You have more time to try every exercise.", Text("MsgBody"));
            Assert.AreEqual("OK", root.GetComponentsInChildren<Transform>(true).First(t => t.name == "MsgButton")
                .GetComponentInChildren<TextMeshProUGUI>().text);
            Assert.IsFalse(Active("MsgClose"), "a button that only closes is the only button");
            Assert.IsFalse(demo.IsRunning, "reading the message is not demo time");
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1 }, Events());

            manager.OnCampaignButton();

            Assert.IsFalse(manager.IsCampaignMessageOpen);
            Assert.IsFalse(builder.IsModalOpen, "back in the simulator");
            Assert.AreEqual(LicenseState.Demo, manager.CurrentState);
            Assert.IsTrue(demo.IsRunning, "the demo goes on");
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_dismissed:" + Id1 }, Events());
        }

        [Test]
        public void OneMessagePerPlacementAndSession_AndOneCampaignPerGlobalWindow()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.AppStart), Message(Id2, CampaignPlacement.PauseMenu));
            State(LicenseState.Licensed);
            builder.HideAll();

            Call(manager, "TickCampaigns");
            Assert.IsTrue(manager.IsCampaignMessageOpen);
            manager.OnCampaignButton();

            Set(manager, "appStartOffered", false);
            Call(manager, "TickCampaigns");
            Assert.IsFalse(manager.IsCampaignMessageOpen, "app_start was used in this session");

            manager.NotifyPauseMenuOpened();
            Assert.IsFalse(manager.IsCampaignMessageOpen, "another campaign within global_min_hours_between");

            now = T0.AddHours(5);
            manager.NotifyPauseMenuOpened();
            Assert.IsFalse(manager.IsCampaignMessageOpen, "still inside the 24 h");
            Assert.AreEqual(2, Events().Count);
        }

        // ───────────── pause_menu ─────────────

        [Test]
        public void PauseMenu_ShowsWhenTheHostSaysSo_OncePerSession()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id2, CampaignPlacement.PauseMenu));
            State(LicenseState.Licensed);
            builder.HideAll();

            Call(manager, "TickCampaigns");
            Assert.IsFalse(manager.IsCampaignMessageOpen, "no app_start message for this headset");

            string shownAt = null;
            manager.OnCampaignMessageShown += placement => shownAt = placement;
            manager.NotifyPauseMenuOpened();
            Assert.IsTrue(manager.IsCampaignMessageOpen);
            Assert.AreEqual(CampaignPlacement.PauseMenu, shownAt);

            manager.OnCampaignButton();
            Assert.IsFalse(builder.IsModalOpen);

            now = T0.AddHours(30); // even past every cap: one per placement and session
            Serve(Message(Id2, CampaignPlacement.PauseMenu));
            manager.NotifyPauseMenuOpened();
            Assert.IsFalse(manager.IsCampaignMessageOpen);
        }

        [Test]
        public void NothingIsShownOverTheWelcomeOrALicenceExpiredPanel()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.AppStart), Message(Id2, CampaignPlacement.PauseMenu),
                  Message(Id2, CampaignPlacement.DemoExpired));

            State(LicenseState.Unlicensed);
            manager.NotifyPauseMenuOpened();
            Call(manager, "TickCampaigns");
            Assert.IsFalse(manager.IsCampaignMessageOpen);

            Set(manager, "isLicenseExpiry", true);
            State(LicenseState.Expired);
            Assert.IsFalse(manager.IsCampaignMessageOpen, "a key that ran out is not an expired demo");
            Assert.IsTrue(Active("LicenseExpiredPanel"));
            Assert.AreEqual(0, Events().Count);
        }

        // ───────────── demo_expired ─────────────

        [Test]
        public void DemoExpired_TheMessageComesFirst_ThenThePanel()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.DemoExpired));
            PlayerPrefs.SetString("vrl_exit_survey_" + ProductId, AppFeedback.Stamp(DateTime.UtcNow)); // survey answered

            State(LicenseState.Expired);
            Assert.IsTrue(manager.IsCampaignMessageOpen);
            Assert.IsTrue(Active("MessagePanel"));
            Assert.IsFalse(Active("DemoExpiredPanel"));

            manager.OnCampaignButton();
            Assert.IsFalse(Active("MessagePanel"));
            Assert.IsTrue(Active("DemoExpiredPanel"), "the licence panel is what stays");
            Assert.AreEqual(LicenseState.Expired, manager.CurrentState);
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_dismissed:" + Id1 }, Events());
        }

        [Test]
        public void DemoExpired_OpenExitSurvey_GoesToTheSurvey_OnlyWhileItIsStillToBeAnswered()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.DemoExpired, CampaignAction.OpenExitSurvey));

            State(LicenseState.Expired);
            Assert.IsTrue(Active("MsgClose"), "the button opens something: a close button is offered too");
            manager.OnCampaignButton();
            Assert.IsTrue(Active("DemoExpiredPanel"));
            Assert.IsTrue(Active("ExpSurvey"), "the one-question survey");
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_clicked:" + Id1 }, Events());
        }

        [Test]
        public void DemoExpired_AnAnswerThatArrivesLate_IsShownOnlyWhileThePanelIsUntouched()
        {
            Create(StorePlatform.None, "");
            PlayerPrefs.SetString("vrl_exit_survey_" + ProductId, AppFeedback.Stamp(DateTime.UtcNow));
            State(LicenseState.Expired);       // nothing stored yet: the panel is up
            Assert.IsTrue(Active("DemoExpiredPanel"));
            Assert.IsTrue(builder.IsDemoExpiredIdle);

            var keyField = Get<TMP_InputField>(builder, "expiredKeyField");
            keyField.SetTextWithoutNotify("ABCD");
            Assert.IsFalse(builder.IsDemoExpiredIdle, "the user is typing a key");
            Serve(Message(Id1, CampaignPlacement.DemoExpired));
            Call(manager, "OnCampaignAnswer");
            Assert.IsFalse(manager.IsCampaignMessageOpen);

            keyField.SetTextWithoutNotify("");
            Call(manager, "OnCampaignAnswer");
            Assert.IsTrue(manager.IsCampaignMessageOpen, "untouched panel, answer just in");
        }

        // ───────────── actions ─────────────

        [Test]
        public void OpenPlans_InAFreeApp_IsADismiss()
        {
            Create(StorePlatform.MetaHorizon, ""); // store build without a subscription SKU
            Serve(Message(Id1, CampaignPlacement.PauseMenu, CampaignAction.OpenPlans));
            State(LicenseState.Demo);
            demo.StartDemo(900f);

            manager.NotifyPauseMenuOpened();
            Assert.IsTrue(manager.IsCampaignMessageOpen);
            Assert.IsFalse(Active("MsgClose"), "nothing to open: one button that closes");

            manager.OnCampaignButton();
            Assert.IsFalse(Exists("PlansPanel"), "a free app has no plans panel");
            Assert.IsFalse(builder.IsModalOpen);
            Assert.IsTrue(demo.IsRunning);
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_dismissed:" + Id1 }, Events());
        }

        [Test]
        public void OpenPlans_WithASku_IsOfferedWithACloseButton_AndClosingIsADismiss()
        {
            Create(StorePlatform.MetaHorizon, "sub_access");
            Serve(Message(Id1, CampaignPlacement.PauseMenu, CampaignAction.OpenPlans));
            State(LicenseState.Demo);
            demo.StartDemo(900f);

            manager.NotifyPauseMenuOpened();
            Assert.IsTrue(Active("MsgClose"));
            Assert.AreEqual(CampaignAction.OpenPlans, (string)Call(manager, "EffectiveCampaignAction", Message(Id1, CampaignPlacement.PauseMenu, CampaignAction.OpenPlans)));

            manager.OnCampaignClose();
            Assert.IsFalse(builder.IsModalOpen);
            Assert.IsTrue(demo.IsRunning);
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_dismissed:" + Id1 }, Events());
        }

        [Test]
        public void OpenPlans_ForALicensedHeadset_IsADismiss()
        {
            Create(StorePlatform.MetaHorizon, "sub_access");
            State(LicenseState.Licensed);
            Assert.AreEqual(CampaignAction.Dismiss, (string)Call(manager, "EffectiveCampaignAction",
                Message(Id1, CampaignPlacement.PauseMenu, CampaignAction.OpenPlans)), "plans are not shown to a licensed headset");
        }

        [Test]
        public void OpenFeedback_OpensTheFeedbackPanel_AndKeepsTheDemoPaused()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.PauseMenu, CampaignAction.OpenFeedback));
            State(LicenseState.Demo);
            demo.StartDemo(900f);

            manager.NotifyPauseMenuOpened();
            manager.OnCampaignButton();

            Assert.IsFalse(Active("MessagePanel"));
            Assert.IsTrue(Active("FeedbackPanel"));
            Assert.IsFalse(demo.IsRunning, "still paused while the feedback panel is open");
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1, "campaign_clicked:" + Id1 }, Events());

            manager.CloseFeedback();
            Assert.IsFalse(builder.IsModalOpen);
            Assert.IsTrue(demo.IsRunning);
        }

        [Test]
        public void OpenFeedback_FromTheExpiredPanel_ComesBackToIt()
        {
            Create(StorePlatform.None, "");
            PlayerPrefs.SetString("vrl_exit_survey_" + ProductId, AppFeedback.Stamp(DateTime.UtcNow));
            Serve(Message(Id1, CampaignPlacement.DemoExpired, CampaignAction.OpenFeedback));

            State(LicenseState.Expired);
            manager.OnCampaignButton();
            Assert.IsTrue(Active("FeedbackPanel"));

            manager.CloseFeedback();
            Assert.IsTrue(Active("DemoExpiredPanel"));
            Assert.IsFalse(manager.IsCampaignMessageOpen, "not shown a second time");
        }

        [Test]
        public void TheStoredAnswerInAnotherLanguage_IsNotShown()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.PauseMenu)); // asked in "en"
            State(LicenseState.Licensed);
            builder.HideAll();

            LicenseStrings.LanguageOverride = "es";
            manager.NotifyPauseMenuOpened();
            Assert.IsFalse(manager.IsCampaignMessageOpen, "the user chose another language after the answer");

            LicenseStrings.LanguageOverride = "en";
            manager.NotifyPauseMenuOpened();
            Assert.IsTrue(manager.IsCampaignMessageOpen);
        }

        [Test]
        public void AStateChangeUnderTheMessage_TakesItAwayWithoutAnEvent()
        {
            Create(StorePlatform.None, "");
            Serve(Message(Id1, CampaignPlacement.PauseMenu));
            State(LicenseState.Licensed);
            builder.HideAll();
            manager.NotifyPauseMenuOpened();
            Assert.IsTrue(Active("MessagePanel"));

            Set(manager, "isLicenseExpiry", true);
            State(LicenseState.Expired); // the key ran out while the message was open

            Assert.IsFalse(manager.IsCampaignMessageOpen);
            Assert.IsFalse(Active("MessagePanel"));
            Assert.IsTrue(Active("LicenseExpiredPanel"));
            CollectionAssert.AreEqual(new[] { "campaign_shown:" + Id1 }, Events());
        }

        // ───────────── the demo limit (headset EE16A1D309: cut at 900 s with the server at 1800) ─────────────

        /// <summary>Runs a coroutine to its end by hand; waits (WaitForSecondsRealtime…) are skipped.</summary>
        private static void Run(IEnumerator routine)
        {
            while (routine.MoveNext())
                if (routine.Current is IEnumerator inner && !(routine.Current is CustomYieldInstruction)) Run(inner);
        }

        private static IEnumerator Reply(Action<RpcResponse> done, RpcResponse response)
        {
            done(response);
            yield break;
        }

        [Test]
        public void RetryDelays_AreShortAtFirst_ThenEveryHalfMinute()
        {
            Assert.AreEqual(5f, DemoLimit.RetryDelaySeconds(0));
            Assert.AreEqual(10f, DemoLimit.RetryDelaySeconds(1));
            Assert.AreEqual(20f, DemoLimit.RetryDelaySeconds(2));
            Assert.AreEqual(30f, DemoLimit.RetryDelaySeconds(3));
            Assert.AreEqual(30f, DemoLimit.RetryDelaySeconds(40));

            Assert.IsTrue(DemoLimit.ShouldKeepAsking(0f, inDemoPath: true));
            Assert.IsFalse(DemoLimit.ShouldKeepAsking(1800f, inDemoPath: true), "the server has answered");
            Assert.IsFalse(DemoLimit.ShouldKeepAsking(0f, inDemoPath: false), "licensed: the demo length no longer matters");
        }

        [Test]
        public void AStatusCheckWithoutAnswerAtLaunch_IsAskedAgain_AndTheRunningDemoGetsTheServersLimit()
        {
            Create(StorePlatform.None, "");
            var client = managerGo.AddComponent<SupabaseClient>();
            Set(manager, "supabaseClient", client);
            SecureLicenseStorage.SetDemoLimitSeconds(0f); // first launch: nothing cached

            var calls = new List<string>();
            int statusCalls = 0;
            client.Transport = (function, body, done) =>
            {
                calls.Add(function);
                if (function != "get_device_status") return Reply(done, new RpcResponse { transportOk = false, error = "held" });
                statusCalls++;
                return Reply(done, statusCalls < 3
                    ? new RpcResponse { transportOk = false, error = "Cannot connect to destination host" }
                    : new RpcResponse
                    {
                        transportOk = true, httpCode = 200,
                        body = "{\"found\":false,\"demo_used_seconds\":0,\"demo_limit_seconds\":1800,\"demo_blocked\":false," +
                               "\"session_count\":0,\"demo_reset_at\":null,\"promo\":null}",
                    });
            };

            // The launch: no answer, so the demo starts against the build's fallback.
            State(LicenseState.Unlicensed);
            Assert.AreEqual(900f, manager.EffectiveDemoLimitSeconds, "the build's fallback, nothing else is known");
            manager.StartDemoMode();
            Assert.AreEqual(900f, demo.LimitSeconds);

            // Until 1.12 nobody asked again and this demo ended at 900 s. Now:
            Run((IEnumerator)Call(manager, "AskServerUntilAnswered"));

            Assert.AreEqual(3, statusCalls, "asked until the server answered");
            Assert.AreEqual(1800f, manager.EffectiveDemoLimitSeconds);
            Assert.AreEqual(1800f, demo.LimitSeconds, "the running demo has the real limit");
            Assert.IsTrue(demo.IsRunning, "and never stopped");
            Assert.AreEqual(LicenseState.Demo, manager.CurrentState);
            Assert.AreEqual(1800f, SecureLicenseStorage.GetDemoLimitSeconds(), "cached for the next offline launch");
            Assert.IsTrue(Get<bool>(manager, "serverDemoTotalKnown"), "a headset the server does not know has no demo time there");
        }

        [Test]
        public void ALateAnswer_ReopensADemoThatEndedOnTheFallback()
        {
            Create(StorePlatform.None, "");
            var client = managerGo.AddComponent<SupabaseClient>();
            Set(manager, "supabaseClient", client);
            SecureLicenseStorage.SetDemoLimitSeconds(0f);
            SecureLicenseStorage.SetDemoUsedSeconds(900f);  // the whole fallback was used, offline
            PlayerPrefs.SetString("vrl_exit_survey_" + ProductId, AppFeedback.Stamp(DateTime.UtcNow));

            client.Transport = (function, body, done) => Reply(done, function == "get_device_status"
                ? new RpcResponse
                {
                    transportOk = true, httpCode = 200,
                    body = "{\"found\":false,\"demo_used_seconds\":0,\"demo_limit_seconds\":1800,\"demo_blocked\":false," +
                           "\"session_count\":0,\"demo_reset_at\":null,\"promo\":null}",
                }
                : new RpcResponse { transportOk = false, error = "held" });

            State(LicenseState.Expired);
            Assert.IsTrue(Active("DemoExpiredPanel"));

            Run((IEnumerator)Call(manager, "AskServerUntilAnswered"));

            Assert.AreEqual(LicenseState.Unlicensed, manager.CurrentState, "15 of 30 minutes are left: the demo is available again");
            Assert.IsTrue(Active("WelcomePanel"));
            Assert.AreEqual(900f, SecureLicenseStorage.GetDemoUsedSeconds(), "the time played is kept, to be reported");
        }
    }
}
