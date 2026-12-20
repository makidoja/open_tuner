using System.Linq;
using System;
using System.Threading;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>A stream a window plays: a name and a URL the player can open.</summary>
    public sealed class StreamEntry
    {
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public StreamEntry() { }
        public StreamEntry(string title, string url) { Title = title ?? ""; Url = (url ?? "").Trim(); }
    }

    /// <summary>
    /// Network streams (v1.8.0): receiver windows that play BATC streams or any URL (RTMP, SRT,
    /// RTSP, HLS, HTTP, UDP, a file). No tuner, so no lock, MER or MODCOD. LockChanged(rx, true)
    /// tells the main window to play the window's URL; a stream that ends is tried again every
    /// StreamReconnectSeconds while it stays assigned.
    /// </summary>
    public sealed class NetworkStreamSource : IReceiverSource
    {
        public event Action<int, ReceiverStatus> StatusChanged;
        public event Action<int, bool> LockChanged;
        /// <summary>A window started or stopped a stream (the browser shows it).</summary>
        public event Action AssignmentsChanged;

        private LinuxSettings _s;
        private readonly string[] _state = Enumerable.Repeat("Idle", LinuxSettings.MaxReceivers).ToArray();
        private readonly string[] _video = new string[LinuxSettings.MaxReceivers], _size = new string[LinuxSettings.MaxReceivers], _audio = new string[LinuxSettings.MaxReceivers];
        private readonly Timer[] _retry = new Timer[LinuxSettings.MaxReceivers];
        private readonly ReceiverStatus[] _status = new ReceiverStatus[LinuxSettings.MaxReceivers];

        public bool Running { get; private set; }
        public bool Live => Running;
        public bool Seen => true;
        public TsPipe[] Pipes { get; } = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(i => new TsPipe()).ToArray();
        public TsStats[] Stats { get; } = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(i => new TsStats()).ToArray();

        public void Bind(LinuxSettings settings) { _s = settings; }

        /// <summary>Saves the settings (tests replace it, so they never touch the real file).</summary>
        public Action SaveSettings;
        private void Save() { if (SaveSettings != null) SaveSettings(); else _s?.Save(); }

        public void Start(LinuxSettings settings)
        {
            _s = settings;
            Running = true;
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                _state[rx] = Assigned(rx) != null ? "Connecting" : "Idle";
                Publish(rx);
                if (rx < _s.ScreenWindows && _s.IsStreamWindow(rx) && Assigned(rx) != null) LockChanged?.Invoke(rx, true);
            }
            Log.Information("Network streams: {N} windows", _s.ScreenWindows);
        }

        public void Stop()
        {
            Running = false;
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++) { CancelRetry(rx); _state[rx] = "Idle"; }
        }

        public void Dispose() { Stop(); }
        public void Tune(int rx, long downlinkKHz, int symbolRate) { }
        public void SetLnbVoltage(int input, int volts) { }
        public ReceiverStatus GetStatus(int rx) { return rx >= 0 && rx < LinuxSettings.MaxReceivers ? _status[rx] : null; }

        public StreamEntry Assigned(int rx)
        {
            var a = _s?.StreamAssigned;
            var e = a != null && rx >= 0 && rx < a.Length ? a[rx] : null;
            return e != null && !string.IsNullOrWhiteSpace(e.Url) ? e : null;
        }

        public string State(int rx) { return rx >= 0 && rx < LinuxSettings.MaxReceivers ? _state[rx] : ""; }

        /// <summary>Play a stream in a window (0 = RX A).</summary>
        public void Play(int rx, StreamEntry entry, bool remember = true)
        {
            if (_s == null || rx < 0 || rx >= LinuxSettings.MaxReceivers || entry == null || string.IsNullOrWhiteSpace(entry.Url)) return;
            CancelRetry(rx);
            _s.StreamAssigned[rx] = new StreamEntry(entry.Title, entry.Url);
            if (remember) AddRecent(entry);
            Save();
            ClearMedia(rx);
            _state[rx] = "Connecting";
            Publish(rx);
            if (Running) { LockChanged?.Invoke(rx, false); LockChanged?.Invoke(rx, true); }
            AssignmentsChanged?.Invoke();
        }

        public void StopWindow(int rx)
        {
            if (_s == null || rx < 0 || rx >= LinuxSettings.MaxReceivers) return;
            CancelRetry(rx);
            _s.StreamAssigned[rx] = null;
            Save();
            ClearMedia(rx);
            _state[rx] = "Idle";
            Publish(rx);
            if (Running) LockChanged?.Invoke(rx, false);
            AssignmentsChanged?.Invoke();
        }

        /// <summary>Main window: the player shows the stream (picture size known).</summary>
        public void MarkPlaying(int rx, string video, string size, string audio)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers || Assigned(rx) == null) return;
            bool changed = _state[rx] != "Playing" || _size[rx] != size || _video[rx] != video;
            _state[rx] = "Playing"; _video[rx] = video; _size[rx] = size; _audio[rx] = audio;
            if (changed) { Publish(rx); AssignmentsChanged?.Invoke(); }
        }

        /// <summary>Main window: the player's stream ended or failed.</summary>
        /// <summary>A web page's stream could not be found (yt-dlp): shown, then retried like a drop.</summary>
        public void Failed(int rx, string reason)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers || Assigned(rx) == null) return;
            Ended(rx);
            if (!string.IsNullOrEmpty(reason))
            {
                _state[rx] = (_retry[rx] != null ? "Offline (" : "Failed (") + reason + ")";
                Publish(rx);
                AssignmentsChanged?.Invoke();
            }
        }

        public void Ended(int rx)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers || Assigned(rx) == null || _retry[rx] != null) return;
            Log.Warning("Network streams: RX {Rx} stream ended ({Url})", rx + 1, Assigned(rx).Url);
            ClearMedia(rx);
            if (Running) LockChanged?.Invoke(rx, false);
            if (!_s.StreamAutoReconnect) { _state[rx] = "Stream ended"; Publish(rx); AssignmentsChanged?.Invoke(); return; }
            _state[rx] = "Offline, retrying in " + _s.StreamReconnectSeconds + " s";
            Publish(rx);
            AssignmentsChanged?.Invoke();
            int r = rx;
            _retry[rx] = new Timer(_ =>
            {
                _retry[r] = null;
                if (!Running || Assigned(r) == null) return;
                _state[r] = "Connecting";
                Publish(r);
                LockChanged?.Invoke(r, true);
            }, null, _s.StreamReconnectSeconds * 1000, Timeout.Infinite);
        }

        private void CancelRetry(int rx)
        {
            try { _retry[rx]?.Dispose(); } catch { }
            _retry[rx] = null;
        }

        private void ClearMedia(int rx) { _video[rx] = _size[rx] = _audio[rx] = ""; }

        public void AddRecent(StreamEntry e)
        {
            _s.StreamRecent.RemoveAll(r => string.Equals(r.Url, e.Url, StringComparison.OrdinalIgnoreCase));
            _s.StreamRecent.Insert(0, new StreamEntry(e.Title, e.Url));
            if (_s.StreamRecent.Count > 15) _s.StreamRecent.RemoveRange(15, _s.StreamRecent.Count - 15);
        }

        public bool IsFavourite(string url) { return _s != null && _s.StreamFavourites.Exists(f => string.Equals(f, url, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>Take a stream off the Recent list (null: clear the list).</summary>
        public void RemoveRecent(string url)
        {
            if (url == null) _s.StreamRecent.Clear();
            else _s.StreamRecent.RemoveAll(r => string.Equals(r.Url, url, StringComparison.OrdinalIgnoreCase));
            Save();
        }

        public void ToggleFavourite(string url)
        {
            if (_s == null) return;
            if (IsFavourite(url)) _s.StreamFavourites.RemoveAll(f => string.Equals(f, url, StringComparison.OrdinalIgnoreCase));
            else _s.StreamFavourites.Add(url);
            Save();
        }

        private void Publish(int rx)
        {
            var e = Assigned(rx);
            var st = new ReceiverStatus
            {
                StreamState = e == null ? "No stream" : _state[rx],
                StreamUrl = e?.Url ?? "",
                Service = e?.Title ?? "",
                Provider = e == null ? "" : e.Url.StartsWith(BatcDirectory.RtmpBase, StringComparison.OrdinalIgnoreCase) ? "BATC stream" : "Network stream",
                VideoType = _video[rx] ?? "",
                AudioType = _audio[rx] ?? "",
                StreamSize = _size[rx] ?? ""
            };
            _status[rx] = st;
            StatusChanged?.Invoke(rx, st);
        }
    }
}
