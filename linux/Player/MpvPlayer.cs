using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform;
using OpenTuner.Linux.Core;
using Serilog;

namespace OpenTuner.Linux.Player
{
    /// <summary>
    /// MPV (bundled libmpv in mpv/, else the system one) drawing into a native X11
    /// child window. The TS is fed through mpv's stream callbacks
    /// ("otts://"), the same way the Windows MPV player does. Plays
    /// H.264, H.265 and (with FFmpeg 7.1+) H.266.
    /// </summary>
    public sealed class MpvPlayer : IVideoPlayer, IStreamStatsSource
    {
        private readonly int _rx;
        private readonly MpvHost _host;
        private IntPtr _mpv;
        private TsPipe _pipe;
        private volatile bool _end;
        private int _volume = 70;
        private bool _mute;
        private readonly byte[] _buf = new byte[65536];

        // Delegates must stay referenced while mpv can call them.
        private readonly Mpv.OpenFn _openFn;
        private readonly Mpv.ReadFn _readFn;
        private readonly Mpv.CloseFn _closeFn;
        private readonly Mpv.CancelFn _cancelFn;

        public Control View => _host;
        public string Name => "MPV";
        public bool Playing { get; private set; }

        public MpvPlayer(int rx)
        {
            _rx = rx;
            Mpv.EnsureLoaded();   // throws if libmpv is missing -> caller falls back to VLC
            _host = new MpvHost(this);
            _openFn = OnOpen;
            _readFn = OnRead;
            _closeFn = c => { };
            _cancelFn = c => { _end = true; };
        }

        /// <summary>Called when the X11 child window exists: create mpv bound to it.</summary>
        internal void Attach(IntPtr window)
        {
            if (_mpv != IntPtr.Zero) return;
            Mpv.UseCNumericLocale();
            _mpv = Mpv.mpv_create();
            if (_mpv == IntPtr.Zero) { Log.Error("RX{Rx} MPV: mpv_create failed", _rx + 1); return; }
            long wid = window.ToInt64();
            Mpv.mpv_set_option(_mpv, "wid", Mpv.FormatInt64, ref wid);
            Opt("hwdec", "auto-safe");
            Opt("keep-open", "always");
            Opt("idle", "yes");
            Opt("osc", "no");
            // mpv's window sits over the receiver and gets the mouse and keys there: none of mpv's
            // own bindings, only ours, which send a message to DATV-OT (wheel and Up/Down volume,
            // M mute, F all receivers, double-click full window, Esc / F11 / W).
            Opt("input-default-bindings", "no");
            Opt("input-conf", InputConf());
            Opt("input-vo-keyboard", "yes");
            Opt("input-cursor", "yes");
            Opt("cursor-autohide", "no");
            // A live receiver arrives in real time: starting with nothing in hand, the sound ran dry a few
            // seconds in (about a second of silence, then smooth). Gather half a second first (as Windows).
            Opt("cache", "yes");
            Opt("cache-pause-initial", "yes");
            Opt("cache-pause-wait", "0.5");
            Opt("demuxer-lavf-probe-info", "nostreams");
            Opt("audio-buffer", "0.2");
            // FFmpeg 9 drops every H.265 picture that refers to a lost one, until the next clean keyframe:
            // on a weak signal the picture froze for longer. Show them, as FFmpeg 7 did.
            Opt("vd-lavc-show-all", "yes");
            int err = Mpv.mpv_initialize(_mpv);
            if (err < 0) { Log.Error("RX{Rx} MPV: initialise failed ({Err})", _rx + 1, err); return; }
            Mpv.mpv_stream_cb_add_ro(_mpv, "otts", IntPtr.Zero, _openFn);
            if (Mpv.VvcDecoder == null)
            {
                // H.266 needs an FFmpeg with the VVC decoder (7.0+). Distro libmpv is often older.
                string decoders = Mpv.Get(_mpv, "decoder-list");
                Mpv.FfmpegVersion = Mpv.Get(_mpv, "ffmpeg-version");
                Mpv.VvcDecoder = decoders.IndexOf("vvc", StringComparison.OrdinalIgnoreCase) >= 0;
                Mpv.Av1Decoder = decoders.IndexOf("libdav1d", StringComparison.OrdinalIgnoreCase) >= 0;
                Log.Information("MPV: AV1 software decoder (dav1d) {State}", Mpv.Av1Decoder ? "available" : "not available: AV1 needs hardware decoding");
                string protocols = Mpv.Get(_mpv, "protocol-list") ?? "";
                Mpv.Protocols = protocols;
                Log.Information("MPV: https {Https}, SRT {Srt}", Mpv.HasProtocol(protocols, "https") ? "yes" : "NO", Mpv.HasProtocol(protocols, "srt") ? "yes" : "NO");
                if (Mpv.VvcDecoder == true)
                    Log.Information("MPV: {Source} libmpv, FFmpeg {Ver}, H.266 (VVC) decoder available", Mpv.Source, Mpv.FfmpegVersion);
                else
                    Log.Warning("MPV: FFmpeg {Ver} has no H.266 (VVC) decoder: H.266 will show no picture. " +
                                "It needs a libmpv built with FFmpeg 7.1 or newer (see HELP); using the {Source} libmpv", Mpv.FfmpegVersion, Mpv.Source);
            }
            SetVolume(_volume);
            SetMute(_mute);
            _events = new System.Threading.Thread(EventLoop) { IsBackground = true, Name = "mpv events RX" + (_rx + 1) };
            _events.Start();
            Log.Information("RX{Rx} MPV: ready (window 0x{Wid:X})", _rx + 1, wid);
            if (_pipe != null && Playing) Command("loadfile", "otts://rx" + (_rx + 1));
            else if (_url != null && Playing) { UrlOptions(true, _cachingMs); Command("loadfile", _url); }
        }

        private void Opt(string name, string value) { Mpv.mpv_set_option_string(_mpv, name, value); }

        private void Command(params string[] args)
        {
            if (_mpv == IntPtr.Zero) return;
            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++) ptrs[i] = Mpv.Utf8(args[i]);
                Mpv.mpv_command(_mpv, ptrs);
            }
            finally
            {
                for (int i = 0; i < args.Length; i++) if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
            }
        }

        private string _url;

        public void PlayUrl(string url, int cachingMs)
        {
            _pipe = null;
            _url = url;
            _end = false;
            Playing = true;
            if (_mpv != IntPtr.Zero) UrlOptions(true, cachingMs);
            _cachingMs = cachingMs;
            Command("loadfile", url);              // no-op until the window exists (Attach loads it)
            Log.Information("RX{Rx} MPV: play URL {Url}", _rx + 1, url);
        }

        private int _cachingMs = 1500;

        /// <summary>URL streams need a cache and normal probing; the receiver TS doesn't.</summary>
        private void UrlOptions(bool url, int cachingMs)
        {
            Mpv.mpv_set_property_string(_mpv, "cache", "yes");
            Mpv.mpv_set_property_string(_mpv, "cache-pause-wait", url ? "1" : "0.5");
            Mpv.mpv_set_property_string(_mpv, "cache-secs", (Math.Max(200, cachingMs) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            Mpv.mpv_set_property_string(_mpv, "demuxer-lavf-probe-info", url ? "auto" : "nostreams");
            Mpv.mpv_set_property_string(_mpv, "network-timeout", "10");
        }

        public bool StreamEnded
        {
            get
            {
                if (_url == null || !Playing || _mpv == IntPtr.Zero) return false;
                return Mpv.Get(_mpv, "eof-reached") == "yes" || Mpv.Get(_mpv, "idle-active") == "yes";
            }
        }

        public string VideoCodecName => _mpv == IntPtr.Zero || !Playing ? "" : Mpv.Get(_mpv, "video-format");

        public void Play(TsPipe pipe)
        {
            if (_url != null && _mpv != IntPtr.Zero) UrlOptions(false, _cachingMs);
            _url = null;
            _pipe = pipe;
            _end = false;
            Playing = true;
            Command("loadfile", "otts://rx" + (_rx + 1));   // no-op until the window exists
            Log.Information("RX{Rx} MPV: play", _rx + 1);
        }

        public void Stop()
        {
            if (!Playing) return;
            Playing = false;
            _end = true;
            Command("stop");
            Log.Information("RX{Rx} MPV: stop", _rx + 1);
        }

        public void SetVolume(int volume)
        {
            _volume = Math.Max(0, Math.Min(100, volume));
            if (_mpv != IntPtr.Zero) Mpv.mpv_set_property_string(_mpv, "volume", opentuner.MediaPlayers.VolumeCurve.CubicVolume(_volume).ToString());   // the slider is in dB (shared with Windows)
        }

        public void SetMute(bool mute)
        {
            _mute = mute;
            if (_mpv != IntPtr.Zero) Mpv.mpv_set_property_string(_mpv, "mute", mute ? "yes" : "no");
        }

        public StreamStats StreamStats()
        {
            if (_mpv == IntPtr.Zero || !Playing) return null;
            var s = new StreamStats();
            double v;
            if (D("cache-speed", out v)) s.InputBytesPerSec = v;
            if (D("video-bitrate", out v)) s.VideoKbps = v / 1000.0;
            if (D("audio-bitrate", out v)) s.AudioKbps = v / 1000.0;
            if (D("estimated-vf-fps", out v) || D("container-fps", out v)) s.Fps = v;
            if (D("demuxer-cache-duration", out v)) s.BufferSeconds = v;
            long a = 0, b = 0;
            long.TryParse(Mpv.Get(_mpv, "frame-drop-count"), out a);
            long.TryParse(Mpv.Get(_mpv, "decoder-frame-drop-count"), out b);
            s.DroppedFrames = a + b;
            s.Container = Mpv.Get(_mpv, "file-format") ?? "";
            s.VideoCodec = Mpv.Get(_mpv, "video-format") ?? "";
            s.AudioCodec = Mpv.Get(_mpv, "audio-codec-name") ?? "";
            return s;
        }

        private bool D(string name, out double v)
        {
            return double.TryParse(Mpv.Get(_mpv, name), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) && !double.IsNaN(v);
        }

        public void MediaInfo(out string size, out string audio)
        {
            size = ""; audio = "";
            if (_mpv == IntPtr.Zero || !Playing) return;
            int w, h, rate, ch;
            if (int.TryParse(Mpv.Get(_mpv, "width"), out w) && int.TryParse(Mpv.Get(_mpv, "height"), out h) && w > 0 && h > 0)
                size = w + " x " + h;
            int.TryParse(Mpv.Get(_mpv, "audio-params/channel-count"), out ch);
            if (int.TryParse(Mpv.Get(_mpv, "audio-params/samplerate"), out rate))
                audio = VlcPlayer.AudioText(rate, ch);
        }

        public string Snapshot(string folder, string baseName)
        {
            if (_mpv == IntPtr.Zero || !Playing) return null;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, baseName + ".png");
            Command("screenshot-to-file", path, "video");
            return path;
        }

        public void Dispose()
        {
            Stop();
            if (_mpv != IntPtr.Zero)
            {
                var h = _mpv;
                _closing = true;
                try { Mpv.mpv_wakeup(h); } catch { }
                try { _events?.Join(2000); } catch { }
                _mpv = IntPtr.Zero;
                try { Mpv.mpv_terminate_destroy(h); } catch { }
            }
        }

        // ---- mouse and keys over the video (mpv input bindings -> "script-message datvot <action>")

        /// <summary>vol+ / vol- / mute / quad / dbl / esc / f11 / w, on the UI thread.</summary>
        public event Action<string> InputAction;

        private System.Threading.Thread _events;
        private volatile bool _closing;
        private static string _inputConf;

        private static string InputConf()
        {
            if (_inputConf != null) return _inputConf;
            string path = Path.Combine(Path.GetTempPath(), "datv-ot-mpv-input-" + Environment.UserName + ".conf");
            File.WriteAllText(path, string.Join("\n", new[]
            {
                "WHEEL_UP script-message datvot vol+",
                "WHEEL_DOWN script-message datvot vol-",
                "UP script-message datvot vol+",
                "DOWN script-message datvot vol-",
                "m script-message datvot mute",
                "M script-message datvot mute",
                "f script-message datvot quad",
                "F script-message datvot quad",
                "c script-message datvot chat",
                "C script-message datvot chat",
                "q script-message datvot spectrum",
                "Q script-message datvot spectrum",
                "MBTN_LEFT_DBL script-message datvot dbl",
                "ESC script-message datvot esc",
                "F11 script-message datvot f11",
                "w script-message datvot w",
                "W script-message datvot w",
            }) + "\n");
            return _inputConf = path;
        }

        private void EventLoop()
        {
            IntPtr ctx = _mpv;
            while (!_closing)
            {
                IntPtr ev;
                try { ev = Mpv.mpv_wait_event(ctx, 0.5); } catch { return; }
                if (ev == IntPtr.Zero) continue;
                int id = Marshal.ReadInt32(ev);
                if (id == 1) return;                                    // MPV_EVENT_SHUTDOWN
                if (id != 16) continue;                                 // MPV_EVENT_CLIENT_MESSAGE
                IntPtr data = Marshal.ReadIntPtr(ev, 16);
                if (data == IntPtr.Zero) continue;
                int n = Marshal.ReadInt32(data);
                IntPtr args = Marshal.ReadIntPtr(data, 8);
                if (n < 2 || args == IntPtr.Zero) continue;
                string tag = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(args, 0));
                string action = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(args, IntPtr.Size));
                if (tag != "datvot" || string.IsNullOrEmpty(action)) continue;
                var handler = InputAction;
                if (handler != null) Avalonia.Threading.Dispatcher.UIThread.Post(() => handler(action));
            }
        }

        // ---- stream callbacks (called on mpv's demuxer thread)

        private Av1PipeReader _reader;      // AV1 in the TS is played as Matroska (new for each open)

        private int OnOpen(IntPtr userData, IntPtr uri, ref Mpv.StreamCbInfo info)
        {
            _end = false;
            var p = _pipe;
            _reader = p != null ? new Av1PipeReader(p, _rx) : null;
            info.Cookie = IntPtr.Zero;
            info.Read = Marshal.GetFunctionPointerForDelegate(_readFn);
            info.Seek = IntPtr.Zero;
            info.Size = IntPtr.Zero;
            info.Close = Marshal.GetFunctionPointerForDelegate(_closeFn);
            info.Cancel = Marshal.GetFunctionPointerForDelegate(_cancelFn);
            return 0;
        }

        private long OnRead(IntPtr cookie, IntPtr buf, ulong nbytes)
        {
            var pipe = _reader;
            if (pipe == null) return 0;
            int want = (int)Math.Min(nbytes, (ulong)_buf.Length);
            while (!_end)
            {
                int n = pipe.Read(_buf, 0, want, 200);
                if (n < 0) return 0;
                if (n == 0) continue;
                Marshal.Copy(_buf, 0, buf, n);
                return n;
            }
            return 0;
        }

        /// <summary>Native child window for mpv to draw into.</summary>
        private sealed class MpvHost : NativeControlHost
        {
            private readonly MpvPlayer _owner;
            public MpvHost(MpvPlayer owner) { _owner = owner; }

            protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
            {
                var handle = base.CreateNativeControlCore(parent);
                _owner.Attach(handle.Handle);
                return handle;
            }
        }
    }

    /// <summary>Minimal libmpv interop (libmpv.so.2).</summary>
    internal static class Mpv
    {
        private const string Lib = "libmpv.so.2";
        public const int FormatInt64 = 4;

        // OpenTuner ships its own libmpv (FFmpeg 9.1, H.266) in the app's mpv/ folder. It is used
        // first; if it can't load (a system library it needs is missing), the system libmpv is used.
        // OPENTUNER_SYSTEM_MPV=1 forces the system one.
        static Mpv() { OpenTuner.Linux.Core.Usb.LibUsb.RegisterResolver(); }

        private static IntPtr _handle;
        private static bool _resolved;
        /// <summary>"bundled", "system" or "" (not loaded).</summary>
        public static string Source { get; private set; } = "";
        public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "mpv", Lib);

        internal static IntPtr TryResolve(string name)
        {
            if (name != Lib) return IntPtr.Zero;
            if (_resolved) return _handle;
            _resolved = true;
            if (Environment.GetEnvironmentVariable("OPENTUNER_SYSTEM_MPV") != "1" && File.Exists(BundledPath))
            {
                try { _handle = NativeLibrary.Load(BundledPath); Source = "bundled"; return _handle; }
                catch (Exception ex) { Log.Warning("MPV: the bundled libmpv did not load ({Err}); trying the system libmpv", ex.Message); }
            }
            if (NativeLibrary.TryLoad(Lib, out _handle)) Source = "system";
            return _handle;
        }

        /// <summary>
        /// CI check: play a file headless and return the video codec and decoded frame count
        /// after a few seconds ("" codec = nothing decoded).
        /// </summary>
        public static string PlayFileProbe(string path, int seconds)
        {
            EnsureLoaded();
            IntPtr ctx = mpv_create();
            if (ctx == IntPtr.Zero) return "mpv_create failed";
            try
            {
                mpv_set_option_string(ctx, "vo", "null");
                mpv_set_option_string(ctx, "ao", "null");
                mpv_set_option_string(ctx, "hwdec", "no");
                mpv_set_option_string(ctx, "keep-open", "yes");
                int err = mpv_initialize(ctx);
                if (err < 0) return "mpv_initialize " + err;
                var args = new[] { Utf8("loadfile"), Utf8(path), IntPtr.Zero };
                try { mpv_command(ctx, args); } finally { Marshal.FreeHGlobal(args[0]); Marshal.FreeHGlobal(args[1]); }
                System.Threading.Thread.Sleep(seconds * 1000);
                return "codec=" + Get(ctx, "video-codec") + " format=" + Get(ctx, "video-format") +
                       " size=" + Get(ctx, "width") + "x" + Get(ctx, "height") +
                       " frames=" + Get(ctx, "estimated-frame-number") + " audio=" + Get(ctx, "audio-codec-name") +
                       " pixfmt=" + Get(ctx, "video-params/pixelformat") + " time=" + Get(ctx, "time-pos") +
                       " decoder=" + Get(ctx, "current-tracks/video/decoder-desc") + " hwdec=" + Get(ctx, "hwdec-current") +
                       " https=" + (HasProtocol(Get(ctx, "protocol-list"), "https") ? "yes" : "no") +
                       " srt=" + (HasProtocol(Get(ctx, "protocol-list"), "srt") ? "yes" : "no");
            }
            finally { mpv_terminate_destroy(ctx); }
        }

        /// <summary>Self-test: load libmpv and say whether it decodes H.266.</summary>
        public static bool ProbeVvc(out string detail)
        {
            EnsureLoaded();
            IntPtr ctx = mpv_create();
            if (ctx == IntPtr.Zero) { detail = "mpv_create failed"; return false; }
            try
            {
                mpv_set_option_string(ctx, "vo", "null");
                mpv_set_option_string(ctx, "ao", "null");
                int err = mpv_initialize(ctx);
                if (err < 0) { detail = "mpv_initialize " + err; return false; }
                string dec = Get(ctx, "decoder-list");
                detail = Source + " libmpv, FFmpeg " + Get(ctx, "ffmpeg-version");
                return dec.IndexOf("vvc", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            finally { mpv_terminate_destroy(ctx); }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int OpenFn(IntPtr userData, IntPtr uri, ref StreamCbInfo info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate long ReadFn(IntPtr cookie, IntPtr buf, ulong nbytes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void CloseFn(IntPtr cookie);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void CancelFn(IntPtr cookie);

        [StructLayout(LayoutKind.Sequential)]
        public struct StreamCbInfo
        {
            public IntPtr Cookie;
            public IntPtr Read;
            public IntPtr Seek;
            public IntPtr Size;
            public IntPtr Close;
            public IntPtr Cancel;
        }

        [DllImport(Lib)] public static extern IntPtr mpv_create();
        [DllImport(Lib)] public static extern int mpv_initialize(IntPtr ctx);
        [DllImport(Lib)] public static extern void mpv_terminate_destroy(IntPtr ctx);
        [DllImport(Lib)] public static extern int mpv_set_option(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref long data);
        [DllImport(Lib)] public static extern int mpv_set_option_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
        [DllImport(Lib)] public static extern int mpv_set_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
        [DllImport(Lib)] public static extern int mpv_command(IntPtr ctx, IntPtr[] args);
        [DllImport(Lib)] public static extern int mpv_stream_cb_add_ro(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string protocol, IntPtr userData, OpenFn open);
        [DllImport(Lib)] public static extern ulong mpv_client_api_version();
        [DllImport(Lib)] public static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Lib)] public static extern void mpv_free(IntPtr data);
        [DllImport(Lib)] public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
        [DllImport(Lib)] public static extern void mpv_wakeup(IntPtr ctx);

        /// <summary>Whether the system libmpv can decode H.266 (null until first checked).</summary>
        public static bool? VvcDecoder;
        public static bool Av1Decoder;
        public static string Protocols = "";
        public static bool HasProtocol(string list, string name)
        {
            foreach (var p in (list ?? "").Split(',')) if (p.Trim() == name) return true;
            return false;
        }
        public static string FfmpegVersion = "";

        public static string Get(IntPtr ctx, string name)
        {
            IntPtr p = mpv_get_property_string(ctx, name);
            if (p == IntPtr.Zero) return "";
            try { return Marshal.PtrToStringUTF8(p) ?? ""; }
            finally { mpv_free(p); }
        }

        [DllImport("libc", EntryPoint = "setlocale")]
        private static extern IntPtr setlocale(int category, string locale);
        private const int LC_NUMERIC = 1;

        /// <summary>libmpv refuses to start unless LC_NUMERIC is "C".</summary>
        public static void UseCNumericLocale()
        {
            try { setlocale(LC_NUMERIC, "C"); } catch { }
        }

        private static bool _checked;
        public static void EnsureLoaded()
        {
            if (_checked) return;
            ulong v = mpv_client_api_version();   // DllNotFoundException if libmpv is not installed
            Log.Information("libmpv client API {Major}.{Minor} ({Source})", v >> 16, v & 0xFFFF, Source);
            _checked = true;
        }

        public static IntPtr Utf8(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s + "\0");
            IntPtr p = Marshal.AllocHGlobal(b.Length);
            Marshal.Copy(b, 0, p, b.Length);
            return p;
        }
    }
}
