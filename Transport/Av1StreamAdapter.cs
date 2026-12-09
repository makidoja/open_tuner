// Ported from DH1RK's OpenTuner (https://github.com/DH1RK/open_tuner, commit f5911e3, issues #305/#306/#310), GPL-3.0.
using System;
using System.IO;
using System.Threading;
using Serilog;

namespace opentuner.Transport
{
    // Sits between the TS queue and a media player (FFMPEG, MPV, VLC; issue #306). None of them reads AV1 in a transport stream.
    // The first bytes are read and analysed until the PMT tells what the stream is: an AV1 stream goes to the player as Matroska
    // (see Av1TsToMatroska), everything else as the transport stream, unchanged (also when no PMT comes within a few seconds).
    public class Av1StreamAdapter
    {
        private readonly CircularBuffer _queue;
        private Av1TsToMatroska _converter = new Av1TsToMatroska();
        private byte[] _prebuffer;                   // TS bytes read for the analysis, given to the player first when the stream is not AV1
        private int _prebuffer_pos;
        private byte[] _chunk;                       // Matroska chunk that did not fit into the last read
        private int _chunk_pos;
        private int _mode = 0;                       // 0 = not decided, 1 = transport stream as it is, 2 = Matroska
        private bool _ts_sync = false;
        private const int DecisionTimeoutMs = 4000;

        public Av1StreamAdapter(CircularBuffer queue)
        {
            _queue = queue;
        }

        // true once the adapter handed out transport stream bytes of its own: the player must not look for 0x47 again then,
        // the bytes in the queue continue the stream where the adapter stopped
        public bool PassThroughStarted { get { return _mode == 1 && _ts_sync; } }

        // bytes in buffer (> 0), 0 = the stream ended (cancelled), -1 = no AV1: the caller reads the queue itself as it always did
        public int Read(byte[] buffer, int offset, int count, Func<bool> cancelled)
        {
            if (_mode == 0)
            {
                if (!Decide(cancelled))
                    return 0;
            }

            if (_mode == 2)
            {
                while (true)
                {
                    if (_chunk == null && !_converter.Output.TryDequeue(out _chunk))
                    {
                        if (cancelled())
                            return 0;

                        byte[] data = Take(65536);
                        if (data == null)
                            Thread.Sleep(1);
                        else
                            _converter.Push(data, 0, data.Length);
                        continue;
                    }

                    int n = Math.Min(count, _chunk.Length - _chunk_pos);
                    Buffer.BlockCopy(_chunk, _chunk_pos, buffer, offset, n);
                    _chunk_pos += n;
                    if (_chunk_pos >= _chunk.Length)
                    {
                        _chunk = null;
                        _chunk_pos = 0;
                    }
                    return n;
                }
            }

            // transport stream: first the bytes that were read for the analysis, then the caller reads the queue
            if (_prebuffer != null)
            {
                int n = 0;
                while (_prebuffer_pos < _prebuffer.Length && n < count)
                {
                    byte b = _prebuffer[_prebuffer_pos++];
                    if (!_ts_sync && b != 0x47)
                        continue;
                    _ts_sync = true;
                    buffer[offset + n++] = b;
                }
                if (_prebuffer_pos >= _prebuffer.Length)
                    _prebuffer = null;
                if (n > 0)
                    return n;
            }

            return -1;
        }

        private bool Decide(Func<bool> cancelled)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var prebuffer = new MemoryStream();

            while (_mode == 0)
            {
                if (cancelled())
                    return false;

                byte[] data = Take(65536);
                if (data == null)
                {
                    Thread.Sleep(1);
                }
                else
                {
                    prebuffer.Write(data, 0, data.Length);
                    _converter.Push(data, 0, data.Length);
                }

                if (_converter.Decision == Av1TsToMatroska.DecisionKind.Av1)
                    _mode = 2;
                else if (_converter.Decision == Av1TsToMatroska.DecisionKind.Other)
                    _mode = 1;
                else if (watch.ElapsedMilliseconds > DecisionTimeoutMs)
                {
                    Log.Information("AV1 converter: no PMT within " + DecisionTimeoutMs + " ms, transport stream is passed on unchanged");
                    _mode = 1;
                }
            }

            if (_mode == 1)
            {
                _prebuffer = prebuffer.ToArray();
                _prebuffer_pos = 0;
                _converter = null;
            }

            return true;
        }

        // the bytes that are in the queue now (at most max), null when there are none
        private byte[] Take(int max)
        {
            int n = Math.Min(_queue.Count, max);
            if (n <= 0)
                return null;
            byte[] data = new byte[n];
            int got = 0;
            while (got < n && _queue.Count > 0)
                data[got++] = _queue.Dequeue();
            if (got < n)
                Array.Resize(ref data, got);
            return data;
        }
    }
}
