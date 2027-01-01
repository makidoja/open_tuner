using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static opentuner.MediaPlayers.MPV.LibMpv;

namespace opentuner.MediaPlayers.MPV
{
    public class MPVMediaPlayer : OTMediaPlayer
    {
        private byte[] _readBuffer;

        public delegate Int64 MyStreamCbReadFn(IntPtr cookie, IntPtr buf, Int64 numbytes);
        public delegate Int64 MyStreamCbSeekFn(IntPtr cookie, Int64 offset);
        public delegate void MyStreamCbCloseFn(IntPtr cookie);
        public delegate Int64 MyStreamCbSizeFn(IntPtr cookie);

        private IntPtr handler_ptr;
        private MyStreamCbOpenFn handler;

        private MyStreamCbReadFn readfn;
        private MyStreamCbCloseFn closefn;

        private CircularBuffer _videoBuffer;

        bool stopFlag = false;

        public override event EventHandler<MediaStatus> onVideoOut;
        private IntPtr _mpvHandle;

        private Int64 _videoViewHandle;
        private long _volume = 100;

        private int _id = 0;

        public override string GetName()
        {
            return "MPV";
        }

        private void debug(string msg)
        {
            //Log.Information("MPVMediaPlayer: " + msg);
        }

        public void startEventLoop()
        {
            Task.Run(() => {
                try
                {
                    EventLoop();
                }
                catch (Exception ex)
                {
                    debug("Eventloop Exception : " + ex.ToString());
                }
            });

        }

        public override StreamStats GetStreamStats()
        {
            if (_mpvHandle == IntPtr.Zero || CurrentUrl == null) return null;
            var s = new StreamStats();
            double v;
            if (D("cache-speed", out v)) s.InputBytesPerSec = v;
            if (D("video-bitrate", out v)) s.VideoKbps = v / 1000.0;
            if (D("audio-bitrate", out v)) s.AudioKbps = v / 1000.0;
            if (D("estimated-vf-fps", out v) || D("container-fps", out v)) s.Fps = v;
            if (D("demuxer-cache-duration", out v)) s.BufferSeconds = v;
            long a, b;
            long.TryParse(GetPropertyString("frame-drop-count") ?? "", out a);
            long.TryParse(GetPropertyString("decoder-frame-drop-count") ?? "", out b);
            s.DroppedFrames = a + b;
            s.Container = GetPropertyString("file-format") ?? "";
            s.VideoCodec = GetPropertyString("video-format") ?? "";
            s.AudioCodec = GetPropertyString("audio-codec-name") ?? "";
            return s;
        }

        private bool D(string name, out double v)
        {
            return double.TryParse(GetPropertyString(name) ?? "", System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) && !double.IsNaN(v);
        }

        public int GetPropertyInt(string propertyName)
        {
            mpv_get_property(_mpvHandle, GetUtf8Bytes(propertyName), mpv_format.MPV_FORMAT_INT64, out IntPtr buffer);
            return buffer.ToInt32();
        }

        public string GetPropertyString(string propertyName)
        {
            mpv_error error = mpv_get_property(_mpvHandle, GetUtf8Bytes(propertyName), mpv_format.MPV_FORMAT_STRING, out IntPtr buffer);

            if (error == mpv_error.MPV_ERROR_SUCCESS)
            {
                string ret = ConvertFromUtf8(buffer);
                mpv_free(buffer);
                return ret;
            }

            return "";
        }


        public void EventLoop()
        {
            while (true)
            {

                if (_mpvHandle == IntPtr.Zero)
                    break;

                IntPtr ptr = LibMpv.mpv_wait_event(_mpvHandle, -1);
                mpv_event evt = (mpv_event)Marshal.PtrToStructure(ptr, typeof(mpv_event));

                try
                {
                    switch (evt.event_id)
                    {
                        case (mpv_event_id.MPV_EVENT_END_FILE):
                            if (!stopFlag) RaiseUrlEnded();   // a network stream ended or failed
                            break;

                        case (mpv_event_id.MPV_EVENT_VIDEO_RECONFIG):
                            //reconfigureVideo();
                            break;

                        case (mpv_event_id.MPV_EVENT_LOG_MESSAGE):
                            var logdata = (mpv_event_log_message)Marshal.PtrToStructure(evt.data, typeof(mpv_event_log_message));
                            string mpvText = ConvertFromUtf8(logdata.text).Trim();
                            if (mpvText.Length > 0) Serilog.Log.Information("MPV: {Text}", mpvText);
                            break;

                        case (mpv_event_id.MPV_EVENT_PLAYBACK_RESTART):
                            MediaStatus info = new MediaStatus();

                            int width = GetPropertyInt("dwidth");
                            int height = GetPropertyInt("dheight");

                            info.VideoHeight = (uint)height;
                            info.VideoWidth = (uint)width;

                            //string data = GetPropertyString("audio-device-list");
                            string data = "";

                            //data = GetPropertyString("video-format");
                            
                            data = GetPropertyString("video-codec");
                            info.VideoCodec = data;
                            data = GetPropertyString("audio-codec-name");
                            info.AudioCodec = data;
                            data = GetPropertyString("audio-device");
                            debug(data);
                            data = GetPropertyString("audio-params/channel-count");
                            uint.TryParse(data, out info.AudioChannels);
                            data = GetPropertyString("audio-params/samplerate");
                            uint.TryParse(data, out info.AudioRate);

                            onVideoOut?.Invoke(this,info);
                            break;
                        default: debug("MPV Event: " + evt.event_id.ToString()); break;
                    }
                }
                catch (Exception ex)
                {
                    debug(ex.ToString());
                }
            }

            debug("Closing Event Loop");

        }

        public MPVMediaPlayer(Int64 VideoViewHandle)
        {
            handler = StreamCBOpenFN;
            handler_ptr = Marshal.GetFunctionPointerForDelegate(handler);
            _videoViewHandle = VideoViewHandle;
        }

        bool ts_sync = false;

        // AV1 in a transport stream goes to mpv as Matroska (DH1RK #306); other streams pass unchanged.
        private opentuner.Transport.Av1StreamAdapter _av1;

        Int64 MyStreamReadFn(IntPtr cookie, IntPtr buf, Int64 numbytes)
        {
            if (stopFlag == true)
                return 0;

            try
            {
                var av1 = _av1;
                if (av1 != null)
                {
                    byte[] converted = new byte[numbytes];
                    int n = av1.Read(converted, 0, (int)numbytes, () => stopFlag);
                    if (n == 0)
                        return 0;
                    if (n > 0)
                    {
                        Marshal.Copy(converted, 0, buf, n);
                        return n;
                    }
                    if (av1.PassThroughStarted)
                        ts_sync = true;
                }

                // Dequeue in one atomic call: the buffer can be cleared between a Count check and a
                // Dequeue (retune, stop). The old byte-by-byte loop then never advanced, logging
                // "Failing to dequeue" without end (1 GB of log) and freezing the player (as fixed for VLC).
                int request = (int)Math.Max(1, Math.Min(numbytes, 65536));
                if (_readBuffer == null || _readBuffer.Length < request) _readBuffer = new byte[request];
                byte[] data = _readBuffer;   // reused: no allocation per read
                int waitStart = Environment.TickCount;
                while (true)
                {
                    if (stopFlag == true)
                        return 0;

                    int waited = Environment.TickCount - waitStart;
                    if (_videoBuffer.Count >= 2000 || waited >= 1000)
                    {
                        int received = _videoBuffer.Dequeue(data, 0, request);
                        if (received > 0)
                        {
                            int first = 0;
                            if (!ts_sync)
                            {
                                while (first < received && data[first] != 0x47)
                                    first++;
                                if (first == received)
                                    continue;   // no sync byte in this block: read on
                                ts_sync = true;
                            }
                            int n = received - first;
                            Marshal.Copy(data, first, buf, n);
                            return n;
                        }
                    }

                    if (waited > 5000)
                    {
                        Log.Information("MyStream : Read Timeout");
                        return 0;
                    }

                    _videoBuffer.WaitForData(2000, 50);   // woken as data arrives (was a 5 ms polling loop)
                }
            }
            catch (Exception ex)
            {
                Log.Information("Stream Read Callback Exception: " + ex.Message);
            }

            Log.Information("TS StreamInput: Shouldn't be here");

            return 0;
        }

        void MyStreamCloseFn(IntPtr cookie)
        {
            debug("Close Callback Called");
        }


        int StreamCBOpenFN(String userdata, String uri, ref MPV_STREAM_CB_INFO info)
        {
            debug("StreamCBOpenFN Called");
            //debug(userdata);
            //debug(uri);

            readfn = MyStreamReadFn;
            closefn = MyStreamCloseFn;

            info.ReadFn = Marshal.GetFunctionPointerForDelegate(readfn);
            info.CloseFn = Marshal.GetFunctionPointerForDelegate(closefn);

            return 0;
        }

        public static IntPtr AllocateUtf8IntPtrArrayWithSentinel(string[] arr, out IntPtr[] byteArrayPointers)
        {
            int numberOfStrings = arr.Length + 1; // add extra element for extra null pointer last (sentinel)
            byteArrayPointers = new IntPtr[numberOfStrings];
            IntPtr rootPointer = Marshal.AllocCoTaskMem(IntPtr.Size * numberOfStrings);
            for (int index = 0; index < arr.Length; index++)
            {
                var bytes = LibMpv.GetUtf8Bytes(arr[index]);
                IntPtr unmanagedPointer = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, unmanagedPointer, bytes.Length);
                byteArrayPointers[index] = unmanagedPointer;
            }
            Marshal.Copy(byteArrayPointers, 0, rootPointer, numberOfStrings);
            return rootPointer;
        }

        private void DoMpvCommand(params string[] args)
        {
            IntPtr[] byteArrayPointers;
            var mainPtr = AllocateUtf8IntPtrArrayWithSentinel(args, out byteArrayPointers);
            LibMpv.mpv_command(_mpvHandle, mainPtr);
            foreach (var ptr in byteArrayPointers)
            {
                Marshal.FreeHGlobal(ptr);
            }
            Marshal.FreeHGlobal(mainPtr);
        }

        public override void Close()
        {
            if (_mpvHandle != IntPtr.Zero)
            {
                LibMpv.mpv_destroy(_mpvHandle);
                _mpvHandle = IntPtr.Zero;
            }
        }

        public override int GetVolume()
        {
            return (int)_volume;
        }

        public override void Initialize(CircularBuffer TSDataQueue)
        {
            _videoBuffer = TSDataQueue;
        }

        public override bool SupportsUrl => true;

        public override void PlayUrl(string url)
        {
            debug("play URL " + url);
            Start(url);
        }

        public override void Play()
        {
            Start(null);
        }

        // url == null: the receiver's TS buffer (as before); else the URL itself.
        private void Start(string url)
        {
            CurrentUrl = url;
            ts_sync = false;
            stopFlag = false;
            _av1 = url == null && _videoBuffer != null ? new opentuner.Transport.Av1StreamAdapter(_videoBuffer) : null;

            if (_mpvHandle != IntPtr.Zero)
            {
                debug("Destroy");
                LibMpv.mpv_destroy(_mpvHandle);
            }

            _mpvHandle = LibMpv.mpv_create();

            debug("start event loop");
            startEventLoop();


            mpv_initialize(_mpvHandle);
            // Warnings too: audio underruns and A/V resyncs show in the log (a short audio drop just
            // after a station starts was reported with MPV).
            mpv_request_log_messages(_mpvHandle, "warn");
            // A stream must end (END_FILE) so it can be reconnected; the TS buffer stays open.
            mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("keep-open"), LibMpv.GetUtf8Bytes(url == null ? "always" : "no"));
            // FFmpeg 9 drops every H.265 picture that refers to a lost one, until the next clean keyframe:
            // on a weak signal the picture froze for longer. Show them, as FFmpeg 7 did.
            mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("vd-lavc-show-all"), LibMpv.GetUtf8Bytes("yes"));
            if (url == null)
            {
                // A live receiver arrives in real time: starting with nothing in hand, the audio ran dry
                // a few seconds in (about a second of silence, then smooth). Gather half a second first.
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("cache"), LibMpv.GetUtf8Bytes("yes"));
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("cache-pause-initial"), LibMpv.GetUtf8Bytes("yes"));
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("cache-pause-wait"), LibMpv.GetUtf8Bytes("0.5"));
            }
            if (url != null)
            {
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("cache"), LibMpv.GetUtf8Bytes("yes"));
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("cache-secs"),
                    LibMpv.GetUtf8Bytes((Math.Max(200, UrlCachingMs) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
                mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("network-timeout"), LibMpv.GetUtf8Bytes("10"));
            }
            //var windowID = _videoView.Handle.ToInt64();
            var windowID = _videoViewHandle;
            LibMpv.mpv_set_option(_mpvHandle, LibMpv.GetUtf8Bytes("wid"), LibMpv.mpv_format.MPV_FORMAT_INT64, ref windowID);

            //mpv_stream_cb_add_ro(_mpvHandle, "myprotocol", "", handler_ptr);
            mpv_stream_cb_add_ro(_mpvHandle, "myprotocol", "", handler);

            _videoBuffer.Clear();

            DoMpvCommand("loadfile", url ?? "myprotocol://fake");
            //DoMpvCommand("loadfile", "udp://127.0.0.1:4003");        }
        }

        public override void SetVolume(int Volume)
        {
            _volume = Volume;
            if (_mpvHandle != IntPtr.Zero)
            {
                try
                {
                    long mpvVolume = VolumeCurve.CubicVolume(Volume);   // the slider is in dB
                    LibMpv.mpv_set_option(_mpvHandle, LibMpv.GetUtf8Bytes("volume"), mpv_format.MPV_FORMAT_INT64, ref mpvVolume);
                }
                catch (Exception ex)
                {
                    Log.Information("Error setting volume for MediaPlayer MPV: " + ex.Message);
                }
            }
        }

        public override void SnapShot(string FileName)
        {
            Log.Information("MPV Snapshot: " + Path.GetDirectoryName(FileName) + "\\");

            if (_mpvHandle != IntPtr.Zero)
            {
                LibMpv.mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("screenshot-directory"), LibMpv.GetUtf8Bytes(Path.GetDirectoryName(FileName) + "\\"));
                LibMpv.mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("screenshot-template"), LibMpv.GetUtf8Bytes("ot_mpv_%n"));
                LibMpv.mpv_set_option_string(_mpvHandle, LibMpv.GetUtf8Bytes("screenshot-format"), LibMpv.GetUtf8Bytes("png"));
                DoMpvCommand("screenshot", "video");
            }
        }

        public override void Stop()
        {
            stopFlag = true;
            if (_mpvHandle != IntPtr.Zero)
            {
                LibMpv.mpv_destroy(_mpvHandle);
                _mpvHandle = IntPtr.Zero;
            }
        }

        public override int getID()
        {
            return _id;
        }

        public override void Initialize(CircularBuffer TSDataQueue, int ID)
        {
            _id = ID;
            Initialize(TSDataQueue);
        }
    }
}
