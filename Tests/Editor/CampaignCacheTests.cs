using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VRLicensing;

namespace VRLicensing.Tests
{
    /// <summary>
    /// v1.13 — in-app campaigns (spec 08 §6, contract §9): the stored answer and the rules the
    /// client keeps by itself while it cannot ask the server, the button actions, the events and
    /// the <c>get_device_messages</c> call.
    /// </summary>
    public class CampaignCacheTests
    {
        private const string Id1 = "11111111-1111-4111-8111-111111111111";
        private const string Id2 = "22222222-2222-4222-8222-222222222222";
        private static readonly DateTime T0 = new DateTime(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc);

        private string stored;
        private CampaignCache NewCache() => new CampaignCache(() => stored, s => stored = s);

        [SetUp]
        public void SetUp() => stored = null;

        private static CampaignMessage Message(string id, string placement, int impressions = 3, int minHours = 0,
            string action = CampaignAction.Dismiss, int priority = 100, string endsAt = null)
        {
            return new CampaignMessage
            {
                campaign_id = id, placement = placement, action = action, priority = priority, locale = "en",
                title = "Title", body = "Body", button_label = "OK", ends_at = endsAt,
                impressions_left = impressions, min_hours_between = minHours,
            };
        }

        private static DeviceMessagesAnswer Answer(DateTime serverNow, int ttl, int globalHours, params CampaignMessage[] messages)
        {
            return new DeviceMessagesAnswer
            {
                ok = true, server_time = serverNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), cache_ttl_seconds = ttl,
                global_min_hours_between = globalHours, messages = messages,
            };
        }

        // ───────────── the answer as the server writes it ─────────────

        [Test]
        public void TheContractsAnswer_IsRead()
        {
            const string json =
                "{\"ok\":true,\"server_time\":\"2026-11-23T10:00:00Z\",\"cache_ttl_seconds\":21600," +
                "\"messages\":[{\"campaign_id\":\"" + Id1 + "\",\"placement\":\"app_start\",\"action\":\"open_plans\"," +
                "\"priority\":100,\"locale\":\"es\",\"title\":\"Demo de 30 minutos\",\"body\":\"Ahora la demo dura 30 minutos.\"," +
                "\"button_label\":\"Ver planes\",\"ends_at\":null,\"impressions_left\":2,\"min_hours_between\":24}]," +
                "\"global_min_hours_between\":24}";
            var answer = JsonUtility.FromJson<DeviceMessagesAnswer>(json);

            Assert.IsTrue(answer.ok);
            Assert.AreEqual(21600, answer.cache_ttl_seconds);
            Assert.AreEqual(24, answer.global_min_hours_between);
            Assert.AreEqual(1, answer.messages.Length);
            CampaignMessage m = answer.messages[0];
            Assert.AreEqual(Id1, m.campaign_id);
            Assert.AreEqual(CampaignPlacement.AppStart, m.placement);
            Assert.AreEqual(CampaignAction.OpenPlans, m.action);
            Assert.AreEqual("Ver planes", m.button_label);
            Assert.AreEqual(2, m.impressions_left);
            Assert.AreEqual(24, m.min_hours_between);
            Assert.IsTrue(string.IsNullOrEmpty(m.ends_at), "null = no end");
            Assert.IsTrue(m.IsWellFormed);

            var refusal = JsonUtility.FromJson<DeviceMessagesAnswer>("{\"ok\":false,\"error\":\"rate_limited\"}");
            Assert.IsFalse(refusal.ok);
            Assert.AreEqual(DeviceMessagesAnswer.ErrorRateLimited, refusal.error);
        }

        [Test]
        public void OnlyUsableMessagesAreKept_AndARefusalKeepsTheStoredAnswer()
        {
            var cache = NewCache();
            var noText = Message(Id2, CampaignPlacement.AppStart); noText.body = " ";
            var unknownPlace = Message(Id2, "main_menu");
            cache.Store(Answer(T0, 21600, 24, Message(Id1, CampaignPlacement.AppStart), noText, unknownPlace, null), "en", T0);
            Assert.AreEqual(1, cache.Count);

            cache.Store(new DeviceMessagesAnswer { ok = false, error = "rate_limited" }, "en", T0.AddMinutes(1));
            cache.Store(null, "en", T0.AddMinutes(1));
            Assert.AreEqual(1, cache.Count, "on an error or offline the cache is kept");
            Assert.IsNotNull(cache.Next(CampaignPlacement.AppStart, T0.AddMinutes(2)));

            cache.Store(Answer(T0.AddMinutes(5), 21600, 24), "en", T0.AddMinutes(5));
            Assert.AreEqual(0, cache.Count, "an empty answer empties it: the server is the authority");
            Assert.IsNull(cache.Next(CampaignPlacement.AppStart, T0.AddMinutes(6)));
        }

        [Test]
        public void OneMessagePerPlacement_LowestPriorityFirst()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 21600, 24,
                Message(Id1, CampaignPlacement.AppStart, priority: 200),
                Message(Id2, CampaignPlacement.AppStart, priority: 50),
                Message(Id1, CampaignPlacement.PauseMenu)), "en", T0);

            Assert.AreEqual(Id2, cache.Next(CampaignPlacement.AppStart, T0).campaign_id);
            Assert.AreEqual(Id1, cache.Next(CampaignPlacement.PauseMenu, T0).campaign_id);
            Assert.IsNull(cache.Next(CampaignPlacement.DemoExpired, T0));
        }

        // ───────────── until min(ends_at, fetch + cache_ttl_seconds), across restarts ─────────────

        [Test]
        public void TheAnswerIsUsedUntilItsTtl_AndSurvivesARestart()
        {
            NewCache().Store(Answer(T0, 21600, 24, Message(Id1, CampaignPlacement.AppStart)), "es", T0);

            var afterRestart = NewCache(); // a new process: only what was saved
            Assert.IsTrue(afterRestart.HasAnswer);
            Assert.AreEqual("es", afterRestart.RequestedLocale);
            Assert.IsNotNull(afterRestart.Next(CampaignPlacement.AppStart, T0.AddHours(5.9)));
            Assert.IsNull(afterRestart.Next(CampaignPlacement.AppStart, T0.AddHours(6)), "fetch + cache_ttl_seconds");

            CampaignMessage m = Message(Id1, CampaignPlacement.AppStart);
            Assert.IsFalse(afterRestart.IsEligible(m, T0.AddHours(7), out string why));
            Assert.AreEqual("cache expired", why);
        }

        [Test]
        public void ACampaignThatEnds_StopsAtItsEnd_OnTheServersClock()
        {
            var cache = NewCache();
            // The device clock is 10 minutes behind the server's.
            DateTime deviceNow = T0.AddMinutes(-10);
            cache.Store(Answer(T0, 21600, 24,
                Message(Id1, CampaignPlacement.AppStart, endsAt: "2026-11-23T11:00:00+00:00")), "en", deviceNow);

            Assert.IsNotNull(cache.Next(CampaignPlacement.AppStart, deviceNow.AddMinutes(59)), "10:59 on the server");
            Assert.IsNull(cache.Next(CampaignPlacement.AppStart, deviceNow.AddMinutes(60)), "11:00 on the server: ended");
        }

        [Test]
        public void AClockSetBack_NeverMakesAMessageAvailable()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 21600, 24, Message(Id1, CampaignPlacement.AppStart)), "en", T0);
            Assert.IsNotNull(cache.Next(CampaignPlacement.AppStart, T0.AddMinutes(-2)), "a small drift is tolerated");
            Assert.IsNull(cache.Next(CampaignPlacement.AppStart, T0.AddHours(-3)), "before the answer: the clock was set back");

            // Shown at 12:00; the clock is then set back to 09:00: still "just shown".
            cache.Store(Answer(T0, 21600, 2, Message(Id1, CampaignPlacement.AppStart, minHours: 1)), "en", T0);
            cache.RecordShown(cache.Next(CampaignPlacement.AppStart, T0.AddHours(2)), T0.AddHours(2));
            CampaignMessage m = Message(Id1, CampaignPlacement.AppStart, minHours: 1);
            Assert.IsFalse(cache.IsEligible(m, T0.AddMinutes(-1), out _));
        }

        // ───────────── impressions_left, min_hours_between, global_min_hours_between offline ─────────────

        [Test]
        public void ImpressionsLeft_IsRespectedWithoutTheServer()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 21600, 0, Message(Id1, CampaignPlacement.PauseMenu, impressions: 2)), "en", T0);

            DateTime t = T0;
            for (int i = 0; i < 2; i++)
            {
                CampaignMessage m = cache.Next(CampaignPlacement.PauseMenu, t);
                Assert.IsNotNull(m, "impression " + (i + 1));
                cache.RecordShown(m, t);
                t = t.AddMinutes(10);
            }
            Assert.IsNull(cache.Next(CampaignPlacement.PauseMenu, t), "no impressions left");
            Assert.IsNull(NewCache().Next(CampaignPlacement.PauseMenu, t), "nor after a restart");

            Assert.IsFalse(cache.IsEligible(Message(Id1, CampaignPlacement.PauseMenu, impressions: 2), t, out string why));
            Assert.AreEqual("no impressions left", why);
        }

        [Test]
        public void MinHoursBetween_IsRespectedWithoutTheServer()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 86400, 0, Message(Id1, CampaignPlacement.PauseMenu, impressions: 5, minHours: 4)), "en", T0);
            cache.RecordShown(cache.Next(CampaignPlacement.PauseMenu, T0), T0);

            Assert.IsNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddHours(3.9)));
            Assert.IsNotNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddHours(4)));
        }

        [Test]
        public void GlobalMinHoursBetween_CoversEveryCampaign()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 172800, 24,
                Message(Id1, CampaignPlacement.AppStart),
                Message(Id2, CampaignPlacement.PauseMenu)), "en", T0);
            cache.RecordShown(cache.Next(CampaignPlacement.AppStart, T0), T0);

            Assert.IsNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddHours(1)), "another campaign, same headset: 24 h");
            Assert.IsFalse(cache.IsEligible(Message(Id2, CampaignPlacement.PauseMenu), T0.AddHours(1), out string why));
            Assert.AreEqual("global_min_hours_between", why);
            Assert.IsNotNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddHours(24)));

            // The cap also holds across a new answer and a restart: it is the headset's, not the answer's.
            cache.Store(Answer(T0.AddHours(2), 172800, 24, Message(Id2, CampaignPlacement.PauseMenu)), "en", T0.AddHours(2));
            Assert.IsNull(NewCache().Next(CampaignPlacement.PauseMenu, T0.AddHours(3)));
        }

        [Test]
        public void ANewAnswer_CountsOnlyTheImpressionsTheServerDidNotKnow()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 21600, 0, Message(Id1, CampaignPlacement.PauseMenu, impressions: 3)), "en", T0);
            CampaignMessage m = cache.Next(CampaignPlacement.PauseMenu, T0);
            cache.RecordShown(m, T0);
            cache.RecordShown(m, T0.AddMinutes(1));

            // Offline: both events are still in the queue. The server answers "3 left" again.
            cache.Store(Answer(T0.AddMinutes(5), 21600, 0, Message(Id1, CampaignPlacement.PauseMenu, impressions: 3)), "en", T0.AddMinutes(5));
            cache.RecordShown(cache.Next(CampaignPlacement.PauseMenu, T0.AddMinutes(6)), T0.AddMinutes(6));
            Assert.IsNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddMinutes(7)), "3 - 2 not yet counted - 1 now");

            // The report gets through with the three events: the next answer already has them.
            var queue = new StoreEventQueue(null, null);
            for (int i = 0; i < 3; i++) queue.EnqueueCampaign(CampaignEvent.Shown, Id1, T0);
            queue.EnqueueCampaign(CampaignEvent.Dismissed, Id1, T0);
            cache.EventsDelivered(queue.Drain());
            cache.Store(Answer(T0.AddMinutes(10), 21600, 0, Message(Id1, CampaignPlacement.PauseMenu, impressions: 1)), "en", T0.AddMinutes(10));
            Assert.IsNotNull(cache.Next(CampaignPlacement.PauseMenu, T0.AddMinutes(11)), "the server's own count now");
        }

        [Test]
        public void Clear_ForgetsEverything()
        {
            var cache = NewCache();
            cache.Store(Answer(T0, 21600, 24, Message(Id1, CampaignPlacement.AppStart)), "en", T0);
            cache.RecordShown(cache.Next(CampaignPlacement.AppStart, T0), T0);
            cache.Clear();
            Assert.IsFalse(NewCache().HasAnswer);
            Assert.AreEqual(0, NewCache().Count);
        }

        // ───────────── actions ─────────────

        [Test]
        public void OpenPlans_NeedsASubscriptionSku()
        {
            Assert.AreEqual(CampaignAction.OpenPlans, CampaignAction.Effective(CampaignAction.OpenPlans, true, true, false));
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective(CampaignAction.OpenPlans, false, true, false),
                "a free app has no plans: the button only closes the message");
        }

        [Test]
        public void EveryOtherAction_FallsBackToDismiss_WhenItCannotBeDone()
        {
            Assert.AreEqual(CampaignAction.OpenFeedback, CampaignAction.Effective(CampaignAction.OpenFeedback, false, true, false));
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective(CampaignAction.OpenFeedback, true, false, true));
            Assert.AreEqual(CampaignAction.OpenExitSurvey, CampaignAction.Effective(CampaignAction.OpenExitSurvey, false, false, true));
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective(CampaignAction.OpenExitSurvey, true, true, false));
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective(CampaignAction.Dismiss, true, true, true));
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective("open_url", true, true, true), "nothing else exists");
            Assert.AreEqual(CampaignAction.Dismiss, CampaignAction.Effective(null, true, true, true));
        }

        [Test]
        public void TheButtonIsAClick_OnlyWhenItOpensSomething()
        {
            Assert.AreEqual(CampaignEvent.Clicked, CampaignEvent.ForButton(CampaignAction.OpenPlans));
            Assert.AreEqual(CampaignEvent.Clicked, CampaignEvent.ForButton(CampaignAction.OpenFeedback));
            Assert.AreEqual(CampaignEvent.Clicked, CampaignEvent.ForButton(CampaignAction.OpenExitSurvey));
            Assert.AreEqual(CampaignEvent.Dismissed, CampaignEvent.ForButton(CampaignAction.Dismiss));
        }

        // ───────────── events: the existing persisted queue, flushed at once ─────────────

        [Test]
        public void CampaignEvents_HaveNameCampaignIdAndTime_AndNothingElse()
        {
            string saved = null;
            var queue = new StoreEventQueue(() => saved, s => saved = s);
            queue.EnqueueCampaign(CampaignEvent.Shown, Id1, new DateTime(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc));

            string json = queue.PeekJson();
            Assert.AreEqual("[{\"name\":\"campaign_shown\",\"campaign_id\":\"" + Id1 + "\",\"at\":\"2026-11-23T10:00:00.0000000Z\"}]", json);
            Assert.AreEqual(Id1, StoreEventQueue.CampaignIdOf(StoreEventQueue.SplitArray(json)[0]));
            Assert.IsNull(StoreEventQueue.CampaignIdOf("{\"name\":\"plans_opened\",\"sku\":\"\",\"term\":\"\",\"at\":\"x\"}"));

            // Persisted: a new queue (next launch) still has it, next to a store event.
            var next = new StoreEventQueue(() => saved, s => saved = s);
            next.Enqueue(StoreEventQueue.PlansOpened, "sub_access", null, DateTime.UtcNow);
            Assert.AreEqual(2, next.Count);
            StringAssert.StartsWith("[{\"name\":\"campaign_shown\"", next.Drain());
            Assert.AreEqual("", saved);
        }

        [Test]
        public void CampaignEvents_AreImmediate()
        {
            Assert.IsTrue(StoreEventQueue.IsImmediate(CampaignEvent.Shown));
            Assert.IsTrue(StoreEventQueue.IsImmediate(CampaignEvent.Clicked));
            Assert.IsTrue(StoreEventQueue.IsImmediate(CampaignEvent.Dismissed));
            Assert.IsTrue(StoreEventQueue.IsImmediate(StoreEventQueue.PlansOpened), "as before");
            Assert.IsFalse(StoreEventQueue.IsImmediate(StoreEventQueue.SubscriptionVerified), "as before");
        }

        // ───────────── get_device_messages ─────────────

        private static void Run(IEnumerator routine)
        {
            while (routine.MoveNext())
                if (routine.Current is IEnumerator inner) Run(inner);
        }

        private static IEnumerator Reply(Action<RpcResponse> done, RpcResponse response)
        {
            done(response);
            yield break;
        }

        [Test]
        public void GetDeviceMessages_SendsTheFourParameters_AndReadsTheAnswer()
        {
            var go = new GameObject("CampaignCacheTests client");
            try
            {
                var client = go.AddComponent<SupabaseClient>();
                var calls = new List<string>();
                string body = null;
                RpcResponse reply = new RpcResponse
                {
                    transportOk = true, httpCode = 200,
                    body = "{\"ok\":true,\"server_time\":\"2026-11-23T10:00:00Z\",\"cache_ttl_seconds\":21600,\"messages\":[]," +
                           "\"global_min_hours_between\":24}",
                };
                client.Transport = (function, json, done) => { calls.Add(function); body = json; return Reply(done, reply); };

                DeviceMessagesAnswer answer = null;
                Run(client.GetDeviceMessages(7, "pt-BR", "1.0.0 (33)", a => answer = a, e => Assert.Fail(e)));

                Assert.AreEqual(new[] { "get_device_messages" }, calls.ToArray());
                StringAssert.Contains("\"p_device_id\":", body);
                StringAssert.Contains("\"p_product_id\":7", body);
                StringAssert.Contains("\"p_locale\":\"pt-BR\"", body);
                StringAssert.Contains("\"p_app_version\":\"1.0.0 (33)\"", body);
                Assert.AreEqual(4, body.Split(new[] { "\"p_" }, StringSplitOptions.None).Length - 1, "nothing else is sent");
                Assert.IsTrue(answer.ok);
                Assert.AreEqual(0, answer.messages.Length);

                // The server's refusal is an answer; no usable answer is an error. Either way the caller keeps its cache.
                reply = new RpcResponse { transportOk = true, httpCode = 200, body = "{\"ok\":false,\"error\":\"rate_limited\"}" };
                answer = null;
                Run(client.GetDeviceMessages(7, "en", null, a => answer = a, e => Assert.Fail(e)));
                Assert.IsFalse(answer.ok);
                Assert.AreEqual("rate_limited", answer.error);

                string error = null;
                reply = new RpcResponse { transportOk = false, error = "Cannot resolve destination host" };
                Run(client.GetDeviceMessages(7, "en", null, a => Assert.Fail("no answer expected"), e => error = e));
                Assert.AreEqual("Cannot resolve destination host", error);

                error = null;
                reply = new RpcResponse { transportOk = true, httpCode = 404, body = "{\"code\":\"PGRST202\"}" };
                Run(client.GetDeviceMessages(7, "en", null, a => Assert.Fail("no answer expected"), e => error = e));
                Assert.AreEqual("HTTP 404", error, "a server without the function: nothing to show, nothing breaks");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
