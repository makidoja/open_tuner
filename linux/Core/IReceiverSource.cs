using System;

namespace OpenTuner.Linux.Core
{
    /// <summary>A receiver back end: PicoTuner / WinterHill over IP, or a MiniTiouner on USB.</summary>
    public interface IReceiverSource : IDisposable
    {
        event Action<int, ReceiverStatus> StatusChanged;
        event Action<int, bool> LockChanged;

        bool Running { get; }
        /// <summary>Status is arriving from the hardware.</summary>
        bool Live { get; }
        /// <summary>Hardware is present (broadcast heard / device on USB) even if not connected.</summary>
        bool Seen { get; }

        TsPipe[] Pipes { get; }
        TsStats[] Stats { get; }

        void Start(LinuxSettings settings);
        void Stop();
        void Tune(int rx, long downlinkKHz, int symbolRate);
        void SetLnbVoltage(int input, int volts);
        ReceiverStatus GetStatus(int rx);
    }
}
