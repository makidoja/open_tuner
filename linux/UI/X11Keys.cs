using System;
using System.Runtime.InteropServices;
using Serilog;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// Reads the keyboard state directly from X11 (XQueryKeymap). Used in full
    /// screen, where the native video window can receive the key events so
    /// Avalonia never sees Esc / F11 (Ubuntu GNOME / XWayland).
    /// </summary>
    internal sealed class X11Keys : IDisposable
    {
        private const string LibX11 = "libX11.so.6";
        [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
        [DllImport(LibX11)] private static extern byte XKeysymToKeycode(IntPtr display, IntPtr keysym);
        [DllImport(LibX11)] private static extern int XQueryKeymap(IntPtr display, byte[] keys);

        private const int XK_Escape = 0xff1b;
        private const int XK_F11 = 0xffc8;

        private IntPtr _display;
        private readonly byte _esc, _f11;
        private readonly byte[] _map = new byte[32];

        public bool Available => _display != IntPtr.Zero;

        public X11Keys()
        {
            try
            {
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return;
                _display = XOpenDisplay(IntPtr.Zero);
                if (_display == IntPtr.Zero) return;
                _esc = XKeysymToKeycode(_display, (IntPtr)XK_Escape);
                _f11 = XKeysymToKeycode(_display, (IntPtr)XK_F11);
            }
            catch (Exception ex)
            {
                Log.Information("X11 key polling unavailable: " + ex.Message);
                _display = IntPtr.Zero;
            }
        }

        /// <summary>True while Esc or F11 is held down.</summary>
        public bool ExitKeyDown()
        {
            if (_display == IntPtr.Zero) return false;
            try
            {
                XQueryKeymap(_display, _map);
                return Down(_esc) || Down(_f11);
            }
            catch { return false; }
        }

        private bool Down(byte code)
        {
            return code != 0 && (_map[code >> 3] & (1 << (code & 7))) != 0;
        }

        public void Dispose()
        {
            if (_display != IntPtr.Zero)
            {
                try { XCloseDisplay(_display); } catch { }
                _display = IntPtr.Zero;
            }
        }
    }
}
