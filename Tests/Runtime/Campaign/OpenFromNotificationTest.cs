using System;
using System.Collections.Generic;
using System.Linq;
using com.noctuagames.sdk;
using com.noctuagames.sdk.LiveOpsCampaign;
using Cysharp.Threading.Tasks;
using NUnit.Framework;

namespace Tests.Runtime.Campaign
{
    /// <summary>
    /// A tapped push notification opens its campaign's popup, or the Inbox Promotion Center when
    /// that campaign cannot be shown; auto-show stays out of the way.
    /// </summary>
    [TestFixture]
    public class OpenFromNotificationTest
    {
        private const string Source = NoctuaLiveOpsCampaign.SourcePushNotification;

        private FakeScreens _screens;
        private MockEventSender _events;
        private FakePrefsStore _prefs;
        private long? _player;

        [SetUp]
        public void SetUp()
        {
            _screens = new FakeScreens();
            _events = new MockEventSender();
            _prefs = new FakePrefsStore();
            _player = 42;
            LiveOpsProgressTestKit.ClearSaved();
        }

        [TearDown]
        public void TearDown() => LiveOpsProgressTestKit.ClearSaved();

        private static CampaignItem Item(string id, string sku = null, bool autoShow = false)
        {
            var action = sku == null
                ? new CampaignAction { TypeRaw = "deeplink", Deeplink = "game://event" }
                : new CampaignAction { TypeRaw = "purchase", ProductId = sku };
            var item = CampaignFactory.Item(
                id,
                sku == null ? CampaignItem.EngagementEvent : CampaignItem.EngagementPurchase,
                CampaignFactory.Node(
                    CampaignNode.TypeContainer,
                    children: new[]
                    {
                        CampaignFactory.Node(
                            CampaignNode.TypeButton,
                            props: new Dictionary<string, object> { { "text", "Go" } },
                            action: action
                        ),
                    }
                ),
                new Dictionary<string, string> { { "title", id } }
            );
            item.CampaignUid = "uid-" + id;
            item.AutoShow = autoShow;
            return item;
        }

        private NoctuaLiveOpsCampaign Module(params CampaignItem[] campaigns) =>
            Module(_ => UniTask.FromResult(false), null, campaigns);

        private NoctuaLiveOpsCampaign Module(
            Func<string, UniTask<bool>> isProductOwned,
            string progressUrl,
            params CampaignItem[] campaigns
        ) =>
            new NoctuaLiveOpsCampaign(
                new CampaignConfig { SchemaVersion = 4, Campaigns = campaigns.ToList() },
                (dispatch, images, fonts) =>
                {
                    _screens.Dispatch = dispatch;
                    return _screens;
                },
                null,
                _events,
                () => Array.Empty<string>(),
                progress: new NoctuaLiveOpsCampaign.ProgressTrackerOptions
                {
                    BaseUrl = progressUrl,
                    PlayerId = () => _player,
                },
                isProductOwned: isProductOwned,
                prefs: _prefs
            );

        private List<Dictionary<string, IConvertible>> Sent(string name) =>
            _events.SentEvents.Where(e => e.Name == name).Select(e => e.Data).ToList();

        [Test]
        public void Uid_IsReadFromThePayload()
        {
            var item = Newtonsoft.Json.JsonConvert.DeserializeObject<CampaignItem>(
                "{\"id\":\"xmas\",\"campaign_uid\":\"cuid-1\"}"
            );
            Assert.AreEqual("cuid-1", item.CampaignUid);
        }

        [Test]
        public void Tap_OpensThatCampaign_NotTheTopOne()
        {
            var top = Item("top");
            top.Priority = 9;
            var module = Module(top, Item("tapped"));

            module.OpenFromNotification("uid-tapped");

            Assert.AreEqual("tapped", _screens.ShownItem.Id);
            Assert.AreEqual(0, _screens.InboxShows);
        }

        [Test]
        public void Tap_IgnoresTheCap_DoesNotCountTowardIt_AndClearsTheDot()
        {
            var item = Item("a");
            item.Frequency = new CampaignFrequency { OnceEver = true };
            var module = Module(item);

            module.OpenFromNotification("uid-a");
            _screens.Close();
            Assert.AreEqual(1, module.GetActiveCampaigns().Count, "the tap did not use the cap");
            Assert.AreEqual(0, module.InboxPromotionCenterBadgeCount);

            module.ShowPopup("a");
            _screens.Close();
            Assert.AreEqual(0, module.GetActiveCampaigns().Count);

            module.OpenFromNotification("uid-a");
            Assert.IsTrue(_screens.IsShowing, "a used-up cap does not stop a tap");
        }

        [Test]
        public void UnknownCampaign_OpensTheInbox()
        {
            var module = Module(Item("a"));
            module.OpenFromNotification("uid-gone");

            Assert.IsFalse(_screens.IsShowing);
            Assert.IsTrue(_screens.IsInboxShowing);
        }

        [Test]
        public void EndedCampaign_OpensTheInbox()
        {
            var ended = Item("a");
            ended.Schedule = new CampaignSchedule { End = "2020-01-01T00:00:00Z" };
            var module = Module(ended);
            module.OpenFromNotification("uid-a");

            Assert.IsFalse(_screens.IsShowing);
            Assert.IsTrue(_screens.IsInboxShowing);
        }

        [Test]
        public void OwnedOffer_OpensTheInbox()
        {
            var module = Module(_ => UniTask.FromResult(true), null, Item("offer", "sku.a"));
            module.OpenFromNotification("uid-offer");

            Assert.IsFalse(_screens.IsShowing);
            Assert.IsTrue(_screens.IsInboxShowing);
            Assert.IsEmpty(Sent(NoctuaLiveOpsCampaign.ImpressionEvent));
        }

        [Test]
        public void RenderFailure_OpensTheInbox_WhoseRowsStillWork()
        {
            var module = Module(Item("a"));
            _screens.FailRender = true;
            module.OpenFromNotification("uid-a");
            Assert.IsTrue(_screens.IsInboxShowing);

            _screens.FailRender = false;
            _screens.Tap("a");
            Assert.IsTrue(_screens.IsShowing);
        }

        [Test]
        public void AnotherPopupOnScreen_IsClosedFirst_WithItsDismissEvent()
        {
            var module = Module(Item("open"), Item("tapped"));
            module.ShowPopup("open");
            module.OpenFromNotification("uid-tapped");

            Assert.AreEqual("tapped", module.ShownCampaignId);
            var dismiss = Sent(NoctuaLiveOpsCampaign.DismissEvent).Single();
            Assert.AreEqual("open", dismiss["campaign_id"]);
            Assert.IsFalse(dismiss.ContainsKey("source"));
        }

        [Test]
        public void SameCampaignOnScreen_StaysOpen()
        {
            var module = Module(Item("a"));
            module.ShowPopup("a");
            module.OpenFromNotification("uid-a");

            Assert.IsTrue(_screens.IsShowing);
            Assert.IsEmpty(Sent(NoctuaLiveOpsCampaign.DismissEvent));
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.ImpressionEvent).Count);
        }

        [Test]
        public void Tap_TurnsAutoShowOff()
        {
            var module = Module(Item("auto", autoShow: true), Item("tapped"));
            module.OpenFromNotification("uid-tapped");
            module.RunAutoShow();

            Assert.AreEqual("tapped", module.ShownCampaignId);
            _screens.Close();
            Assert.IsFalse(_screens.IsShowing);
        }

        [Test]
        public void Tap_WhileAutoShowIsStillChecking_Wins()
        {
            var check = new UniTaskCompletionSource<bool>();
            var module = Module(_ => check.Task, null, Item("auto", "sku.a", autoShow: true), Item("tapped"));
            module.RunAutoShow();
            Assert.IsFalse(_screens.IsShowing);

            module.OpenFromNotification("uid-tapped");
            check.TrySetResult(false);

            Assert.AreEqual("tapped", module.ShownCampaignId);
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.ImpressionEvent).Count);
        }

        [Test]
        public void LaterTap_Wins_OverOneStillChecking()
        {
            var check = new UniTaskCompletionSource<bool>();
            var module = Module(_ => check.Task, null, Item("slow", "sku.a"), Item("later"));
            module.OpenFromNotification("uid-slow");
            module.OpenFromNotification("uid-later");
            check.TrySetResult(false);

            Assert.AreEqual("later", module.ShownCampaignId);
            Assert.IsFalse(_screens.IsInboxShowing);
        }

        [Test]
        public void EveryEvent_CarriesTheSource()
        {
            var module = Module(Item("a"));
            module.OpenFromNotification("uid-a");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);
            _screens.Close();

            foreach (var name in new[]
                     {
                         NoctuaLiveOpsCampaign.ImpressionEvent,
                         CampaignActionDispatcher.ClickEvent,
                         NoctuaLiveOpsCampaign.DismissEvent,
                     })
            {
                Assert.AreEqual(Source, Sent(name).Single()["source"], name);
            }
        }

        [Test]
        public void PurchaseSettledAfterClosing_CarriesTheSource()
        {
            var module = Module(Item("offer", "sku.a"));
            module.SetPurchaseHandler((_, __) => UniTask.CompletedTask);
            module.OpenFromNotification("uid-offer");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);
            _screens.Close();

            module.HandlePurchaseSettled(new PurchaseOutcome("sku.a", DateTime.UtcNow, "completed", 99, 0));

            Assert.AreEqual(Source, Sent(CampaignActionDispatcher.PurchaseResultEvent).Single()["source"]);
        }

        [Test]
        public void OfferKnownPerPlayer_WaitsForTheLogin()
        {
            _player = null;
            var once = Item("once");
            once.PurchaseOnceForever = true;
            var module = Module(_ => UniTask.FromResult(false), "http://localhost:1/api/v1", once);

            module.OpenFromNotification("uid-once");

            Assert.IsFalse(_screens.IsShowing);
            Assert.IsFalse(_screens.IsInboxShowing, "the login may follow in a moment");
        }

        // ---- the facade: a tap that launched the app -------------------------------

        [Test]
        public void TapBeforeReady_OpensOnAttach_LastOneWins_AndNoAutoShow()
        {
            var facade = new NoctuaCampaign();
            facade.OpenFromNotification("uid-first");
            facade.OpenFromNotification("uid-tapped");

            var module = Module(Item("auto", autoShow: true), Item("first"), Item("tapped"));
            facade.Attach(module);
            module.RunAutoShow();

            Assert.AreEqual("tapped", module.ShownCampaignId);
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.ImpressionEvent).Count);
        }

        [Test]
        public void EmptyUid_DoesNothing_AndAutoShowStillRuns()
        {
            var facade = new NoctuaCampaign();
            facade.OpenFromNotification("");
            var module = Module(Item("auto", autoShow: true));
            facade.Attach(module);
            facade.OpenFromNotification(null);
            module.RunAutoShow();

            Assert.AreEqual("auto", module.ShownCampaignId);
            Assert.IsFalse(_screens.IsInboxShowing);
        }
    }
}
