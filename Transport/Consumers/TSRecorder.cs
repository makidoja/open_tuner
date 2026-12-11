using opentuner.MediaSources;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WebSocketSharp;

namespace opentuner
{
    public class TSRecorder
    {

        public CircularBuffer ts_data_queue = new CircularBuffer(GlobalDefines.CircularBufferStartingCapacity);

        object locker = new object();

        public event EventHandler<bool> onRecordStatusChange;

        protected bool _record;
        public bool record
        {
            get
            {
                lock (locker)
                    return _record;
            }
            set
            {
                lock (locker)
                    _record =value;
            }
        }

        /// <summary>Recording carries on through lost lock (setting): one file for a whole net.</summary>
        public static bool KeepThroughLostLock;

        /// <summary>Started by Auto Record: stops when the station drops, whatever the setting.</summary>
        public bool AutoStarted { get; set; }

        /// <summary>Added to the file name (e.g. the callsign); cleared when the recording stops.</summary>
        public string NameTag { get; set; }

        /// <summary>
        /// The receiver lost lock: stop recording unless recording carries on through lost
        /// lock. Returns true when it stopped (so the source clears its record button).
        /// </summary>
        public bool StopForLostLock()
        {
            if (!record) return false;
            if (KeepThroughLostLock && !AutoStarted) return false;
            record = false;
            return true;
        }

        public int ID { get { return _id; } }
        private int _id = 0;

        bool recording = false;
        string media_path = "";

        private bool _running = false;
        private Thread _recorderThread = null;

        public TSRecorder(string _media_path, int id, OTSource TSSource)
        {
            media_path = _media_path;
            this._id = id;

            // register for TS Stream
            TSSource.RegisterTSConsumer(id, ts_data_queue);

            recording = false;

            _recorderThread = new Thread(worker_thread);
            _recorderThread.Start();
        }

        private static string SafeTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return "";
            var sb = new StringBuilder();
            foreach (char c in tag.Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : (c == ' ' || c == '/' ? '-' : '\0'));
            string s = sb.ToString().Replace("\0", "");
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        public void Close()
        {
            // TODO: close file properly if recording when closing
            _running = false;
            _recorderThread?.Abort();
        }

        public void worker_thread()
        {
            _running = true;
            BinaryWriter binWriter = null;
            byte data;
            bool ts_sync = true;
            try
            {
                while (_running)
                {
                    if (recording == false && record == true)
                    {
                        // open a new file
                        Log.Information("recording");

                        string filename = DateTime.Now.ToString("yyyy-dd-M--HH-mm-ss") + "_" + _id + ".ts";
                        string tag = SafeTag(NameTag);
                        if (tag.Length > 0)
                            filename = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_RX" + (_id + 1) + "_" + tag + ".ts";

                        // if path doesn't exist then save in same folder
                        if (Directory.Exists(media_path))
                        {
                            filename = this.media_path + filename;
                        }
                        
                        binWriter = new BinaryWriter(File.Open(filename, FileMode.Create));
                        recording = true;
                        ts_sync = true;

                        ts_data_queue.Clear();

                        onRecordStatusChange?.Invoke(this, true);
                    }
                    else
                    {
                        if (recording == true && record == false)
                        {
                            Log.Information("stop recording");
                            recording = false;
                            AutoStarted = false;
                            NameTag = null;

                            // stop record
                            binWriter.Close();
                            binWriter.Dispose();
                            binWriter = null;

                            onRecordStatusChange?.Invoke(this, false);
                        }
                    }

                    int ts_data_count = ts_data_queue.Count;

                    if (ts_data_count > 0)
                    {
                        //if (_ts_data_queue.TryDequeue(out data))
                        //{                        
                        data = ts_data_queue.Dequeue();

                            if (record == true)
                            {

                                if (binWriter != null)
                                {
                                    if (ts_sync == true && data == 0x47)
                                    {
                                        Log.Information("TS Header Sync");
                                        ts_sync = false;
                                    }

                                    if (ts_sync == false)
                                    { 
                                        binWriter.Write(data);
                                    }
                                }
                            }
                        //}
                    }
                    else
                    {
                        Thread.Sleep(100);
                    }
                }
            }
            catch (ThreadAbortException)
            {
                //Log.Information("TS Recorder Thread: Closed");
                Thread.ResetAbort();
            }
        }
    }
}
