using System;
using opentuner.MediaSources.WinterHill;

namespace opentuner
{
    public partial class MainForm
    {
        public bool BackendSourceInitialised
        {
            get { return source_connected && videoSource != null; }
        }

        public void BackendSetVolume(int tuner, int volume)
        {
            volume = Math.Max(0, Math.Min(100, volume));
            RememberAudio(tuner, volume);

            if (opentuner.MediaSources.Network.StreamMix.IsStreamWindow(tuner))
            {
                // A stream window: the stream source sets its player's volume.
                try { opentuner.MediaSources.Network.StreamMix.Net.ModernApplyVolume(tuner, volume); } catch { }
                return;
            }

            if (videoSource != null)
            {
                try { videoSource.ModernApplyVolume(tuner, volume); } catch { }
                if (videoSource is WinterHillSource) return;
            }

            if (_mediaPlayers == null || tuner < 0 || tuner >= _mediaPlayers.Count || _mediaPlayers[tuner] == null)
                return;

            try { _mediaPlayers[tuner].SetVolume(volume); }
            catch { }
        }

        // ---- sticky QO-100 spectrum (modern window) ----

        public bool BackendShowQo100Spectrum
        {
            get { return _settings != null && _settings.show_qo100_spectrum; }
            set
            {
                if (_settings == null || _settings.show_qo100_spectrum == value) return;
                _settings.show_qo100_spectrum = value;
                try { _settingsManager.SaveSettings(_settings); } catch { }
            }
        }

        // ---- sticky mute / volume (modern window) ----

        public bool BackendRememberAudio
        {
            get { return _settings != null && _settings.remember_audio; }
        }

        public bool BackendMuteAtStartup
        {
            get { return _settings != null && _settings.mute_at_startup; }
        }

        public bool BackendRememberedMuted(int tuner)
        {
            return _settings != null && _settings.audio_muted != null && tuner >= 0 &&
                tuner < _settings.audio_muted.Length && _settings.audio_muted[tuner];
        }

        public int BackendRememberedVolume(int tuner)
        {
            if (_settings == null || _settings.audio_volume == null || tuner < 0 || tuner >= _settings.audio_volume.Length)
                return 60;
            int v = _settings.audio_volume[tuner];
            return v > 0 && v <= 100 ? v : 60;
        }

        private void RememberAudio(int tuner, int volume)
        {
            int n = GlobalDefines.MaxReceivers;
            if (_settings == null || tuner < 0 || tuner >= n) return;
            if (_settings.audio_muted == null || _settings.audio_muted.Length < n)
            { var a = new bool[n]; if (_settings.audio_muted != null) Array.Copy(_settings.audio_muted, a, _settings.audio_muted.Length); _settings.audio_muted = a; }
            if (_settings.audio_volume == null || _settings.audio_volume.Length < n)
            { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = _settings.audio_volume != null && i < _settings.audio_volume.Length ? _settings.audio_volume[i] : 60; _settings.audio_volume = a; }

            bool mute = volume <= 0;
            bool changed = _settings.audio_muted[tuner] != mute;
            _settings.audio_muted[tuner] = mute;
            if (!mute) _settings.audio_volume[tuner] = volume;

            // Save straight away on mute / unmute so it survives a crash;
            // volume moves are saved when the app closes.
            if (changed && _settings.remember_audio)
                try { _settingsManager.SaveSettings(_settings); } catch { }
        }

        public int BackendGetVolume(int tuner)
        {
            WinterHillSource winterHill = videoSource as WinterHillSource;
            if (winterHill != null)
                return winterHill.ModernGetVolume(tuner);

            if (_mediaPlayers == null || tuner < 0 || tuner >= _mediaPlayers.Count || _mediaPlayers[tuner] == null)
                return 0;

            try { return _mediaPlayers[tuner].GetVolume(); }
            catch { return 0; }
        }

        public void BackendEnsureAudible(int tuner)
        {
            WinterHillSource winterHill = videoSource as WinterHillSource;
            if (winterHill != null)
            {
                winterHill.ModernEnsureAudible(tuner, 60);
                return;
            }

            int current = BackendGetVolume(tuner);
            if (current <= 0)
                BackendSetVolume(tuner, 60);
        }
    }
}
