using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine.Scripting;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// A campaign's row in the Inbox Promotion Center (<c>inbox_promotion_center</c>). Every
    /// field is optional; a missing one falls back to the campaign's own content.
    /// </summary>
    [Preserve]
    public class InboxPromotionCenterCard
    {
        /// <summary>Row title per language, e.g. <c>{"en": "Christmas Special", "id": "Spesial Natal"}</c>.</summary>
        [JsonProperty("title")]
        public Dictionary<string, string> Title;

        /// <summary>Row subtitle per language.</summary>
        [JsonProperty("subtitle")]
        public Dictionary<string, string> Subtitle;

        /// <summary>Thumbnail tiers, the same shape as an image node's <c>srcset</c>.</summary>
        [JsonProperty("image")]
        public List<CampaignImageSrc> Image;

        /// <summary>Per-language thumbnail tiers that replace <see cref="Image"/> for that language.</summary>
        [JsonProperty("image_i18n")]
        public Dictionary<string, List<CampaignImageSrc>> ImageI18n;

        /// <summary>When the campaign ends (ISO-8601 UTC), for the row's time-left pill.</summary>
        [JsonProperty("ends_at")]
        public string EndsAt;
    }
}
