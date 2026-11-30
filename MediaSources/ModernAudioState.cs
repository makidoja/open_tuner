using opentuner.MediaSources.Longmynd;
using opentuner.MediaSources.Minitiouner;

// Modern window volume / mute: each source keeps its own DefaultMuted / DefaultVolume
// (re-applied whenever video starts), so the modern controls write through to them.
// Without this the source re-muted (or un-muted) a receiver the user had just changed.
namespace opentuner.MediaSources.Minitiouner
{
    public partial class MinitiounerSource
    {
        public override void ModernApplyVolume(int device, int volume)
        {
            if (_settings == null || device < 0 || device >= _settings.DefaultMuted.Length || device >= muted.Length) return;
            bool mute = volume <= 0;
            _settings.DefaultMuted[device] = mute;
            muted[device] = mute;
            if (!mute) { _settings.DefaultVolume[device] = (uint)volume; preMute[device] = volume; }
            if (device < _media_player.Count && _media_player[device] != null)
                try { _media_player[device].SetVolume(mute ? 0 : volume); } catch { }
        }
    }
}

namespace opentuner.MediaSources.Longmynd
{
    public partial class LongmyndSource
    {
        public override void ModernApplyVolume(int device, int volume)
        {
            if (_settings == null || device != 0) return;
            bool mute = volume <= 0;
            _settings.DefaultMuted = mute;
            muted = mute;
            if (!mute) { _settings.DefaultVolume = (uint)volume; preMute = volume; }
            if (_media_player != null)
                try { _media_player.SetVolume(mute ? 0 : volume); } catch { }
        }
    }
}

namespace opentuner.MediaSources.WinterHill
{
    public partial class WinterHillSource
    {
        public override void ModernApplyVolume(int device, int volume)
        {
            ModernSetVolume(device, volume);
        }
    }
}
