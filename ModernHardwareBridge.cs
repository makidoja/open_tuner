using opentuner.MediaSources.WinterHill;
using opentuner.MediaSources.Minitiouner;
using opentuner.MediaSources.Longmynd;

namespace opentuner
{
    public partial class MainForm
    {
        private WinterHillSource BackendWinterHill()
        {
            return videoSource as WinterHillSource;
        }

        public bool BackendSupportsLnbPower
        {
            get
            {
                WinterHillSource wh = BackendWinterHill();
                if (wh != null) return wh.ModernSupportsLnbPower;
                LongmyndSource lm = videoSource as LongmyndSource;
                if (lm != null) return lm.ModernSupportsLnbPower;
                MinitiounerSource usb = videoSource as MinitiounerSource;
                return usb != null && usb.ModernSupportsLnbPower;
            }
        }

        public bool BackendDualPicoTunerEnabled
        {
            get
            {
                WinterHillSource wh = BackendWinterHill();
                return wh != null && wh.ModernDualPicoTunerEnabled;
            }
        }

        public int BackendGetLnbVoltage(int output)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) return wh.ModernGetLnbVoltage(output);
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) return lm.ModernGetLnbVoltage(output);
            MinitiounerSource usb = videoSource as MinitiounerSource;
            return usb == null ? 0 : usb.ModernGetLnbVoltage(output);
        }

        public void BackendSetLnbVoltage(int output, int volts)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) { wh.ModernSetLnbVoltage(output, volts); return; }
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) { lm.ModernSetLnbVoltage(output, volts); return; }
            MinitiounerSource usb = videoSource as MinitiounerSource;
            if (usb != null) usb.ModernSetLnbVoltage(output, volts);
        }

        public string BackendGetRfInput(int tuner)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) return wh.ModernGetRfInput(tuner);
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) return lm.ModernGetRfInput(tuner);
            MinitiounerSource usb = videoSource as MinitiounerSource;
            return usb == null ? "—" : usb.ModernGetRfInput(tuner);
        }

        public void BackendSetRfInput(int tuner, int input)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) { wh.ModernSetRfInput(tuner, input); return; }
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) { lm.ModernSetRfInput(tuner, input); return; }
            MinitiounerSource usb = videoSource as MinitiounerSource;
            if (usb != null) usb.ModernSetRfInput(tuner, input);
        }

        public long BackendGetOffset(int tuner)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) return wh.ModernGetOffset(tuner);
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) return lm.ModernGetOffset(tuner);
            MinitiounerSource usb = videoSource as MinitiounerSource;
            return usb == null ? 0 : usb.ModernGetOffset(tuner);
        }

        public void BackendSetOffset(int tuner, long offsetKHz)
        {
            WinterHillSource wh = BackendWinterHill();
            if (wh != null) { wh.ModernSetOffset(tuner, offsetKHz); return; }
            LongmyndSource lm = videoSource as LongmyndSource;
            if (lm != null) { lm.ModernSetOffset(tuner, offsetKHz); return; }
            MinitiounerSource usb = videoSource as MinitiounerSource;
            if (usb != null) usb.ModernSetOffset(tuner, offsetKHz);
        }

        public string BackendGetDeliverySystem(int tuner)
        {
            WinterHillSource wh = BackendWinterHill();
            return wh == null ? "DVB" : wh.ModernGetDeliverySystem(tuner);
        }

        public string BackendHardwareName
        {
            get
            {
                WinterHillSource wh = BackendWinterHill();
                return wh == null ? BackendDeviceName : wh.ModernHardwareName;
            }
        }
    }
}
