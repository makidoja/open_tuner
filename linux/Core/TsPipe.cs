using System;
using System.Threading;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Bounded byte queue between a receiver's UDP TS socket (writer) and a
    /// video player (reader). Reads block until data arrives, the pipe is
    /// flushed (retune / loss of lock) or it is closed.
    /// </summary>
    public sealed class TsPipe
    {
        private readonly byte[] _buf;
        private int _head, _count;
        private readonly object _lock = new object();
        private bool _closed;
        private long _generation;      // bumped on Flush, so a blocked reader can notice
        public long BytesIn { get; private set; }

        public TsPipe(int capacity = 4 * 1024 * 1024)
        {
            _buf = new byte[capacity];
        }

        public int Count { get { lock (_lock) return _count; } }

        /// <summary>Sees every write (any thread), e.g. the UDP stream output. Must not block.</summary>
        public Action<TsPipe, byte[], int, int> Tap { get; set; }

        public void Write(byte[] data, int offset, int length)
        {
            if (length <= 0) return;
            try { Tap?.Invoke(this, data, offset, length); } catch { }
            lock (_lock)
            {
                if (_closed) return;
                BytesIn += length;
                // Overflow (player stalled): drop the oldest data, keep it live.
                if (length > _buf.Length) { offset += length - _buf.Length; length = _buf.Length; }
                int free = _buf.Length - _count;
                if (length > free)
                {
                    int drop = length - free;
                    _head = (_head + drop) % _buf.Length;
                    _count -= drop;
                }
                int tail = (_head + _count) % _buf.Length;
                int first = Math.Min(length, _buf.Length - tail);
                Buffer.BlockCopy(data, offset, _buf, tail, first);
                if (first < length) Buffer.BlockCopy(data, offset + first, _buf, 0, length - first);
                _count += length;
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>
        /// Read up to <paramref name="max"/> bytes. Waits up to
        /// <paramref name="timeoutMs"/> for data. Returns 0 on timeout,
        /// -1 when closed.
        /// </summary>
        public int Read(byte[] dest, int offset, int max, int timeoutMs)
        {
            lock (_lock)
            {
                long gen = _generation;
                int deadline = Environment.TickCount + timeoutMs;
                while (_count == 0 && !_closed)
                {
                    int left = deadline - Environment.TickCount;
                    if (left <= 0) return 0;
                    Monitor.Wait(_lock, left);
                    if (gen != _generation) return 0;
                }
                if (_closed && _count == 0) return -1;
                int n = Math.Min(max, _count);
                int first = Math.Min(n, _buf.Length - _head);
                Buffer.BlockCopy(_buf, _head, dest, offset, first);
                if (first < n) Buffer.BlockCopy(_buf, 0, dest, offset + first, n - first);
                _head = (_head + n) % _buf.Length;
                _count -= n;
                return n;
            }
        }

        public void Flush()
        {
            lock (_lock)
            {
                _head = 0; _count = 0;
                _generation++;
                Monitor.PulseAll(_lock);
            }
        }

        public void Close()
        {
            lock (_lock)
            {
                _closed = true;
                Monitor.PulseAll(_lock);
            }
        }

        public void Reopen()
        {
            lock (_lock)
            {
                _closed = false;
                _head = 0; _count = 0;
                _generation++;
            }
        }
    }
}
