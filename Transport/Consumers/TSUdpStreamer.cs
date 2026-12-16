using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Sockets;
using System.CodeDom;
using opentuner.MediaSources;
using Serilog;

namespace opentuner
{
    public class TSUdpStreamer
    {
        public CircularBuffer ts_data_queue = new CircularBuffer(GlobalDefines.CircularBufferStartingCapacity);

        object locker = new object();

        protected bool _stream;
        public bool stream
        {
            get
            {
                lock (locker)
                    return _stream;
            }
            set
            {
                lock (locker)
                    _stream = value;
            }
        }

        bool streaming = false;

        string udp_address = "";
        int udp_port = 0;

        private bool _running = false;
        private Thread _StreamThread = null;

        public event EventHandler<bool> onStreamStatusChange;

        public int ID { get { return _id; } }
        private int _id = 0;

        public TSUdpStreamer(string udp_address, int udp_port, int Id, OTSource TSSource)
        {
            this.udp_address = udp_address;
            this.udp_port = udp_port;
            this._id = Id;

            // register for TS Stream
            TSSource.RegisterTSConsumer(Id, ts_data_queue);

            streaming = false;

            _StreamThread = new Thread(worker_thread);
            _StreamThread.Start();
        }

        public void Close()
        {
            _running = false;
            _StreamThread?.Abort();
        }

        public void worker_thread()
        {
            _running = true;
            // Create a UDP client to send data to VLC
            UdpClient udpClient = new UdpClient();

            // Set the destination IP address and port of VLC
            IPAddress vlcIpAddress = IPAddress.Parse(udp_address); // replace with the actual IP address of VLC
            int vlcPort = udp_port;

            bool ts_sync = false;
            IPEndPoint target = new IPEndPoint(vlcIpAddress, vlcPort);
            byte[] pending = new byte[64 * 1024];
            int pendingLength = 0;
            byte[] datagram = new byte[7 * 188];

            try
            {
                while (_running)
                {

                    if (streaming == false && stream == true)
                    {
                        streaming = true;
                        ts_sync = false;

                        onStreamStatusChange?.Invoke(this, true);
                    }
                    else
                    {
                        if (streaming == true && stream == false)
                        {
                            streaming = false;
                            onStreamStatusChange?.Invoke(this, false);
                        }
                    }

                    if (!streaming)
                    {
                        // Not streaming: throw the data away, and wait for the next block.
                        pendingLength = 0;
                        if (ts_data_queue.WaitForData(1, 200)) ts_data_queue.Clear();
                        continue;
                    }

                    // Streaming: blocks, not bytes; datagrams of 7 TS packets (1316 bytes, as VLC,
                    // OBS and the original OpenTuner use); wait for data instead of polling.
                    if (!ts_data_queue.WaitForData(1, 200))
                        continue;
                    if (pendingLength == pending.Length) pendingLength = 0;   // never synced: start again
                    pendingLength += ts_data_queue.Dequeue(pending, pendingLength, pending.Length - pendingLength);

                    int pos = 0;
                    while (true)
                    {
                        if (!ts_sync)
                        {
                            while (pos < pendingLength && pending[pos] != 0x47) pos++;
                            if (pos >= pendingLength) break;
                            ts_sync = true;
                            Log.Debug("TS Synced");
                        }
                        // As many whole packets as are here, up to 7 per datagram, each starting 0x47.
                        int packets = 0;
                        while (packets < 7 && pos + (packets + 1) * 188 <= pendingLength && pending[pos + packets * 188] == 0x47)
                            packets++;
                        if (packets == 0)
                        {
                            if (pos + 188 <= pendingLength)
                            {
                                Log.Debug("TS Sync Lost");
                                ts_sync = false;
                                pos++;
                                continue;
                            }
                            break;   // a part packet: wait for the rest
                        }
                        // A short datagram only when no more data is waiting (keeps latency low).
                        // (Waits only when the datagram is short for lack of data, not at a sync loss.)
                        bool shortOfData = pos + (packets + 1) * 188 > pendingLength;
                        if (packets < 7 && shortOfData && ts_data_queue.Count >= 188)
                            break;
                        Buffer.BlockCopy(pending, pos, datagram, 0, packets * 188);
                        udpClient.Send(datagram, packets * 188, target);
                        pos += packets * 188;
                    }
                    if (pos > 0)
                    {
                        Buffer.BlockCopy(pending, pos, pending, 0, pendingLength - pos);
                        pendingLength -= pos;
                    }
                }
            }
            catch (ThreadAbortException)
            {
                //Log.Information("TS UDP Thread Closed");
                Thread.ResetAbort();
            }
        }
    }
}
