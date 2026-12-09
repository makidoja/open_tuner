using System;
using System.Diagnostics;
using System.IO;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Sits between a receiver's TsPipe and a video player. Neither mpv nor VLC shows AV1
    /// carried in a transport stream, so once the PMT says the video is AV1 the stream is
    /// handed to the player as Matroska (Av1TsToMatroska, from DH1RK's OpenTuner #306).
    /// Anything else, or no PMT within a few seconds, passes through unchanged.
    /// Read() follows TsPipe.Read: bytes, 0 = nothing yet (call again), -1 = closed.
    /// </summary>
    public sealed class Av1PipeReader
    {
        private const int DecisionMs = 4000;
        private readonly TsPipe _pipe;
        private readonly int _rx;
        private Av1TsToMatroska _conv = new Av1TsToMatroska();
        private int _mode;                                  // 0 = undecided, 1 = TS unchanged, 2 = Matroska
        private MemoryStream _pre = new MemoryStream();     // TS read while deciding
        private byte[] _preBytes; private int _prePos;
        private byte[] _chunk; private int _chunkPos;
        private readonly byte[] _tmp = new byte[65536];
        private Stopwatch _watch;

        public Av1PipeReader(TsPipe pipe, int rx = 0) { _pipe = pipe; _rx = rx; }

        /// <summary>True once the stream was found to be AV1 and is being converted.</summary>
        public bool IsAv1 => _mode == 2;

        public int Read(byte[] dest, int offset, int max, int timeoutMs)
        {
            if (max <= 0) return 0;
            if (_mode == 1)
            {
                if (_preBytes != null)
                {
                    int n = Math.Min(max, _preBytes.Length - _prePos);
                    Buffer.BlockCopy(_preBytes, _prePos, dest, offset, n);
                    _prePos += n;
                    if (_prePos >= _preBytes.Length) _preBytes = null;
                    if (n > 0) return n;
                }
                return _pipe.Read(dest, offset, max, timeoutMs);
            }
            if (_mode == 2)
            {
                if (_chunk == null && !_conv.Output.TryDequeue(out _chunk))
                {
                    int r = _pipe.Read(_tmp, 0, _tmp.Length, timeoutMs);
                    if (r <= 0) return r;
                    _conv.Push(_tmp, 0, r);
                    if (!_conv.Output.TryDequeue(out _chunk)) return 0;
                }
                int n = Math.Min(max, _chunk.Length - _chunkPos);
                Buffer.BlockCopy(_chunk, _chunkPos, dest, offset, n);
                _chunkPos += n;
                if (_chunkPos >= _chunk.Length) { _chunk = null; _chunkPos = 0; }
                return n;
            }

            // Undecided: read, analyse, keep a copy for the pass-through case.
            int got = _pipe.Read(_tmp, 0, _tmp.Length, timeoutMs);
            if (got < 0) return got;
            if (got > 0)
            {
                if (_watch == null) _watch = Stopwatch.StartNew();
                _pre.Write(_tmp, 0, got);
                _conv.Push(_tmp, 0, got);
            }
            if (_conv.Decision == Av1TsToMatroska.DecisionKind.Av1)
            {
                _mode = 2;
                _pre = null;
                Log.Information("RX{Rx}: AV1 in the transport stream (video PID {Pid}), played as Matroska", _rx + 1, _conv.VideoPid);
            }
            else if (_conv.Decision == Av1TsToMatroska.DecisionKind.Other || (_watch != null && _watch.ElapsedMilliseconds > DecisionMs))
            {
                if (_conv.Decision != Av1TsToMatroska.DecisionKind.Other)
                    Log.Information("RX{Rx}: no PMT within {Ms} ms, transport stream passed on unchanged", _rx + 1, DecisionMs);
                _mode = 1;
                _preBytes = _pre.ToArray(); _prePos = 0;
                _pre = null; _conv = null;
            }
            return 0;
        }
    }
}
