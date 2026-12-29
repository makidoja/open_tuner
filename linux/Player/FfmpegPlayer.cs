using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OpenTuner.Linux.Core;
using Serilog;

namespace OpenTuner.Linux.Player
{
    /// <summary>
    /// The FFmpeg player (as Windows has): the system's ffmpeg decodes the receiver's TS (or a URL).
    /// One ffmpeg gives the picture as raw frames, drawn here; another gives the sound as PCM, played
    /// through PulseAudio / PipeWire (paplay, pw-play) or ALSA (aplay) with the volume applied here.
    /// Two, so a stream with no sound (or no picture) still plays the other.
    /// </summary>
    public sealed class FfmpegPlayer : IVideoPlayer
    {
        private const int W = 960, H = 540;          // frame size: the picture is scaled to fit, letterboxed
        private const int Frame = W * H * 4;
        private static string _ffmpeg;

        private readonly int _rx;
        private readonly Grid _view;
        private readonly Image _image;
        private WriteableBitmap _bitmap;
        private readonly object _frameLock = new object();
        private byte[] _frame, _shown;
        private int _painting;

        private Process _video, _audio, _sink;
        private Thread _feed;
        private TsPipe _pipe;
        private string _url;
        private volatile bool _stopping;
        private int _gen;   // each Play: threads of an earlier one stop (and don't read the new pipe)
        private volatile int _volume = 80;
        private volatile bool _mute;
        private string _size = "", _audioInfo = "", _codec = "";

        public Control View => _view;
        public string Name => "FFmpeg";
        public bool Playing { get; private set; }
        public string VideoCodecName => _codec;

        /// <summary>The system's ffmpeg, or null.</summary>
        public static string FindFfmpeg()
        {
            if (_ffmpeg != null) return _ffmpeg.Length > 0 ? _ffmpeg : null;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/usr/local/bin").Split(':'))
            {
                try
                {
                    string f = Path.Combine(dir, "ffmpeg");
                    if (File.Exists(f)) { _ffmpeg = f; return f; }
                }
                catch { }
            }
            _ffmpeg = "";
            return null;
        }

        public FfmpegPlayer(int rx)
        {
            _rx = rx;
            if (FindFfmpeg() == null) throw new FileNotFoundException("ffmpeg is not installed (sudo apt install ffmpeg)");
            _image = new Image { Stretch = Stretch.Uniform };
            _view = new Grid { Background = Brushes.Black };
            _view.Children.Add(_image);
        }

        // ------------------------------------------------------------------ play

        public void Play(TsPipe pipe)
        {
            Stop();
            _pipe = pipe;
            _url = null;
            Start("-fflags nobuffer+discardcorrupt -flags low_delay -probesize 1000000 -analyzeduration 1500000 -f mpegts -i pipe:0", true);
            int gen = _gen;
            _feed = new Thread(() => Feed(gen)) { IsBackground = true, Name = "ffmpeg feed RX" + (_rx + 1) };
            _feed.Start();
            Log.Information("RX{Rx} FFmpeg: play", _rx + 1);
        }

        public void PlayUrl(string url, int cachingMs)
        {
            Stop();
            _pipe = null;
            _url = url;
            bool file = url.IndexOf("://", StringComparison.Ordinal) < 0;
            string input = (file ? "-re " : "-rw_timeout 10000000 ") + "-fflags +discardcorrupt -i \"" + url.Replace("\"", "\\\"") + "\"";
            Start(input, false);
            Log.Information("RX{Rx} FFmpeg: play URL {Url}", _rx + 1, url);
        }

        public bool StreamEnded
        {
            get
            {
                if (_url == null || !Playing) return false;
                try { return _video == null || _video.HasExited; } catch { return true; }
            }
        }

        private void Start(string input, bool fromPipe)
        {
            _stopping = false;
            _size = ""; _audioInfo = ""; _codec = "";
            Playing = true;
            string vf = "scale=" + W + ":" + H + ":force_original_aspect_ratio=decrease,pad=" + W + ":" + H + ":(ow-iw)/2:(oh-ih)/2,format=bgra";
            _video = Run("-hide_banner -nostats -loglevel info " + input + " -map 0:v:0 -an -sn -vf " + vf + " -f rawvideo -pix_fmt bgra pipe:1", fromPipe, "video");
            _audio = Run("-hide_banner -nostats -loglevel info " + input + " -map 0:a:0 -vn -sn -ac 2 -ar 48000 -f s16le pipe:1", fromPipe, "audio");
            if (_video != null) new Thread(() => ReadVideo(_video)) { IsBackground = true, Name = "ffmpeg video RX" + (_rx + 1) }.Start();
            if (_audio != null)
            {
                _sink = AudioSink();
                new Thread(() => ReadAudio(_audio, _sink)) { IsBackground = true, Name = "ffmpeg audio RX" + (_rx + 1) }.Start();
            }
        }

        private Process Run(string args, bool stdin, string what)
        {
            try
            {
                var psi = new ProcessStartInfo(_ffmpeg, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = stdin, RedirectStandardOutput = true, RedirectStandardError = true
                };
                var p = Process.Start(psi);
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) OnLog(what, e.Data); };
                p.BeginErrorReadLine();
                return p;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "RX{Rx} FFmpeg: could not start the {What} decoder", _rx + 1, what);
                return null;
            }
        }

        private static readonly Regex VideoLine = new Regex(@"Stream #\S+.*?Video: (\w+).*?, (\d{2,5})x(\d{2,5})", RegexOptions.Compiled);
        private static readonly Regex AudioLine = new Regex(@"Stream #\S+.*?Audio: (\w+).*?, (\d+) Hz, ([\w.]+)", RegexOptions.Compiled);

        private void OnLog(string what, string line)
        {
            if (_stopping) return;
            Match m;
            if (what == "video" && _size.Length == 0 && (m = VideoLine.Match(line)).Success)
            {
                _codec = m.Groups[1].Value;
                _size = m.Groups[2].Value + " x " + m.Groups[3].Value;
                Log.Information("RX{Rx} FFmpeg: {Codec} {Size}", _rx + 1, _codec, _size);
            }
            else if (what == "audio" && _audioInfo.Length == 0 && (m = AudioLine.Match(line)).Success)
            {
                int hz;
                int.TryParse(m.Groups[2].Value, out hz);
                string ch = m.Groups[3].Value == "stereo" ? "2 channels" : m.Groups[3].Value == "mono" ? "1 channel" : m.Groups[3].Value;
                _audioInfo = hz.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " Hz, " + ch;
                Log.Information("RX{Rx} FFmpeg: audio {Codec}, {Info}", _rx + 1, m.Groups[1].Value, _audioInfo);
            }
            else if (line.IndexOf("rror", StringComparison.Ordinal) >= 0 && line.IndexOf("does not contain any stream", StringComparison.Ordinal) < 0
                     && line.IndexOf("matches no streams", StringComparison.Ordinal) < 0)
                Log.Debug("RX{Rx} FFmpeg {What}: {Line}", _rx + 1, what, line);
        }

        /// <summary>The receiver's TS to both decoders.</summary>
        private void Feed(int gen)
        {
            var buf = new byte[188 * 348];
            Stream v = null, a = null;
            try { v = _video?.StandardInput.BaseStream; } catch { }
            try { a = _audio?.StandardInput.BaseStream; } catch { }
            while (!_stopping && gen == _gen)
            {
                var pipe = _pipe;
                if (pipe == null) break;
                int n = pipe.Read(buf, 0, buf.Length, 200);
                if (n <= 0) continue;
                if (v != null) { try { v.Write(buf, 0, n); v.Flush(); } catch { v = null; } }
                if (a != null) { try { a.Write(buf, 0, n); a.Flush(); } catch { a = null; } }
                if (v == null && a == null) break;
            }
            try { v?.Close(); } catch { }
            try { a?.Close(); } catch { }
        }

        // ------------------------------------------------------------------ picture

        private void ReadVideo(Process p)
        {
            Stream s;
            try { s = p.StandardOutput.BaseStream; } catch { return; }
            var buf = new byte[Frame];
            while (!_stopping)
            {
                int got = 0;
                while (got < Frame)
                {
                    int n;
                    try { n = s.Read(buf, got, Frame - got); } catch { n = 0; }
                    if (n <= 0) return;
                    got += n;
                }
                lock (_frameLock)
                {
                    if (_frame == null) _frame = new byte[Frame];
                    Buffer.BlockCopy(buf, 0, _frame, 0, Frame);
                }
                // One frame waiting at most: a busy screen drops frames rather than falling behind.
                if (Interlocked.Exchange(ref _painting, 1) == 0)
                    Dispatcher.UIThread.Post(Paint, DispatcherPriority.Render);
            }
        }

        private void Paint()
        {
            try
            {
                if (_stopping) return;
                if (_bitmap == null)
                {
                    _bitmap = new WriteableBitmap(new PixelSize(W, H), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    _image.Source = _bitmap;
                }
                using (var fb = _bitmap.Lock())
                {
                    lock (_frameLock)
                    {
                        if (_frame == null) return;
                        if (fb.RowBytes == W * 4) Marshal.Copy(_frame, 0, fb.Address, Frame);
                        else for (int y = 0; y < H; y++) Marshal.Copy(_frame, y * W * 4, fb.Address + y * fb.RowBytes, W * 4);
                        if (_shown == null) _shown = new byte[Frame];
                        Buffer.BlockCopy(_frame, 0, _shown, 0, Frame);
                    }
                }
                _image.InvalidateVisual();
            }
            catch (Exception ex) { Log.Debug(ex, "RX{Rx} FFmpeg: paint", _rx + 1); }
            finally { Interlocked.Exchange(ref _painting, 0); }
        }

        // ------------------------------------------------------------------ sound

        /// <summary>A program that plays raw 48 kHz stereo 16-bit PCM from its input.</summary>
        private Process AudioSink()
        {
            string[][] sinks =
            {
                new[] { "paplay", "--raw --format=s16le --rate=48000 --channels=2 --latency-msec=120 --client-name=DATV-OT --stream-name=\"RX " + (char)('A' + _rx) + "\"" },
                new[] { "pw-play", "--format=s16 --rate=48000 --channels=2 --latency=120ms -" },
                new[] { "aplay", "-q -t raw -f S16_LE -r 48000 -c 2 -B 150000 -" },
            };
            foreach (var sink in sinks)
            {
                string exe = Which(sink[0]);
                if (exe == null) continue;
                try
                {
                    var p = Process.Start(new ProcessStartInfo(exe, sink[1]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true });
                    p.ErrorDataReceived += (s, e) => { };
                    p.BeginErrorReadLine();
                    Log.Information("RX{Rx} FFmpeg: sound through {Sink}", _rx + 1, sink[0]);
                    return p;
                }
                catch (Exception ex) { Log.Debug(ex, "RX{Rx} FFmpeg: {Sink} did not start", _rx + 1, sink[0]); }
            }
            Log.Warning("RX{Rx} FFmpeg: no sound player found (paplay, pw-play or aplay): picture only. " +
                        "Install one: sudo apt install pulseaudio-utils", _rx + 1);
            return null;
        }

        private static string Which(string name)
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin").Split(':'))
            {
                try { string f = Path.Combine(dir, name); if (File.Exists(f)) return f; } catch { }
            }
            return null;
        }

        private void ReadAudio(Process p, Process sink)
        {
            Stream s, o = null;
            try { s = p.StandardOutput.BaseStream; } catch { return; }
            try { o = sink?.StandardInput.BaseStream; } catch { }
            var buf = new byte[4800 * 4];   // 100 ms
            while (!_stopping)
            {
                int n;
                try { n = s.Read(buf, 0, buf.Length); } catch { n = 0; }
                if (n <= 0) return;
                if (o == null) continue;
                n &= ~1;
                double gain = _mute ? 0 : opentuner.MediaPlayers.VolumeCurve.CubicVolume(_volume) / 100.0;
                if (gain < 0.999)
                {
                    for (int i = 0; i < n; i += 2)
                    {
                        int v = (short)(buf[i] | (buf[i + 1] << 8));
                        v = (int)(v * gain);
                        buf[i] = (byte)v; buf[i + 1] = (byte)(v >> 8);
                    }
                }
                try { o.Write(buf, 0, n); o.Flush(); } catch { o = null; }
            }
        }

        // ------------------------------------------------------------------ the rest

        public void Stop()
        {
            if (!Playing && _video == null && _audio == null) return;
            _stopping = true;
            Interlocked.Increment(ref _gen);
            Playing = false;
            _pipe = null;
            foreach (var p in new[] { _video, _audio, _sink })
            {
                if (p == null) continue;
                try { if (!p.HasExited) p.Kill(); } catch { }
                try { p.Dispose(); } catch { }
            }
            _video = _audio = _sink = null;
            Log.Information("RX{Rx} FFmpeg: stop", _rx + 1);
        }

        public void SetVolume(int volume) { _volume = Math.Max(0, Math.Min(100, volume)); }
        public void SetMute(bool mute) { _mute = mute; }

        public string Snapshot(string folder, string baseName)
        {
            byte[] f;
            lock (_frameLock) f = _shown == null ? null : (byte[])_shown.Clone();
            if (f == null) return null;
            try
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, baseName + ".png");
                var bmp = new WriteableBitmap(new PixelSize(W, H), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                using (var fb = bmp.Lock())
                {
                    if (fb.RowBytes == W * 4) Marshal.Copy(f, 0, fb.Address, Frame);
                    else for (int y = 0; y < H; y++) Marshal.Copy(f, y * W * 4, fb.Address + y * fb.RowBytes, W * 4);
                }
                bmp.Save(path);
                return path;
            }
            catch (Exception ex) { Log.Warning(ex, "RX{Rx} FFmpeg: snapshot failed", _rx + 1); return null; }
        }

        public void MediaInfo(out string size, out string audio) { size = _size; audio = _audioInfo; }

        public void Dispose()
        {
            Stop();
        }
    }
}
