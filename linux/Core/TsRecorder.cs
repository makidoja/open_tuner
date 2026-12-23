using System;
using System.IO;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// A receiver's transport stream, untouched, to a .ts file (as the Windows RECORD): plays in VLC,
    /// mpv or ffmpeg, and keeps every programme and PID as received.
    /// </summary>
    public sealed class TsRecorder : IDisposable
    {
        private readonly object _lock = new object();
        private FileStream _file;
        public string Path { get; private set; } = "";
        public long Bytes { get; private set; }
        public DateTime Started { get; private set; }
        public bool Recording { get { lock (_lock) return _file != null; } }

        public bool Start(string path, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                lock (_lock)
                {
                    StopLocked();
                    _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
                    Path = path; Bytes = 0; Started = DateTime.Now;
                }
                Log.Information("Recording to {Path}", path);
                return true;
            }
            catch (Exception ex) { error = ex.Message; Log.Warning(ex, "Recording could not start: {Path}", path); return false; }
        }

        /// <summary>From the TS tap (any thread).</summary>
        public void Write(byte[] data, int offset, int length)
        {
            lock (_lock)
            {
                if (_file == null) return;
                try { _file.Write(data, offset, length); Bytes += length; }
                catch (Exception ex) { Log.Warning(ex, "Recording stopped: {Path}", Path); StopLocked(); }
            }
        }

        public void Stop() { lock (_lock) StopLocked(); }

        private void StopLocked()
        {
            if (_file == null) return;
            try { _file.Flush(); _file.Dispose(); } catch { }
            _file = null;
            Log.Information("Recording ended: {Path}, {Mb:F1} MB", Path, Bytes / 1048576.0);
        }

        public void Dispose() { Stop(); }
    }
}
