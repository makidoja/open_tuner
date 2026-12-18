using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using OpenTuner.Linux.Core;
using Serilog;

namespace OpenTuner.Linux.Player
{
    /// <summary>VLC (system libvlc) in an Avalonia VideoView, fed from a TsPipe.</summary>
    public sealed class VlcPlayer : IVideoPlayer
    {
        private static LibVLC _libVlc;
        private static readonly object InitLock = new object();

        private readonly int _rx;
        private readonly VideoView _view;
        private MediaPlayer _player;
        private Media _media;
        private PipeInput _input;
        private int _volume = 70;
        private bool _mute;

        public Control View => _view;
        public string Name => "VLC";
        public bool Playing { get; private set; }

        public VlcPlayer(int rx)
        {
            _rx = rx;
            lock (InitLock)
            {
                if (_libVlc == null)
                {
                    RegisterLibVlcResolver();
                    LibVLCSharp.Shared.Core.Initialize();   // finds the system libvlc (apt install vlc)
                    // No keyboard/mouse handling in VLC's own video window, so Esc and
                    // clicks reach OpenTuner (VLC otherwise swallows them).
                    _libVlc = new LibVLC("--no-osd", "--no-video-title-show", "--ts-trust-pcr", "--network-caching=300",
                        "--no-keyboard-events", "--no-mouse-events");
                    Log.Information("VLC {Version} loaded", _libVlc.Version);
                }
            }
            _view = new VideoView();
        }

        private static bool _resolverSet;

        /// <summary>
        /// LibVLCSharp asks for "libvlc", which only exists as libvlc.so when the
        /// developer package (libvlc-dev) is installed. Distributions ship the
        /// runtime as libvlc.so.5 (libvlccore.so.9), so map the names ourselves.
        /// </summary>
        private static void RegisterLibVlcResolver()
        {
            if (_resolverSet) return;
            _resolverSet = true;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, (name, assembly, path) =>
                {
                    string[] candidates;
                    if (name.IndexOf("vlccore", StringComparison.OrdinalIgnoreCase) >= 0)
                        candidates = new[] { "libvlccore.so.9", "libvlccore.so" };
                    else if (name.IndexOf("vlc", StringComparison.OrdinalIgnoreCase) >= 0)
                        candidates = new[] { "libvlc.so.5", "libvlc.so" };
                    else
                        return IntPtr.Zero;
                    foreach (string c in candidates)
                    {
                        IntPtr handle;
                        if (NativeLibrary.TryLoad(c, out handle))
                        {
                            Log.Information("VLC library: {Lib}", c);
                            return handle;
                        }
                    }
                    return IntPtr.Zero;   // default search, then a clear error
                });
            }
            catch (InvalidOperationException)
            {
                // A resolver was already set for this assembly.
            }
        }

        private bool _urlMode;

        public void PlayUrl(string url, int cachingMs)
        {
            Stop();
            _urlMode = true;
            _media = new Media(_libVlc, new Uri(url));
            _media.AddOption(":network-caching=" + Math.Max(200, cachingMs));
            _player = new MediaPlayer(_media);
            _player.Volume = opentuner.MediaPlayers.VolumeCurve.CubicVolume(_volume);   // the slider is in dB (shared with Windows)
            _player.Mute = _mute;
            _view.MediaPlayer = _player;
            _player.Play();
            Playing = true;
            Log.Information("RX{Rx} VLC: play URL {Url}", _rx + 1, url);
        }

        public bool StreamEnded
        {
            get
            {
                var p = _player;
                if (!_urlMode || !Playing || p == null) return false;
                var state = p.State;
                return state == VLCState.Ended || state == VLCState.Error || state == VLCState.Stopped;
            }
        }

        public string VideoCodecName
        {
            get
            {
                try
                {
                    var media = _player?.Media;
                    if (media == null) return "";
                    foreach (var t in media.Tracks)
                        if (t.TrackType == TrackType.Video) return media.CodecDescription(TrackType.Video, t.Codec) ?? "";
                }
                catch { }
                return "";
            }
        }

        public void Play(TsPipe pipe)
        {
            Stop();
            _urlMode = false;
            _input = new PipeInput(pipe);
            _media = new Media(_libVlc, _input);
            _player = new MediaPlayer(_media);
            _player.Volume = opentuner.MediaPlayers.VolumeCurve.CubicVolume(_volume);   // the slider is in dB (shared with Windows)
            _player.Mute = _mute;
            _view.MediaPlayer = _player;
            _player.Play();
            Playing = true;
            Log.Information("RX{Rx} VLC: play", _rx + 1);
        }

        public void Stop()
        {
            if (!Playing && _player == null) return;
            Playing = false;
            var player = _player; var media = _media; var input = _input;
            _player = null; _media = null; _input = null;
            input?.End();
            _view.MediaPlayer = null;
            // libvlc stop can block while the input thread unwinds: do it off the UI thread.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { player?.Stop(); } catch { }
                try { player?.Dispose(); } catch { }
                try { media?.Dispose(); } catch { }
                try { input?.Dispose(); } catch { }
            });
            Log.Information("RX{Rx} VLC: stop", _rx + 1);
        }

        public void SetVolume(int volume)
        {
            _volume = Math.Max(0, Math.Min(100, volume));
            if (_player != null) _player.Volume = opentuner.MediaPlayers.VolumeCurve.CubicVolume(_volume);   // the slider is in dB (shared with Windows)
        }

        public void SetMute(bool mute)
        {
            _mute = mute;
            if (_player != null) _player.Mute = mute;
        }

        public void MediaInfo(out string size, out string audio)
        {
            size = ""; audio = "";
            try
            {
                var player = _player;
                if (player == null || !Playing) return;
                uint w = 0, h = 0;
                if (player.Size(0, ref w, ref h) && w > 0 && h > 0)
                    size = w.ToString(System.Globalization.CultureInfo.InvariantCulture) + " x " + h.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var media = player.Media;
                if (media == null) return;
                foreach (var t in media.Tracks)
                {
                    if (t.TrackType != TrackType.Audio || t.Data.Audio.Rate == 0) continue;
                    audio = AudioText((int)t.Data.Audio.Rate, (int)t.Data.Audio.Channels);
                    break;
                }
            }
            catch { }
        }

        internal static string AudioText(int rate, int channels)
        {
            if (rate <= 0) return "";
            return rate.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " Hz" +
                (channels > 0 ? ", " + channels + (channels == 1 ? " channel" : " channels") : "");
        }

        public string Snapshot(string folder, string baseName)
        {
            if (_player == null || !Playing) return null;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, baseName + ".png");
            return _player.TakeSnapshot(0, path, 0, 0) ? path : null;
        }

        public void Dispose() { Stop(); }

        /// <summary>Feeds VLC from the pipe; blocks while there is no data (live stream).</summary>
        private sealed class PipeInput : MediaInput
        {
            private readonly Av1PipeReader _pipe;   // AV1 in the TS is played as Matroska
            private volatile bool _end;
            private byte[] _buf = new byte[65536];

            public PipeInput(TsPipe pipe) { _pipe = new Av1PipeReader(pipe); CanSeek = false; }
            public void End() { _end = true; }

            public override bool Open(out ulong size) { size = ulong.MaxValue; return true; }
            public override void Close() { }
            public override bool Seek(ulong offset) { return false; }

            public override int Read(IntPtr buf, uint len)
            {
                int want = (int)Math.Min(len, (uint)_buf.Length);
                while (!_end)
                {
                    int n = _pipe.Read(_buf, 0, want, 200);
                    if (n < 0) return 0;          // pipe closed: end of stream
                    if (n == 0) continue;         // no data yet / flushed: keep waiting
                    Marshal.Copy(_buf, 0, buf, n);
                    return n;
                }
                return 0;
            }
        }
    }
}
