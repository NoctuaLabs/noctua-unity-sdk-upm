using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using com.noctuagames.sdk;
using com.noctuagames.sdk.LiveOpsCampaign;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Tests.Runtime.Campaign
{
    /// <summary>
    /// Inbox Promotion Center building blocks: the payload, the per-player "new" badge, the
    /// cap-free listing and the row each campaign becomes.
    /// </summary>
    [TestFixture]
    public class InboxPromotionCenterRowsTest
    {
        private const string FixtureDir =
            "Packages/com.noctuagames.sdk/Tests/Runtime/Campaign/Fixtures/";
        private static readonly DateTime Now = new DateTime(
            2026,
            12,
            18,
            12,
            0,
            0,
            DateTimeKind.Utc
        );

        private static readonly Dictionary<LocaleTextKey, string> English = new Dictionary<
            LocaleTextKey,
            string
        >
        {
            { LocaleTextKey.InboxPromotionCenterOngoing, "Ongoing" },
            { LocaleTextKey.InboxPromotionCenterDaysLeft, "{0}d left" },
            { LocaleTextKey.InboxPromotionCenterHoursLeft, "{0}h left" },
            { LocaleTextKey.InboxPromotionCenterMinutesLeft, "{0}m left" },
            { LocaleTextKey.InboxPromotionCenterFrom, "From {0}" },
            { LocaleTextKey.InboxPromotionCenterDiscount, "-{0}%" },
        };

        private static string Translate(LocaleTextKey key) => English[key];

        private static InboxPromotionCenterRow Row(
            CampaignItem stored,
            CampaignItem rendered = null,
            string language = "en",
            bool isNew = false
        ) => InboxPromotionCenterRows.Build(stored, rendered, language, Now, isNew, Translate);

        private static CampaignItem Item(
            string engagement = CampaignItem.EngagementEvent,
            Dictionary<string, string> data = null,
            CampaignNode view = null
        ) =>
            CampaignFactory.Item(
                "c1",
                engagement,
                view ?? CampaignFactory.Node(CampaignNode.TypeContainer),
                data
            );

        private static CampaignItem Fixture(string name)
        {
            var json = File.ReadAllText(Path.GetFullPath(FixtureDir + name));
            var config = JsonConvert.DeserializeObject<CampaignConfig>(json);
            return config?.Campaigns?.FirstOrDefault()
                ?? JsonConvert.DeserializeObject<CampaignItem>(json);
        }

        // ---- payload -----------------------------------------------------------

        [Test]
        public void Payload_Deserializes_CardAndUpdatedAt()
        {
            var item = JsonConvert.DeserializeObject<CampaignItem>(
                @"{
                ""id"": ""xmas"",
                ""updated_at"": ""2026-12-18T09:30:00Z"",
                ""inbox_promotion_center"": {
                    ""title"": { ""en"": ""Christmas Special"", ""id"": ""Spesial Natal"" },
                    ""subtitle"": { ""en"": ""Join the event!"" },
                    ""image"": [ { ""url"": ""https://cdn/x_en.png"", ""w"": 480 } ],
                    ""image_i18n"": { ""id"": [ { ""url"": ""https://cdn/x_id.png"", ""w"": 480 } ] },
                    ""ends_at"": ""2026-12-24T16:59:59.000Z""
                }
            }"
            );

            Assert.AreEqual("2026-12-18T09:30:00Z", item.UpdatedAt);
            Assert.AreEqual("Spesial Natal", item.InboxPromotionCenter.Title["id"]);
            Assert.AreEqual(480, item.InboxPromotionCenter.Image[0].Width);
            Assert.AreEqual(
                "https://cdn/x_id.png",
                item.InboxPromotionCenter.ImageI18n["id"][0].Url
            );
            Assert.AreEqual("2026-12-24T16:59:59.000Z", item.InboxPromotionCenter.EndsAt);
        }

        [Test]
        public void Payload_WithoutCard_StaysNull()
        {
            var item = JsonConvert.DeserializeObject<CampaignItem>(@"{ ""id"": ""old"" }");
            Assert.IsNull(item.InboxPromotionCenter);
            Assert.IsNull(item.UpdatedAt);
        }

        // ---- badge -------------------------------------------------------------

        [Test]
        public void Badge_NewUntilSeen_PerPlayer_AndSurvivesANewGate()
        {
            var prefs = new FakePrefsStore();
            var gate = new CampaignFrequencyGate(prefs: prefs);
            var item = Item();
            item.UpdatedAt = "2026-12-18T09:30:00Z";

            Assert.IsFalse(gate.IsInboxSeen(item, "42"));
            gate.MarkInboxSeen(item, "42");

            Assert.IsTrue(gate.IsInboxSeen(item, "42"));
            Assert.IsFalse(gate.IsInboxSeen(item, "7"), "another player still sees it as new");
            Assert.IsTrue(
                new CampaignFrequencyGate(prefs: prefs).IsInboxSeen(item, "42"),
                "stored, not in memory"
            );
        }

        [Test]
        public void Badge_ComesBack_WhenUpdatedAtChanges()
        {
            var gate = new CampaignFrequencyGate(prefs: new FakePrefsStore());
            var item = Item();
            item.UpdatedAt = "2026-12-18T09:30:00Z";
            gate.MarkInboxSeen(item, "42");

            var edited = item.ShallowCopy();
            edited.UpdatedAt = "2026-12-19T08:00:00Z";

            Assert.IsFalse(gate.IsInboxSeen(edited, "42"));
        }

        [Test]
        public void Badge_WithoutUpdatedAt_IsSeenOnceOpened()
        {
            var gate = new CampaignFrequencyGate(prefs: new FakePrefsStore());
            var item = Item();
            gate.MarkInboxSeen(item, null);
            Assert.IsTrue(gate.IsInboxSeen(item, null));
        }

        [Test]
        public void Badge_DoesNotTouchTheFrequencyCap()
        {
            var gate = new CampaignFrequencyGate(utcNow: () => Now, prefs: new FakePrefsStore());
            var item = Item();
            item.Frequency = new CampaignFrequency { OnceEver = true };

            gate.MarkInboxSeen(item, "42");

            Assert.IsTrue(gate.CanShow(item));
        }

        // ---- listing -----------------------------------------------------------

        [Test]
        public void Listing_IgnoresTheCap_ButKeepsEveryOtherRule()
        {
            var env = new FakeEnv { Now = Now, CountryCode = "ID" };
            var gate = new CampaignFrequencyGate(utcNow: () => Now, prefs: new FakePrefsStore());

            var capped = CampaignFactory.Item(
                "capped",
                CampaignItem.EngagementEvent,
                CampaignFactory.Node(CampaignNode.TypeContainer)
            );
            capped.Frequency = new CampaignFrequency { OnceEver = true };
            gate.RecordShow(capped);

            var otherCountry = CampaignFactory.Item(
                "vn_only",
                CampaignItem.EngagementEvent,
                CampaignFactory.Node(CampaignNode.TypeContainer)
            );
            otherCountry.Targeting = new CampaignTargeting
            {
                Countries = new List<string> { "VN" },
            };

            var ended = CampaignFactory.Item(
                "ended",
                CampaignItem.EngagementEvent,
                CampaignFactory.Node(CampaignNode.TypeContainer)
            );
            ended.Schedule = new CampaignSchedule { End = "2026-12-01T00:00:00Z" };

            var resolver = new CampaignResolver(
                new CampaignConfig
                {
                    SchemaVersion = 1,
                    Campaigns = new List<CampaignItem> { capped, otherCountry, ended },
                },
                env,
                gate
            );

            CollectionAssert.IsEmpty(resolver.GetActiveCampaigns());
            CollectionAssert.AreEqual(
                new[] { "capped" },
                resolver.GetActiveCampaigns(null, ignoreFrequency: true).Select(c => c.Id)
            );
            Assert.AreEqual(
                "frequency cap",
                resolver.LastResolutions.First(r => r.Id == "capped").Reason,
                "the Inspector keeps reporting the popup rules"
            );
        }

        // ---- tabs --------------------------------------------------------------

        [Test]
        public void Tab_PurchaseIsOffers_ProgressIsRewards_RestIsEvents()
        {
            Assert.AreEqual(
                InboxPromotionCenterRow.TabOffers,
                InboxPromotionCenterRows.TabOf(Item(CampaignItem.EngagementPurchase))
            );
            var daily = Item(CampaignItem.EngagementPurchase);
            daily.ProgressScope = "scope";
            Assert.AreEqual(
                InboxPromotionCenterRow.TabOffers,
                InboxPromotionCenterRows.TabOf(daily),
                "a daily offer still sells"
            );

            var missions = Item();
            missions.ProgressScope = "scope";
            Assert.AreEqual(
                InboxPromotionCenterRow.TabRewards,
                InboxPromotionCenterRows.TabOf(missions)
            );
            Assert.AreEqual(
                InboxPromotionCenterRow.TabEvents,
                InboxPromotionCenterRows.TabOf(Item())
            );
        }

        // ---- title, subtitle, languages ---------------------------------------

        [Test]
        public void Title_PrefersTheCard_ByExactThenBaseThenEnglish()
        {
            var item = Item(data: new Dictionary<string, string> { { "title", "Data title" } });
            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                Title = new Dictionary<string, string>
                {
                    { "en", "Sale" },
                    { "id", "Diskon" },
                    { "pt-BR", "Promoção" },
                },
            };

            Assert.AreEqual("Promoção", Row(item, language: "pt-BR").Title);
            Assert.AreEqual("Diskon", Row(item, language: "id-ID").Title);
            Assert.AreEqual("Sale", Row(item, language: "th").Title);
        }

        [Test]
        public void Localized_FallsBackToFirstValue_WhenNoEnglish()
        {
            var values = new Dictionary<string, string> { { "id", "" }, { "vi", "Giảm giá" } };
            Assert.AreEqual("Giảm giá", InboxPromotionCenterRows.Localized<string>(values, "th"));
            Assert.IsNull(InboxPromotionCenterRows.Localized<string>(null, "en"));
        }

        [Test]
        public void Title_WithoutCard_UsesDataTitle_ThenFirstText_ThenId()
        {
            Assert.AreEqual(
                "Data title",
                Row(
                    Item(data: new Dictionary<string, string> { { "title", " Data title " } })
                ).Title
            );

            var view = CampaignFactory.Node(
                CampaignNode.TypeContainer,
                children: new[]
                {
                    CampaignFactory.Node(
                        CampaignNode.TypeText,
                        new Dictionary<string, object> { { "text", "{{missing}}" } }
                    ),
                    CampaignFactory.Node(
                        CampaignNode.TypeText,
                        new Dictionary<string, object> { { "text", "{{t_title}}" } }
                    ),
                }
            );
            Assert.AreEqual(
                "Card title",
                Row(
                    Item(
                        data: new Dictionary<string, string> { { "t_title", "Card title" } },
                        view: view
                    )
                ).Title
            );

            Assert.AreEqual("c1", Row(Item()).Title);
        }

        [Test]
        public void Subtitle_PrefersTheCard_ThenData()
        {
            var item = Item(data: new Dictionary<string, string> { { "subtitle", "From data" } });
            Assert.AreEqual("From data", Row(item).Subtitle);

            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                Subtitle = new Dictionary<string, string> { { "en", "From card" } },
            };
            Assert.AreEqual("From card", Row(item).Subtitle);
            Assert.AreEqual(
                string.Empty,
                Row(item).Price ?? string.Empty,
                "a written subtitle hides the price line"
            );
        }

        [Test]
        public void ExistingFixtures_AllBuildARow()
        {
            foreach (
                var name in new[]
                {
                    "custom-cards.json",
                    "daily-missions.json",
                    "limited-bonus.json",
                    "multi-offer.json",
                    "purchase-daily.json",
                    "single-offer-extras.json",
                }
            )
            {
                var item = Fixture(name);
                var row = Row(item, NoctuaLiveOpsCampaign.ApplyLanguage(item, "en"));
                Assert.IsNotEmpty(row.Title, name);
                Assert.IsNotNull(row.Image, name);
            }
        }

        // ---- price line --------------------------------------------------------

        /// <summary>
        /// The price cases shared byte-for-byte with noctua-admin's discount.test.ts
        /// (constants/live-ops-popup/__fixtures__/discount-price-cases.json), so the admin's
        /// live example and the game always show the same crossed-out price.
        /// </summary>
        [Test]
        public void OriginalPrice_MatchesEverySharedPriceCase()
        {
            var cases = JsonConvert.DeserializeObject<List<PriceCase>>(
                File.ReadAllText(Path.GetFullPath(FixtureDir + "discount-price-cases.json"))
            );
            Assert.That(cases, Is.Not.Empty);
            foreach (var c in cases)
            {
                Assert.AreEqual(
                    c.Expected,
                    InboxPromotionCenterRows.OriginalPriceFor(c.Price, c.Percent, c.Rounding, c.Step, c.UsdPrice),
                    $"{c.Price} -{c.Percent}% {c.Rounding} step {c.Step} usd {c.UsdPrice}"
                );
            }
        }

        [Test]
        public void OriginalPrice_OfAnAbsurdPrice_IsNull_NotAnOverflow()
        {
            var huge = "$" + new string('9', 28);
            Assert.DoesNotThrow(() =>
            {
                Assert.IsNull(InboxPromotionCenterRows.OriginalPriceFor(huge, 10, "nice"));
                Assert.IsNull(InboxPromotionCenterRows.OriginalPriceFor(huge, 10, "exact"));
                Assert.IsNull(InboxPromotionCenterRows.OriginalPriceFor(huge, 10, "step", "100", "$0.01"));
            });
        }

        [Test]
        public void PlainText_KeepsPayloadMarkupInert_EvenWhenItRebuildsTheClosingTag()
        {
            foreach (var payload in new[]
            {
                "</no</noparse>parse><size=300>FREE",
                "</NoParse><color=red>FREE",
                "</no</no</noparse>parse>parse><b>FREE",
                "</noparse x><size=200>FREE",
                "</ NOPARSE=1><color=red>FREE",
            })
            {
                var text = InboxPromotionCenterPresenter.PlainText(payload);
                var inner = text.Substring("<noparse>".Length, text.Length - "<noparse></noparse>".Length);
                Assert.IsTrue(text.StartsWith("<noparse>") && text.EndsWith("</noparse>"), payload);
                StringAssert.DoesNotContain("</noparse>", inner.ToLowerInvariant(), payload);
            }
        }

        private sealed class PriceCase
        {
            [JsonProperty("price")] public string Price;
            [JsonProperty("percent")] public int Percent;
            [JsonProperty("rounding")] public string Rounding;
            [JsonProperty("step")] public string Step;
            [JsonProperty("usd_price")] public string UsdPrice;
            [JsonProperty("expected")] public string Expected;
        }

        [Test]
        public void Discount_StepRounding_InTheRowAndThePopup_AfterLocalPricesLoad()
        {
            var stored = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "product_id", "starter" },
                    { "discount_percent", "20" },
                    { "discount_rounding", "step" },
                    { "discount_rounding_step", "0.50" },
                }
            );
            var rendered = NoctuaLiveOpsCampaign.ApplyStorePrices(
                stored,
                new Dictionary<string, string> { { "starter", "Rp 15.000" } }
            );

            Assert.AreEqual("$1.50", Row(stored).OriginalPrice);
            Assert.AreEqual("Rp 20.000", Row(stored, rendered).OriginalPrice);
            Assert.AreEqual(
                "Rp 20.000",
                NoctuaLiveOpsCampaign.ApplyDiscount(rendered, stored).Data["original_price"],
                "the popup matches the inbox row"
            );
        }

        [Test]
        public void Discount_FromUsdFallback_ThenLocalPrice_WithBadge()
        {
            var stored = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "product_id", "starter" },
                    { "discount_percent", "10" },
                }
            );

            var before = Row(stored);
            Assert.AreEqual("$0.99", before.Price, "before prices load the USD fallback shows");
            Assert.AreEqual("$1.10", before.OriginalPrice);
            Assert.AreEqual("-10%", before.Discount);

            var rendered = NoctuaLiveOpsCampaign.ApplyStorePrices(
                stored,
                new Dictionary<string, string> { { "starter", "Rp 15.000" } }
            );
            var after = Row(stored, rendered);
            Assert.AreEqual("Rp 15.000", after.Price);
            Assert.AreEqual(
                "Rp 16.700",
                after.OriginalPrice,
                "same currency as the sale price, nice rounding"
            );
            Assert.AreEqual("-10%", after.Discount);
        }

        [TestCase(null, "-10%")]
        [TestCase("1", "-10%")]
        [TestCase("0", "")]
        public void Discount_InboxBadgeSwitch_HidesOnlyTheBadge(string inboxBadge, string expected)
        {
            var data = new Dictionary<string, string>
            {
                { "price", "$0.99" },
                { "discount_percent", "10" },
            };
            if (inboxBadge != null)
                data["discount_badge_inbox"] = inboxBadge;

            var row = Row(Item(CampaignItem.EngagementPurchase, data));

            Assert.AreEqual(expected, row.Discount);
            Assert.AreEqual("$1.10", row.OriginalPrice, "the strike stays either way");
        }

        [Test]
        public void ApplyDiscount_AddsOriginalPrice_InTheLocalCurrency_ForThePopup()
        {
            var stored = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "product_id", "starter" },
                    { "discount_percent", "10" },
                }
            );

            var usd = NoctuaLiveOpsCampaign.ApplyDiscount(stored);
            Assert.AreEqual("$1.10", usd.Data["original_price"]);
            Assert.IsFalse(
                stored.Data.ContainsKey("original_price"),
                "the stored campaign is never mutated"
            );

            var local = NoctuaLiveOpsCampaign.ApplyDiscount(
                NoctuaLiveOpsCampaign.ApplyStorePrices(
                    stored,
                    new Dictionary<string, string> { { "starter", "Rp 15.000" } }
                )
            );
            Assert.AreEqual("Rp 16.700", local.Data["original_price"]);
        }

        [Test]
        public void ApplyDiscount_LeavesTheItemAlone_WithoutAValidDiscount_OrWhenTheCampaignSendsItsOwn()
        {
            var none = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string> { { "price", "$0.99" } }
            );
            Assert.AreSame(none, NoctuaLiveOpsCampaign.ApplyDiscount(none));

            var bad = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "discount_percent", "100" },
                }
            );
            Assert.AreSame(bad, NoctuaLiveOpsCampaign.ApplyDiscount(bad));

            var own = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "discount_percent", "10" },
                    { "original_price", "$2.00" },
                }
            );
            Assert.AreEqual(
                "$2.00",
                NoctuaLiveOpsCampaign.ApplyDiscount(own).Data["original_price"]
            );
        }

        [Test]
        public void Discount_ExactRounding_IsRespected()
        {
            var stored = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "Rp 150.000" },
                    { "discount_percent", "10" },
                    { "discount_rounding", "exact" },
                }
            );
            Assert.AreEqual("Rp 166.667", Row(stored).OriginalPrice);
        }

        [TestCase(null)]
        [TestCase("0")]
        [TestCase("100")]
        [TestCase("12.5")]
        [TestCase("abc")]
        public void Discount_Missing_OrInvalid_HidesStrikeAndBadge(string percent)
        {
            var data = new Dictionary<string, string> { { "price", "$4.99" } };
            if (percent != null)
                data["discount_percent"] = percent;

            var row = Row(Item(CampaignItem.EngagementPurchase, data));

            Assert.AreEqual("$4.99", row.Price);
            Assert.AreEqual(string.Empty, row.OriginalPrice);
            Assert.AreEqual(string.Empty, row.Discount);
        }

        [Test]
        public void Discount_BadgeShows_EvenWhenTheCardHasASubtitle()
        {
            var item = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "price", "$0.99" },
                    { "discount_percent", "25" },
                }
            );
            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                Subtitle = new Dictionary<string, string> { { "en", "Starter pack" } },
            };

            var row = Row(item);

            Assert.AreEqual("Starter pack", row.Subtitle);
            Assert.AreEqual("-25%", row.Discount);
        }

        [Test]
        public void Price_MultiOffer_ShowsFromTheCheapest_InLocalPrice()
        {
            var stored = Item(
                CampaignItem.EngagementPurchase,
                new Dictionary<string, string>
                {
                    { "store_price.gold", "$19.99" },
                    { "store_price.normal", "$4.99" },
                    { "store_price.mid", "$9.99" },
                }
            );
            var rendered = NoctuaLiveOpsCampaign.ApplyStorePrices(
                stored,
                new Dictionary<string, string>
                {
                    { "gold", "Rp299.000" },
                    { "normal", "Rp79.000" },
                    { "mid", "Rp149.000" },
                }
            );

            Assert.AreEqual("From Rp79.000", Row(stored, rendered).Price);
        }

        // ---- pill --------------------------------------------------------------

        [Test]
        public void Pill_CountsDown_FromEndsAt_ThenSchedule_OtherwiseNone()
        {
            var item = Item();
            Assert.IsNull(Row(item).Pill, "no end time, no pill");

            item.Schedule = new CampaignSchedule { End = "2026-12-21T12:00:00Z" };
            Assert.AreEqual("3d left", Row(item).Pill);

            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                EndsAt = "2026-12-18T17:30:00Z",
            };
            Assert.AreEqual("5h left", Row(item).Pill, "the card's ends_at wins");

            item.InboxPromotionCenter.EndsAt = "2026-12-18T12:00:30Z";
            Assert.AreEqual("1m left", Row(item).Pill);
        }

        [Test]
        public void HasEnded_ByEndsAt()
        {
            var item = Item();
            Assert.IsFalse(InboxPromotionCenterRows.HasEnded(item, Now));
            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                EndsAt = "2026-12-18T11:59:59Z",
            };
            Assert.IsTrue(InboxPromotionCenterRows.HasEnded(item, Now));
        }

        // ---- image -------------------------------------------------------------

        [Test]
        public void Image_LanguageTiers_ThenCard_ThenFirstPopupImage_ThenNone()
        {
            var view = CampaignFactory.Node(
                CampaignNode.TypeContainer,
                children: new[]
                {
                    CampaignFactory.Node(
                        CampaignNode.TypeImage,
                        new Dictionary<string, object> { { "url", "{{bg}}" } }
                    ),
                }
            );
            var item = Item(
                data: new Dictionary<string, string> { { "bg", "https://cdn/bg.png" } },
                view: view
            );
            Assert.AreEqual("https://cdn/bg.png", Row(item).Image.Single().Url);

            item.InboxPromotionCenter = new InboxPromotionCenterCard
            {
                Image = new List<CampaignImageSrc>
                {
                    new CampaignImageSrc { Url = "https://cdn/en.png", Width = 480 },
                },
                ImageI18n = new Dictionary<string, List<CampaignImageSrc>>
                {
                    {
                        "id",
                        new List<CampaignImageSrc>
                        {
                            new CampaignImageSrc { Url = "https://cdn/id.png", Width = 480 },
                        }
                    },
                },
            };
            Assert.AreEqual("https://cdn/en.png", Row(item, language: "vi").Image.Single().Url);
            Assert.AreEqual("https://cdn/id.png", Row(item, language: "id-ID").Image.Single().Url);

            CollectionAssert.IsEmpty(
                Row(Item()).Image,
                "no image: the row shows its category icon"
            );
        }

        [Test]
        public void Image_UnfilledToken_IsSkipped()
        {
            var view = CampaignFactory.Node(
                CampaignNode.TypeImage,
                new Dictionary<string, object> { { "url", "{{bg}}" } }
            );
            CollectionAssert.IsEmpty(Row(Item(view: view)).Image);
        }

        [Test]
        public void IsNew_IsCarriedThrough()
        {
            Assert.IsTrue(Row(Item(), isNew: true).IsNew);
            Assert.IsFalse(Row(Item()).IsNew);
        }

        // ---- tabs ----------------------------------------------------------------

        private static InboxPromotionCenterRow TabRow(string id, string tab) =>
            new InboxPromotionCenterRow { CampaignId = id, Tab = tab };

        private static readonly InboxPromotionCenterRow[] Mixed =
        {
            TabRow("o1", InboxPromotionCenterRow.TabOffers),
            TabRow("e1", InboxPromotionCenterRow.TabEvents),
            TabRow("o2", InboxPromotionCenterRow.TabOffers),
        };

        [Test]
        public void Tabs_ListOnlyTabsWithRows_InTheFixedOrder()
        {
            CollectionAssert.AreEqual(
                new[] { InboxPromotionCenterRow.TabAll, InboxPromotionCenterRow.TabOffers, InboxPromotionCenterRow.TabEvents },
                InboxPromotionCenterRows.TabsWithRows(Mixed)
            );
            CollectionAssert.AreEqual(
                new[] { InboxPromotionCenterRow.TabAll },
                InboxPromotionCenterRows.TabsWithRows(new InboxPromotionCenterRow[0]),
                "an empty list keeps All, so the empty state shows"
            );
        }

        [Test]
        public void InTab_FiltersInListOrder_SoPositionIsTheIndexInTheTab()
        {
            CollectionAssert.AreEqual(
                new[] { "o1", "o2" },
                InboxPromotionCenterRows.InTab(Mixed, InboxPromotionCenterRow.TabOffers).Select(r => r.CampaignId),
                "o2 is position 2 in Offers, though it is 3rd in All"
            );
            CollectionAssert.AreEqual(
                new[] { "o1", "e1", "o2" },
                InboxPromotionCenterRows.InTab(Mixed, InboxPromotionCenterRow.TabAll).Select(r => r.CampaignId)
            );
        }

        [Test]
        public void TabToKeep_FallsBackToAll_WhenTheTabEmptied()
        {
            var noEvents = new[] { TabRow("o1", InboxPromotionCenterRow.TabOffers) };
            Assert.AreEqual(
                InboxPromotionCenterRow.TabAll,
                InboxPromotionCenterRows.TabToKeep(noEvents, InboxPromotionCenterRow.TabEvents)
            );
            Assert.AreEqual(
                InboxPromotionCenterRow.TabOffers,
                InboxPromotionCenterRows.TabToKeep(noEvents, InboxPromotionCenterRow.TabOffers)
            );
        }
    }
}
