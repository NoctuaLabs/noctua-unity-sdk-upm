using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace com.noctuagames.sdk
{
    public partial class Noctua
    {
        /// <summary>
        /// Get Firebase Installation ID asynchronously using native plugin where supported.
        /// </summary>
        /// <returns>A task that resolves to the Firebase Installation ID or empty string when not available.</returns>
        public static Task<string> GetFirebaseInstallationID()
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<string>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseInstallationID((id) =>
                    {
                        // Normalize null to empty string
                        var safeId = id ?? string.Empty;
                        tcs.TrySetResult(safeId);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(string.Empty);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning("exception: " + ex.Message);

                tcs.TrySetResult(string.Empty);

            }

            return tcs.Task;
        #else
            return Task.FromResult(string.Empty);
        #endif
        }

        /// <summary>
        /// Get Firebase Analytics session ID asynchronously using native plugin where supported.
        /// </summary>
        /// <returns>A task that resolves to the Firebase Analytics session ID or empty string when not available.</returns>
        public static Task<string> GetFirebaseAnalyticsSessionID()
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<string>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseAnalyticsSessionID((id) =>
                    {
                        var safeId = id ?? string.Empty;
                        tcs.TrySetResult(safeId);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(string.Empty);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning("exception: " + ex.Message);

                tcs.TrySetResult(string.Empty);
            }

            return tcs.Task;
        #else
            return Task.FromResult(string.Empty);
        #endif
        }

        /// <summary>
        /// Get the current Firebase Cloud Messaging (FCM) registration token asynchronously.
        /// </summary>
        /// <remarks>
        /// The token is minted once the APNs (iOS) / Firebase registration handshake completes.
        /// Calling this too early after <c>Noctua.InitAsync()</c> may return an empty string —
        /// on iOS the token is available only after the delegate callback
        /// <c>messaging:didReceiveRegistrationToken:</c> fires, which in turn requires the user
        /// to grant notification permission and the APNs device token to be forwarded
        /// (handled automatically by <c>CustomAppController</c>).
        /// Recommended pattern for game code:
        /// <code>
        /// var token = await Noctua.GetFirebaseMessagingToken();
        /// if (string.IsNullOrEmpty(token))
        /// {
        ///     // Retry after a short delay — the APNs handshake usually finishes within
        ///     // a few seconds of the user granting notification permission.
        /// }
        /// </code>
        /// On Android the token is typically available immediately after SDK init.
        /// On Editor / unsupported platforms returns an empty string.
        /// </remarks>
        /// <returns>A task that resolves to the FCM token, or empty string when unavailable.</returns>
        /// <summary>
        /// Fires when a remote push notification arrives (foreground OR background).
        /// The delivered <see cref="NoctuaNotificationPayload"/> exposes parsed
        /// title/body + custom deeplink field + raw JSON. Subscribe once during SDK init.
        /// </summary>
        /// <remarks>
        /// The SDK tracks <c>live_ops_push_notification_received</c> automatically — no subscription needed.
        /// </remarks>
        public static event Action<NoctuaNotificationPayload> OnRemoteNotificationReceived
        {
            add    => _pushHandlers.OnReceived += value;
            remove => _pushHandlers.OnReceived -= value;
        }

        /// <summary>
        /// Fires when the user taps a notification — primary deeplink hook. Inspect
        /// <see cref="NoctuaNotificationPayload.Deeplink"/> or
        /// <see cref="NoctuaNotificationPayload.GetCustomString(string)"/> to read the
        /// game-specific route field and navigate to the matching scene.
        /// </summary>
        /// <remarks>
        /// The SDK tracks <c>live_ops_push_notification_opened</c> automatically — no subscription needed.
        /// A notification of a popup campaign with no deeplink also opens that popup by itself.
        /// A tap that launched the app is kept for the first subscriber, once init completed.
        /// </remarks>
        public static event Action<NoctuaNotificationPayload> OnNotificationTapped
        {
            add    => _pushHandlers.Taps.Tapped += value;
            remove => _pushHandlers.Taps.Tapped -= value;
        }

        /// <summary>
        /// Fires when Firebase Cloud Messaging rotates the FCM registration token
        /// (reinstall, app-data clear, device restore, periodic refresh). Re-register
        /// the new value with your backend push service.
        /// </summary>
        public static event Action<string> OnFirebaseMessagingTokenRefresh
        {
            add    => _pushHandlers.OnTokenRefresh += value;
            remove => _pushHandlers.OnTokenRefresh -= value;
        }

        // Single shared handlers container so we register with the native plugin exactly once
        // regardless of how many managed subscribers attach to the events above.
        private static readonly PushHandlers _pushHandlers = new PushHandlers();

        private class PushHandlers
        {
            private bool _registered;
            private bool _tapRegistered;
            public event Action<NoctuaNotificationPayload> OnReceived;
            public readonly NotificationTaps Taps = new NotificationTaps();
            public event Action<string>                    OnTokenRefresh;

            public PushHandlers()
            {
                // Lazy-register on first subscriber attach via EnsureRegistered() — but we
                // also support the pattern where Noctua.InitAsync() already completed and a
                // subscriber attaches later. Hooking the native side eagerly at construction
                // would force the static field to run before InitAsync — risky — so we defer.
            }

            private void EnsureRegistered()
            {
                if (_registered) return;
                _registered = true;

                try
                {
                    if (Instance.Value?._nativePlugin == null) { _registered = false; return; }

                    Instance.Value._nativePlugin.SetRemoteNotificationReceivedHandler(json =>
                    {
                        var payload = NoctuaNotificationPayload.FromJson(json);
                        Track(NoctuaNotificationPayload.ReceivedEventName, payload);
                        OnReceived?.Invoke(payload);
                    });
                    RegisterTapHandler();
                    Taps.Open();
                    Instance.Value._nativePlugin.SetFirebaseMessagingTokenRefreshHandler(token =>
                        OnTokenRefresh?.Invoke(token ?? string.Empty));
                }
                catch (Exception ex)
                {
                    Instance.Value?._log?.Warning($"PushHandlers registration failed: {ex.Message}");
                    _registered = false;
                }
            }

            /// <summary>Both natives replay a tap that launched the app synchronously, inside this call.</summary>
            public void RegisterTapHandler()
            {
                if (_tapRegistered || Instance.Value?._nativePlugin == null) return;
                _tapRegistered = true;

                Instance.Value._nativePlugin.SetNotificationTappedHandler(json =>
                {
                    var payload = NoctuaNotificationPayload.FromJson(json);
                    Track(NoctuaNotificationPayload.OpenedEventName, payload);
                    OpenCampaign(payload);
                    Taps.Add(payload);
                });
            }

            // Must never stop the game's callback from running.
            private static void OpenCampaign(NoctuaNotificationPayload payload)
            {
                try
                {
                    LiveOps.Campaign.OpenFromNotification(payload.PopupCampaignUid);
                }
                catch (Exception ex)
                {
                    Instance.Value?._log?.Warning($"Failed to open the tapped campaign: {ex.Message}");
                }
            }

            // Built-in backend-only tracking; must never stop the game's callback from running.
            private static void Track(string eventName, NoctuaNotificationPayload payload)
            {
                try
                {
                    Instance.Value?._event?.InternalTrackEvent(eventName, payload.ToTrackingProperties());
                }
                catch (Exception ex)
                {
                    Instance.Value?._log?.Warning($"Failed to track {eventName}: {ex.Message}");
                }
            }

            public static void Poke(PushHandlers self) => self.EnsureRegistered();
        }

        /// <summary>Internal hook — call after InitAsync to register the native push bridges.</summary>
        internal static void RegisterPushHandlers() => PushHandlers.Poke(_pushHandlers);

        /// <summary>
        /// Internal hook — call before campaigns are set up: a notification that launched the app
        /// must be known before auto-show picks another popup.
        /// </summary>
        private static void RegisterNotificationTapHandler(ILogger log)
        {
            try { _pushHandlers.RegisterTapHandler(); }
            catch (Exception e) { log.Warning($"Notification tap handler registration failed: {e.Message}"); }
        }

        // IosPlugin stores a single static callback slot per native call, so two concurrent
        // GetFirebaseMessagingToken() fetches would leave all but the last one hanging.
        private static readonly SemaphoreSlim _fcmTokenRefreshLock = new(1, 1);

        /// <summary>
        /// Records a token pushed by the native refresh callback (iOS) or a manual fetch.
        /// Empty/null means "not available yet", not "revoked" — never clears a good token.
        /// </summary>
        private static void AcceptFcmToken(string token)
        {
            var self = Instance.Value;

            if (string.IsNullOrEmpty(token) || string.Equals(token, self._cachedFcmToken, StringComparison.Ordinal))
            {
                return;
            }

            var isFirst = string.IsNullOrEmpty(self._cachedFcmToken);
            self._cachedFcmToken = token;

            self._log.Info(isFirst ? "FCM token acquired" : "FCM token rotated");
            TrackFcmTokenChangeAsync(token).Forget();

            if (self.ResolveLiveSandbox())
            {
                self._log.Info($"[sandbox] FCM token: {token}");
            }
        }

        private const string FcmTokenHashPrefsKey = "NoctuaFcmTokenHash";

        /// <summary>
        /// Sends <see cref="NoctuaNotificationPayload.TokenUpdatedEventName"/> once per install and
        /// on every real rotation — not on each launch, which re-acquires the same token. Compares
        /// against a persisted hash, so the token itself never touches local storage.
        /// </summary>
        private static async UniTaskVoid TrackFcmTokenChangeAsync(string token)
        {
            try
            {
                // Token fetches resume off the main thread; PlayerPrefs must not.
                await UniTask.SwitchToMainThread();

                var hash = NoctuaNotificationPayload.HashToken(token);
                var change = NoctuaNotificationPayload.TokenChangeKind(
                    PlayerPrefs.GetString(FcmTokenHashPrefsKey, string.Empty), hash);
                if (change == null) return;

                PlayerPrefs.SetString(FcmTokenHashPrefsKey, hash);
                PlayerPrefs.Save();

                Instance.Value?._event?.InternalTrackEvent(
                    NoctuaNotificationPayload.TokenUpdatedEventName,
                    new Dictionary<string, IConvertible> { { "change", change } });
            }
            catch (Exception e)
            {
                Instance.Value?._log?.Warning($"FCM token change tracking failed: {e.Message}");
            }
        }

        /// <summary>
        /// Fetches the current token from the native plugin once and records it via
        /// <see cref="AcceptFcmToken"/>. Concurrent calls are serialized; a failure or an empty
        /// result leaves any previously-cached token intact.
        /// </summary>
        private static async UniTask RefreshFcmTokenAsync()
        {
            await _fcmTokenRefreshLock.WaitAsync();

            try
            {
                AcceptFcmToken(await GetFirebaseMessagingToken());
            }
            catch (Exception e)
            {
                Instance.Value._log.Warning($"FCM token fetch failed: {e.Message}");
            }
            finally
            {
                _fcmTokenRefreshLock.Release();
            }
        }

        /// <summary>
        /// Called after init. The iOS APNs ↔ FCM handshake usually completes within a few seconds
        /// when permission was granted on a previous run; on Android the token is normally ready
        /// immediately. Caps at ~12s so a permanently-unavailable token never becomes a long-lived
        /// background task.
        /// </summary>
        private static async UniTaskVoid FetchAndCacheFcmToken()
        {
            const int initialFetchAttempts = 6;
            const int initialFetchRetryDelayMs = 2000;

            for (var attempt = 1; attempt <= initialFetchAttempts; attempt++)
            {
                await RefreshFcmTokenAsync();

                if (!string.IsNullOrEmpty(Instance.Value._cachedFcmToken))
                {
                    return;
                }

                if (attempt < initialFetchAttempts)
                {
                    await UniTask.Delay(initialFetchRetryDelayMs);
                }
            }

            Instance.Value._log.Warning("FCM token still unavailable after retries — check notification " +
                "permission grant, APNs entitlement, or Firebase Messaging library link. Requests will " +
                "omit X-FCM-TOKEN until a token arrives.");
        }

        /// <summary>
        /// Re-checks the token when the app returns to the foreground. A safety net behind the native
        /// rotation callback, and the only rotation signal on Android with a native SDK older than
        /// 0.37.0 (no <c>setFcmTokenRefreshListener</c>).
        /// </summary>
        private static void OnFcmTokenResume() => RefreshFcmTokenAsync().Forget();

        /// <summary>
        /// The FCM token currently being sent to the Noctua backend on the <c>X-FCM-TOKEN</c>
        /// header of every request, or an empty string when no token has been acquired yet
        /// (on iOS, until the user grants notification permission).
        /// </summary>
        /// <remarks>
        /// This is a cached read and never blocks — unlike <see cref="GetFirebaseMessagingToken"/>,
        /// which round-trips to the native plugin. A non-empty value means the backend is
        /// receiving the token and can target this device with a push.
        /// </remarks>
        public static string RegisteredFcmToken => Instance.Value._cachedFcmToken ?? string.Empty;

        /// <summary>
        /// The Firebase Installation ID currently being sent to the Noctua backend on the
        /// <c>X-FID</c> header of every request, or an empty string when the ID has not been
        /// fetched yet.
        /// </summary>
        /// <remarks>
        /// This is a cached read and never blocks — unlike <see cref="GetFirebaseInstallationID"/>,
        /// which round-trips to the native plugin. The FID is stable across sessions and does not
        /// rotate like the FCM token.
        /// </remarks>
        public static string RegisteredFid => Instance.Value._cachedFid ?? string.Empty;

        public static Task<string> GetFirebaseMessagingToken()
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<string>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseMessagingToken((token) =>
                    {
                        tcs.TrySetResult(token ?? string.Empty);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(string.Empty);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFirebaseMessagingToken exception: {ex.Message}");
                tcs.TrySetResult(string.Empty);
            }

            return tcs.Task;
        #else
            return Task.FromResult(string.Empty);
        #endif
        }

        /// <summary>
        /// Get a string value from Firebase Remote Config asynchronously using native plugin where supported.
        /// </summary>
        /// <param name="key">The Remote Config key to retrieve.</param>
        /// <returns>A task that resolves to the string value or empty string when not available.</returns>
        public static Task<string> GetFirebaseRemoteConfigString(string key)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<string>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseRemoteConfigString(key, (value) =>
                    {
                        var safeValue = value ?? string.Empty;
                        tcs.TrySetResult(safeValue);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(string.Empty);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFirebaseRemoteConfigString exception: {ex.Message}");
                tcs.TrySetResult(string.Empty);
            }

            return tcs.Task;
        #else
            return Task.FromResult(string.Empty);
        #endif
        }

        /// <summary>
        /// Get a boolean value from Firebase Remote Config asynchronously using native plugin where supported.
        /// </summary>
        /// <param name="key">The Remote Config key to retrieve.</param>
        /// <returns>A task that resolves to the boolean value or false when not available.</returns>
        public static Task<bool> GetFirebaseRemoteConfigBoolean(string key)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<bool>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseRemoteConfigBoolean(key, (value) =>
                    {
                        tcs.TrySetResult(value);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(false);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFirebaseRemoteConfigBoolean exception: {ex.Message}");
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        #else
            return Task.FromResult(false);
        #endif
        }

        /// <summary>
        /// Get a double value from Firebase Remote Config asynchronously using native plugin where supported.
        /// </summary>
        /// <param name="key">The Remote Config key to retrieve.</param>
        /// <returns>A task that resolves to the double value or 0.0 when not available.</returns>
        public static Task<double> GetFirebaseRemoteConfigDouble(string key)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<double>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseRemoteConfigDouble(key, (value) =>
                    {
                        tcs.TrySetResult(value);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(0.0);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFirebaseRemoteConfigDouble exception: {ex.Message}");
                tcs.TrySetResult(0.0);
            }

            return tcs.Task;
        #else
            return Task.FromResult(0.0);
        #endif
        }

        /// <summary>
        /// Get a long value from Firebase Remote Config asynchronously using native plugin where supported.
        /// </summary>
        /// <param name="key">The Remote Config key to retrieve.</param>
        /// <returns>A task that resolves to the long value or 0L when not available.</returns>
        public static Task<long> GetFirebaseRemoteConfigLong(string key)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<long>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFirebaseRemoteConfigLong(key, (value) =>
                    {
                        tcs.TrySetResult(value);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(0L);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFirebaseRemoteConfigLong exception: {ex.Message}");
                tcs.TrySetResult(0L);
            }

            return tcs.Task;
        #else
            return Task.FromResult(0L);
        #endif
        }

        /// <summary>
        /// Subscribes the device to a Firebase Cloud Messaging (FCM) topic.
        /// </summary>
        /// <param name="topic">The FCM topic name.</param>
        /// <returns>A task that resolves to true on success, false on failure or when not supported.</returns>
        public static Task<bool> SubscribeToFcmTopic(string topic)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<bool>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.SubscribeToFcmTopic(topic, (success) =>
                    {
                        tcs.TrySetResult(success);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(false);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"SubscribeToFcmTopic exception: {ex.Message}");
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        #else
            return Task.FromResult(false);
        #endif
        }

        /// <summary>
        /// Unsubscribes the device from a Firebase Cloud Messaging (FCM) topic.
        /// </summary>
        /// <param name="topic">The FCM topic name.</param>
        /// <returns>A task that resolves to true on success, false on failure or when not supported.</returns>
        public static Task<bool> UnsubscribeFromFcmTopic(string topic)
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<bool>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.UnsubscribeFromFcmTopic(topic, (success) =>
                    {
                        tcs.TrySetResult(success);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(false);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"UnsubscribeFromFcmTopic exception: {ex.Message}");
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        #else
            return Task.FromResult(false);
        #endif
        }

        /// <summary>
        /// Retrieves the current Firebase Cloud Messaging (FCM) registration token.
        /// </summary>
        /// <returns>A task that resolves to the FCM token string, or empty when not available.</returns>
        public static Task<string> GetFcmToken()
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<string>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.GetFcmToken((token) =>
                    {
                        tcs.TrySetResult(token ?? string.Empty);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(string.Empty);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"GetFcmToken exception: {ex.Message}");
                tcs.TrySetResult(string.Empty);
            }

            return tcs.Task;
        #else
            return Task.FromResult(string.Empty);
        #endif
        }

        /// <summary>
        /// Deletes the current Firebase Cloud Messaging (FCM) registration token.
        /// </summary>
        /// <returns>A task that resolves to true on success, false on failure or when not supported.</returns>
        public static Task<bool> DeleteFcmToken()
        {
        #if UNITY_ANDROID || UNITY_IOS
            var tcs = new TaskCompletionSource<bool>();

            try
            {
                if (Instance.Value._nativePlugin != null)
                {
                    Instance.Value._nativePlugin.DeleteFcmToken((success) =>
                    {
                        tcs.TrySetResult(success);
                    });
                }
                else
                {
                    Instance.Value._log.Warning("Native plugin is null");
                    tcs.TrySetResult(false);
                }
            }
            catch (Exception ex)
            {
                Instance.Value._log.Warning($"DeleteFcmToken exception: {ex.Message}");
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        #else
            return Task.FromResult(false);
        #endif
        }

        private const string SubscribedFcmTopicsPrefsKey = "NoctuaSubscribedFcmTopics";

        // IosPlugin uses a single static callback slot per Subscribe/UnsubscribeFromFcmTopic call,
        // so concurrent awaits would race and overwrite each other's pending callback — same
        // hazard as the FCM token / Firebase ID single-callback pitfall. Serialize the whole sync.
        private static readonly SemaphoreSlim _fcmTopicsSyncLock = new(1, 1);

        /// <summary>
        /// Diffs <paramref name="topics"/> against the last-persisted subscribed-topic set,
        /// subscribes to newly-added topics, and unsubscribes from topics no longer present.
        /// Intended to be called (fire-and-forget) after every successful <c>InitAsync()</c> with
        /// the merged <c>noctua.playerRemoteConfigs.tags</c> config — each tag maps 1:1 onto an
        /// FCM topic.
        /// </summary>
        /// <param name="topics">
        /// <c>null</c> means neither the local config nor the server supplied a list — a no-op that
        /// leaves existing subscriptions untouched. An empty list explicitly means "subscribe to
        /// nothing", unsubscribing from everything previously tracked.
        /// </param>
        /// <remarks>
        /// Runs in offline mode too. The caller passes the merged config, where the offline init
        /// stub cannot contribute a tag list — it leaves <c>PlayerRemoteConfigs</c> null, so the
        /// override is skipped and the local <c>noctuagg.json</c> defaults survive. A stub response
        /// can therefore never drive an unsubscribe; only a real local or server list can.
        /// Individual subscribe/unsubscribe calls that fail while offline are retried on the next
        /// init, since the persisted set only advances on success.
        /// </remarks>
        internal static async UniTask SyncFcmTopicsAsync(List<string> topics)
        {
            if (topics == null)
            {
                return;
            }

            await _fcmTopicsSyncLock.WaitAsync();

            try
            {
                var desired = new HashSet<string>(
                    topics.Where(t => !string.IsNullOrWhiteSpace(t)),
                    StringComparer.Ordinal);

                var stored = LoadStoredFcmTopics();

                var toSubscribe = desired.Except(stored).ToList();
                var toUnsubscribe = stored.Except(desired).ToList();

                if (toSubscribe.Count == 0 && toUnsubscribe.Count == 0)
                {
                    return;
                }

                // Sequential, not parallel — see the lock's comment on iOS static callback slots.
                foreach (var topic in toSubscribe)
                {
                    if (await SubscribeToFcmTopicWithTimeout(topic))
                    {
                        stored.Add(topic);
                        SaveStoredFcmTopics(stored);
                    }
                }

                foreach (var topic in toUnsubscribe)
                {
                    if (await UnsubscribeFromFcmTopicWithTimeout(topic))
                    {
                        stored.Remove(topic);
                        SaveStoredFcmTopics(stored);
                    }
                }
            }
            finally
            {
                _fcmTopicsSyncLock.Release();
            }
        }

        private static async UniTask<bool> SubscribeToFcmTopicWithTimeout(string topic)
        {
            try
            {
                var task = SubscribeToFcmTopic(topic);
                var winner = await Task.WhenAny(task, Task.Delay(5000));
                if (winner != task)
                {
                    Instance.Value._log.Warning($"SubscribeToFcmTopic('{topic}') timed out after 5s");
                    return false;
                }

                var ok = task.Result;
                if (!ok)
                {
                    Instance.Value._log.Warning($"SubscribeToFcmTopic('{topic}') returned false");
                }

                return ok;
            }
            catch (Exception e)
            {
                Instance.Value._log.Warning($"SubscribeToFcmTopic('{topic}') failed: {e.Message}");
                return false;
            }
        }

        private static async UniTask<bool> UnsubscribeFromFcmTopicWithTimeout(string topic)
        {
            try
            {
                var task = UnsubscribeFromFcmTopic(topic);
                var winner = await Task.WhenAny(task, Task.Delay(5000));
                if (winner != task)
                {
                    Instance.Value._log.Warning($"UnsubscribeFromFcmTopic('{topic}') timed out after 5s");
                    return false;
                }

                var ok = task.Result;
                if (!ok)
                {
                    Instance.Value._log.Warning($"UnsubscribeFromFcmTopic('{topic}') returned false");
                }

                return ok;
            }
            catch (Exception e)
            {
                Instance.Value._log.Warning($"UnsubscribeFromFcmTopic('{topic}') failed: {e.Message}");
                return false;
            }
        }

        private static HashSet<string> LoadStoredFcmTopics()
        {
            var json = PlayerPrefs.GetString(SubscribedFcmTopicsPrefsKey, "");
            if (string.IsNullOrEmpty(json))
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            try
            {
                var list = JsonConvert.DeserializeObject<List<string>>(json);
                return new HashSet<string>(list ?? new List<string>(), StringComparer.Ordinal);
            }
            catch (Exception e)
            {
                Instance.Value._log.Warning($"Failed to parse stored FCM topics, resetting: {e.Message}");
                return new HashSet<string>(StringComparer.Ordinal);
            }
        }

        private static void SaveStoredFcmTopics(HashSet<string> topics)
        {
            PlayerPrefs.SetString(SubscribedFcmTopicsPrefsKey, JsonConvert.SerializeObject(topics.ToList()));
            PlayerPrefs.Save();
        }
    }
}
