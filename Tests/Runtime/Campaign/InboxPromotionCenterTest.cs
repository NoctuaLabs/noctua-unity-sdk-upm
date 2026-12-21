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
    /// The Inbox Promotion Center on <see cref="NoctuaLiveOpsCampaign"/>: what it lists, the
    /// badge, reopening a campaign, and the events (list events, and <c>source</c> on every
    /// event of a campaign opened from the list).
    /// </summary>
    [TestFixture]
    public class InboxPromotionCenterTest
    {
        private const string Source = NoctuaLiveOpsCampaign.SourceInboxPromotionCenter;

        /// <summary>Popup and list screens in memory: Show/Close fire the callbacks synchronously, like the real presenters.</summary>
        private sealed class FakeScreens : ICampaignPopupUI, IInboxPromotionCenterUI
        {
            public Action<CampaignAction, CampaignItem> Dispatch;
            public CampaignItem ShownItem;
            public IReadOnlyList<InboxPromotionCenterRow> Rows;
            public int InboxShows;
            public int InboxRefreshes;

            private Action<CampaignItem> _onShown;
            private Action _onClosed;
            private Action<InboxPromotionCenterRow, string, int> _onRowTapped;
            private Action _onInboxClosed;

            public bool IsShowing { get; private set; }
            public bool IsInboxShowing { get; private set; }

            public void SetCallbacks(Action<CampaignItem> onShown, Action onClosed, Action onFailed)
            {
                _onShown = onShown;
                _onClosed = onClosed;
            }

            public void Show(CampaignItem item, int configSchemaVersion)
            {
                ShownItem = item;
                IsShowing = true;
                _onShown?.Invoke(item);
            }

            public bool Refresh(CampaignItem item, int configSchemaVersion) => IsShowing;

            public void SetBusy(bool busy) { }

            public void Close()
            {
                if (!IsShowing)
                    return;
                IsShowing = false;
                _onClosed?.Invoke();
            }

            public void ShowInbox(
                IReadOnlyList<InboxPromotionCenterRow> rows,
                Action<InboxPromotionCenterRow, string, int> onRowTapped,
                Action onClosed
            )
            {
                Rows = rows;
                _onRowTapped = onRowTapped;
                _onInboxClosed = onClosed;
                IsInboxShowing = true;
                InboxShows++;
            }

            public void RefreshInbox(IReadOnlyList<InboxPromotionCenterRow> rows)
            {
                Rows = rows;
                InboxRefreshes++;
            }

            public void CloseInbox()
            {
                if (!IsInboxShowing)
                    return;
                IsInboxShowing = false;
                _onInboxClosed?.Invoke();
            }

            public void Tap(string campaignId, string tab = "all")
            {
                var row = Rows.First(r => r.CampaignId == campaignId);
                // The same rule the presenter draws with, so position is the SDK's own.
                var inTab = InboxPromotionCenterRows.InTab(Rows, tab).ToList();
                _onRowTapped(row, tab, inTab.IndexOf(row) + 1);
            }
        }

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
            ClearRealPrefs();
        }

        // A purchase record and the facade's purchase queue live in the real PlayerPrefs.
        [TearDown]
        public void TearDown() => ClearRealPrefs();

        private static void ClearRealPrefs()
        {
            LiveOpsProgressTestKit.ClearSaved();
            UnityEngine.PlayerPrefs.DeleteKey("Noctua.LiveOps.Campaign.PurchaseInbox");
            UnityEngine.PlayerPrefs.Save();
        }

        private static CampaignItem Event(
            string id,
            int priority = 0,
            CampaignFrequency frequency = null
        )
        {
            var item = CampaignFactory.Item(
                id,
                CampaignItem.EngagementEvent,
                CampaignFactory.Node(
                    CampaignNode.TypeContainer,
                    children: new[]
                    {
                        CampaignFactory.Node(
                            CampaignNode.TypeButton,
                            props: new Dictionary<string, object> { { "text", "Go" } },
                            action: new CampaignAction
                            {
                                TypeRaw = "deeplink",
                                Deeplink = "game://event",
                            }
                        ),
                    }
                ),
                new Dictionary<string, string> { { "title", id } }
            );
            item.Priority = priority;
            item.Frequency = frequency;
            return item;
        }

        private static CampaignItem Offer(string id, string sku) =>
            CampaignFactory.Item(
                id,
                CampaignItem.EngagementPurchase,
                CampaignFactory.Node(
                    CampaignNode.TypeContainer,
                    children: new[]
                    {
                        CampaignFactory.Node(
                            CampaignNode.TypeButton,
                            props: new Dictionary<string, object> { { "text", "Buy" } },
                            action: new CampaignAction { TypeRaw = "purchase", ProductId = sku }
                        ),
                    }
                ),
                new Dictionary<string, string>
                {
                    { "title", id },
                    { "price", "$4.99" },
                    { "product_id", sku },
                }
            );

        private NoctuaLiveOpsCampaign Module(params CampaignItem[] campaigns) =>
            Module(_ => UniTask.FromResult(false), campaigns);

        private NoctuaLiveOpsCampaign Module(
            Func<string, UniTask<bool>> isProductOwned,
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
                    PlayerId = () => _player,
                },
                isProductOwned: isProductOwned,
                prefs: _prefs
            );

        private IEnumerable<(string Name, Dictionary<string, IConvertible> Data)> Sent(
            string name
        ) => _events.SentEvents.Where(e => e.Name == name);

        // ---- listing and badge -------------------------------------------------

        [Test]
        public void Lists_CappedCampaigns_ByPriority()
        {
            var once = Event(
                "once",
                priority: 1,
                frequency: new CampaignFrequency { OnceEver = true }
            );
            var module = Module(once, Event("top", priority: 9));
            module.ShowPopup("once");
            module.ClosePopup();

            CollectionAssert.AreEqual(
                new[] { "top", "once" },
                module.GetInboxPromotionCenterCampaigns().Select(c => c.Id)
            );
            CollectionAssert.AreEqual(
                new[] { "top" },
                module.GetActiveCampaigns().Select(c => c.Id),
                "the popup rules are unchanged"
            );
        }

        [Test]
        public void Badge_CountsUnopened_AutoPopupKeepsIt_OpeningFromListClearsIt()
        {
            var module = Module(Event("a"), Event("b"));
            Assert.AreEqual(2, module.InboxPromotionCenterBadgeCount);

            module.ShowPopup("a");
            module.ClosePopup();
            Assert.AreEqual(
                2,
                module.InboxPromotionCenterBadgeCount,
                "an auto or game popup does not clear the dot"
            );

            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
            Assert.IsFalse(
                _screens.Rows.First(r => r.CampaignId == "a").IsNew,
                "the list redraws without the dot"
            );
            Assert.IsTrue(_screens.Rows.First(r => r.CampaignId == "b").IsNew);
        }

        [Test]
        public void Badge_IsPerPlayer()
        {
            var module = Module(Event("a"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            Assert.AreEqual(0, module.InboxPromotionCenterBadgeCount);

            _player = 7;
            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
        }

        // ---- opening a campaign ------------------------------------------------

        [Test]
        public void OpeningFromList_DoesNotCountTowardTheCap()
        {
            var module = Module(
                Event("once", frequency: new CampaignFrequency { OnceEver = true })
            );

            module.ShowInboxPromotionCenter();
            _screens.Tap("once");
            Assert.AreEqual("once", _screens.ShownItem.Id);
            _screens.Close();

            CollectionAssert.AreEqual(
                new[] { "once" },
                module.GetActiveCampaigns().Select(c => c.Id),
                "it can still auto-show"
            );
        }

        [Test]
        public void ClosingTheCampaign_ReturnsToTheList()
        {
            var module = Module(Event("a"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            var refreshes = _screens.InboxRefreshes;

            _screens.Close();

            Assert.IsTrue(_screens.IsInboxShowing);
            Assert.Greater(_screens.InboxRefreshes, refreshes);
        }

        [Test]
        public void Show_WhileOpen_IsANoOp_AndCloseClosesBoth()
        {
            var module = Module(Event("a"));
            module.ShowInboxPromotionCenter();
            module.ShowInboxPromotionCenter();
            Assert.AreEqual(1, _screens.InboxShows);

            _screens.Tap("a");
            module.CloseInboxPromotionCenter();

            Assert.IsFalse(_screens.IsShowing);
            Assert.IsFalse(_screens.IsInboxShowing);
        }

        [Test]
        public void EmptyList_StillOpens()
        {
            var module = Module();
            module.ShowInboxPromotionCenter();

            Assert.IsTrue(_screens.IsInboxShowing);
            CollectionAssert.IsEmpty(_screens.Rows);
            Assert.AreEqual(
                0,
                Sent(NoctuaLiveOpsCampaign.InboxImpressionEvent).Single().Data["listed_count"]
            );
        }

        // ---- events ------------------------------------------------------------

        [Test]
        public void ListEvents_CarryCounts_TabPosition_AndDuration()
        {
            var module = Module(Event("a", priority: 2), Event("b", priority: 1));
            module.ShowInboxPromotionCenter();
            _screens.Tap("b", tab: "events");
            _screens.Close();
            module.CloseInboxPromotionCenter();

            var impression = Sent(NoctuaLiveOpsCampaign.InboxImpressionEvent).Single().Data;
            Assert.AreEqual(2, impression["listed_count"]);
            Assert.AreEqual(2, impression["new_count"]);

            var click = Sent(NoctuaLiveOpsCampaign.InboxClickEvent).Single().Data;
            Assert.AreEqual("b", click["campaign_id"]);
            Assert.AreEqual(CampaignItem.EngagementEvent, click["engagement_type"]);
            Assert.AreEqual("events", click["tab"]);
            Assert.AreEqual(2, click["position"]);
            Assert.AreEqual(true, click["is_new"]);
            Assert.AreEqual(2, click["listed_count"]);

            var dismiss = Sent(NoctuaLiveOpsCampaign.InboxDismissEvent).Single().Data;
            Assert.AreEqual(1, dismiss["click_count"]);
            Assert.IsTrue(dismiss.ContainsKey("visible_ms"));
        }

        [Test]
        public void Events_FollowTheDocumentedOrder()
        {
            var module = Module(Event("a"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);
            module.CloseInboxPromotionCenter();

            CollectionAssert.AreEqual(
                new[]
                {
                    NoctuaLiveOpsCampaign.InboxImpressionEvent,
                    NoctuaLiveOpsCampaign.InboxClickEvent,
                    NoctuaLiveOpsCampaign.ImpressionEvent,
                    CampaignActionDispatcher.ClickEvent,
                    NoctuaLiveOpsCampaign.DismissEvent,
                    NoctuaLiveOpsCampaign.InboxDismissEvent,
                },
                _events.SentEvents.Select(e => e.Name).Where(n => n.StartsWith("live_ops_"))
            );
        }

        [Test]
        public void CampaignEvents_FromTheList_CarrySource()
        {
            var module = Module(Event("a"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);

            Assert.AreEqual(
                Source,
                Sent(NoctuaLiveOpsCampaign.ImpressionEvent).Single().Data["source"]
            );
            Assert.AreEqual(
                Source,
                Sent(CampaignActionDispatcher.ClickEvent).Single().Data["source"]
            );
            Assert.AreEqual(
                Source,
                Sent(NoctuaLiveOpsCampaign.DismissEvent).Single().Data["source"]
            );
        }

        [Test]
        public void CampaignEvents_FromAGamePopup_HaveNoSource()
        {
            var module = Module(Event("a"));
            module.ShowPopup("a");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);

            foreach (
                var name in new[]
                {
                    NoctuaLiveOpsCampaign.ImpressionEvent,
                    CampaignActionDispatcher.ClickEvent,
                    NoctuaLiveOpsCampaign.DismissEvent,
                }
            )
            {
                Assert.IsFalse(Sent(name).Single().Data.ContainsKey("source"), name);
            }
        }

        [Test]
        public void GamePopup_AfterAnInboxOne_HasNoSource()
        {
            var module = Module(Event("a"), Event("b"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            _screens.Close();
            module.CloseInboxPromotionCenter();
            _events.SentEvents.Clear();

            module.ShowPopup("b");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);

            Assert.IsFalse(
                Sent(CampaignActionDispatcher.ClickEvent).Single().Data.ContainsKey("source")
            );
        }

        [Test]
        public void PurchaseResult_SettledAfterThePopupClosed_KeepsSource()
        {
            var module = Module(Offer("starter", "pack1"));
            module.SetPurchaseHandler((sku, item) => UniTask.CompletedTask);

            module.ShowInboxPromotionCenter();
            _screens.Tap("starter");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);
            _screens.Close();
            module.HandlePurchaseSettled(
                new PurchaseOutcome("pack1", DateTime.UtcNow, "completed", 99, 0)
            );

            var result = Sent(CampaignActionDispatcher.PurchaseResultEvent).Single().Data;
            Assert.AreEqual(Source, result["source"]);
            Assert.AreEqual("starter", result["campaign_id"]);
        }

        [Test]
        public void PurchaseResult_FromAGamePopup_HasNoSource()
        {
            var module = Module(Offer("starter", "pack1"));
            module.SetPurchaseHandler((sku, item) => UniTask.CompletedTask);

            module.ShowPopup("starter");
            _screens.Dispatch(_screens.ShownItem.View.Children[0].Action, _screens.ShownItem);
            module.HandlePurchaseSettled(
                new PurchaseOutcome("pack1", DateTime.UtcNow, "completed", 99, 0)
            );

            Assert.IsFalse(
                Sent(CampaignActionDispatcher.PurchaseResultEvent)
                    .Single()
                    .Data.ContainsKey("source")
            );
        }

        // ---- owned offers and repeated taps ----------------------------------

        [Test]
        public void ListOpen_DropsAnOfferThePlayerAlreadyOwns()
        {
            var module = Module(_ => UniTask.FromResult(true), Offer("starter", "pack1"), Event("a"));

            module.ShowInboxPromotionCenter();

            CollectionAssert.AreEqual(new[] { "a" }, _screens.Rows.Select(r => r.CampaignId));
            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
        }

        [Test]
        public void OwnedOffer_TappedBeforeOwnershipIsKnown_OpensNothing_AndLeavesTheList()
        {
            var owned = new UniTaskCompletionSource<bool>();
            var module = Module(_ => owned.Task, Offer("starter", "pack1"));
            module.ShowInboxPromotionCenter();

            _screens.Tap("starter");
            owned.TrySetResult(true);

            Assert.IsNull(_screens.ShownItem, "nothing to open: the player owns it");
            CollectionAssert.IsEmpty(_screens.Rows, "the list redraws without it");
            Assert.IsTrue(_screens.IsInboxShowing);
        }

        [Test]
        public void DoubleTap_WhileTheRowIsOpening_OpensItOnce()
        {
            var owned = new UniTaskCompletionSource<bool>();
            var module = Module(_ => owned.Task, Offer("starter", "pack1"), Event("a"));
            module.ShowInboxPromotionCenter();

            _screens.Tap("starter");
            _screens.Tap("starter");
            _screens.Tap("a");
            owned.TrySetResult(false);

            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.InboxClickEvent).Count());
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.ImpressionEvent).Count());
            Assert.AreEqual("starter", _screens.ShownItem.Id);
        }

        [Test]
        public void Tap_WhileACampaignFromTheListIsOpen_IsIgnored()
        {
            var module = Module(Event("a"), Event("b"));
            module.ShowInboxPromotionCenter();

            _screens.Tap("a");
            _screens.Tap("b");

            Assert.AreEqual("a", _screens.ShownItem.Id);
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.InboxClickEvent).Count());
        }

        [Test]
        public void BlockedPurchaseResult_KeepsTheSource()
        {
            var dispatcher = new CampaignActionDispatcher(
                new CampaignActionHandlers { IsPurchaseBlocked = _ => true },
                _events
            ) { CurrentSource = Source };

            dispatcher.Dispatch(
                new CampaignAction { TypeRaw = "purchase", ProductId = "pack1", Id = "btn" },
                Offer("starter", "pack1")
            );

            var result = Sent(CampaignActionDispatcher.PurchaseResultEvent).Single().Data;
            Assert.AreEqual(CampaignActionDispatcher.StatusAlreadyPurchased, result["status"]);
            Assert.AreEqual(Source, result["source"]);
        }

        // ---- badge changed event ---------------------------------------------

        private List<int> WatchBadge(NoctuaLiveOpsCampaign module)
        {
            var counts = new List<int>();
            module.OnInboxPromotionCenterBadgeChanged += counts.Add;
            return counts;
        }

        [Test]
        public void ReadyCheck_DropsAnOwnedOffer_FromTheBadge_BeforeTheListOpens()
        {
            var module = Module(_ => UniTask.FromResult(true), Offer("starter", "pack1"), Event("a"));
            var counts = WatchBadge(module);

            module.RefreshInboxBadge();

            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
            CollectionAssert.AreEqual(new[] { 1 }, counts, "the first known count is raised once");
        }

        [Test]
        public void BadgeChanged_FiresOncePerRealChange()
        {
            var module = Module(Event("a"), Event("b"));
            var counts = WatchBadge(module);
            module.RefreshInboxBadge();

            module.ShowInboxPromotionCenter();
            _screens.Tap("a");
            _screens.Close();
            module.RefreshInbox();
            _screens.CloseInbox();

            CollectionAssert.AreEqual(new[] { 2, 1 }, counts);
        }

        [Test]
        public void BadgeChanged_FiresWhenTheListClosesWithANewCount()
        {
            var owned = new UniTaskCompletionSource<bool>();
            var module = Module(_ => owned.Task, Offer("starter", "pack1"), Event("a"));
            var counts = WatchBadge(module);

            module.ShowInboxPromotionCenter();
            owned.TrySetResult(true);
            _screens.CloseInbox();

            CollectionAssert.AreEqual(new[] { 1 }, counts, "owned offer learned while the list was open");
        }

        [Test]
        public void LoginDuringTheReadyCheck_ChecksAgain_SoTheOwnedOfferStillLeavesTheBadge()
        {
            var firstAnswer = new UniTaskCompletionSource<bool>();
            var calls = 0;
            var module = Module(_ => ++calls == 1 ? firstAnswer.Task : UniTask.FromResult(true),
                Offer("starter", "pack1"), Event("a"));
            var counts = WatchBadge(module);

            module.RefreshInboxBadge();
            module.ClearOwnership(); // the login lands while the store is still answering
            firstAnswer.TrySetResult(true);

            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
            Assert.AreEqual(1, counts.Last(), "the last count raised leaves the owned offer out");
        }

        [Test]
        public void RecordedPurchase_DropsTheOffer_AndFiresBadgeChanged_WhileTheListIsClosed()
        {
            var daily = Offer("daily_deal", "pack1");
            daily.PurchaseOncePerDay = true;
            var module = new NoctuaLiveOpsCampaign(
                new CampaignConfig { SchemaVersion = 4, Campaigns = new List<CampaignItem> { daily, Event("a") } },
                (dispatch, images, fonts) => _screens,
                null,
                _events,
                () => Array.Empty<string>(),
                progress: new NoctuaLiveOpsCampaign.ProgressTrackerOptions
                {
                    // A purchase_daily record stays on the device: nothing calls the tracker.
                    BaseUrl = LiveOpsProgressTestKit.UnreachableBaseUrl,
                    AccessTokens = new LiveOpsProgressTestKit.StubTokens(),
                    PlayerId = () => _player,
                },
                isProductOwned: _ => UniTask.FromResult(false),
                prefs: _prefs
            );
            var counts = WatchBadge(module);
            module.RefreshInboxBadge();

            var recorded = module.RecordCampaignPurchaseAsync("daily_deal");

            Assert.AreEqual(UniTaskStatus.Succeeded, recorded.Status, "a daily record finishes at once");
            Assert.IsFalse(_screens.IsInboxShowing);
            Assert.AreEqual(1, module.InboxPromotionCenterBadgeCount);
            CollectionAssert.AreEqual(new[] { 2, 1 }, counts, "the purchase alone moves the badge");
            CollectionAssert.AreEqual(
                new[] { "a" },
                module.GetInboxPromotionCenterRows().Select(r => r.CampaignId),
                "a bought campaign leaves the list"
            );
        }

        [Test]
        public void ClosingTheList_WhileARowIsOpening_OpensNothing_AndKeepsTheDot()
        {
            var owned = new UniTaskCompletionSource<bool>();
            var module = Module(_ => owned.Task, Offer("starter", "pack1"), Event("a"));
            module.ShowInboxPromotionCenter();
            _screens.Tap("starter"); // waits on the store

            _screens.CloseInbox();
            owned.TrySetResult(false);

            Assert.IsFalse(_screens.IsShowing, "no campaign on its own once the list is gone");
            CollectionAssert.IsEmpty(Sent(NoctuaLiveOpsCampaign.ImpressionEvent));
            Assert.IsTrue(module.GetInboxPromotionCenterRows().Single(r => r.CampaignId == "starter").IsNew);
            Assert.AreEqual(1, Sent(NoctuaLiveOpsCampaign.InboxDismissEvent).Count());
        }

        // ---- Noctua.LiveOps.Campaign facade ------------------------------------

        [Test]
        public void Facade_IsSafeBeforeInit_RaisesTheCountOnAttach_AndDropsTheOldModule()
        {
            var liveOps = new NoctuaCampaign();
            var counts = new List<int>();
            liveOps.OnInboxPromotionCenterBadgeChanged += counts.Add;

            Assert.AreEqual(0, liveOps.InboxPromotionCenterBadgeCount);
            Assert.DoesNotThrow(() =>
            {
                liveOps.ShowInboxPromotionCenter();
                liveOps.CloseInboxPromotionCenter();
            });

            var owned = new UniTaskCompletionSource<bool>();
            var first = Module(_ => owned.Task, Offer("starter", "pack1"), Event("a"));
            liveOps.Attach(first); // its ready check waits on the store
            CollectionAssert.IsEmpty(counts, "no count until the first is known");

            var second = Module(Event("b"), Event("c"));
            liveOps.Attach(second);
            CollectionAssert.AreEqual(new[] { 2 }, counts, "attaching raises the new module's count");
            Assert.AreEqual(2, liveOps.InboxPromotionCenterBadgeCount);

            owned.TrySetResult(true); // the old module now raises 1
            CollectionAssert.AreEqual(new[] { 2 }, counts, "the replaced module no longer reaches the game");

            liveOps.ShowInboxPromotionCenter();
            Assert.IsTrue(_screens.IsInboxShowing);
            liveOps.CloseInboxPromotionCenter();
            Assert.IsFalse(_screens.IsInboxShowing);
        }
    }
}
