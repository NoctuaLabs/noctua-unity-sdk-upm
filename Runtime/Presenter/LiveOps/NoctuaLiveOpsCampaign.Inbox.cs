using System;
using System.Collections.Generic;
using System.Diagnostics;
using Cysharp.Threading.Tasks;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// The Inbox Promotion Center: a list of every live campaign, so the player can reopen one
    /// they closed. Opening from the list never counts toward a campaign's frequency cap, and
    /// every event of a campaign opened there carries <c>source: inbox_promotion_center</c>.
    /// </summary>
    public partial class NoctuaLiveOpsCampaign
    {
        public const string SourceInboxPromotionCenter = "inbox_promotion_center";
        public const string InboxImpressionEvent = "live_ops_inbox_promotion_center_impression";
        public const string InboxClickEvent = "live_ops_inbox_promotion_center_click";
        public const string InboxDismissEvent = "live_ops_inbox_promotion_center_dismiss";

        private readonly IInboxPromotionCenterUI _inboxUI;

        // The visit in progress: its timer and how many rows the player opened.
        private Stopwatch _inboxTimer;
        private int _inboxClicks;

        // A row is opening (ownership or progress still loading): later taps are ignored.
        private bool _inboxOpening;

        // The count last raised through OnInboxPromotionCenterBadgeChanged; -1 before the first.
        private int _raisedBadge = -1;

        // RefreshInboxBadge ran (live ops is ready): a login must check ownership again.
        private bool _inboxBadgeStarted;

        /// <summary>
        /// Fires with the new red badge count when it changes: ownership learned after ready,
        /// a dot cleared, a campaign bought, the list closed. Never for a redraw with the same count.
        /// </summary>
        public event Action<int> OnInboxPromotionCenterBadgeChanged;

        /// <summary>
        /// Campaigns the list shows: live and targeted (the frequency cap ignored), not ended,
        /// not owned and not already bought. Highest priority first.
        /// </summary>
        public IReadOnlyList<CampaignItem> GetInboxPromotionCenterCampaigns()
        {
            var listed = new List<CampaignItem>();
            try
            {
                var now = _utcNow();
                foreach (var item in _resolver.GetActiveCampaigns(null, ignoreFrequency: true))
                {
                    if (InboxPromotionCenterRows.HasEnded(item, now) || IsCampaignPurchased(item)) continue;
                    listed.Add(item);
                }
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} listing the Inbox Promotion Center failed: {e.Message}");
            }
            return listed;
        }

        /// <summary>How many listed campaigns the player has not opened from the list yet: the red badge.</summary>
        public int InboxPromotionCenterBadgeCount
        {
            get
            {
                var count = 0;
                var player = InboxPlayer();
                foreach (var item in GetInboxPromotionCenterCampaigns())
                {
                    if (!_frequency.IsInboxSeen(item, player)) count++;
                }
                return count;
            }
        }

        /// <summary>The rows the list shows now, in the player's language and with any known local prices.</summary>
        public IReadOnlyList<InboxPromotionCenterRow> GetInboxPromotionCenterRows()
        {
            var rows = new List<InboxPromotionCenterRow>();
            var language = _locale?.GetLanguage();
            var player = InboxPlayer();
            var now = _utcNow();
            foreach (var item in GetInboxPromotionCenterCampaigns())
            {
                try
                {
                    var rendered = ApplyStorePrices(ApplyLanguage(item, language), _storePrices);
                    rows.Add(InboxPromotionCenterRows.Build(
                        item, rendered, language, now, !_frequency.IsInboxSeen(item, player), InboxLabel));
                }
                catch (Exception e)
                {
                    _log.Warning($"{LogTag} campaign '{item.Id}' has no inbox row: {e.Message}");
                }
            }
            return rows;
        }

        /// <summary>Opens the list. No-op while it is already open, or when there is no UI (tests, headless).</summary>
        public void ShowInboxPromotionCenter()
        {
            try
            {
                if (_inboxUI == null || _inboxUI.IsInboxShowing) return;

                var rows = GetInboxPromotionCenterRows();
                _inboxClicks = 0;
                _inboxTimer = Stopwatch.StartNew();
                _inboxUI.ShowInbox(rows, OnInboxRowTapped, OnInboxClosed);

                var newCount = 0;
                foreach (var row in rows) if (row.IsNew) newCount++;
                _events?.Send(InboxImpressionEvent, new Dictionary<string, IConvertible>
                {
                    { "listed_count", rows.Count },
                    { "new_count", newCount },
                });

                RefreshInboxPricesAsync().Forget();
                RefreshInboxOwnershipAsync().Forget();
            }
            catch (Exception e)
            {
                _log.Error("ShowInboxPromotionCenter failed: " + e.Message);
            }
        }

        /// <summary>Closes the list, and the campaign opened from it if one is on top.</summary>
        public void CloseInboxPromotionCenter()
        {
            try
            {
                if (_inboxUI == null || !_inboxUI.IsInboxShowing) return;
                if (_dispatcher.CurrentSource == SourceInboxPromotionCenter) ClosePopup();
                _inboxUI.CloseInbox();
            }
            catch (Exception e)
            {
                _log.Error("CloseInboxPromotionCenter failed: " + e.Message);
            }
        }

        private void OnInboxRowTapped(InboxPromotionCenterRow row, string tab, int position)
        {
            try
            {
                // One campaign at a time: a second tap while one opens, or is open, would
                // replace its callbacks and lose its dismiss event.
                if (_inboxOpening || _shownItem != null) return;

                var stored = FindListed(row?.CampaignId);
                if (stored == null)
                {
                    // Ended or bought since the list was drawn.
                    RefreshInbox();
                    return;
                }

                _inboxClicks++;
                _events?.Send(InboxClickEvent, new Dictionary<string, IConvertible>
                {
                    { "campaign_id", stored.Id },
                    { "engagement_type", stored.EngagementType ?? string.Empty },
                    { "tab", tab ?? string.Empty },
                    { "position", position },
                    { "is_new", row.IsNew },
                    { "listed_count", GetInboxPromotionCenterCampaigns().Count },
                });

                OpenFromInboxAsync(stored).Forget();
            }
            catch (Exception e)
            {
                _log.Error("opening a campaign from the Inbox Promotion Center failed: " + e.Message);
            }
        }

        /// <summary>
        /// Opens a tapped campaign. The red dot clears only when it really opened; when it did
        /// not (owned after all, no progress, failed to render), the list redraws so the row
        /// no longer promises something it cannot show.
        /// </summary>
        private async UniTaskVoid OpenFromInboxAsync(CampaignItem stored)
        {
            _inboxOpening = true;
            try
            {
                var shown = false;
                var notOwned = !NeedsOwnershipCheck(stored) || !await IsOwnedAfterCheckAsync(stored);
                // The player may close the list while the store answers: then open nothing,
                // rather than a campaign with no list under it.
                if (notOwned && IsInboxShowing())
                {
                    shown = GatesOnProgress(stored)
                        ? await ShowWithProgressAsync(stored, null, auto: false, SourceInboxPromotionCenter)
                        : ShowResolved(stored, null, source: SourceInboxPromotionCenter);
                }
                if (shown) _frequency.MarkInboxSeen(stored, InboxPlayer());
            }
            catch (Exception e)
            {
                _log.Error("opening a campaign from the Inbox Promotion Center failed: " + e.Message);
            }
            finally
            {
                _inboxOpening = false;
                RefreshInbox();
            }
        }

        /// <summary>
        /// Checks ownership of every listed offer, then raises the badge count. Called once live
        /// ops is ready and again after a login clears ownership, so an owned offer never counts.
        /// </summary>
        public void RefreshInboxBadge()
        {
            _inboxBadgeStarted = true;
            RefreshInboxOwnershipAsync().Forget();
        }

        /// <summary>Raises <see cref="OnInboxPromotionCenterBadgeChanged"/> when the count differs from the last one raised.</summary>
        private void NotifyInboxBadge()
        {
            try
            {
                var count = InboxPromotionCenterBadgeCount;
                if (count == _raisedBadge) return;
                _raisedBadge = count;
                OnInboxPromotionCenterBadgeChanged?.Invoke(count);
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} inbox badge update failed: {e.Message}");
            }
        }

        /// <summary>Learns the ownership of every listed offer, so one the player already owns drops off the list and the badge.</summary>
        private async UniTaskVoid RefreshInboxOwnershipAsync()
        {
            try
            {
                var checkedAny = false;
                foreach (var item in GetInboxPromotionCenterCampaigns())
                {
                    if (!NeedsOwnershipCheck(item)) continue;
                    checkedAny = true;
                    await EnsureOnceForeverStateAsync(item);
                    await PrefetchOwnershipAsync(item);
                }
                if (checkedAny) RefreshInbox();
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} inbox ownership refresh failed: {e.Message}");
            }
            NotifyInboxBadge();
        }

        private void OnInboxClosed()
        {
            var payload = new Dictionary<string, IConvertible> { { "click_count", _inboxClicks } };
            if (_inboxTimer != null) payload["visible_ms"] = _inboxTimer.ElapsedMilliseconds;
            _inboxTimer = null;
            _inboxClicks = 0;
            _events?.Send(InboxDismissEvent, payload);
            NotifyInboxBadge();
        }

        private bool IsInboxShowing() => _inboxUI != null && _inboxUI.IsInboxShowing;

        /// <summary>A campaign opened from the list closed: the list under it may have changed (bought, claimed).</summary>
        private void OnInboxCampaignClosed() => RefreshInbox();

        /// <summary>Redraws the open list (a no-op when it is closed) and raises a changed badge count.</summary>
        public void RefreshInbox()
        {
            try
            {
                if (_inboxUI != null && _inboxUI.IsInboxShowing)
                    _inboxUI.RefreshInbox(GetInboxPromotionCenterRows());
                // Only once a count was raised: before ready-time ownership is known it may be wrong.
                if (_raisedBadge >= 0) NotifyInboxBadge();
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} refreshing the Inbox Promotion Center failed: {e.Message}");
            }
        }

        private async UniTaskVoid RefreshInboxPricesAsync()
        {
            try
            {
                var anyPrices = false;
                foreach (var item in GetInboxPromotionCenterCampaigns()) anyPrices |= UsesStorePrices(item);
                if (!anyPrices || !await PrefetchStorePricesAsync()) return;
                RefreshInbox();
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} inbox local price refresh failed: {e.Message}");
            }
        }

        private CampaignItem FindListed(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var item in GetInboxPromotionCenterCampaigns())
            {
                if (item.Id == id) return item;
            }
            return null;
        }

        private string InboxPlayer() => _playerId?.Invoke()?.ToString();

        private string InboxLabel(LocaleTextKey key) => _locale?.GetTranslation(key) ?? key.ToString();
    }
}
