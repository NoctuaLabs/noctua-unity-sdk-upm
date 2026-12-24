using System;
using System.Collections.Generic;
using com.noctuagames.sdk;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Tests.Runtime
{
    /// <summary>A tap reaches the game once init completed and someone subscribed, whichever comes last.</summary>
    [TestFixture]
    public class NotificationTapsTest
    {
        private static NoctuaNotificationPayload Tap(string id) =>
            NoctuaNotificationPayload.FromJson($"{{\"campaign_id\":\"{id}\"}}");

        private readonly List<string> _got = new List<string>();

        [SetUp]
        public void SetUp() => _got.Clear();

        private void Record(NoctuaNotificationPayload p) => _got.Add(p.GetCustomString("campaign_id"));

        [Test]
        public void Tap_BeforeInit_WaitsForOpen()
        {
            var taps = new NotificationTaps();
            taps.Tapped += Record;
            taps.Add(Tap("a"));
            CollectionAssert.IsEmpty(_got);

            taps.Open();
            CollectionAssert.AreEqual(new[] { "a" }, _got);
        }

        [Test]
        public void Taps_BeforeAnySubscriber_GoToTheFirst_Once_InOrder()
        {
            var taps = new NotificationTaps();
            taps.Open();
            taps.Add(Tap("a"));
            taps.Add(Tap("b"));

            taps.Tapped += Record;
            taps.Tapped += Record;
            CollectionAssert.AreEqual(new[] { "a", "b" }, _got);
        }

        [Test]
        public void ThrowingHandler_DoesNotStopLaterTaps()
        {
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var taps = new NotificationTaps();
                taps.Open();
                Action<NoctuaNotificationPayload> bad = _ => throw new InvalidOperationException();
                taps.Tapped += bad;
                Assert.DoesNotThrow(() => taps.Add(Tap("a")));
                taps.Tapped -= bad;
                taps.Tapped += Record;
                taps.Add(Tap("b"));
                CollectionAssert.AreEqual(new[] { "b" }, _got);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }

        [TestCase("engagement_popup_purchase", "", "cuid-1")]
        [TestCase("engagement_popup_deeplink", "", "cuid-1")]
        [TestCase("engagement_popup_purchase", "game://shop", "")]
        [TestCase("notification", "", "")]
        [TestCase("", "", "")]
        public void PopupCampaignUid_OnlyForAPopupCampaignWithNoDeeplink(string channel, string deeplink, string expected)
        {
            var payload = NoctuaNotificationPayload.FromJson(
                $"{{\"campaign_id\":\"cuid-1\",\"noctua_channel\":\"{channel}\",\"deeplink\":\"{deeplink}\"}}");
            Assert.AreEqual(expected, payload.PopupCampaignUid);
        }

        [Test]
        public void PopupCampaignUid_MalformedPush_IsEmpty() =>
            Assert.AreEqual("", NoctuaNotificationPayload.FromJson("not json").PopupCampaignUid);
    }
}
