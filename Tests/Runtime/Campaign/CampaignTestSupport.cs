using System;
using System.Collections.Generic;
using System.Linq;
using com.noctuagames.sdk.LiveOpsCampaign;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tests.Runtime.Campaign
{
    /// <summary>
    /// A real UI Toolkit panel so <c>SendEvent</c> dispatches and <c>resolvedStyle</c> is
    /// computed. Cheap enough for EditMode; call <see cref="Dispose"/> in TearDown.
    /// </summary>
    public sealed class CampaignPanelFixture : IDisposable
    {
        private readonly GameObject _go;
        private readonly PanelSettings _panelSettings;

        public VisualElement Root { get; }

        public CampaignPanelFixture()
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _go = new GameObject("CampaignPanelFixture");
            var doc = _go.AddComponent<UIDocument>();
            doc.panelSettings = _panelSettings;
            Root = doc.rootVisualElement;
        }

        public void Add(VisualElement ve) => Root.Add(ve);

        public void Dispose()
        {
            UnityEngine.Object.DestroyImmediate(_go);
            UnityEngine.Object.DestroyImmediate(_panelSettings);
        }
    }

    /// <summary>In-memory <see cref="IPlayerPrefsStore"/> so the frequency gate is deterministic.</summary>
    public sealed class FakePrefsStore : IPlayerPrefsStore
    {
        private readonly Dictionary<string, string> _s = new Dictionary<string, string>();
        private readonly Dictionary<string, int> _i = new Dictionary<string, int>();

        public string GetString(string key, string fallback) => _s.TryGetValue(key, out var v) ? v : fallback;
        public int GetInt(string key, int fallback) => _i.TryGetValue(key, out var v) ? v : fallback;
        public void SetString(string key, string value) => _s[key] = value;
        public void SetInt(string key, int value) => _i[key] = value;
        public void Save() { }
    }

    /// <summary>Fixed environment for <see cref="CampaignResolver"/> targeting tests.</summary>
    public sealed class FakeEnv : ICampaignEnvironment
    {
        public List<string> Tags = new List<string>();
        public string CountryCode = "ID";
        public string Version = "1.0.0";
        public string Sdk = "0.138.1";
        public DateTime Now = DateTime.UtcNow;

        public IReadOnlyList<string> PlayerTags() => Tags;
        public string Country() => CountryCode;
        public string AppVersion() => Version;
        public string SdkVersion() => Sdk;
        public DateTime UtcNow() => Now;
    }

    /// <summary>Records image requests + pin/unpin calls; never calls back with a texture.</summary>
    public sealed class FakeImageSource : ICampaignImageSource
    {
        public readonly List<string> Requested = new List<string>();
        public readonly List<string> Pinned = new List<string>();
        public readonly List<string> Unpinned = new List<string>();

        public void GetImage(string url, Action<Texture2D> onLoaded)
        {
            Requested.Add(url);
            onLoaded?.Invoke(null);
        }

        public void Pin(IReadOnlyCollection<string> urls)
        {
            if (urls != null) Pinned.AddRange(urls);
        }

        public void Unpin(IReadOnlyCollection<string> urls)
        {
            if (urls != null) Unpinned.AddRange(urls);
        }
    }

    /// <summary>
    /// Records requested font Resources paths and calls back with <see cref="Next"/> (null by
    /// default — the renderer must handle "unknown/failed" gracefully).
    /// </summary>
    public sealed class FakeFontSource
    {
        public readonly List<string> Requested = new List<string>();
        public UnityEngine.TextCore.Text.FontAsset Next;

        public void GetFont(string resourcesPath, Action<UnityEngine.TextCore.Text.FontAsset> onLoaded)
        {
            Requested.Add(resourcesPath);
            onLoaded?.Invoke(Next);
        }
    }

    /// <summary>Captures every action the renderer dispatches.</summary>
    public sealed class RecordingActions
    {
        public readonly List<(CampaignAction action, CampaignItem item)> Calls =
            new List<(CampaignAction, CampaignItem)>();

        public void Dispatch(CampaignAction action, CampaignItem campaign) => Calls.Add((action, campaign));
    }

    /// <summary>Popup and list screens in memory: Show/Close fire the callbacks synchronously, like the real presenters.</summary>
    public sealed class FakeScreens : ICampaignPopupUI
    {
        public Action<CampaignAction, CampaignItem> Dispatch;
        public CampaignItem ShownItem;
        public IReadOnlyList<InboxPromotionCenterRow> Rows;
        public int InboxShows;
        public int InboxRefreshes;

        private Action<CampaignItem> _onShown;
        private Action _onClosed;
        private Action _onFailed;

        /// <summary>Set to make the next popups fail to render.</summary>
        public bool FailRender;
        private Action<InboxPromotionCenterRow, string, int> _onRowTapped;
        private Action _onInboxClosed;

        public bool IsShowing { get; private set; }
        public bool IsInboxShowing { get; private set; }

        public void SetCallbacks(Action<CampaignItem> onShown, Action onClosed, Action onFailed)
        {
            _onShown = onShown;
            _onClosed = onClosed;
            _onFailed = onFailed;
        }

        public void Show(CampaignItem item, int configSchemaVersion)
        {
            if (FailRender)
            {
                _onFailed?.Invoke();
                return;
            }
            ShownItem = item;
            IsShowing = true;
            _onShown?.Invoke(item);
        }

        public bool Refresh(CampaignItem item, int configSchemaVersion) => IsShowing;

        public void SetBusy(bool busy) { }

        public void Close()
        {
            if (!IsShowing)
                return;
            IsShowing = false;
            _onClosed?.Invoke();
        }

        public void ShowInbox(
            IReadOnlyList<InboxPromotionCenterRow> rows,
            Action<InboxPromotionCenterRow, string, int> onRowTapped,
            Action onClosed
        )
        {
            Rows = rows;
            _onRowTapped = onRowTapped;
            _onInboxClosed = onClosed;
            IsInboxShowing = true;
            InboxShows++;
        }

        public void RefreshInbox(IReadOnlyList<InboxPromotionCenterRow> rows)
        {
            Rows = rows;
            InboxRefreshes++;
        }

        public void CloseInbox()
        {
            if (!IsInboxShowing)
                return;
            IsInboxShowing = false;
            _onInboxClosed?.Invoke();
        }

        public void Tap(string campaignId, string tab = "all")
        {
            var row = Rows.First(r => r.CampaignId == campaignId);
            // The same rule the presenter draws with, so position is the SDK's own.
            var inTab = InboxPromotionCenterRows.InTab(Rows, tab).ToList();
            _onRowTapped(row, tab, inTab.IndexOf(row) + 1);
        }
    }

    internal static class CampaignFactory
    {
        public static CampaignNode Node(string type, Dictionary<string, object> props = null,
            CampaignStyleProps style = null, CampaignAction action = null, params CampaignNode[] children)
            => new CampaignNode
            {
                Type = type,
                Props = props,
                Style = style,
                Action = action,
                Children = children != null && children.Length > 0 ? new List<CampaignNode>(children) : null,
            };

        public static CampaignItem Item(string id, string engagementType, CampaignNode view,
            Dictionary<string, string> data = null)
            => new CampaignItem { Id = id, EngagementType = engagementType, View = view, Data = data };
    }
}
