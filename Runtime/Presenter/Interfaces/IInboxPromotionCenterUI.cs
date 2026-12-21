using System;
using System.Collections.Generic;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// The Inbox Promotion Center screen, kept free of UI types so the module that fills it is
    /// unit-tested with a fake. It sits under the campaign popup, so a campaign opened from it
    /// returns to it when closed.
    /// </summary>
    public interface IInboxPromotionCenterUI
    {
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
