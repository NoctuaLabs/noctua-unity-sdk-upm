using System;
using System.Collections.Generic;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// The campaign popup as the live ops logic sees it, so <see cref="NoctuaLiveOpsCampaign"/>
    /// (Presenter) does not reference UI types. Implemented by <c>CampaignUIHost</c>.
    /// </summary>
    public interface ICampaignPopupUI
    {
        /// <summary>True while a campaign is on screen.</summary>
        bool IsShowing { get; }

        /// <summary>Sets what runs when the next campaign is shown, closed, or fails to render.</summary>
        void SetCallbacks(Action<CampaignItem> onShown, Action onClosed, Action onFailed);

        /// <summary>Shows <paramref name="item"/>, replacing any campaign on screen.</summary>
        void Show(CampaignItem item, int configSchemaVersion);

        /// <summary>Re-renders the campaign on screen in place. False when nothing is showing or the render failed.</summary>
        bool Refresh(CampaignItem item, int configSchemaVersion);

        /// <summary>Veils the popup with a spinner while a purchase or claim runs.</summary>
        void SetBusy(bool busy);

        /// <summary>Closes the popup if one is showing.</summary>
        void Close();

        /// <summary>
        /// True while the Inbox Promotion Center is on screen. It sits under the popup, so a
        /// campaign opened from it returns to it when closed.
        /// </summary>
        bool IsInboxShowing { get; }

        /// <summary>
        /// Shows <paramref name="rows"/>. <paramref name="onRowTapped"/> gets the row, the tab the
        /// player was on (<c>all</c>, <c>offers</c>, <c>events</c> or <c>rewards</c>) and its
        /// 1-based position in that tab. <paramref name="onClosed"/> fires once when the screen closes.
        /// </summary>
        void ShowInbox(IReadOnlyList<InboxPromotionCenterRow> rows,
            Action<InboxPromotionCenterRow, string, int> onRowTapped, Action onClosed);

        /// <summary>Redraws the open screen with new rows (a dot cleared, an offer bought), keeping the selected tab.</summary>
        void RefreshInbox(IReadOnlyList<InboxPromotionCenterRow> rows);

        void CloseInbox();
    }
}
