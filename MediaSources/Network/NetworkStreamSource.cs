using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using opentuner.MediaPlayers;
using opentuner.Utilities;
using Serilog;

namespace opentuner.MediaSources.Network
{
    public class NetworkStreamSettings
    {
        public int Version = 1;
        public int Windows = 4;                    // 1, 2, 4 or 8 windows
        public int CachingMs = 1500;               // network buffer
        public bool AutoReconnect = true;
        public int ReconnectSeconds = 10;
        public bool LiveOnly = true;               // stream browser filter
        public string GroupFilter = "All";         // All, Repeater, Member, Event, Favourites, Recent
        public List<string> Favourites = new List<string>();      // URLs
        public List<StreamEntry> Recent = new List<StreamEntry>();
        public StreamEntry[] Assigned = new StreamEntry[GlobalDefines.MaxReceivers];       // what each window plays (restored at connect)
        public int[] Volume = System.Linq.Enumerable.Repeat(50, GlobalDefines.MaxReceivers).ToArray();
        public bool[] Muted = new bool[GlobalDefines.MaxReceivers];
        public int ExtraWindows = 0;               // with a tuner: stream windows beside the receivers (0 to 2)
        public bool[] Override = new bool[GlobalDefines.MaxReceivers];      // with a tuner: receiver windows showing a stream instead
    }

    public class StreamEntry
    {
        public string Title = "";
        public string Url = "";
        public StreamEntry() { }
        public StreamEntry(string title, string url) { Title = title ?? ""; Url = url ?? ""; }
    }

    /// <summary>
    /// Network streams (v1.8.0): receiver windows that play BATC streams or any URL the player
    /// can open (RTMP, SRT, RTSP, HLS, HTTP, UDP, a file). No tuner: there is no lock, MER or
    /// MODCOD to show, only the stream itself. A stream that ends is reconnected every
    /// ReconnectSeconds while it stays assigned.
    /// </summary>
    public class NetworkStreamSource : OTSource
    {
        private readonly SettingsManager<NetworkStreamSettings> _settingsManager = new SettingsManager<NetworkStreamSettings>("networkstream_settings");
        private NetworkStreamSettings _settings;
        private List<OTMediaPlayer> _players = new List<OTMediaPlayer>();
        private readonly CircularBuffer[] _emptyQueues = new CircularBuffer[GlobalDefines.MaxReceivers];
        private readonly string[] _state = new string[GlobalDefines.MaxReceivers];
        private readonly MediaStatus[] _media = new MediaStatus[GlobalDefines.MaxReceivers];
        private readonly long[] _startedAt = new long[GlobalDefines.MaxReceivers];
        private readonly System.Threading.Timer[] _retry = new System.Threading.Timer[GlobalDefines.MaxReceivers];
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private bool _connected;

        public override event SourceDataChange OnSourceData;
        /// <summary>A window started or stopped a stream (the browser shows it).</summary>
        public event Action AssignmentsChanged;

        public static NetworkStreamSource Current { get; private set; }

        public NetworkStreamSource()
        {
            _settings = _settingsManager.LoadSettings(new NetworkStreamSettings());
            Normalise();
            // Each run starts with no streams chosen: the ones from last time are not wanted at the next
            // start (favourites and recent stay). Cleared here, at start, so a crash clears them too.
            bool any = false;
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++)
            {
                if (_settings.Assigned[i] != null || _settings.Override[i]) any = true;
                _settings.Assigned[i] = null;
                _settings.Override[i] = false;
            }
            if (any) { try { _settingsManager.SaveSettings(_settings); } catch { } Log.Information("Network streams: last run's streams cleared"); }
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) _emptyQueues[i] = new CircularBuffer(4096);
        }

        private static T[] Grow<T>(T[] a, T fill)
        {
            if (a != null && a.Length == GlobalDefines.MaxReceivers) return a;
            var r = new T[GlobalDefines.MaxReceivers];
            for (int i = 0; i < r.Length; i++) r[i] = a != null && i < a.Length ? a[i] : fill;
            return r;
        }

        private void Normalise()
        {
            if (_settings.Windows != 1 && _settings.Windows != 2 && _settings.Windows != 8) _settings.Windows = 4;
            // One per window for all 8 (A-H): saved 4 are kept, the rest added.
            _settings.Assigned = Grow(_settings.Assigned, null);
            _settings.Volume = Grow(_settings.Volume, 50);
            _settings.Muted = Grow(_settings.Muted, false);
            _settings.Override = Grow(_settings.Override, false);
            _settings.ExtraWindows = Math.Max(0, Math.Min(2, _settings.ExtraWindows));
            if (_settings.Favourites == null) _settings.Favourites = new List<string>();
            if (_settings.Recent == null) _settings.Recent = new List<StreamEntry>();
            _settings.CachingMs = Math.Max(200, Math.Min(20000, _settings.CachingMs));
            _settings.ReconnectSeconds = Math.Max(3, Math.Min(300, _settings.ReconnectSeconds));
        }

        public NetworkStreamSettings Settings => _settings;
        public void SaveSettings() { try { _settingsManager.SaveSettings(_settings); } catch (Exception ex) { Log.Warning(ex, "Network streams: saving settings"); } }

        public override string GetName() { return "Network streams (BATC, URL)"; }
        public override string GetDeviceName() { return "Network streams"; }
        public override string GetDescription()
        {
            return "Watch BATC streams or any network stream (RTMP, SRT, RTSP, HLS, HTTP, UDP)" + Environment.NewLine +
                   "in the receiver windows. No tuner needed." + Environment.NewLine + Environment.NewLine +
                   "Use the VLC or MPV player. Open the stream browser from Source settings.";
        }
        public override string GetMoreInfoLink() { return "https://batc.org.uk/live/"; }
        public override bool DeviceConnected => _connected;

        public override int Initialize(VideoChangeCallback VideoChangeCB, Control Parent)
        {
            _connected = true;
            Current = this;
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) _state[i] = "Idle";
            Log.Information("Network streams: {N} windows", _settings.Windows);
            return _settings.Windows;
        }

        public override int GetVideoSourceCount() { return _settings.Windows; }

        private System.Threading.Timer _statsTimer;

        public override void ConfigureVideoPlayers(List<OTMediaPlayer> MediaPlayers)
        {
            _players = MediaPlayers ?? new List<OTMediaPlayer>();
            // Once a second: the playing streams' figures for TS Info.
            if (_statsTimer == null)
                _statsTimer = new System.Threading.Timer(_ =>
                {
                    for (int i = 0; i < GlobalDefines.MaxReceivers; i++)
                    {
                        if (_overlay != null && !_overlay(i)) continue;
                        if (_state[i] == "Playing") Publish(i);
                    }
                }, null, 1000, 1000);
            for (int i = 0; i < _players.Count; i++)
            {
                int rx = i;
                _players[i].UrlCachingMs = _settings.CachingMs;
                _players[i].UrlEnded += (s, e) => OnUrlEnded(rx);
                _players[i].onVideoOut += (s, m) => { _media[rx] = m; Publish(rx); };
            }
            // Restore what each window played last time, once the windows are up.
            var overlay = _overlay;
            new System.Threading.Timer(_ =>
            {
                for (int i = 0; i < _players.Count && i < GlobalDefines.MaxReceivers; i++)
                {
                    if (overlay != null && !overlay(i)) continue;      // a receiver window: the tuner's
                    if (_settings.Assigned[i] != null && !string.IsNullOrWhiteSpace(_settings.Assigned[i].Url))
                        Play(i, _settings.Assigned[i], false);
                    else Publish(i);
                }
            }, null, 1500, Timeout.Infinite);
        }

        // ---- streams beside a tuner (StreamMix): this source plays only the stream windows
        private Func<int, bool> _overlay;
        public bool OverlayActive => _overlay != null;

        public void AttachOverlay(List<OTMediaPlayer> players, Func<int, bool> isStreamWindow)
        {
            _overlay = isStreamWindow;
            _connected = true;
            Current = this;
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) { CancelRetry(i); _state[i] = "Idle"; }
            ConfigureVideoPlayers(players);
        }

        public void DetachOverlay()
        {
            if (_overlay == null) return;
            _overlay = null;
            _connected = false;
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) { CancelRetry(i); _state[i] = "Idle"; }
            _players = new List<OTMediaPlayer>();
            SaveSettings();
        }

        /// <summary>Play a stream in a receiver window (0 = RX A).</summary>
        private readonly int[] _webGen = new int[GlobalDefines.MaxReceivers];

        public string Play(int rx, StreamEntry entry, bool remember = true)
        {
            if (rx < 0 || rx >= _players.Count || entry == null || string.IsNullOrWhiteSpace(entry.Url)) return "No such window";
            OTMediaPlayer player = _players[rx];
            if (!player.SupportsUrl)
            {
                _state[rx] = "Player can't play streams";
                Publish(rx);
                return player.GetName() + " can't play network streams: choose VLC or MPV in Settings.";
            }
            CancelRetry(rx);
            _settings.Assigned[rx] = new StreamEntry(entry.Title, entry.Url.Trim());
            if (remember) AddRecent(entry);
            SaveSettings();
            _media[rx] = null;
            _state[rx] = "Connecting";
            _startedAt[rx] = Clock.ElapsedMilliseconds;
            int gen = ++_webGen[rx];
            string url = entry.Url.Trim();
            if (WebStream.IsWebPage(url))
            {
                // YouTube / Twitch page: yt-dlp finds the stream address first (a few seconds).
                _state[rx] = "Finding the stream (yt-dlp)";
                Publish(rx);
                AssignmentsChanged?.Invoke();
                System.Threading.Tasks.Task.Run(() =>
                {
                    string error;
                    string direct = WebStream.Resolve(url, out error);
                    if (gen != _webGen[rx] || _settings.Assigned[rx] == null || _settings.Assigned[rx].Url != url) return;
                    if (direct == null)
                    {
                        _state[rx] = "Failed: " + error;
                        Publish(rx);
                        ScheduleRetry(rx);
                        AssignmentsChanged?.Invoke();
                        return;
                    }
                    try
                    {
                        player.PlayUrl(direct);
                        player.SetVolume(_settings.Muted[rx] ? 0 : _settings.Volume[rx]);
                        _state[rx] = "Playing";
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Network streams: RX {Rx} could not play {Url}", rx + 1, url);
                        _state[rx] = "Failed: " + ex.Message;
                        ScheduleRetry(rx);
                    }
                    Publish(rx);
                    AssignmentsChanged?.Invoke();
                });
                return null;
            }
            Publish(rx);
            try
            {
                player.PlayUrl(url);
                player.SetVolume(_settings.Muted[rx] ? 0 : _settings.Volume[rx]);
                _state[rx] = "Playing";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Network streams: RX {Rx} could not play {Url}", rx + 1, entry.Url);
                _state[rx] = "Failed: " + ex.Message;
                ScheduleRetry(rx);
            }
            Publish(rx);
            AssignmentsChanged?.Invoke();
            return null;
        }

        /// <summary>Not connected yet: remember what a window plays; it starts at CONNECT.</summary>
        public void Assign(int rx, StreamEntry entry)
        {
            if (rx < 0 || rx >= GlobalDefines.MaxReceivers || entry == null || string.IsNullOrWhiteSpace(entry.Url)) return;
            _settings.Assigned[rx] = new StreamEntry(entry.Title, entry.Url.Trim());
            AddRecent(entry);
            SaveSettings();
            AssignmentsChanged?.Invoke();
        }

        public void StopWindow(int rx)
        {
            if (rx < 0 || rx >= GlobalDefines.MaxReceivers) return;
            CancelRetry(rx);
            _settings.Assigned[rx] = null;
            SaveSettings();
            _state[rx] = "Idle";
            _media[rx] = null;
            try { if (rx < _players.Count) _players[rx].Stop(); } catch (Exception ex) { Log.Warning(ex, "Network streams: stop RX {Rx}", rx + 1); }
            Publish(rx);
            AssignmentsChanged?.Invoke();
        }

        public StreamEntry Assigned(int rx) { return rx >= 0 && rx < GlobalDefines.MaxReceivers ? _settings.Assigned[rx] : null; }
        public string State(int rx) { return rx >= 0 && rx < GlobalDefines.MaxReceivers ? _state[rx] : ""; }

        private void OnUrlEnded(int rx)
        {
            // Ignore the end of the previous stream while a new one starts.
            if (Clock.ElapsedMilliseconds - _startedAt[rx] < 3000) return;
            if (_settings.Assigned[rx] == null) return;
            Log.Warning("Network streams: RX {Rx} stream ended ({Url})", rx + 1, _settings.Assigned[rx].Url);
            _media[rx] = null;
            ScheduleRetry(rx);
        }

        private void ScheduleRetry(int rx)
        {
            if (!_settings.AutoReconnect || _settings.Assigned[rx] == null) { _state[rx] = "Stream ended"; Publish(rx); return; }
            _state[rx] = "Offline, retrying in " + _settings.ReconnectSeconds + " s";
            Publish(rx);
            CancelRetry(rx);
            _retry[rx] = new System.Threading.Timer(_ =>
            {
                var entry = _settings.Assigned[rx];
                if (entry != null && _connected) Play(rx, entry, false);
            }, null, _settings.ReconnectSeconds * 1000, Timeout.Infinite);
        }

        private void CancelRetry(int rx)
        {
            try { _retry[rx]?.Dispose(); } catch { }
            _retry[rx] = null;
        }

        public void AddRecent(StreamEntry entry)
        {
            _settings.Recent.RemoveAll(r => string.Equals(r.Url, entry.Url, StringComparison.OrdinalIgnoreCase));
            _settings.Recent.Insert(0, new StreamEntry(entry.Title, entry.Url));
            if (_settings.Recent.Count > 15) _settings.Recent.RemoveRange(15, _settings.Recent.Count - 15);
        }

        /// <summary>Take a stream off the Recent list (null: clear the list).</summary>
        public void RemoveRecent(string url)
        {
            if (url == null) _settings.Recent.Clear();
            else _settings.Recent.RemoveAll(r => string.Equals(r.Url, url, StringComparison.OrdinalIgnoreCase));
            SaveSettings();
        }

        public bool IsFavourite(string url) { return _settings.Favourites.Exists(f => string.Equals(f, url, StringComparison.OrdinalIgnoreCase)); }

        public void ToggleFavourite(string url)
        {
            if (IsFavourite(url)) _settings.Favourites.RemoveAll(f => string.Equals(f, url, StringComparison.OrdinalIgnoreCase));
            else _settings.Favourites.Add(url);
            SaveSettings();
        }

        /// <summary>The window's info line: the stream, not RF (there is none).</summary>
        private void Publish(int rx)
        {
            if (rx < 0 || rx >= GlobalDefines.MaxReceivers) return;
            try
            {
                var entry = _settings.Assigned[rx];
                var m = _media[rx];
                bool playing = entry != null && _state[rx] == "Playing" && m != null;
                OTSourceData data = new OTSourceData();
                data.video_number = rx;
                data.demod_locked = false;                         // no tuner, no RF lock
                data.demode_state = entry == null ? "No stream" : playing ? "Stream" : _state[rx];
                data.service_name = entry?.Title ?? "";
                data.service_provider = entry?.Url ?? "";
                data.tuner_metrics_available = false;
                data.carrier_offset_available = false;
                data.mer = double.NaN;
                data.rf_input_level = double.NaN;
                data.ts_metrics_available = false;
                data.streaming = playing;
                data.video_codec = m?.VideoCodec ?? "";
                data.video_resolution = m != null && m.VideoWidth > 0 ? m.VideoWidth + "x" + m.VideoHeight : "";
                data.audio_codec = m?.AudioCodec ?? "";
                data.audio_rate = m != null && m.AudioRate > 0 ? m.AudioRate.ToString() : "";
                data.volume = _settings.Muted[rx] ? 0 : _settings.Volume[rx];
                // TS Info: a URL stream bypasses the TS counters; the player says what comes in.
                StreamStats ss = null;
                try { ss = playing && rx < _players.Count ? _players[rx].GetStreamStats() : null; } catch { }
                data.stream_stats = ss ?? new StreamStats();
                if (ss != null)
                {
                    data.ts_metrics_available = true;
                    data.ts_bitrate_mbps = ss.InputBytesPerSec * 8 / 1e6;
                }
                OnSourceData?.Invoke(rx, data, "Stream");
            }
            catch (Exception ex) { Log.Warning(ex, "Network streams: status update failed"); }
        }

        // ---- tuner calls: nothing to tune
        public override void SetFrequency(int device, uint frequency, uint symbol_rate, bool offset_included) { }
        public override long GetFrequency(int device, bool offset_included) { return 0; }

        public override int GetVolume(int device) { return device >= 0 && device < GlobalDefines.MaxReceivers ? (_settings.Muted[device] ? 0 : _settings.Volume[device]) : 0; }

        public override void UpdateVolume(int device, int volume_delta)
        {
            if (device < 0 || device >= GlobalDefines.MaxReceivers) return;
            _settings.Volume[device] = Math.Max(0, Math.Min(200, _settings.Volume[device] + volume_delta));
            ApplyVolume(device);
        }

        public override void ModernApplyVolume(int device, int volume)
        {
            if (device < 0 || device >= GlobalDefines.MaxReceivers) return;
            _settings.Volume[device] = Math.Max(0, Math.Min(200, volume));
            ApplyVolume(device);
        }

        public override void ToggleMute(int device)
        {
            if (device < 0 || device >= GlobalDefines.MaxReceivers) return;
            _settings.Muted[device] = !_settings.Muted[device];
            ApplyVolume(device);
        }

        private void ApplyVolume(int rx)
        {
            try { if (rx < _players.Count) _players[rx].SetVolume(_settings.Muted[rx] ? 0 : _settings.Volume[rx]); } catch { }
            SaveSettings();
        }

        public override Dictionary<string, string> GetSignalData(int device)
        {
            var d = new Dictionary<string, string>();
            var entry = device >= 0 && device < GlobalDefines.MaxReceivers ? _settings.Assigned[device] : null;
            d["ServiceName"] = entry?.Title ?? "";
            d["ServiceProvider"] = "BATC stream";
            d["dbMargin"] = "";
            d["Mer"] = "";
            d["SR"] = "";
            d["Frequency"] = "";
            return d;
        }

        public override void StartStreaming(int device) { }
        public override void StopStreaming(int device) { }
        public override CircularBuffer GetVideoDataQueue(int device) { return _emptyQueues[Math.Max(0, Math.Min(3, device))]; }
        public override void RegisterTSConsumer(int device, CircularBuffer ts_buffer_queue) { }   // no TS to record (the players read the URL)
        public override void ConfigureTSRecorders(List<TSRecorder> TSRecorders) { }
        public override void ConfigureTSStreamers(List<TSUdpStreamer> TSStreamers) { }
        public override void ConfigureMediaPath(string MediaPath) { }
        public override void OverrideDefaultMuted(bool Override) { }
        public override void UpdateFrequencyPresets(List<StoredFrequency> FrequencyPresets) { }

        public override void ShowSettings()
        {
            using (var browser = new StreamBrowserForm(this))
                browser.ShowDialog();
        }

        public override void Close()
        {
            _connected = false;
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) CancelRetry(i);
            SaveSettings();
            if (Current == this) Current = null;
        }
    }
}
