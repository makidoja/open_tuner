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
        void Stop();
        void SetVolume(int volume);   // 0..100
        void SetMute(bool mute);
        /// <summary>Save a PNG of the current frame; returns the path or null.</summary>
        string Snapshot(string folder, string baseName);
        /// <summary>What the decoder reports, for TS Info: picture size ("1280 x 720") and audio ("48,000 Hz, 2 channels"); empty if unknown.</summary>
        void MediaInfo(out string size, out string audio);
    }

    public static class Players
    {
        /// <summary>
        /// Create the chosen player, falling back to VLC (and then to a
        /// placeholder) if its library is not installed.
        /// </summary>
        public static IVideoPlayer Create(string kind, int rx)
        {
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
                    "or MPV:  sudo apt install libmpv2  (then choose MPV in SETTINGS)\n\nDetails are in the log.");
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
        public void Stop() { }
        public void SetVolume(int volume) { }
        public void SetMute(bool mute) { }
        public string Snapshot(string folder, string baseName) { return null; }
        public void MediaInfo(out string size, out string audio) { size = ""; audio = ""; }
        public void Dispose() { }
    }
}
