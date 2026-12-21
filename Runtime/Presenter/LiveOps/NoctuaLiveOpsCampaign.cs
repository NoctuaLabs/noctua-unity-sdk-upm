using System;
using System.Collections.Generic;
using System.Linq;
using com.noctuagames.sdk.Events;
using Cysharp.Threading.Tasks;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// Public entry point for the server-driven campaign feature, exposed as
    /// <c>Noctua.LiveOps.Campaign.Module</c>; games use the <c>Noctua.LiveOps.Campaign</c> facade in front of it.
    /// Owns the manager, renderer, dispatcher and UI host for the module.
    /// </summary>
    public sealed partial class NoctuaLiveOpsCampaign
    {
        public const string ImpressionEvent = "live_ops_campaign_impression";
        public const string DismissEvent = "live_ops_campaign_dismiss";

        private readonly ILogger _log = new NoctuaLogger(typeof(NoctuaLiveOpsCampaign));

        private const string LogTag = "[campaign]";
        private readonly CampaignResolver _resolver;
        private readonly ICampaignPopupUI _ui;
        private readonly CampaignFrequencyGate _frequency;
        private readonly CampaignActionDispatcher _dispatcher;
        private readonly CampaignActionHandlers _handlers;
        private readonly IEventSender _events;
        // Local store prices (SKU → display price) for {{store_price.<sku>}} and the single-offer
        // templates' price. Null until a fetch succeeds; a failed fetch is retried on the next popup.
        private readonly Func<UniTask<IReadOnlyDictionary<string, string>>> _fetchStorePrices;
        private IReadOnlyDictionary<string, string> _storePrices;
        private bool _fetchingStorePrices;
        private int _storePricesGeneration;
        // "Does the player own this SKU?": the store check, which only knows non-consumables and
        // subscriptions (a one-time consumable offer is the campaign's purchase_once). Null =
        // ownership never hides a campaign or flips a card. Answers are cached per SKU; a SKU
        // missing from the cache is unknown, and unknown never hides anything.
        private readonly Func<string, UniTask<bool>> _isProductOwned;
        // SKU → true for a non-consumable or subscription, false for a consumable, null when
        // unknown — the product list's type.
        private readonly Func<string, UniTask<bool?>> _isNonConsumable;
        private readonly Dictionary<string, bool> _ownership = new Dictionary<string, bool>();
        private int _ownershipGeneration;

        /// <summary>Token prefix for a local price; the rest of the key is the SKU (dots included).</summary>
        public const string StorePricePrefix = "store_price.";

        /// <summary>
        /// Token prefix for ownership: <c>owned.&lt;sku&gt;</c> is <c>"1"</c> when the player owns the
        /// SKU and <c>"0"</c> when not. Ship it in <c>data</c> with a <c>"0"</c> default.
        /// </summary>
        public const string OwnedPrefix = "owned.";

        /// <summary>How long one ownership check may take before the SKU is treated as unknown.</summary>
        public const int OwnershipTimeoutMs = 1500;

        /// <summary>Optional <c>data</c> key overriding the text an owned product's Buy button shows.</summary>
        public const string PurchasedLabelKey = "purchased_label";

        /// <summary>Background of an owned product's button, and the label used with no translation.</summary>
        public const string PurchasedButtonColor = "#6B7280";
        public const string DefaultPurchasedLabel = "Purchased";

        private readonly ILocaleProvider _locale;

        /// <summary>The single-offer templates' price key, and the SKU key it belongs to.</summary>
        public const string PriceKey = "price";
        public const string ProductIdKey = "product_id";

        private Action<string> _deeplinkHandler;
        private bool _autoShown;

        // The stored campaign currently on screen and the game values it was shown with, so
        // UpdatePopupData can re-merge against the original rather than a merged copy.
        private CampaignItem _shownItem;
        private IReadOnlyDictionary<string, string> _shownPlayerData;

        /// <summary>Fires with a campaign id when its popup is shown.</summary>
        public event Action<string> OnCampaignShown;

        /// <summary>Fires with a campaign id when any of its actions is tapped.</summary>
        public event Action<string> OnCampaignClicked;

        /// <summary>Fires with a campaign id when its popup is dismissed.</summary>
        public event Action<string> OnCampaignDismissed;

        public NoctuaLiveOpsCampaign(
            CampaignConfig merged,
            Func<Action<CampaignAction, CampaignItem>, ICampaignImageSource, Action<string, Action<UnityEngine.TextCore.Text.FontAsset>>, ICampaignPopupUI> createPopupUI,
            ILocaleProvider locale,
            IEventSender events,
            Func<IReadOnlyList<string>> playerTags,
            Func<UniTask<IReadOnlyDictionary<string, string>>> fetchStorePrices = null,
            ProgressTrackerOptions progress = null,
            Func<string, UniTask<bool>> isProductOwned = null,
            Func<string, UniTask<bool?>> isNonConsumable = null,
            Func<bool> isOffline = null,
            IPlayerPrefsStore prefs = null)
        {
            _events = events;
            _fetchStorePrices = fetchStorePrices;
            _isProductOwned = isProductOwned;
            _isNonConsumable = isNonConsumable;
            _locale = locale;
            InitProgress(progress, locale);

            var env = new DefaultCampaignEnvironment(playerTags, locale);
            var assets = new CampaignAssetSource(isOffline: isOffline);
            var fonts = new CampaignFontSource();

            _frequency = new CampaignFrequencyGate(prefs: prefs);
            _resolver = new CampaignResolver(
                merged, env, _frequency,
                isOffline: isOffline,
                assetsReady: assets.AreAllImagesCached,
                isOwned: IsFullyOwned);

            try { assets.Preload(merged); }
            catch (Exception e) { _log.Warning("campaign asset preload failed: " + e.Message); }

            try { fonts.Preload(merged); }
            catch (Exception e) { _log.Warning("campaign font preload failed: " + e.Message); }

            _handlers = new CampaignActionHandlers
            {
                Deeplink = route =>
                {
                    if (_deeplinkHandler == null)
                    {
                        _log.Warning($"{LogTag} a campaign's deeplink action fired, but no handler " +
                                     "is set -- pass Deeplink to Noctua.LiveOps.Campaign.Configure.");
                        return;
                    }
                    _deeplinkHandler.Invoke(route);
                },
                IsPurchaseBlocked = IsCampaignPurchased,
                PurchaseBlocked = OnPurchaseBlocked,
                // A purchase_once campaign is recorded from its verified order instead
                // (RecordOrderPurchaseAsync), which also covers an order verified later.
                ClaimAllAsync = ClaimAllFromPopupAsync,
                ClaimAsync = ClaimFromPopupAsync,
            };

            _dispatcher = new CampaignActionDispatcher(
                _handlers,
                events,
                onDispatched: (item, _) => { if (item != null) SafeInvoke(OnCampaignClicked, item.Id); });

            _ui = createPopupUI?.Invoke(_dispatcher.Dispatch, assets, fonts.GetFont);
            // The list is part of the popup UI host; a custom popup UI without it gets no list.
            _inboxUI = _ui as IInboxPromotionCenterUI;
            if (_ui != null && _inboxUI == null)
                _log.Warning($"{LogTag} the popup UI does not implement IInboxPromotionCenterUI, " +
                             "so ShowInboxPromotionCenter() will show nothing.");
        }

        /// <summary>The resolver behind this facade — read by the sandbox Inspector.</summary>
        public CampaignResolver Resolver => _resolver;

        /// <summary>The id of the campaign on screen, or null.</summary>
        public string ShownCampaignId => _shownItem?.Id;

        /// <summary>The per-player values the popup on screen was last rendered with, or null.</summary>
        public IReadOnlyDictionary<string, string> ShownPlayerData => _shownItem == null ? null : _shownPlayerData;

        /// <summary>
        /// Composition-root hook, wired to <c>NoctuaIAPService.OnPurchaseSettled</c>: sends
        /// <c>live_ops_campaign_purchase_result</c> for purchases started from a campaign's Buy
        /// button. Games never call this — any purchase made through <c>Noctua.IAP</c> is seen.
        /// </summary>
        public void HandlePurchaseSettled(PurchaseOutcome outcome) => _dispatcher.HandlePurchaseSettled(outcome);

        /// <summary>
        /// Applies <paramref name="handlers"/>: each non-null field replaces what was set before.
        /// Games use <c>Noctua.LiveOps.Campaign.Configure</c>, which also works before init.
        /// </summary>
        public void Configure(CampaignHandlers handlers)
        {
            if (handlers == null) return;

            if (handlers.Deeplink != null) _deeplinkHandler = handlers.Deeplink;
            if (handlers.Rewards != null) SetRewardsHandler(handlers.Rewards);
        }

        /// <summary>
        /// Sets what a <c>purchase</c> action runs. The SDK wires its own purchase here at init
        /// (<c>Noctua.Initialization</c>); games do not call it. While it runs the popup veils
        /// itself with a spinner and further purchase taps are ignored; the popup stays open, so
        /// a failed or cancelled purchase returns the player to the offer.
        /// </summary>
        public void SetPurchaseHandler(Func<string, CampaignItem, UniTask> handler)
        {
            // Once the purchase settles, ask again whether the SKU is owned so the open popup
            // flips its card in place. After the game's handler, so a game-supplied ownership
            // record has already been updated.
            _handlers.PurchaseAsync = handler == null
                ? (Func<string, CampaignItem, UniTask>)null
                : async (pid, item) =>
                {
                    try { await handler(pid, item); }
                    finally { RefreshOwnershipAsync(pid).Forget(); }
                };
        }

        /// <summary>
        /// Eligible campaigns, highest priority first. Pass
        /// <see cref="CampaignItem.EngagementPurchase"/> / <see cref="CampaignItem.EngagementEvent"/>
        /// to filter, or nothing for all.
        /// </summary>
        public IReadOnlyList<CampaignItem> GetActiveCampaigns(string engagementType = null) =>
            _resolver.GetActiveCampaigns(engagementType);

        /// <summary>
        /// Shows a campaign in the popup — the one with <paramref name="id"/>, or the
        /// highest-priority eligible campaign of any engagement type when <paramref name="id"/>
        /// is null. No-op when nothing is eligible.
        /// </summary>
        public void ShowPopup(string id = null) => ShowPopup(id, null);

        /// <summary>
        /// Shows a campaign with per-player values — e.g. mission progress — for the keys the
        /// campaign declares in <c>player_data</c>. Keys the campaign does not declare are
        /// ignored (and logged); declared keys left out render their defaults.
        /// </summary>
        public void ShowPopup(string id, IReadOnlyDictionary<string, string> playerData)
        {
            try
            {
                var stored = _resolver.GetTopCampaign(id: id);
                if (stored == null)
                {
                    _log.Debug($"ShowPopup: no eligible campaign (id='{id}')");
                    return;
                }

                if (IsCampaignPurchased(stored))
                {
                    _log.Info($"{LogTag} campaign '{stored.Id}' not shown — the player already bought it ({(stored.PurchaseOnceForever ? "purchase_once" : "purchase_daily, today")})");
                    return;
                }

                // An offer whose SKUs were never checked: ask the store first, so a bought
                // offer is not shown and an owned card never flashes its Buy button.
                if (NeedsOwnershipCheck(stored))
                {
                    ShowAfterOwnershipCheckAsync(stored, playerData).Forget();
                    return;
                }

                ShowStored(stored, playerData);
            }
            catch (Exception e)
            {
                _log.Error("ShowPopup failed: " + e.Message);
            }
        }

        private void ShowStored(CampaignItem stored, IReadOnlyDictionary<string, string> playerData)
        {
            // Daily missions with the tracker configured: shown only with real progress.
            if (GatesOnProgress(stored))
            {
                ShowWithProgressAsync(stored, playerData, auto: false).Forget();
                return;
            }

            ShowResolved(stored, playerData);
        }

        private async UniTaskVoid ShowAfterOwnershipCheckAsync(
            CampaignItem stored, IReadOnlyDictionary<string, string> playerData)
        {
            try
            {
                if (await IsOwnedAfterCheckAsync(stored)) return;
                ShowStored(stored, playerData);
            }
            catch (Exception e)
            {
                _log.Error("ShowPopup failed: " + e.Message);
            }
        }

        /// <summary>
        /// Shows a campaign whose per-player values are settled. <paramref name="gameData"/> is the
        /// game's own part of them, kept so later progress refreshes stay under it.
        /// <paramref name="source"/> is where the player opened it from
        /// (<see cref="SourceInboxPromotionCenter"/>), or null for an auto or game-called popup.
        /// False when it could not be shown.
        /// </summary>
        private bool ShowResolved(
            CampaignItem stored,
            IReadOnlyDictionary<string, string> playerData,
            bool progressBacked = false,
            IReadOnlyDictionary<string, string> gameData = null,
            string source = null)
        {
            try
            {
                var item = RenderItem(stored, playerData);

                var popup = _ui;
                // Per-showing, captured by both callbacks: a later ShowPopup gets its own timer.
                System.Diagnostics.Stopwatch visibleTimer = null;
                popup.SetCallbacks(
                    onShown: shown =>
                    {
                        visibleTimer = System.Diagnostics.Stopwatch.StartNew();
                        // Opened by the player from the list: not an auto show, so the cap stays put.
                        if (source == null) _resolver.MarkShown(shown);
                        _events?.Send(ImpressionEvent, WithSource(CampaignPayload(shown), source));
                        SafeInvoke(OnCampaignShown, shown.Id);
                    },
                    onClosed: () =>
                    {
                        if (ReferenceEquals(_shownItem, stored))
                        {
                            _shownItem = null;
                            _shownPlayerData = null;
                            _shownProgressBacked = false;
                            _shownGameData = null;
                        }
                        if (_dispatcher.CurrentDismiss == (Action)popup.Close) _dispatcher.CurrentDismiss = null;
                        if (_dispatcher.CurrentBusy == (Action<bool>)popup.SetBusy) _dispatcher.CurrentBusy = null;
                        if (ReferenceEquals(_dispatcher.CurrentSource, source)) _dispatcher.CurrentSource = null;
                        _events?.Send(DismissEvent, WithSource(DismissPayload(item, CurrentDismissReason(), visibleTimer), source));
                        SafeInvoke(OnCampaignDismissed, item.Id);
                        if (source != null) OnInboxCampaignClosed();
                    },
                    onFailed: () => _log.Warning($"ShowPopup: campaign '{item.Id}' failed to render"));

                _dispatcher.CurrentDismiss = popup.Close;
                _dispatcher.CurrentBusy = popup.SetBusy;
                _dispatcher.CurrentSource = source;
                _shownItem = stored;
                _shownPlayerData = playerData;
                _shownProgressBacked = progressBacked;
                _shownGameData = gameData == null
                    ? new Dictionary<string, string>()
                    : new Dictionary<string, string>(gameData);
                popup.Show(item, _resolver.Config.SchemaVersion);

                // Shown with the USD fallback; swap in the player's local prices once known.
                RefreshStorePricesAsync(stored).Forget();
                return true;
            }
            catch (Exception e)
            {
                _log.Error("ShowPopup failed: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// The player's local price per SKU, from the SKU Management product list. Null until
        /// fetched — popups show the admin's USD fallback until then.
        /// </summary>
        public IReadOnlyDictionary<string, string> StorePrices => _storePrices;

        /// <summary>
        /// Forgets the cached local prices — the composition root calls this when the account
        /// changes, since the currency and product list are per player.
        /// </summary>
        public void ClearStorePrices()
        {
            _storePrices = null;
            _storePricesGeneration++;
        }

        /// <summary>
        /// Loads local prices if none are cached. Popups do this on their own; call it ahead of
        /// time to have prices ready before the first popup. Resolves true only when this call
        /// stored new prices. A failure (offline, not logged in, IAP off) is not cached.
        /// </summary>
        public async UniTask<bool> PrefetchStorePricesAsync()
        {
            if (_fetchStorePrices == null || _storePrices != null || _fetchingStorePrices) return false;

            _fetchingStorePrices = true;
            var generation = _storePricesGeneration;
            try
            {
                var prices = await _fetchStorePrices();
                // An account switch mid-fetch makes this answer stale.
                if (prices == null || generation != _storePricesGeneration) return false;

                _storePrices = prices;
                return true;
            }
            catch (Exception e)
            {
                _log.Debug($"{LogTag} local prices unavailable, using fallbacks: {e.Message}");
                return false;
            }
            finally
            {
                _fetchingStorePrices = false;
            }
        }

        /// <summary>True when <paramref name="item"/> shows at least one store price.</summary>
        public static bool UsesStorePrices(CampaignItem item)
        {
            if (item?.Data == null) return false;
            if (item.Data.ContainsKey(PriceKey) && item.Data.TryGetValue(ProductIdKey, out var sku)
                && !string.IsNullOrEmpty(sku))
            {
                return true;
            }
            foreach (var key in item.Data.Keys)
            {
                if (key.StartsWith(StorePricePrefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// A copy of <paramref name="item"/> whose price keys carry the local price wherever
        /// <paramref name="prices"/> has one. Keys the campaign does not ship are never added,
        /// and SKUs with no local price keep their fallback. Pure: never mutates the stored item.
        /// </summary>
        /// <summary>
        /// The campaign with its <c>i18n</c> overrides for <paramref name="language"/> laid over
        /// <c>data</c>. Matches the exact code first, then the base language (<c>id-ID</c> → <c>id</c>),
        /// ignoring case. The same item when there is nothing to override.
        /// </summary>
        public static CampaignItem ApplyLanguage(CampaignItem item, string language)
        {
            if (item?.I18n == null || string.IsNullOrWhiteSpace(language)) return item;

            var overrides = FindLanguage(item.I18n, language.Trim());
            if (overrides == null || overrides.Count == 0) return item;

            var data = item.Data != null
                ? new Dictionary<string, string>(item.Data)
                : new Dictionary<string, string>();
            foreach (var pair in overrides)
            {
                if (pair.Key != null && pair.Value != null) data[pair.Key] = pair.Value;
            }

            var copy = item.ShallowCopy();
            copy.Data = data;
            return copy;
        }

        private static Dictionary<string, string> FindLanguage(
            Dictionary<string, Dictionary<string, string>> i18n, string language)
        {
            var baseLanguage = language.Split('-', '_')[0];
            Dictionary<string, string> fallback = null;
            foreach (var pair in i18n)
            {
                if (string.Equals(pair.Key, language, StringComparison.OrdinalIgnoreCase)) return pair.Value;
                if (string.Equals(pair.Key, baseLanguage, StringComparison.OrdinalIgnoreCase)) fallback = pair.Value;
            }
            return fallback;
        }

        public static CampaignItem ApplyStorePrices(CampaignItem item, IReadOnlyDictionary<string, string> prices)
        {
            if (item?.Data == null || prices == null) return item;

            Dictionary<string, string> data = null;

            void Override(string key, string sku, string current)
            {
                if (string.IsNullOrEmpty(sku)) return;
                if (!prices.TryGetValue(sku, out var price) || string.IsNullOrEmpty(price)) return;
                if (price == current) return;

                data ??= new Dictionary<string, string>(item.Data);
                data[key] = price;
            }

            foreach (var pair in item.Data)
            {
                if (pair.Key.StartsWith(StorePricePrefix, StringComparison.Ordinal))
                {
                    Override(pair.Key, pair.Key.Substring(StorePricePrefix.Length), pair.Value);
                }
            }
            if (item.Data.TryGetValue(PriceKey, out var singlePrice)
                && item.Data.TryGetValue(ProductIdKey, out var singleSku))
            {
                Override(PriceKey, singleSku, singlePrice);
            }

            if (data == null) return item;

            var copy = item.ShallowCopy();
            copy.Data = data;
            return copy;
        }

        /// <summary>
        /// A copy of <paramref name="item"/> with <c>original_price</c> worked out from its
        /// <c>price</c> and <c>discount_percent</c>, for <c>{{original_price}}</c> in popup text.
        /// Apply it after <see cref="ApplyStorePrices"/> so the full price shares the local
        /// currency. The same item when there is no valid discount or the campaign sends its
        /// own <c>original_price</c>. Pure: never mutates the stored item.
        /// <paramref name="usdSource"/> is the item before local prices, whose USD <c>price</c>
        /// converts a <c>"step"</c> rounding; without it the price is taken as USD.
        /// </summary>
        public static CampaignItem ApplyDiscount(CampaignItem item, CampaignItem usdSource = null)
        {
            var data = item?.Data;
            if (data == null || data.ContainsKey(InboxPromotionCenterRows.OriginalPriceKey)) return item;
            if (!data.TryGetValue(InboxPromotionCenterRows.DiscountPercentKey, out var raw)
                || !int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var percent))
                return item;
            data.TryGetValue(PriceKey, out var price);
            data.TryGetValue(InboxPromotionCenterRows.DiscountRoundingKey, out var rounding);
            data.TryGetValue(InboxPromotionCenterRows.DiscountRoundingStepKey, out var step);
            string usdPrice = null;
            usdSource?.Data?.TryGetValue(PriceKey, out usdPrice);
            var original = InboxPromotionCenterRows.OriginalPriceFor(price, percent, rounding, step, usdPrice);
            if (original == null) return item;

            var copy = item.ShallowCopy();
            copy.Data = new Dictionary<string, string>(data) { [InboxPromotionCenterRows.OriginalPriceKey] = original };
            return copy;
        }

        private async UniTaskVoid RefreshStorePricesAsync(CampaignItem stored)
        {
            try
            {
                if (!UsesStorePrices(stored)) return;
                if (!await PrefetchStorePricesAsync()) return;

                var popup = _ui;
                if (!ReferenceEquals(_shownItem, stored) || popup == null || !popup.IsShowing) return;

                popup.Refresh(RenderItem(stored, _shownPlayerData), _resolver.Config.SchemaVersion);
            }
            catch (Exception e)
            {
                _log.Warning($"{LogTag} local price refresh failed: {e.Message}");
            }
        }

        /// <summary>The stored campaign with the game's values and the known local prices folded in.</summary>
        private CampaignItem RenderItem(CampaignItem stored, IReadOnlyDictionary<string, string> playerData)
        {
            var item = WithStoreSkus(MergePlayerData(ApplyLanguage(stored, _locale?.GetLanguage()), playerData));
            var ownership = OwnershipFor(item);
            return MarkOwnedButtons(
                ApplyOwnership(ApplyDiscount(ApplyStorePrices(item, _storePrices), item), ownership),
                ownership,
                PurchasedLabel());
        }

        /// <summary>
        /// Refreshes the open popup with new per-player values — call it after the game handles
        /// a <c>keep_open</c> deeplink such as a claim, so the card flips to its new state in
        /// place. Keys left out keep the value the popup was last shown or updated with. No-op
        /// when nothing is showing.
        /// </summary>
        public void UpdatePopupData(IReadOnlyDictionary<string, string> playerData)
        {
            try
            {
                var popup = _ui;
                if (_shownItem == null || popup == null || !popup.IsShowing)
                {
                    _log.Debug("UpdatePopupData: no campaign popup is showing");
                    return;
                }

                var combined = new Dictionary<string, string>();
                if (_shownPlayerData != null) foreach (var pair in _shownPlayerData) combined[pair.Key] = pair.Value;
                if (playerData != null) foreach (var pair in playerData) combined[pair.Key] = pair.Value;
                // The game's values keep winning over later progress refreshes.
                if (_shownProgressBacked && playerData != null)
                {
                    foreach (var pair in playerData) _shownGameData[pair.Key] = pair.Value;
                }

                if (!popup.Refresh(RenderItem(_shownItem, combined), _resolver.Config.SchemaVersion))
                {
                    _log.Warning($"UpdatePopupData: campaign '{_shownItem.Id}' could not re-render; kept current content");
                    return;
                }
                _shownPlayerData = combined;
            }
            catch (Exception e)
            {
                _log.Error("UpdatePopupData failed: " + e.Message);
            }
        }

        private CampaignItem MergePlayerData(CampaignItem stored, IReadOnlyDictionary<string, string> playerData) =>
            CampaignPlayerData.Merge(stored, playerData, key =>
                _log.Warning($"{LogTag} campaign '{stored.Id}' does not declare player_data key '{key}' — ignored"));

        /// <summary>
        /// Closes the campaign popup if one is showing — e.g. from inside a deeplink handler
        /// after navigating the player away. No-op when nothing is showing. Fires
        /// <c>live_ops_campaign_dismiss</c> and <see cref="OnCampaignDismissed"/> like the close button.
        /// </summary>
        public void ClosePopup()
        {
            _closingProgrammatically = true;
            try { _ui?.Close(); }
            catch (Exception e) { _log.Error("ClosePopup failed: " + e.Message); }
            finally { _closingProgrammatically = false; }
        }

        // True only while ClosePopup() runs; the popup's close callback fires inside it.
        private bool _closingProgrammatically;

        /// <summary>
        /// Reason for the close in progress. The popup's close callback runs synchronously inside
        /// whichever call closed it, so the dispatcher's CTA reason or ClosePopup's flag is still
        /// set; anything else is the shell's close button, the only other caller of Close().
        /// </summary>
        private string CurrentDismissReason() =>
            _dispatcher.ActiveDismissReason
            ?? (_closingProgrammatically
                ? CampaignActionDispatcher.DismissReasonProgrammatic
                : CampaignActionDispatcher.DismissReasonCloseButton);

        /// <summary>
        /// Composition-root hook: shows the first eligible <c>auto_show</c> campaign once,
        /// right after init. Safe to call more than once — only the first has effect.
        /// </summary>
        public void RunAutoShow() => RunAutoShowAsync().Forget();

        /// <summary>
        /// <see cref="RunAutoShow"/>, awaitable: true when a popup was shown. A daily missions
        /// campaign with no progress to show (tracker down, no saved copy) is skipped for the next
        /// eligible one; when it was skipped only because nobody is logged in yet and nothing else
        /// showed, it is tried again after the first login.
        /// </summary>
        public UniTask<bool> RunAutoShowAsync()
        {
            if (_autoShown) return UniTask.FromResult(false);
            _autoShown = true;
            return AutoShowCoreAsync();
        }

        private async UniTask<bool> AutoShowCoreAsync()
        {
            try
            {
                var waitingForPlayer = false;
                foreach (var item in _resolver.GetActiveCampaigns())
                {
                    if (!item.AutoShow) continue;

                    // Whether a purchase_once / purchase_daily offer was bought is known per player. Before login it
                    // cannot be told, so auto-show stops here and runs again after the first login
                    // (OnAccountChangedAsync): a bought offer must never pop up, even greyed out, and a
                    // lower-priority popup must not take this offer's turn.
                    if ((item.PurchaseOnceForever || item.PurchaseOncePerDay) && IsProgressConfigured && TryProgressCaller() == null)
                    {
                        _autoShowNeedsPlayer = true;
                        return false;
                    }

                    // A bought offer gives way to the next auto_show campaign.
                    if (await IsOwnedAfterCheckAsync(item)) continue;

                    if (!GatesOnProgress(item))
                    {
                        ShowResolved(item, null);
                        return true;
                    }

                    if (TryProgressCaller() == null)
                    {
                        waitingForPlayer = true;
                        continue;
                    }

                    if (await ShowWithProgressAsync(item, null, auto: true)) return true;
                }

                _autoShowNeedsPlayer = waitingForPlayer;
                return false;
            }
            catch (Exception e)
            {
                _log.Warning("RunAutoShow failed: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// Properties shared by impression and dismiss. <c>campaign_id</c> is always present, as
        /// before; <c>engagement_type</c> is added only when the campaign declares one, so
        /// existing queries on these events keep matching.
        /// </summary>
        public static Dictionary<string, IConvertible> CampaignPayload(CampaignItem item)
        {
            var payload = new Dictionary<string, IConvertible> { { "campaign_id", item?.Id ?? string.Empty } };
            if (!string.IsNullOrEmpty(item?.EngagementType)) payload["engagement_type"] = item.EngagementType;
            return payload;
        }

        /// <summary>
        /// <see cref="CampaignPayload"/> plus <c>reason</c> and, when the popup was actually shown,
        /// <c>visible_ms</c>. A popup that never fired onShown sends no duration rather than a 0.
        /// </summary>
        public static Dictionary<string, IConvertible> DismissPayload(
            CampaignItem item, string reason, System.Diagnostics.Stopwatch visibleTimer)
        {
            var payload = CampaignPayload(item);
            if (!string.IsNullOrEmpty(reason)) payload["reason"] = reason;
            if (visibleTimer != null) payload["visible_ms"] = visibleTimer.ElapsedMilliseconds;
            return payload;
        }

        /// <summary><paramref name="payload"/> with <c>source</c> added when the popup was opened from somewhere; unchanged otherwise.</summary>
        public static Dictionary<string, IConvertible> WithSource(Dictionary<string, IConvertible> payload, string source)
        {
            if (!string.IsNullOrEmpty(source)) payload["source"] = source;
            return payload;
        }

        private void SafeInvoke(Action<string> evt, string arg)
        {
            try { evt?.Invoke(arg); }
            catch (Exception e) { _log.Warning("campaign event handler threw: " + e.Message); }
        }
    }
}
