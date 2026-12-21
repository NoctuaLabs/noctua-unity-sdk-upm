using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using com.noctuagames.sdk.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace com.noctuagames.sdk.LiveOpsCampaign
{
    /// <summary>
    /// The Inbox Promotion Center screen: a header, tabs (All / Offers / Events / Rewards, empty
    /// ones hidden) and one row per campaign. Draws the rows it is given; what they say and what
    /// a tap does is decided by <see cref="NoctuaLiveOpsCampaign"/>.
    /// </summary>
    public class InboxPromotionCenterPresenter : Presenter<object>
    {
        public const string TabAll = InboxPromotionCenterRow.TabAll;

        private const string TabOnClass = "ipc-tab--on";
        private const string EmptyOnClass = "ipc-empty--on";

        // Thumbnails are 96pt wide; ask for a tier that stays sharp on a 2x screen.
        private const int ThumbnailPixelWidth = 192;


        private readonly ILogger _log = new NoctuaLogger(typeof(InboxPromotionCenterPresenter));

        private VisualElement _tabs;
        private ScrollView _list;
        private VisualElement _empty;
        private bool _bound;

        private ICampaignImageSource _images;
        private IReadOnlyList<InboxPromotionCenterRow> _rows =
            Array.Empty<InboxPromotionCenterRow>();
        private string _tab = TabAll;
        private Action<InboxPromotionCenterRow, string, int> _onRowTapped;
        private Action _onClosed;

        public bool IsShowing { get; private set; }

        protected override void Attach() { }

        protected override void Detach() { }

        protected override void Update() { }

        private void Start() => EnsureBound();

        public void Configure(ICampaignImageSource images) => _images = images;

        public void Show(
            IReadOnlyList<InboxPromotionCenterRow> rows,
            Action<InboxPromotionCenterRow, string, int> onRowTapped,
            Action onClosed
        )
        {
            EnsureBound();
            _onRowTapped = onRowTapped;
            _onClosed = onClosed;
            _tab = TabAll;
            IsShowing = true;
            Visible = true;
            Refresh(rows);
        }

        public void Refresh(IReadOnlyList<InboxPromotionCenterRow> rows)
        {
            if (!IsShowing)
                return;
            _rows = rows ?? Array.Empty<InboxPromotionCenterRow>();
            try
            {
                _tab = InboxPromotionCenterRows.TabToKeep(_rows, _tab);
                DrawTabs();
                DrawRows();
            }
            catch (Exception e)
            {
                _log.Warning($"drawing the Inbox Promotion Center failed: {e.Message}");
            }
        }

        public void Close()
        {
            if (!IsShowing)
                return;
            IsShowing = false;
            Visible = false;
            _list?.Clear();

            var onClosed = _onClosed;
            _onClosed = null;
            _onRowTapped = null;
            try
            {
                onClosed?.Invoke();
            }
            catch (Exception e)
            {
                _log.Warning($"inbox close callback threw: {e.Message}");
            }
        }

        // Bound synchronously: the UI host calls Show() on the frame it activates this GameObject.
        private void EnsureBound()
        {
            if (_bound || View == null)
                return;
            _bound = true;

            _tabs = View.Q<VisualElement>("Tabs");
            _list = View.Q<ScrollView>("List");
            _empty = View.Q<VisualElement>("Empty");

            SetText("Title", LocaleTextKey.InboxPromotionCenterTitle);
            SetText("Subtitle", LocaleTextKey.InboxPromotionCenterSubtitle);
            SetText("EmptyTitle", LocaleTextKey.InboxPromotionCenterEmpty);
            SetText("EmptyHint", LocaleTextKey.InboxPromotionCenterEmptyHint);

            // Landscape panels are only 360 units tall (ScreenRotationMonitor): a compact
            // header leaves room for the rows. Follows the panel, so rotating mid-visit works.
            var root = View.Q<VisualElement>("Root");
            var dialog = View.Q<VisualElement>("Dialog");
            root?.RegisterCallback<GeometryChangedEvent>(e =>
                dialog?.EnableInClassList("ipc-dialog--landscape", e.newRect.width > e.newRect.height));

            var close = View.Q<Button>("CloseButton");
            if (close != null)
                close.clicked += Close;
            Visible = false;
        }

        private void SetText(string name, LocaleTextKey key)
        {
            var label = View.Q<Label>(name);
            if (label != null)
                label.text = Label(key);
        }

        private string Label(LocaleTextKey key) =>
            Locale != null ? Locale.GetTranslation(key) : key.ToString();

        // ---- tabs ----------------------------------------------------------------

        private void DrawTabs()
        {
            if (_tabs == null)
                return;
            _tabs.Clear();

            var shown = 0;
            foreach (var tab in InboxPromotionCenterRows.TabsWithRows(_rows))
            {
                var button = new Button(() => SelectTab(tab)) { text = Label(TabLabel(tab)) };
                button.AddToClassList("ipc-tab");
                if (tab == _tab)
                    button.AddToClassList(TabOnClass);
                _tabs.Add(button);
                shown++;
            }

            // "All" alone says nothing: hide the bar when every row is in one category.
            _tabs.style.display = shown > 2 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static LocaleTextKey TabLabel(string tab) =>
            tab switch
            {
                InboxPromotionCenterRow.TabOffers => LocaleTextKey.InboxPromotionCenterTabOffers,
                InboxPromotionCenterRow.TabEvents => LocaleTextKey.InboxPromotionCenterTabEvents,
                InboxPromotionCenterRow.TabRewards => LocaleTextKey.InboxPromotionCenterTabRewards,
                _ => LocaleTextKey.InboxPromotionCenterTabAll,
            };

        private void SelectTab(string tab)
        {
            if (tab == _tab)
                return;
            _tab = tab;
            DrawTabs();
            DrawRows();
        }

        // ---- rows ----------------------------------------------------------------

        private void DrawRows()
        {
            if (_list == null)
                return;
            _list.Clear();

            var rows = InboxPromotionCenterRows.InTab(_rows, _tab);
            for (var i = 0; i < rows.Count; i++)
                _list.Add(BuildRow(rows[i], i + 1));
            var position = rows.Count;

            if (_empty != null)
            {
                _empty.EnableInClassList(EmptyOnClass, position == 0);
                _list.style.display = position == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        private VisualElement BuildRow(InboxPromotionCenterRow row, int position)
        {
            var element = new VisualElement();
            element.AddToClassList("ipc-row");
            var tab = _tab;
            element.RegisterCallback<ClickEvent>(_ => Tap(row, tab, position));

            element.Add(BuildThumbnail(row));

            var info = new VisualElement();
            info.AddToClassList("ipc-info");
            var heading = new VisualElement();
            heading.AddToClassList("ipc-heading");
            heading.Add(TextLabel(row.Title, "ipc-name"));
            if (!string.IsNullOrEmpty(row.Discount))
                heading.Add(TextLabel(row.Discount, "ipc-discount"));
            info.Add(heading);
            var desc = TextLabel(Description(row), "ipc-desc");
            desc.enableRichText = true;
            info.Add(desc);
            // Under the text, not beside it, so the title keeps the row's width.
            if (!string.IsNullOrEmpty(row.Pill))
                info.Add(TextLabel(row.Pill, "ipc-pill"));
            element.Add(info);

            var chevron = new VisualElement();
            chevron.AddToClassList("ipc-chevron");
            element.Add(chevron);
            return element;
        }

        private void Tap(InboxPromotionCenterRow row, string tab, int position)
        {
            try
            {
                _onRowTapped?.Invoke(row, tab, position);
            }
            catch (Exception e)
            {
                _log.Warning($"inbox row tap threw: {e.Message}");
            }
        }

        /// <summary>The subtitle, or the price line with the full price (from the discount) struck through. Admin text never reaches the rich-text parser.</summary>
        private static string Description(InboxPromotionCenterRow row)
        {
            if (!string.IsNullOrEmpty(row.Subtitle))
                return PlainText(row.Subtitle);
            if (string.IsNullOrEmpty(row.Price))
                return string.Empty;

            var line = "<color=#E5E7EB><b>" + PlainText(row.Price) + "</b></color>";
            if (!string.IsNullOrEmpty(row.OriginalPrice) && row.OriginalPrice != row.Price)
                line += "  <s>" + PlainText(row.OriginalPrice) + "</s>";
            return line;
        }

        /// <summary>
        /// <paramref name="text"/> wrapped so the rich-text parser shows it as typed. Every
        /// closing noparse tag inside is removed, in any case and with any attributes, until none is left: removing it
        /// once would let "&lt;/no&lt;/noparse&gt;parse&gt;" rebuild one and switch markup back on.
        /// </summary>
        public static string PlainText(string text)
        {
            var inner = text ?? string.Empty;
            while (NoparseEnd.IsMatch(inner))
                inner = NoparseEnd.Replace(inner, string.Empty);
            return "<noparse>" + inner + "</noparse>";
        }

        private static readonly Regex NoparseEnd = new Regex(
            @"<\s*/\s*noparse\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static Label TextLabel(string text, string className)
        {
            var label = new Label(text ?? string.Empty) { enableRichText = false };
            label.AddToClassList(className);
            return label;
        }

        private VisualElement BuildThumbnail(InboxPromotionCenterRow row)
        {
            var thumb = new VisualElement();
            thumb.AddToClassList("ipc-thumb");
            thumb.AddToClassList("ipc-thumb--" + row.Tab);

            var url = PickTier(row.Image);
            if (url == null || _images == null)
            {
                thumb.Add(TextLabel(CategoryGlyph(row.Tab), "ipc-thumb-icon"));
            }
            else
            {
                _images.GetImage(url, texture =>
                {
                    if (texture == null)
                    {
                        thumb.Add(TextLabel(CategoryGlyph(row.Tab), "ipc-thumb-icon"));
                        return;
                    }
                    thumb.style.backgroundImage = new StyleBackground(texture);
                });
            }

            if (row.IsNew)
            {
                var dot = new VisualElement();
                dot.AddToClassList("ipc-dot");
                thumb.Add(dot);
            }
            return thumb;
        }

        private static string CategoryGlyph(string tab) =>
            tab switch
            {
                InboxPromotionCenterRow.TabOffers => "$",
                InboxPromotionCenterRow.TabRewards => "+",
                _ => "!",
            };

        /// <summary>The smallest tier at least <see cref="ThumbnailPixelWidth"/> wide, else the largest.</summary>
        private static string PickTier(List<CampaignImageSrc> tiers)
        {
            if (tiers == null || tiers.Count == 0)
                return null;
            CampaignImageSrc best = null;
            CampaignImageSrc largest = null;
            foreach (var t in tiers)
            {
                if (largest == null || t.Width > largest.Width)
                    largest = t;
                if (t.Width >= ThumbnailPixelWidth && (best == null || t.Width < best.Width))
                    best = t;
            }
            return (best ?? largest)?.Url;
        }
    }
}
