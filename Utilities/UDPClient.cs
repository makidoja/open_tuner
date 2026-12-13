using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WebSocketSharp;
using Serilog;

namespace opentuner.Utilities
{
    public class UDPClient
    {
        private UdpClient udpClient;
        private int port;
        private bool isListening;
        private bool isStopped;
        private Thread listenThread;
        
        private int _id;
        private volatile string lastRemoteAddress = "";
        private volatile int lastRemotePort = 0;

        public event EventHandler<byte[]> DataReceived;
        public event EventHandler<bool> ConnectionStatusChanged;

        public int getID() { return _id; }

        // When the receiver is on this PC (an SDR receiver at 127.0.0.1), take packets from
        // this PC only: a PicoTuner on the network also sends status here, and mixing the two
        // made the lock flap every second and sent the tunes to the PicoTuner.
        public bool LoopbackOnly { get; set; }

        // Expose the most recent packet sender. This is particularly useful for
        // PicoTuner/WinterHill UDP mode, where status packets provide the authoritative
        // receiver IP even if a stale or local PC address was saved in settings.
        public string LastRemoteAddress { get { return lastRemoteAddress; } }
        public int LastRemotePort { get { return lastRemotePort; } }

        // Stop the listener loop first, then close the socket: closing it under a running loop
        // threw on every exit (fix from DH1RK's fork, issue #16).
        public void Close()
        {
            bool wasListening = isListening;
            isListening = false;
            for (int i = 0; wasListening && (i < 50) && !isStopped; i++)
                Thread.Sleep(10);
            udpClient?.Close();
        }

        public UDPClient(int port)
        {
            this.port = port;
            udpClient = new UdpClient(port);
            isListening = false;
            listenThread = new Thread(ListenForData);
        }

        // Listens on a multicast group (from DH1RK's fork): several receivers can share the port.
        public UDPClient(int port, IPAddress multicastGroup)
        {
            this.port = port;
            udpClient = new UdpClient(AddressFamily.InterNetwork);
            udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            udpClient.JoinMulticastGroup(multicastGroup);
            isListening = false;
            listenThread = new Thread(ListenForData);
        }

        public UDPClient(int port, int ID)
        {
            _id = ID;
            this.port = port;
            udpClient = new UdpClient(port);
            isListening = false;
            listenThread = new Thread(ListenForData);
        }


        public void Connect()
        {
            if (!isListening)
            {
                isListening = true;
                isStopped = false;
                listenThread.Start();

                OnConnectionStatusChanged(true);
            }
        }

        public void Disconnect()
        {
            if (isListening)
            {
                isListening = false;
                for (int i = 0; (i < 50) && !isStopped; i++) // wait till thread is stopped. max. 0.5 Seconds
                {
                    Thread.Sleep(100);
                }
//                listenThread.Join(); // Wait for the thread to finish
                udpClient.Close();

                OnConnectionStatusChanged(false);
            }
        }

        private void ListenForData()
        {
            IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);

            try
            {
                while (isListening)
                {
                    if (0 != udpClient.Available)
                    {
                        byte[] receivedBytes = udpClient.Receive(ref remoteEndPoint);
                        if (LoopbackOnly && remoteEndPoint != null && !IPAddress.IsLoopback(remoteEndPoint.Address))
                            continue;
                        if (remoteEndPoint != null)
                        {
                            lastRemoteAddress = remoteEndPoint.Address.ToString();
                            lastRemotePort = remoteEndPoint.Port;
                        }

                        try
                        {
                            OnDataReceived(receivedBytes);
                        }
                        catch (Exception ex)
                        {
                            Log.Error("OnDataReceived event failed: " + ex.Message);
                        }
                    }
                    else
                    {
                        Thread.Sleep(25);
                    }
                }
                isStopped = true;
            }
            catch (Exception ex)
            {
                Log.Error("Listen for UDP Data Exception: "  + this.port.ToString() + " : "+  ex.Message);
                OnConnectionStatusChanged(false);
                isStopped = true;
            }
        }

        protected virtual void OnDataReceived(byte[] data)
        {
            DataReceived?.Invoke(this, data);
        }

        protected virtual void OnConnectionStatusChanged(bool status)
        {
            ConnectionStatusChanged?.Invoke(this, status);
        }
    }
}
