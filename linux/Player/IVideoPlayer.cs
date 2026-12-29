using System;
using Avalonia.Controls;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.Player
{
    /// <summary>A video player that plays a receiver's live TS from a <see cref="TsPipe"/>.</summary>
    public interface IVideoPlayer : IDisposable
    {
        /// <summary>The control that shows the video (added to the receiver panel).</summary>
        Control View { get; }
        string Name { get; }
        bool Playing { get; }
        void Play(TsPipe pipe);
        /// <summary>Network streams: play a URL directly (RTMP, SRT, RTSP, HLS, HTTP, UDP, a file).</summary>
        void PlayUrl(string url, int cachingMs);
        /// <summary>A URL stream ended or failed (for reconnecting).</summary>
        bool StreamEnded { get; }
        /// <summary>Video codec the decoder reports (URL streams), empty if unknown.</summary>
        string VideoCodecName { get; }
        void Stop();
        void SetVolume(int volume);   // 0..100
        void SetMute(bool mute);
        /// <summary>Save a PNG of the current frame; returns the path or null.</summary>
        string Snapshot(string folder, string baseName);
        /// <summary>What the decoder reports, for TS Info: picture size ("1280 x 720") and audio ("48,000 Hz, 2 channels"); empty if unknown.</summary>
        void MediaInfo(out string size, out string audio);
    }

    /// <summary>What a player reports about a URL stream, for the TS Info tab.</summary>
    public sealed class StreamStats
    {
        public double InputBytesPerSec;     // network input rate (the stream's own bitrate)
        public double VideoKbps, AudioKbps, Fps, BufferSeconds;
        public long DroppedFrames;
        public string Container = "", VideoCodec = "", AudioCodec = "";
    }

    /// <summary>Players that can report <see cref="StreamStats"/> (MPV).</summary>
    public interface IStreamStatsSource
    {
        StreamStats StreamStats();
    }

    public static class Players
    {
        /// <summary>
        /// Create the chosen player, falling back to VLC (and then to a
        /// placeholder) if its library is not installed.
        /// </summary>
        public static IVideoPlayer Create(string kind, int rx)
        {
            if (kind == "FFmpeg")
            {
                try { return new FfmpegPlayer(rx); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "FFmpeg player could not start ({Why}); using MPV", ex.Message); kind = "MPV"; }
            }
            if (kind == "MPV")
            {
                try { return new MpvPlayer(rx); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "MPV could not start; using VLC"); }
            }
            try { return new VlcPlayer(rx); }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "VLC could not start");
                return new NullPlayer("No video player library found.\n\nInstall VLC:  sudo apt install vlc\n" +
                    "or choose MPV (built in) in SETTINGS.\n\nDetails are in the log.");
            }
        }
    }

    /// <summary>Shown when no player library is available (and in screenshots).</summary>
    public sealed class NullPlayer : IVideoPlayer
    {
        private readonly TextBlock _text;
        public NullPlayer(string reason)
        {
            _text = new TextBlock
            {
                Text = reason ?? "",
                Foreground = Avalonia.Media.Brushes.Gray,
                FontSize = 14,
                TextAlignment = Avalonia.Media.TextAlignment.Center,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Margin = new Avalonia.Thickness(20)
            };
        }
        public Control View => _text;
        public string Name => "None";
        public bool Playing => false;
        public void Play(TsPipe pipe) { }
        public void PlayUrl(string url, int cachingMs) { }
        public bool StreamEnded => false;
        public string VideoCodecName => "";
        public void Stop() { }
        public void SetVolume(int volume) { }
        public void SetMute(bool mute) { }
        public string Snapshot(string folder, string baseName) { return null; }
        public void MediaInfo(out string size, out string audio) { size = ""; audio = ""; }
        public void Dispose() { }
    }
}
