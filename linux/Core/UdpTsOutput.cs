using System;
using System.Net;
using System.Net.Sockets;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// A receiver's transport stream, untouched, to a UDP address and port (VLC, OBS, ffmpeg,
    /// another PC or a multicast group), as the original OpenTuner's UDP Stream: 7 TS packets
    /// (1316 bytes) per datagram.
    /// </summary>
    public sealed class UdpTsOutput : IDisposable
    {
        private const int Datagram = 7 * 188;
        private readonly object _lock = new object();
        private readonly byte[] _buf = new byte[Datagram];
        private int _fill;
        private UdpClient _udp;
        private IPEndPoint _to;
        private bool _warned;
        public long BytesSent { get; private set; }

        public bool Enabled { get { lock (_lock) return _udp != null; } }
        public string Target { get; private set; } = "";

        /// <summary>Start sending to host:port; false with a reason if the address is not usable.</summary>
        public bool Start(string host, int port, out string error)
        {
            error = null;
            IPAddress ip;
            if (!IPAddress.TryParse((host ?? "").Trim(), out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            { error = "not an IPv4 address: " + host; return false; }
            if (port < 1 || port > 65535) { error = "port out of range: " + port; return false; }
            lock (_lock)
            {
                StopLocked();
                _udp = new UdpClient(AddressFamily.InterNetwork);
                if (IsMulticast(ip)) _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
                else if (ip.Equals(IPAddress.Broadcast)) _udp.EnableBroadcast = true;
                _to = new IPEndPoint(ip, port);
                _fill = 0; _warned = false; BytesSent = 0;
                Target = ip + ":" + port;
            }
            return true;
        }

        public void Stop() { lock (_lock) StopLocked(); }

        private void StopLocked()
        {
            try { _udp?.Dispose(); } catch { }
            _udp = null;
            _fill = 0;
        }

        private static bool IsMulticast(IPAddress ip)
        {
            byte b = ip.GetAddressBytes()[0];
            return b >= 224 && b <= 239;
        }

        /// <summary>TS bytes from the receiver (any chunk size); whole datagrams go out.</summary>
        public void Write(byte[] data, int offset, int length)
        {
            lock (_lock)
            {
                if (_udp == null) return;
                while (length > 0)
                {
                    int n = Math.Min(length, Datagram - _fill);
                    Buffer.BlockCopy(data, offset, _buf, _fill, n);
                    _fill += n; offset += n; length -= n;
                    if (_fill == Datagram)
                    {
                        try { _udp.Send(_buf, Datagram, _to); BytesSent += Datagram; }
                        catch (Exception ex)
                        {
                            if (!_warned) { _warned = true; Log.Warning("UDP stream output to {To}: {Msg}", Target, ex.Message); }
                        }
                        _fill = 0;
                    }
                }
            }
        }

        public void Dispose() { Stop(); }
    }
}
