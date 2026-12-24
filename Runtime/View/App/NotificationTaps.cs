using System;
using System.Collections.Generic;

namespace com.noctuagames.sdk
{
    /// <summary>
    /// Taps on push notifications, held until the game can take them: the SDK is initialized
    /// (<see cref="Open"/>) and the game has subscribed. A tap that launched the app is read
    /// before both, and would otherwise be lost.
    /// </summary>
    public sealed class NotificationTaps
    {
        private readonly ILogger _log = new NoctuaLogger(typeof(NotificationTaps));
        private readonly Queue<NoctuaNotificationPayload> _held = new();
        private Action<NoctuaNotificationPayload> _handler;
        private bool _open;

        /// <summary>Fires once per tap. The first subscriber gets the taps held so far.</summary>
        public event Action<NoctuaNotificationPayload> Tapped
        {
            add
            {
                _handler += value;
                Deliver();
            }
            remove => _handler -= value;
        }

        public void Add(NoctuaNotificationPayload payload)
        {
            _held.Enqueue(payload);
            Deliver();
        }

        /// <summary>The SDK is initialized: the game may now receive taps.</summary>
        public void Open()
        {
            _open = true;
            Deliver();
        }

        private void Deliver()
        {
            while (_open && _handler != null && _held.Count > 0)
            {
                var payload = _held.Dequeue();
                try { _handler.Invoke(payload); }
                catch (Exception e) { _log.Error($"OnNotificationTapped handler threw: {e.Message}"); }
            }
        }
    }
}
