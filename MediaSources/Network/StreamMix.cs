using System;
using System.Collections.Generic;
using System.Linq;
using opentuner.MediaPlayers;
using Serilog;

namespace opentuner.MediaSources.Network
{
    /// <summary>
    /// Streams and live receivers together (v1.8.2): with a tuner connected, extra windows
    /// beside the receivers play network streams (e.g. RX A/B live, RX C/D BATC streams), and
    /// any receiver window can be switched to a stream and back. The tuner source is not
    /// changed: its players are GatedPlayers that are closed while their window shows a stream,
    /// and the Network streams source plays the streams on the real players.
    /// </summary>
    public static class StreamMix
    {
        public static NetworkStreamSource Net { get; private set; }
        public static bool Active { get; private set; }
        /// <summary>Windows the tuner has.</summary>
        public static int TunerWindows { get; private set; }
        /// <summary>Windows on screen (tuner + extra stream windows).</summary>
        public static int ScreenWindows { get; private set; }

        private static readonly CircularBuffer[] EmptyQueues = System.Linq.Enumerable.Range(0, GlobalDefines.MaxReceivers).Select(i => new CircularBuffer(4096)).ToArray();
        private static List<OTMediaPlayer> _raw = new List<OTMediaPlayer>();
        private static List<OTMediaPlayer> _wrapped = new List<OTMediaPlayer>();

        /// <summary>Raised (on a worker thread) with a stream window's info line.</summary>
        public static event OTSource.SourceDataChange StreamWindowData;

        /// <summary>How many windows on screen for a tuner with this many receivers.</summary>
        public static int ScreenFor(int tunerWindows, int extra)
        {
            extra = Math.Max(0, Math.Min(2, extra));
            if (extra == 0 || tunerWindows >= 4) return tunerWindows;
            int n = tunerWindows + extra;
            return n >= 3 ? 4 : n;      // 3 windows would not tile: 2 x 2 instead
        }

        /// <summary>A tuner is connecting: plan the windows. Call before the players are made.</summary>
        public static int Begin(NetworkStreamSource net, int tunerWindows)
        {
            End();
            Net = net;
            TunerWindows = tunerWindows;
            ScreenWindows = net == null ? tunerWindows : ScreenFor(tunerWindows, net.Settings.ExtraWindows);
            Active = net != null;
            // A receiver window switched to a stream is for this session only: every CONNECT
            // starts with all receiver windows on the receiver (extra stream windows keep theirs).
            if (Active && net.Settings.Override != null)
            {
                bool any = false;
                for (int i = 0; i < net.Settings.Override.Length; i++) { any |= net.Settings.Override[i]; net.Settings.Override[i] = false; }
                if (any) { net.SaveSettings(); Log.Information("Stream windows: receiver windows back on the receiver at connect"); }
            }
            if (Active)
                Log.Information("Stream windows: {Tuner} receiver window(s), {Screen} on screen", TunerWindows, ScreenWindows);
            return ScreenWindows;
        }

        public static bool IsStreamWindow(int rx)
        {
            if (!Active || rx < 0) return false;
            if (rx >= TunerWindows) return true;
            var o = Net?.Settings.Override;
            return o != null && rx < o.Length && o[rx];
        }

        /// <summary>TS queue for a player: the tuner's, or an empty one for an extra stream window.</summary>
        public static CircularBuffer QueueFor(OTSource tuner, int nr)
        {
            if (Active && nr >= TunerWindows) return EmptyQueues[Math.Max(0, Math.Min(EmptyQueues.Length - 1, nr))];
            return tuner.GetVideoDataQueue(nr);
        }

        /// <summary>The source that owns a window's volume (the stream source for stream windows).</summary>
        public static OTSource SourceFor(OTSource tuner, int nr)
        {
            return IsStreamWindow(nr) && Net != null ? Net : tuner;
        }

        /// <summary>The players for the main form: receiver windows behind a gate, extra windows as they are.</summary>
        public static List<OTMediaPlayer> Wrap(List<OTMediaPlayer> raw)
        {
            _raw = raw ?? new List<OTMediaPlayer>();
            if (!Active) { _wrapped = _raw; return _raw; }
            _wrapped = new List<OTMediaPlayer>();
            for (int i = 0; i < _raw.Count; i++)
            {
                if (i < TunerWindows)
                {
                    var g = new GatedPlayer(_raw[i], i);
                    if (IsStreamWindow(i)) g.SetGated(true);
                    _wrapped.Add(g);
                }
                else _wrapped.Add(_raw[i]);
            }
            return _wrapped;
        }

        /// <summary>The tuner's own players (its receiver windows only).</summary>
        public static List<OTMediaPlayer> TunerPlayers(List<OTMediaPlayer> wrapped)
        {
            return Active ? wrapped.Take(TunerWindows).ToList() : wrapped;
        }

        /// <summary>The players exist: start the stream windows.</summary>
        public static void Attach()
        {
            if (!Active) return;
            Net.OnSourceData += ForwardStreamData;
            Net.AttachOverlay(_raw, IsStreamWindow);
        }

        private static void ForwardStreamData(int rx, OTSourceData data, string description)
        {
            if (IsStreamWindow(rx)) StreamWindowData?.Invoke(rx, data, description);
        }

        /// <summary>Stream browser PLAY / CHOOSE in a window (a receiver window becomes a stream window).</summary>
        public static string PlayIn(int rx, StreamEntry entry)
        {
            if (!Active || rx < 0 || rx >= ScreenWindows) return "No such window";
            if (rx < TunerWindows && !Net.Settings.Override[rx])
            {
                Net.Settings.Override[rx] = true;
                Log.Information("RX " + (char)('A' + rx) + ": receiver window now plays a stream");
            }
            if (rx < _wrapped.Count && _wrapped[rx] is GatedPlayer g) g.SetGated(true);
            return Net.Play(rx, entry);
        }

        /// <summary>Stream browser STOP: a receiver window goes back to the receiver.</summary>
        public static void StopIn(int rx)
        {
            if (!Active || rx < 0 || rx >= GlobalDefines.MaxReceivers) return;
            Net.StopWindow(rx);
            if (rx < TunerWindows && Net.Settings.Override[rx])
            {
                Net.Settings.Override[rx] = false;
                Net.SaveSettings();
                Log.Information("RX " + (char)('A' + rx) + ": back to the receiver");
                if (rx < _wrapped.Count && _wrapped[rx] is GatedPlayer g) g.SetGated(false);
            }
        }

        /// <summary>The tuner disconnects.</summary>
        public static void End()
        {
            if (Net != null)
            {
                Net.OnSourceData -= ForwardStreamData;
                try { Net.DetachOverlay(); } catch (Exception ex) { Log.Warning(ex, "Stream windows: detach"); }
            }
            Active = false;
            TunerWindows = ScreenWindows = 0;
            _raw = new List<OTMediaPlayer>();
            _wrapped = new List<OTMediaPlayer>();
        }
    }
}
