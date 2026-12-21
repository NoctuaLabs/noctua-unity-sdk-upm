using System.Collections.Generic;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>What one row of the Inbox Promotion Center shows, already resolved for the player's language and currency.</summary>
    public sealed class InboxPromotionCenterRow
    {
        /// <summary>The tab that shows every row; never a row's own <see cref="Tab"/>.</summary>
        public const string TabAll = "all";
        public const string TabOffers = "offers";
        public const string TabEvents = "events";
        public const string TabRewards = "rewards";

        public string CampaignId;
        public string EngagementType;

        /// <summary><see cref="TabOffers"/>, <see cref="TabEvents"/> or <see cref="TabRewards"/>.</summary>
        public string Tab;

        public string Title;

        /// <summary>The written subtitle. Empty when the row shows its price line instead.</summary>
        public string Subtitle;

        /// <summary>The price line ("$4.99", or "From $4.99" for a multi-offer). Empty when the row sells nothing; shown only when the row has no subtitle.</summary>
        public string Price;

        /// <summary>The struck-through full price next to <see cref="Price"/>, worked out from <c>discount_percent</c>. Empty for none.</summary>
        public string OriginalPrice = string.Empty;

        /// <summary>The discount badge ("-10%"). Empty for none.</summary>
        public string Discount = string.Empty;

        /// <summary>Thumbnail tiers. Empty when the row shows its category icon.</summary>
        public List<CampaignImageSrc> Image = new List<CampaignImageSrc>();

        /// <summary>"3d left", "5h left", "1m left". Null when the campaign has no end time: no pill.</summary>
        public string Pill;

        /// <summary>The red dot: the player has not opened this version of the campaign from the list.</summary>
        public bool IsNew;
    }
}
