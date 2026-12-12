using System;
using Serilog;

namespace opentuner.MediaPlayers
{
    /// <summary>
    /// Streams and live receivers together: the tuner source and the main form drive a
    /// receiver window's player through this gate. While the window shows a network stream
    /// (StreamMix), the gate is closed: the tuner's Play / Stop / volume calls are remembered
    /// but not passed on, and the stream player uses the real player directly. When the
    /// window goes back to the receiver, the gate opens and the tuner's last wish is applied.
    /// </summary>
    public class GatedPlayer : OTMediaPlayer
    {
        private readonly OTMediaPlayer _inner;
        private readonly int _window;
        private volatile bool _gated;
        private bool _tunerPlaying;
        private int _tunerVolume = -1;

        public GatedPlayer(OTMediaPlayer inner, int window)
        {
            _inner = inner;
            _window = window;
            _inner.onVideoOut += (s, m) => { if (!_gated) onVideoOut?.Invoke(this, m); };
        }

        public OTMediaPlayer Inner => _inner;
        public bool Gated => _gated;

        /// <summary>Close the gate (the window shows a stream) or open it (back to the receiver).</summary>
        public void SetGated(bool gated)
        {
            if (_gated == gated) return;
            _gated = gated;
            if (gated)
            {
                try { if (_tunerPlaying) _inner.Stop(); } catch (Exception ex) { Log.Warning(ex, "Window {Rx}: stopping the receiver picture", _window + 1); }
                return;
            }
            // Back to the receiver: drop the stream and start the receiver picture if it was wanted.
            try { _inner.Stop(); } catch { }
            if (_tunerPlaying)
            {
                try
                {
                    _inner.Play();
                    if (_tunerVolume >= 0) _inner.SetVolume(_tunerVolume);
                }
                catch (Exception ex) { Log.Warning(ex, "Window {Rx}: restarting the receiver picture", _window + 1); }
            }
        }

        public override event EventHandler<MediaStatus> onVideoOut;
        public override int getID() { return _inner.getID(); }
        public override void Initialize(CircularBuffer TSDataQueue) { _inner.Initialize(TSDataQueue); }
        public override void Initialize(CircularBuffer TSDataQueue, int ID) { _inner.Initialize(TSDataQueue, ID); }
        public override void Close() { _inner.Close(); }

        public override void Play()
        {
            _tunerPlaying = true;
            if (!_gated) _inner.Play();
        }

        public override void Stop()
        {
            _tunerPlaying = false;
            if (!_gated) _inner.Stop();
        }

        public override void SnapShot(string FileName) { _inner.SnapShot(FileName); }

        public override void SetVolume(int Volume)
        {
            _tunerVolume = Volume;
            if (!_gated) _inner.SetVolume(Volume);
        }

        public override int GetVolume() { return _inner.GetVolume(); }
        public override string GetName() { return _inner.GetName(); }
        public override bool SupportsUrl => _inner.SupportsUrl;
        public override StreamStats GetStreamStats() { return _inner.GetStreamStats(); }
        public override void PlayUrl(string url) { _inner.PlayUrl(url); }
    }
}
