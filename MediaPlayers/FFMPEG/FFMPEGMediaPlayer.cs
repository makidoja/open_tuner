using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FlyleafLib;
using FlyleafLib.Controls.WinForms;
using FlyleafLib.MediaPlayer;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Serilog;
using LibVLCSharp.Shared;

namespace opentuner.MediaPlayers.FFMPEG
{
   
    public class FFMPEGMediaPlayer : OTMediaPlayer
    {
        private int player_volume = 0;

        public override event EventHandler<MediaStatus> onVideoOut;

        public Player player { get; set; }
        public Config config { get; set; }

        FlyleafHost media_player;

        MediaStream media_stream;

        CircularBuffer ts_data_queue;

        int _id = 0;

        public FFMPEGMediaPlayer( FlyleafHost MediaPlayer )
        {
            media_player = MediaPlayer;

            config = new Config();
            config.Video.BackgroundColor = System.Windows.Media.Colors.Black;
            config.Demuxer.AllowTimeouts = false;
            
            config.Player.MinBufferDuration = TimeSpan.FromSeconds(1.5).Ticks;
            config.Decoder.MaxAudioFrames = 40;
            config.Demuxer.BufferDuration = TimeSpan.FromSeconds(10).Ticks;

            player = new Player(config);
            
            media_player.Player = player;
            player.OpenCompleted += Player_OpenCompleted;
            player.PlaybackStopped += Player_PlaybackStopped;

            media_player.Enabled = true;
        }

        private void Player_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
        }

        private void Player_BufferingStarted(object sender, EventArgs e)
        {
        }

        private void Player_PlaybackStopped(object sender, PlaybackStoppedArgs e)
        {
            Log.Information("FFMPEG : Playback Stopped");
        }

        private void Player_OpenCompleted(object sender, OpenCompletedArgs e)
        {
            Log.Information("FFMPEG : Open Completed");

            // OpenAsync is genuinely asynchronous. Calling Play() immediately after
            // OpenAsync() races the demuxer/player initialisation and can leave a locked
            // receiver with a black video surface. Start playback only once Flyleaf has
            // confirmed that the stream is open.
            try
            {
                if (!player.IsPlaying)
                    player.Play();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "FFMPEG : Could not start playback after open");
            }

            player.Audio.Volume = VolumeCurve.LinearVolume(player_volume);

            MediaStatus media_status = new MediaStatus();

            media_status.VideoCodec = player.Video.Codec;
            media_status.VideoWidth = Convert.ToUInt32(player.Video.Width);
            media_status.VideoHeight = Convert.ToUInt32(player.Video.Height);
            media_status.AudioCodec = player.Audio.Codec;
            media_status.AudioChannels = Convert.ToUInt32(player.Audio.Channels);
            media_status.AudioRate = Convert.ToUInt32(player.Audio.SampleRate);

            if (onVideoOut != null)
            {
                onVideoOut(this, media_status);
            }
        }

        public override void Initialize(CircularBuffer TSDataQueue)
        {
            Log.Information("FFMPEG: " + TSDataQueue.ToString());
           
            ts_data_queue = TSDataQueue;
            media_stream = new MediaStream(TSDataQueue);
            Log.Information("MediaStream: Open");
        }

        public override void Close()
        {
            if (player != null)
            {
                player.Dispose();
            }
            if (media_player != null)
            {
                media_player.Dispose();
            }
            if (media_stream != null)
            {
                media_stream.Dispose();
            }
        }

        public override void Play()
        {
            Log.Information("FFMPEG: Playing");

            ts_data_queue.Clear();

            media_stream.ts_sync = false;
            media_stream.end = false;
            Log.Information("FFMPEG Play: opening stream");

            // Playback is started from Player_OpenCompleted. This avoids the intermittent
            // black-window race caused by Play() being issued before OpenAsync finished.
            player.OpenAsync(media_stream);
        }
        public override void Stop()
        {
            Log.Information("FFMPEG Stop");
            media_stream.end = true;
            if (player.IsPlaying) { player.Stop(); }
        }

        public override void SnapShot(string FileName)
        {
            player.TakeSnapshotToFile(FileName);
        }

        public override void SetVolume(int Volume)
        {
            player_volume = Volume;
            player.Audio.Volume = VolumeCurve.LinearVolume(Volume);   // the slider is in dB
        }

        public override int GetVolume()
        {
            return player_volume;
        }

        public override string GetName()
        {
            return "FFMPEG";
        }

        public override int getID()
        {
            return _id;
        }

        public override void Initialize(CircularBuffer TSDataQueue, int ID)
        {
            _id = ID;
            Initialize(TSDataQueue);
        }
    }

    public class MediaStream : Stream
    {
        CircularBuffer ts_data_queue;
        public bool ts_sync = false;
        public bool end = false;

        BinaryWriter testFile = null;


        // AV1 in a transport stream goes to FFmpeg as Matroska (DH1RK #306); other streams pass unchanged.
        private readonly opentuner.Transport.Av1StreamAdapter _av1;

        public MediaStream(CircularBuffer TSDataQueue) 
        {
            ts_data_queue = TSDataQueue;
            _av1 = new opentuner.Transport.Av1StreamAdapter(TSDataQueue);
        }

        public override bool CanRead => throw new NotImplementedException();

        public override bool CanSeek { get { return false; } }

        public override bool CanWrite { get { return false; } }

        public override long Length { get { return 0; } }

        public override long Position { set { }  get { return 0; } }

        public override void Flush()
        {
            Log.Information("MediaStream: Flush");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_av1 != null)
            {
                int n = _av1.Read(buffer, offset, count, () => end);
                if (n >= 0)
                    return n;
                if (_av1.PassThroughStarted)
                    ts_sync = true;
            }
            return ReadTransportStream(buffer, offset, count);
        }

        private byte[] _chunk;

        private int ReadTransportStream(byte[] buffer, int offset, int count)
        {
            // Wait for 100 kB without spinning (the old loop had no sleep: a whole core while waiting).
            while (!ts_data_queue.WaitForData(100000, 100))
            {
                if (end == true)
                {
                    return 0;
                }
            }

            int queue_count = ts_data_queue.Count;   

            if (queue_count > 0)
            {
                byte raw_ts_data = 0;

                int buildLen = count-2;

                if (queue_count < buildLen)
                {
                    buildLen = queue_count;
                }

                // One atomic dequeue: the queue can be cleared between Count and Dequeue (retune, stop),
                // and the old byte loop then spun for ever logging.
                if (_chunk == null || _chunk.Length < Math.Max(1, buildLen)) _chunk = new byte[Math.Max(1, buildLen)];
                byte[] chunk = _chunk;   // reused: no allocation per read
                int received = ts_data_queue.Dequeue(chunk, 0, buildLen);
                int first = 0;
                if (!ts_sync)
                {
                    while (first < received && chunk[first] != 0x47) first++;
                    if (first < received) ts_sync = true;
                }
                int n = received - first;
                if (n > 0)
                {
                    Array.Copy(chunk, first, buffer, offset, n);
                    return n;
                }
                if (end) return 0;
                return ReadTransportStream(buffer, offset, count);   // nothing usable yet (0 would mean the end)
            }

            Log.Information("TS StreamInput: Shouldn't be here");
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Log.Information("MediaStream: Seeking " + offset.ToString() + "," + origin.ToString());
            return 0;
        }

        public override void SetLength(long value)
        {
            Log.Information("MediaStream: SetLength");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Log.Information("MediaStream: Write");
        }
    }
}
