using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace opentuner.MediaPlayers
{
    /// <summary>What a player reports about a URL stream, for the TS Info tab.</summary>
    public sealed class StreamStats
    {
        public double InputBytesPerSec;     // network input rate (the stream's own bitrate)
        public double VideoKbps, AudioKbps, Fps, BufferSeconds;
        public long DroppedFrames;
        public string Container = "", VideoCodec = "", AudioCodec = "";
    }

    public abstract class OTMediaPlayer
    {
        /// <summary>URL stream figures for TS Info, or null if this player cannot tell.</summary>
        public virtual StreamStats GetStreamStats() { return null; }

        public abstract int getID();
        public abstract event EventHandler<MediaStatus> onVideoOut;
        public abstract void Initialize(CircularBuffer TSDataQueue);
        public abstract void Initialize(CircularBuffer TSDataQueue, int ID);

        public abstract void Close();
        public abstract void Play();
        public abstract void Stop();
        public abstract void SnapShot(string FileName);
        public abstract void SetVolume(int Volume);
        public abstract int GetVolume();

        public abstract string GetName();

        // ---- Network streams (v1.8.0): play a URL (RTMP, SRT, RTSP, HLS, HTTP, UDP, a file)
        // directly instead of the receiver's TS buffer. Not every player can.
        public virtual bool SupportsUrl => false;

        /// <summary>The URL being played, or null in TS buffer mode.</summary>
        public string CurrentUrl { get; protected set; }

        /// <summary>Network buffering in ms for URL playback.</summary>
        public int UrlCachingMs { get; set; } = 1500;

        public virtual void PlayUrl(string url)
        {
            throw new NotSupportedException(GetName() + " cannot play a URL");
        }

        /// <summary>Raised when a URL stream ends or fails (for reconnecting).</summary>
        public event EventHandler UrlEnded;
        protected void RaiseUrlEnded()
        {
            if (CurrentUrl != null) UrlEnded?.Invoke(this, EventArgs.Empty);
        }
    }
}
