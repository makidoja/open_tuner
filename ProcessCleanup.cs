using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Serilog;

namespace opentuner
{
    /// <summary>
    /// No DATV-OT processes left behind. Helpers (sdrwh) go in a job that Windows ends when DATV-OT ends,
    /// even after a crash; on exit the process ends once the windows are closed (a receiver thread can no
    /// longer keep it running unseen); and at start, a hidden DATV-OT or a helper left from an earlier run
    /// (which would hold the receiver's UDP ports) is ended.
    /// </summary>
    internal static class ProcessCleanup
    {
        private static readonly string[] Helpers = { "sdrwh" };
        private static IntPtr _job = IntPtr.Zero;

        /// <summary>At start, before anything opens its ports.</summary>
        public static void EndLeftovers()
        {
            try
            {
                Process self = Process.GetCurrentProcess();
                string myPath = SafePath(self);
                string myDir = Path.GetDirectoryName(myPath ?? AppDomain.CurrentDomain.BaseDirectory) ?? "";
                bool otherVisible = false;
                foreach (Process p in Process.GetProcessesByName(self.ProcessName))
                {
                    if (p.Id == self.Id) continue;
                    if (myPath != null && !string.Equals(SafePath(p), myPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) { otherVisible = true; continue; }   // a running copy: leave it
                    Log.Warning("Ending a DATV-OT left running from an earlier session (no window, PID {Pid})", p.Id);
                    Kill(p);
                }
                if (otherVisible) return;   // its helpers are its own
                foreach (string name in Helpers)
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        string path = SafePath(p);
                        if (path == null || !path.StartsWith(myDir, StringComparison.OrdinalIgnoreCase)) continue;
                        Log.Warning("Ending {Name} left running from an earlier session (PID {Pid})", name, p.Id);
                        Kill(p);
                    }
            }
            catch (Exception ex) { Log.Warning(ex, "Checking for processes left from an earlier session"); }
        }

        /// <summary>A helper DATV-OT started: Windows ends it when DATV-OT ends, however it ends.</summary>
        public static void EndWithDatvOt(Process child)
        {
            try
            {
                if (child == null || child.HasExited) return;
                if (_job == IntPtr.Zero)
                {
                    IntPtr job = CreateJobObject(IntPtr.Zero, null);
                    if (job == IntPtr.Zero) return;
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                    IntPtr mem = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(info, mem, false);
                        if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, mem, (uint)size))
                        { CloseHandle(job); return; }
                    }
                    finally { Marshal.FreeHGlobal(mem); }
                    _job = job;   // kept open for DATV-OT's life: closing it (at exit) ends the helpers
                }
                if (!AssignProcessToJobObject(_job, child.Handle))
                    Log.Warning("Could not tie {Name} to DATV-OT (error {Err}): it is still stopped on exit", child.ProcessName, Marshal.GetLastWin32Error());
            }
            catch (Exception ex) { Log.Warning(ex, "Tying a helper to DATV-OT"); }
        }

        /// <summary>After the main window has closed and settings are saved: end the process, so no
        /// receiver, stream or network thread keeps a hidden DATV-OT running.</summary>
        public static void ExitNow(int code)
        {
            try { Log.Information("DATV-OT closed"); Log.CloseAndFlush(); } catch { }
            Environment.Exit(code);
        }

        private static string SafePath(Process p)
        {
            try { return p.MainModule?.FileName; } catch { return null; }
        }

        private static void Kill(Process p)
        {
            try { p.Kill(); p.WaitForExit(3000); } catch (Exception ex) { Log.Warning(ex, "Could not end PID {Pid}", p.Id); }
        }

        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
