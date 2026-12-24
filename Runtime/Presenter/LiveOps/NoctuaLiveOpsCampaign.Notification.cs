using System;
using Cysharp.Threading.Tasks;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// Opening a campaign from its push notification. Like the inbox, it ignores the frequency
    /// cap and never counts toward it; every event carries <c>source: push_notification</c>.
    /// </summary>
    public partial class NoctuaLiveOpsCampaign
    {
        public const string SourcePushNotification = "push_notification";

        // Counts taps: a slow check for an earlier tap must not open over a later one.
        private int _notificationTap;

        // The player came for one campaign: auto-show stays quiet for the rest of the session.
        private bool _openedFromNotification;

        // A tapped campaign that only a logged-in player can be shown; opens after the login.
        private string _notificationNeedsPlayer;

        /// <summary>
        /// Opens the campaign whose notification the player tapped, or the Inbox Promotion Center
        /// when it cannot be shown (ended, bought, owned, or not known to this session).
        /// </summary>
        public void OpenFromNotification(string campaignUid) => OpenFromNotificationAsync(campaignUid).Forget();

        /// <summary><see cref="OpenFromNotification"/>, awaitable: true when the campaign itself is on screen.</summary>
        public async UniTask<bool> OpenFromNotificationAsync(string campaignUid)
        {
            if (string.IsNullOrEmpty(campaignUid)) return false;

            var tap = ++_notificationTap;
            _openedFromNotification = true;
            _autoShown = true;
            _autoShowNeedsPlayer = false;
            _notificationNeedsPlayer = null;
            try
            {
                if (_shownItem?.CampaignUid == campaignUid)
                {
                    MarkOpenedFromNotification(_shownItem);
                    return true;
                }

                var stored = FindListedByUid(campaignUid);
                if (stored != null)
                {
                    // Whether it was bought, or how far its missions are, is known per player.
                    if ((stored.PurchaseOnceForever || stored.PurchaseOncePerDay || GatesOnProgress(stored))
                        && IsProgressConfigured && TryProgressCaller() == null)
                    {
                        _notificationNeedsPlayer = campaignUid;
                        return false;
                    }

                    var owned = NeedsOwnershipCheck(stored) && await IsOwnedAfterCheckAsync(stored);
                    if (tap != _notificationTap) return false;

                    if (!owned)
                    {
                        // Closed first, so its dismiss event is sent before its callbacks are replaced.
                        if (_shownItem != null) ClosePopup();
                        if (GatesOnProgress(stored))
                            await ShowWithProgressAsync(stored, null, auto: true, SourcePushNotification);
                        else
                            ShowResolved(stored, null, source: SourcePushNotification);

                        if (ReferenceEquals(_shownItem, stored))
                        {
                            MarkOpenedFromNotification(stored);
                            return true;
                        }
                        if (tap != _notificationTap) return false;
                    }
                }

                _log.Info($"{LogTag} campaign '{campaignUid}' from a notification cannot be shown; opening the inbox");
            }
            catch (Exception e)
            {
                _log.Error("opening a campaign from a notification failed: " + e.Message);
            }

            if (_shownItem != null) ClosePopup();
            ShowInboxPromotionCenter();
            return false;
        }

        private void MarkOpenedFromNotification(CampaignItem stored)
        {
            _frequency.MarkInboxSeen(stored, InboxPlayer());
            RefreshInbox();
        }

        private CampaignItem FindListedByUid(string campaignUid)
        {
            foreach (var item in GetInboxPromotionCenterCampaigns())
            {
                if (item.CampaignUid == campaignUid) return item;
            }
            return null;
        }
    }
}
