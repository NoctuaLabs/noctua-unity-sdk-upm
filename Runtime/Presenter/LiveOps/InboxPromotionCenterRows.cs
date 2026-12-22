using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// Builds Inbox Promotion Center rows from campaigns. Pure: every input is passed in, so the
    /// fallbacks for campaigns without an <c>inbox_promotion_center</c> card are unit-tested.
    /// </summary>
    public static class InboxPromotionCenterRows
    {
        public const string DiscountPercentKey = "discount_percent";
        public const string DiscountRoundingKey = "discount_rounding";
        public const string RoundingExact = "exact";
        public const string RoundingStep = "step";
        /// <summary>The round-up step in USD for <see cref="RoundingStep"/>, e.g. "0.50".</summary>
        public const string DiscountRoundingStepKey = "discount_rounding_step";
        /// <summary>The full price the popup shows struck through, computed by <see cref="NoctuaLiveOpsCampaign.ApplyDiscount"/>.</summary>
        public const string OriginalPriceKey = "original_price";
        /// <summary><c>"0"</c> hides the row's "-10%" badge and keeps the strike; missing means shown.</summary>
        public const string DiscountBadgeInboxKey = "discount_badge_inbox";

        private static readonly Regex Token = new Regex(@"\{\{\s*([^}\s]+)\s*\}\}", RegexOptions.CultureInvariant);

        /// <summary>
        /// The row for one campaign. <paramref name="stored"/> is the campaign as received (its
        /// prices are the admin's USD fallbacks); <paramref name="rendered"/> is the same campaign
        /// with the player's language and local prices applied.
        /// </summary>
        public static InboxPromotionCenterRow Build(
            CampaignItem stored,
            CampaignItem rendered,
            string language,
            DateTime utcNow,
            bool isNew,
            Func<LocaleTextKey, string> translate)
        {
            rendered ??= stored;
            var card = stored.InboxPromotionCenter;
            var data = rendered.Data ?? new Dictionary<string, string>();

            var row = new InboxPromotionCenterRow
            {
                CampaignId = stored.Id,
                EngagementType = stored.EngagementType,
                Tab = TabOf(stored),
                Title = FirstNonEmpty(Localized(card?.Title, language), Value(data, "title"), FirstText(rendered.View, data), stored.Id),
                Subtitle = FirstNonEmpty(Localized(card?.Subtitle, language), Value(data, "subtitle")),
                IsNew = isNew,
            };

            SetPriceLine(row, stored, data, translate);
            if (row.Subtitle.Length > 0) row.Price = string.Empty;
            row.Image = ImageOf(card, language, rendered.View, data);
            SetPill(row, EndsAt(stored), utcNow, translate);
            return row;
        }

        /// <summary>
        /// True when the campaign has ended by its <c>inbox_promotion_center.ends_at</c> or
        /// <c>schedule.end</c>: the server stops sending it, but an app left open past the end
        /// still holds it.
        /// </summary>
        public static bool HasEnded(CampaignItem item, DateTime utcNow) =>
            CampaignResolver.TryParseInstant(EndsAt(item), out var end) && utcNow >= end;

        /// <summary>Offers sell something; rewards track progress; everything else is an event.</summary>
        public static string TabOf(CampaignItem item)
        {
            if (string.Equals(item.EngagementType, CampaignItem.EngagementPurchase, StringComparison.OrdinalIgnoreCase))
                return InboxPromotionCenterRow.TabOffers;
            return string.IsNullOrEmpty(item.ProgressScope)
                ? InboxPromotionCenterRow.TabEvents
                : InboxPromotionCenterRow.TabRewards;
        }

        /// <summary>
        /// The value for <paramref name="language"/>: the exact code, then its base language
        /// (<c>id-ID</c> → <c>id</c>), then, unless <paramref name="exactOnly"/>, <c>en</c> and the
        /// first non-empty value. Case is ignored. <paramref name="exactOnly"/> is for overrides
        /// such as <c>image_i18n</c>, whose default lives in another field.
        /// </summary>
        public static T Localized<T>(IReadOnlyDictionary<string, T> values, string language, bool exactOnly = false)
            where T : class
        {
            if (values == null || values.Count == 0) return null;
            var exact = (language ?? string.Empty).Trim();
            var baseLanguage = exact.Split('-', '_')[0];

            T Find(string code)
            {
                if (code.Length == 0) return null;
                foreach (var pair in values)
                {
                    if (string.Equals(pair.Key, code, StringComparison.OrdinalIgnoreCase) && !IsEmpty(pair.Value))
                        return pair.Value;
                }
                return null;
            }

            var found = Find(exact) ?? Find(baseLanguage);
            if (found != null || exactOnly) return found;
            found = Find("en");
            if (found != null) return found;
            foreach (var pair in values)
            {
                if (!IsEmpty(pair.Value)) return pair.Value;
            }
            return null;
        }

        private static string Localized(Dictionary<string, string> values, string language) =>
            Localized((IReadOnlyDictionary<string, string>)values, language);

        private static bool IsEmpty<T>(T value) where T : class => value switch
        {
            null => true,
            string s => s.Trim().Length == 0,
            System.Collections.ICollection c => c.Count == 0,
            _ => false,
        };

        // ---- tabs ----------------------------------------------------------------

        private static readonly string[] TabOrder =
        {
            InboxPromotionCenterRow.TabAll,
            InboxPromotionCenterRow.TabOffers,
            InboxPromotionCenterRow.TabEvents,
            InboxPromotionCenterRow.TabRewards,
        };

        /// <summary>The tabs to draw, in their fixed order: All, then each tab that has a row.</summary>
        public static IReadOnlyList<string> TabsWithRows(IReadOnlyList<InboxPromotionCenterRow> rows)
        {
            var tabs = new List<string>();
            foreach (var tab in TabOrder)
            {
                if (tab == InboxPromotionCenterRow.TabAll || InTab(rows, tab).Count > 0) tabs.Add(tab);
            }
            return tabs;
        }

        /// <summary>The rows <paramref name="tab"/> shows, in list order: a row's position is its index here + 1.</summary>
        public static IReadOnlyList<InboxPromotionCenterRow> InTab(IReadOnlyList<InboxPromotionCenterRow> rows, string tab)
        {
            var shown = new List<InboxPromotionCenterRow>();
            if (rows == null) return shown;
            foreach (var row in rows)
            {
                if (tab == InboxPromotionCenterRow.TabAll || row.Tab == tab) shown.Add(row);
            }
            return shown;
        }

        /// <summary><paramref name="tab"/> while it still has rows, otherwise All.</summary>
        public static string TabToKeep(IReadOnlyList<InboxPromotionCenterRow> rows, string tab) =>
            tab == InboxPromotionCenterRow.TabAll || InTab(rows, tab).Count > 0 ? tab : InboxPromotionCenterRow.TabAll;

        // ---- price line --------------------------------------------------------

        private static void SetPriceLine(
            InboxPromotionCenterRow row, CampaignItem stored, IReadOnlyDictionary<string, string> data,
            Func<LocaleTextKey, string> translate)
        {
            var single = Value(data, NoctuaLiveOpsCampaign.PriceKey);
            if (single.Length > 0)
            {
                row.Price = single;
                // Worked out from the price on screen, so it shares its currency: the USD
                // fallback before local prices load, the local price after.
                if (int.TryParse(Value(data, DiscountPercentKey), NumberStyles.None, CultureInfo.InvariantCulture, out var percent))
                {
                    var original = OriginalPriceFor(
                        single, percent, Value(data, DiscountRoundingKey), Value(data, DiscountRoundingStepKey),
                        Value(stored.Data, NoctuaLiveOpsCampaign.PriceKey));
                    if (original != null)
                    {
                        row.OriginalPrice = original;
                        if (Value(data, DiscountBadgeInboxKey) != "0")
                            row.Discount = string.Format(CultureInfo.InvariantCulture, translate(LocaleTextKey.InboxPromotionCenterDiscount), percent);
                    }
                }
                return;
            }

            // A multi-offer lists one store_price.<sku> per offer: show the cheapest, picked by
            // the admin's USD fallbacks (one currency, so they compare), in the local price.
            string cheapestKey = null;
            var cheapest = decimal.MaxValue;
            if (stored.Data != null)
            {
                foreach (var pair in stored.Data)
                {
                    if (!pair.Key.StartsWith(NoctuaLiveOpsCampaign.StorePricePrefix, StringComparison.Ordinal)) continue;
                    if (!TryParseAmount(pair.Value, out var amount) || amount >= cheapest) continue;
                    cheapest = amount;
                    cheapestKey = pair.Key;
                }
            }
            if (cheapestKey == null) return;

            var local = Value(data, cheapestKey);
            if (local.Length > 0) row.Price = string.Format(CultureInfo.InvariantCulture, translate(LocaleTextKey.InboxPromotionCenterFrom), local);
        }

        /// <summary>
        /// The full price before a <paramref name="percent"/> discount, in the same format as
        /// <paramref name="price"/> (a store <c>display_price</c> like "Rp 150.000" or "1,99 €",
        /// or the admin's "$0.99"): price ÷ (1 − percent ÷ 100), so the saving on screen equals
        /// the badge. <paramref name="rounding"/> <c>"exact"</c> keeps the currency's precision;
        /// anything else rounds up to a clean price: the next cent, or for currencies shown
        /// without decimals, 3 significant digits (Rp 166.667 → Rp 167.000).
        /// <para><c>"step"</c> rounds up to the next multiple of <paramref name="stepUsd"/> (0.01
        /// to 100). For a local <paramref name="price"/> the step is converted with the rate local ÷
        /// <paramref name="usdPrice"/> (the admin's USD fallback; null or equal means the price is
        /// already USD) and tidied down to 1, 2 or 5 × 10ⁿ, so the result stays a round number.
        /// Falls back to the clean rounding when the step or the rate can't be worked out.</para>
        /// Null when the percent is outside 1 to 99, <paramref name="price"/> holds no number, or
        /// the result would not fit a decimal.
        /// </summary>
        public static string OriginalPriceFor(
            string price, int percent, string rounding, string stepUsd = null, string usdPrice = null)
        {
            try
            {
                return OriginalPriceOrThrow(price, percent, rounding, stepUsd, usdPrice);
            }
            catch (OverflowException)
            {
                return null; // a price past decimal's range (a payload typo): show no strike, keep the row
            }
        }

        private static string OriginalPriceOrThrow(string price, int percent, string rounding, string stepUsd, string usdPrice)
        {
            if (percent < 1 || percent > 99 || string.IsNullOrEmpty(price)) return null;
            var number = Number.Match(price);
            if (!number.Success) return null;

            var format = PriceFormat.Of(number.Value);
            if (!format.TryParse(number.Value, out var amount) || amount <= 0) return null;

            var full = amount * 100m / (100 - percent);
            decimal rounded;
            if (string.Equals(rounding, RoundingExact, StringComparison.OrdinalIgnoreCase))
                rounded = Math.Round(full, format.Decimals, MidpointRounding.AwayFromZero);
            else if (string.Equals(rounding, RoundingStep, StringComparison.OrdinalIgnoreCase)
                     && TryLocalStep(stepUsd, amount, price, usdPrice, format.Decimals, out var step))
                rounded = Math.Ceiling(full / step) * step;
            else
                rounded = RoundUpClean(full, format.Decimals);
            return price.Substring(0, number.Index) + format.Write(rounded) + price.Substring(number.Index + number.Length);
        }

        private static readonly Regex Number = new Regex(@"\d(?:[\d.,'\u00A0\u202F ]*\d)?", RegexOptions.CultureInvariant);

        private static bool TryLocalStep(
            string stepUsd, decimal amount, string price, string usdPrice, int decimals, out decimal step)
        {
            step = 0;
            if (!decimal.TryParse(stepUsd, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var usdStep)
                || usdStep < 0.01m || usdStep > 100m || usdStep != Math.Round(usdStep, 2))
                return false;
            if (string.IsNullOrEmpty(usdPrice) || usdPrice == price)
            {
                step = usdStep;
                return true;
            }

            var usdNumber = Number.Match(usdPrice);
            if (!usdNumber.Success) return false;
            if (!PriceFormat.Of(usdNumber.Value).TryParse(usdNumber.Value, out var usd) || usd <= 0) return false;

            step = TidyDown(usdStep * amount / usd, decimals);
            return true;
        }

        /// <summary>The largest 1, 2 or 5 × 10ⁿ not above <paramref name="value"/>, and never below the currency's smallest unit.</summary>
        private static decimal TidyDown(decimal value, int decimals)
        {
            var unit = 1m;
            for (var i = 0; i < decimals; i++) unit /= 10m;
            if (value <= unit) return unit;

            var power = 1m;
            while (power * 10m <= value) power *= 10m;
            while (power > value) power /= 10m;
            var tidy = 5m * power <= value ? 5m * power : 2m * power <= value ? 2m * power : power;
            return Math.Max(tidy, unit);
        }

        private static decimal RoundUpClean(decimal value, int decimals)
        {
            decimal step;
            if (decimals > 0)
            {
                step = 1m;
                for (var i = 0; i < decimals; i++) step /= 10m;
            }
            else
            {
                var digits = Math.Floor(value).ToString(CultureInfo.InvariantCulture).Length;
                step = 1m;
                for (var i = 3; i < digits; i++) step *= 10m;
            }
            return Math.Ceiling(value / step) * step;
        }

        /// <summary>
        /// How a price writes its number: "150.000" groups with '.', "1,99" has 2 decimals after
        /// ','. A separator followed by 1 or 2 digits at the end is the decimal mark; one followed
        /// by 3 is grouping. Writing back with the same marks keeps an ambiguous case such as
        /// "KWD 1.234" right, because the scale cancels out.
        /// </summary>
        private readonly struct PriceFormat
        {
            public readonly int Decimals;
            private readonly char _decimalMark;
            private readonly string _groupMark;

            private PriceFormat(int decimals, char decimalMark, string groupMark)
            {
                Decimals = decimals;
                _decimalMark = decimalMark;
                _groupMark = groupMark;
            }

            public static PriceFormat Of(string number)
            {
                var last = number.LastIndexOfAny(new[] { '.', ',' });
                var tail = last < 0 ? 0 : number.Length - last - 1;
                var hasDecimals = last >= 0 && tail >= 1 && tail <= 2;
                var integer = hasDecimals ? number.Substring(0, last) : number;
                string group = null;
                foreach (var c in integer)
                {
                    if (!char.IsDigit(c)) { group = c.ToString(); break; }
                }
                return new PriceFormat(hasDecimals ? tail : 0, hasDecimals ? number[last] : '.', group);
            }

            public bool TryParse(string number, out decimal amount)
            {
                var digits = new System.Text.StringBuilder();
                for (var i = 0; i < number.Length; i++)
                {
                    if (char.IsDigit(number[i])) digits.Append(number[i]);
                }
                if (!decimal.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out amount)) return false;
                for (var i = 0; i < Decimals; i++) amount /= 10m;
                return true;
            }

            public string Write(decimal amount)
            {
                var text = amount.ToString("F" + Decimals, CultureInfo.InvariantCulture);
                var dot = text.IndexOf('.');
                var integer = dot < 0 ? text : text.Substring(0, dot);
                if (_groupMark != null)
                {
                    var grouped = new System.Text.StringBuilder();
                    for (var i = 0; i < integer.Length; i++)
                    {
                        if (i > 0 && (integer.Length - i) % 3 == 0) grouped.Append(_groupMark);
                        grouped.Append(integer[i]);
                    }
                    integer = grouped.ToString();
                }
                return dot < 0 ? integer : integer + _decimalMark + text.Substring(dot + 1);
            }
        }

        /// <summary>The number in an admin-entered USD price like "$4.99" or "USD 4.99".</summary>
        private static bool TryParseAmount(string price, out decimal amount)
        {
            amount = 0;
            if (string.IsNullOrEmpty(price)) return false;
            var digits = Regex.Replace(price, @"[^0-9.]", string.Empty);
            return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
        }

        // ---- pill --------------------------------------------------------------

        private static string EndsAt(CampaignItem item) =>
            FirstNonEmpty(item.InboxPromotionCenter?.EndsAt, item.Schedule?.End);

        private static void SetPill(InboxPromotionCenterRow row, string endsAt, DateTime utcNow, Func<LocaleTextKey, string> translate)
        {
            // An open-ended campaign gets no pill: "Ongoing" on every row said nothing and
            // took the title's room on narrow screens.
            if (!CampaignResolver.TryParseInstant(endsAt, out var end) || end <= utcNow) return;

            var left = end - utcNow;
            var (key, amount) = left.TotalDays >= 1 ? (LocaleTextKey.InboxPromotionCenterDaysLeft, (int)left.TotalDays)
                : left.TotalHours >= 1 ? (LocaleTextKey.InboxPromotionCenterHoursLeft, (int)left.TotalHours)
                : (LocaleTextKey.InboxPromotionCenterMinutesLeft, Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)));
            row.Pill = string.Format(CultureInfo.InvariantCulture, translate(key), amount);
        }

        // ---- image -------------------------------------------------------------

        private static List<CampaignImageSrc> ImageOf(
            InboxPromotionCenterCard card, string language, CampaignNode view, IReadOnlyDictionary<string, string> data)
        {
            // An image_i18n entry replaces the default image for its own language only.
            var tiers = Localized((IReadOnlyDictionary<string, List<CampaignImageSrc>>)card?.ImageI18n, language, exactOnly: true);
            if (!IsEmpty(tiers)) return Usable(tiers);
            if (!IsEmpty(card?.Image)) return Usable(card.Image);
            return FirstImage(view, data) ?? new List<CampaignImageSrc>();
        }

        private static List<CampaignImageSrc> Usable(List<CampaignImageSrc> tiers)
        {
            var kept = new List<CampaignImageSrc>();
            foreach (var t in tiers)
            {
                if (t != null && !string.IsNullOrWhiteSpace(t.Url)) kept.Add(t);
            }
            return kept;
        }

        /// <summary>The popup's first image, already preloaded with the campaign.</summary>
        private static List<CampaignImageSrc> FirstImage(CampaignNode node, IReadOnlyDictionary<string, string> data)
        {
            if (node == null) return null;
            if (node.Type == CampaignNode.TypeImage)
            {
                var srcset = Usable(node.PropSrcset() ?? new List<CampaignImageSrc>());
                if (srcset.Count > 0) return srcset;
                var url = Fill(node.PropString("url"), data, out var missing);
                if (!missing && url.Length > 0)
                    return new List<CampaignImageSrc> { new CampaignImageSrc { Url = url } };
            }
            if (node.Children == null) return null;
            foreach (var child in node.Children)
            {
                var found = FirstImage(child, data);
                if (found != null) return found;
            }
            return null;
        }

        // ---- text --------------------------------------------------------------

        /// <summary>The popup's first text, with its <c>{{tokens}}</c> filled from data.</summary>
        private static string FirstText(CampaignNode node, IReadOnlyDictionary<string, string> data)
        {
            if (node == null) return null;
            if (node.Type == CampaignNode.TypeText)
            {
                var text = Fill(node.PropString("text"), data, out var missing);
                if (!missing && text.Length > 0) return text;
            }
            if (node.Children == null) return null;
            foreach (var child in node.Children)
            {
                var found = FirstText(child, data);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary><paramref name="raw"/> with its <c>{{tokens}}</c> filled from data; <paramref name="missing"/> when one has no value.</summary>
        private static string Fill(string raw, IReadOnlyDictionary<string, string> data, out bool missing)
        {
            var anyMissing = false;
            var filled = Token.Replace(raw ?? string.Empty, m =>
            {
                if (data.TryGetValue(m.Groups[1].Value, out var v) && !string.IsNullOrEmpty(v)) return v;
                anyMissing = true;
                return string.Empty;
            }).Trim();
            missing = anyMissing;
            return filled;
        }

        private static string Value(IReadOnlyDictionary<string, string> data, string key) =>
            data != null && data.TryGetValue(key, out var v) && v != null ? v.Trim() : string.Empty;

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return string.Empty;
        }
    }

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
