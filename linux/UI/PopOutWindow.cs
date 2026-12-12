using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// A receiver's video in its own normal, resizable window. It gets its own player (mpv draws
    /// into a native window that cannot move between windows); the main window hands the stream
    /// over and takes it back when this closes. F11 switches it to full screen and back; Esc
    /// leaves full screen, or closes the window. Size and place are kept per receiver.
    /// </summary>
    public sealed class PopOutWindow : Window
    {
        public int Rx { get; }

        public PopOutWindow(int rx, Control video, string bounds)
        {
            Rx = rx;
            Title = "DATV-OT - RX " + (char)('A' + rx) + "   (F11 full screen, Esc or close puts it back)";
            Background = Brushes.Black;
            MinWidth = 320;
            MinHeight = 180;
            CanResize = true;
            Content = new Border { Background = Brushes.Black, Child = video };
            if (!Place(bounds))
            {
                Width = 960;
                Height = 540;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            KeyDown += OnKey;
        }

        private bool Place(string bounds)
        {
            if (string.IsNullOrWhiteSpace(bounds)) return false;
            string[] f = bounds.Split(',');
            int x, y, w, h;
            if (f.Length != 4 || !int.TryParse(f[0], out x) || !int.TryParse(f[1], out y) ||
                !int.TryParse(f[2], out w) || !int.TryParse(f[3], out h) || w < 320 || h < 180) return false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(x, y);
            Width = w;
            Height = h;
            return true;
        }

        /// <summary>"x,y,width,height" for the settings (only while a normal window).</summary>
        public string Bounds()
        {
            if (WindowState != WindowState.Normal) return null;
            return string.Join(",", Position.X.ToString(CultureInfo.InvariantCulture), Position.Y.ToString(CultureInfo.InvariantCulture),
                ((int)Width).ToString(CultureInfo.InvariantCulture), ((int)Height).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>M / F / Up / Down in this window (the main window decides what they do).</summary>
        public Func<Key, bool> MediaKey;

        public void ToggleFull()
        {
            WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        }

        /// <summary>Esc: leave full screen, else close (the video goes back to the main window).</summary>
        public void LeaveOrClose()
        {
            if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
            else Close();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.None && MediaKey != null && MediaKey(e.Key)) { e.Handled = true; return; }
            if (e.Key == Key.F11 || e.Key == Key.W)
            {
                WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
                else Close();
                e.Handled = true;
            }
        }
    }
}
