using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using opentuner.MediaSources.Minitiouner.HardwareInterfaces;
using Serilog;

namespace OpenTuner.Linux.Core.Usb
{
    public enum UsbNimKind { Ftdi, PicoTuner }

    /// <summary>What was found on USB, before anything is opened.</summary>
    public sealed class UsbNimDetection
    {
        public UsbNimKind Kind;
        public string Name = "";
        public UsbDeviceInfo Main;      // FTDI: I2C on interface A, RX A TS on B. PicoTuner: the device.
        public UsbDeviceInfo Second;    // FTDI dual-tuner boards: RX B TS on this chip's interface B.
        public int Receivers => Kind == UsbNimKind.PicoTuner || Second != null ? 2 : 1;
        public override string ToString() { return Name + " (" + Receivers + " receiver" + (Receivers == 1 ? "" : "s") + ")"; }
    }

    /// <summary>
    /// MiniTiouner NIM over USB on Linux, through libusb: the FTDI FT2232H
    /// module (MiniTiouner Express / S / Pro 2 / BATC V2) or a PicoTuner in
    /// USB mode, which speaks the same FTDI MPSSE protocol. A port of the
    /// Windows FTDIInterface (D2XX) and PicoTunerInterface (LibUsbDotNet):
    /// the I2C byte sequences, GPIO pins and start-up are the same, so the
    /// shared stv0910 / stv6120 / NimThread code drives it unchanged.
    /// </summary>
    public sealed class UsbNimInterface : MTHardwareInterface
    {
        public const int FtdiVendor = 0x0403, Ft2232hProduct = 0x6010;
        private const uint I2cTimeout = 1000, TsTimeout = 250;
        private const int UsbPacket = 512;   // high speed: 2 status bytes at the start of every packet

        private readonly UsbNimDetection _found;
        private readonly bool _ftdi;
        private IntPtr _main, _second;
        private int _i2cIface, _tsIface0, _tsIface1;
        private byte _i2cOut, _i2cIn;
        private readonly IntPtr[] _tsHandle = new IntPtr[2];
        private readonly byte[] _tsEp = new byte[2];
        private readonly List<KeyValuePair<IntPtr, int>> _claimed = new List<KeyValuePair<IntPtr, int>>();

        private readonly byte[] _out = new byte[600];
        private int _n;
        private readonly byte[] _in = new byte[600];
        private readonly byte[] _usbIn = new byte[4096];
        private readonly object _i2cLock = new object();

        private byte _gpioHigh, _gpioHighDir, _gpioLow, _gpioLowDir;

        /// <summary>Set when disconnecting: every NIM register access then throws, which ends the NIM thread.</summary>
        public volatile bool Stopping;

        public UsbNimInterface(UsbNimDetection found)
        {
            _found = found;
            _ftdi = found.Kind == UsbNimKind.Ftdi;
            if (_ftdi) { _gpioHigh = 0x6F; _gpioHighDir = 0xF1; }   // LNB bias off, 12 V, NIM not reset
            else { _gpioHigh = 0x01; _gpioHighDir = 0xFF; }
            _gpioLow = 0x00; _gpioLowDir = 0xFF;
        }

        public override bool RequireSerialTS => !_ftdi;   // PicoTuner: serial TS; FTDI: parallel into the FIFO
        public override string GetName => _found.Name;
        public int Receivers => _found.Receivers;

        // ------------------------------------------------------------ detection

        /// <summary>
        /// Find a MiniTiouner. preference: 0 = auto (PicoTuner, then FTDI),
        /// 1 = FTDI module, 2 = PicoTuner (USB). Uses sysfs, so it works
        /// before USB permissions are set up.
        /// </summary>
        public static UsbNimDetection Detect(int preference, out string message, IEnumerable<string> exclude = null)
        {
            var devices = UsbDeviceInfo.List();
            // A second USB receiver must not take the device(s) the first one has open.
            if (exclude != null)
            {
                var skip = new HashSet<string>(exclude);
                devices.RemoveAll(d => skip.Contains(d.SysPath));
            }
            foreach (var d in devices)
                if (d.Vendor == FtdiVendor || d.ProductName.IndexOf("Pico", StringComparison.OrdinalIgnoreCase) >= 0 || d.Vendor == 0x2E8A)
                    Log.Information("USB: {Device}", d.ToString());

            UsbNimDetection pico = null, ftdi = null;
            foreach (var d in devices)
            {
                bool named = d.ProductName.IndexOf("PicoTuner", StringComparison.OrdinalIgnoreCase) >= 0;
                foreach (var i in d.InterfaceNames) named |= i.IndexOf("PicoTuner", StringComparison.OrdinalIgnoreCase) >= 0;
                if (named && pico == null) pico = new UsbNimDetection { Kind = UsbNimKind.PicoTuner, Name = "PicoTuner (USB)", Main = d };
            }

            // FT2232H chips, identified by their EEPROM product string (as the Windows build).
            UsbDeviceInfo main = null, second = null, generic = null;
            var others = new List<UsbDeviceInfo>();   // FT2232H chips with a name we don't know
            string boardName = "";
            foreach (var d in devices)
            {
                if (d.Vendor != FtdiVendor || d.Product != Ft2232hProduct) continue;
                string p = d.ProductName;
                if (Has(p, "NIM DB tuner") || Has(p, "MiniTiouner_Pro_TS1")) { second = d; continue; }
                if (Has(p, "NIM tuner")) { main = d; boardName = "BATC V2 MiniTiouner"; continue; }
                if (Has(p, "MiniTiouner_Pro_TS2")) { main = d; boardName = "MiniTiouner Pro 2"; continue; }
                if (Has(p, "MiniTiouner-Express")) { main = d; boardName = "MiniTiouner Express"; continue; }
                if (Has(p, "MiniTiouner") || Has(p, "Minitiouner S")) { main = d; boardName = "MiniTiouner-S"; continue; }
                generic = generic ?? d;
                others.Add(d);
            }
            // Dual-tuner board whose second TS chip has a name we don't know: with exactly one
            // other FT2232H present, use it for RX B (a single-chip board just has none).
            if (main != null && second == null && others.Count == 1 && others[0] != main)
            {
                second = others[0];
                Serilog.Log.Warning("MiniTiouner USB: second TS chip not recognised by name ('{Name}'); using it for RX B", second.ProductName);
            }
            if (main == null && generic != null && preference == 1)
            {
                main = generic;   // FTDI chosen by hand: an FT2232H with a blank/unknown product string
                boardName = "FT2232H module ('" + generic.ProductName + "')";
            }
            if (main != null) ftdi = new UsbNimDetection { Kind = UsbNimKind.Ftdi, Name = boardName, Main = main, Second = second };

            UsbNimDetection pick = preference == 1 ? ftdi : preference == 2 ? pico : (pico ?? ftdi);
            if (pick != null) { message = "Found " + pick; return pick; }

            if (preference == 1)
                message = generic != null || second != null
                    ? "An FTDI FT2232H is connected but it is not a recognised MiniTiouner (product '" + (generic ?? second).ProductName + "')."
                    : "No MiniTiouner FTDI module found on USB (FT2232H, 0403:6010).";
            else if (preference == 2)
                message = "No PicoTuner found on USB. Check it is running the USB firmware and is plugged in.";
            else
                message = "No MiniTiouner (FTDI module or PicoTuner) found on USB.";
            return null;
        }

        private static bool Has(string s, string part) { return s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        public override byte hw_detect(ref uint i2c_port, ref uint ts_port, ref uint ts_port2, ref string detectedDeviceName, string i2c_serial, string ts_serial, string ts2_serial)
        {
            return hw_detect(ref i2c_port, ref ts_port, ref ts_port2, ref detectedDeviceName);
        }

        public override byte hw_detect(ref uint i2c_port, ref uint ts_port, ref uint ts_port2, ref string detectedDeviceName)
        {
            i2c_port = 0; ts_port = 1; ts_port2 = _found.Receivers > 1 ? 2u : 99u;
            detectedDeviceName = _found.Name;
            return 0;
        }

        // ------------------------------------------------------------ open / close

        public string OpenError { get; private set; } = "";

        public override byte hw_init(uint i2c_device, uint ts_device, uint ts_device2)
        {
            LibUsb.RegisterResolver();
            string err;
            _main = LibUsb.Open(_found.Main.Bus, _found.Main.Address, out err);
            if (_main == IntPtr.Zero) return Fail(_found.Name + ": " + err);

            if (_ftdi)
            {
                // FT2232H: interface A = MPSSE I2C (EP 0x02 out, 0x81 in), interface B = TS FIFO (EP 0x83 in).
                _i2cIface = 0; _i2cOut = 0x02; _i2cIn = 0x81;
                _tsIface0 = 1;
                if (!ClaimOrFail(_main, 0) || !ClaimOrFail(_main, 1)) return 1;
                _tsHandle[0] = _main; _tsEp[0] = 0x83;
                if (_found.Second != null)
                {
                    _second = LibUsb.Open(_found.Second.Bus, _found.Second.Address, out err);
                    if (_second == IntPtr.Zero) return Fail("second TS chip: " + err);
                    _tsIface1 = 1;
                    if (!ClaimOrFail(_second, 1)) return 1;
                    _tsHandle[1] = _second; _tsEp[1] = 0x83;
                }
                if (!FtdiSetup(_main, 0, latency: 16, mpsse: true)) return Fail("could not set the FTDI MPSSE mode");
                FtdiSetup(_main, 1, latency: 2, mpsse: false);
                if (_second != IntPtr.Zero) FtdiSetup(_second, 1, latency: 2, mpsse: false);
            }
            else
            {
                // PicoTuner: I2C EP 0x02 out / 0x81 in, TS for RX A on 0x83 (TS2), RX B on 0x84 (TS1).
                _i2cOut = 0x02; _i2cIn = 0x81;
                var map = UsbDescriptors.EndpointInterfaces(_main);
                _i2cIface = map.ContainsKey(_i2cIn) ? map[_i2cIn] : 0;
                _tsIface0 = map.ContainsKey(0x83) ? map[0x83] : 1;
                _tsIface1 = map.ContainsKey(0x84) ? map[0x84] : _tsIface0;
                if (!ClaimOrFail(_main, _i2cIface)) return 1;
                if (_tsIface0 != _i2cIface && !ClaimOrFail(_main, _tsIface0)) return 1;
                if (_tsIface1 != _tsIface0 && _tsIface1 != _i2cIface && !ClaimOrFail(_main, _tsIface1)) return 1;
                _tsHandle[0] = _main; _tsEp[0] = 0x83;
                _tsHandle[1] = _main; _tsEp[1] = 0x84;
            }
            Log.Information("USB NIM: {Name} open (I2C interface {I2c}, TS RX A interface {Ts0}{Ts1})", _found.Name, _i2cIface, _tsIface0,
                _tsHandle[1] != IntPtr.Zero ? ", RX B interface " + _tsIface1 : "");

            byte e = MpsseSync();
            if (e == 0) e = SetupIo();
            if (e == 0) e = NimReset();
            if (e != 0) return Fail("no reply from the MPSSE / NIM (I2C setup failed)");
            return 0;
        }

        private byte Fail(string why)
        {
            OpenError = why;
            Log.Error("USB NIM: " + why);
            hw_close();
            return 1;
        }

        private bool ClaimOrFail(IntPtr handle, int iface)
        {
            int r = LibUsb.Claim(handle, iface);
            if (r == 0) { _claimed.Add(new KeyValuePair<IntPtr, int>(handle, iface)); return true; }
            Fail("could not claim USB interface " + iface + ": " + LibUsb.Error(r) +
                (r == LibUsb.ErrorBusy ? " (is another program, e.g. a second OpenTuner, using it?)" : ""));
            return false;
        }

        /// <summary>FTDI vendor requests (as D2XX ResetDevice / SetLatency / SetBitMode / Purge). wIndex = interface + 1.</summary>
        private static bool FtdiSetup(IntPtr h, int iface, byte latency, bool mpsse)
        {
            ushort index = (ushort)(iface + 1);
            int r = 0;
            r |= Ctrl(h, 0x00, 0x0000, index);            // reset
            r |= Ctrl(h, 0x09, latency, index);            // latency timer (ms)
            if (mpsse)
            {
                r |= Ctrl(h, 0x0B, 0x0000, index);        // bit mode: reset
                r |= Ctrl(h, 0x0B, 0x0200, index);        // bit mode: MPSSE
            }
            r |= Ctrl(h, 0x00, 0x0001, index);            // purge RX
            r |= Ctrl(h, 0x00, 0x0002, index);            // purge TX
            Thread.Sleep(10);
            return r == 0;
        }

        private static int Ctrl(IntPtr h, byte request, ushort value, ushort index)
        {
            int r = LibUsb.libusb_control_transfer(h, 0x40, request, value, index, null, 0, 1000);
            if (r < 0) Log.Warning("FTDI control {Req:x2} {Val:x4}/{Idx}: {Err}", request, value, index, LibUsb.Error(r));
            return r < 0 ? 1 : 0;
        }

        public override void hw_close()
        {
            foreach (var c in _claimed)
            {
                try { LibUsb.libusb_release_interface(c.Key, c.Value); } catch { }
            }
            _claimed.Clear();
            if (_second != IntPtr.Zero) { try { LibUsb.libusb_close(_second); } catch { } _second = IntPtr.Zero; }
            if (_main != IntPtr.Zero) { try { LibUsb.libusb_close(_main); } catch { } _main = IntPtr.Zero; }
            _tsHandle[0] = _tsHandle[1] = IntPtr.Zero;
            Log.Information("USB NIM: closed");
        }

        // ------------------------------------------------------------ I2C transport

        private byte Send()
        {
            int sent;
            int r = LibUsb.libusb_bulk_transfer(_main, _i2cOut, _out, _n, out sent, I2cTimeout);
            int wanted = _n;
            _n = 0;
            if (r != 0 || sent != wanted)
            {
                Log.Warning("USB NIM: I2C write {Sent}/{Wanted}: {Err}", sent, wanted, LibUsb.Error(r));
                return 1;
            }
            return 0;
        }

        /// <summary>Read <paramref name="count"/> data bytes, dropping the 2 status bytes of every USB packet.</summary>
        private byte Receive(int count)
        {
            int have = 0;
            for (int attempt = 0; attempt < 60 && have < count; attempt++)
            {
                int got;
                int r = LibUsb.libusb_bulk_transfer(_main, _i2cIn, _usbIn, _usbIn.Length, out got, I2cTimeout);
                if (r != 0 && r != LibUsb.ErrorTimeout) { Log.Warning("USB NIM: I2C read: {Err}", LibUsb.Error(r)); return 1; }
                for (int p = 0; p < got; p += UsbPacket)
                {
                    int len = Math.Min(UsbPacket, got - p);
                    for (int k = 2; k < len && have < _in.Length; k++) _in[have++] = _usbIn[p + k];
                }
            }
            return have >= count ? (byte)0 : (byte)1;
        }

        private void Drain()
        {
            int got;
            for (int i = 0; i < 20; i++)
            {
                int r = LibUsb.libusb_bulk_transfer(_main, _i2cIn, _usbIn, _usbIn.Length, out got, 50);
                if (r != 0 || got <= 2) break;
            }
        }

        private void Put(byte b) { _out[_n++] = b; }

        private byte MpsseSync()
        {
            Drain();
            foreach (byte bad in _ftdi ? new byte[] { 0xAA, 0xAB } : new byte[] { 0xAA })
            {
                // A bad command echoes 0xFA, cmd: proves the MPSSE is listening.
                _n = 0; Put(bad);
                if (Send() != 0 || Receive(2) != 0) return 1;
                if (_in[0] != 0xFA || _in[1] != bad)
                {
                    Log.Warning("USB NIM: MPSSE sync reply {A:x2} {B:x2} (expected FA {C:x2})", _in[0], _in[1], bad);
                    return 1;
                }
            }
            Log.Information("USB NIM: MPSSE synced");
            return 0;
        }

        private byte SetupIo()
        {
            _n = 0;
            Put(0x8A); Put(0x97); Put(0x8D);   // 60 MHz clock, no adaptive, no 3-phase
            if (Send() != 0) return 1;
            const ushort clockDivisor = 0x0095;
            Put(0x80); Put(_gpioLow); Put(_gpioLowDir);
            Put(0x82); Put(_gpioHigh); Put(_gpioHighDir);
            Put(0x86); Put((byte)(clockDivisor & 0xFF)); Put((byte)(clockDivisor >> 8));
            if (Send() != 0) return 1;
            Thread.Sleep(30);
            Put(0x85);                           // loopback off
            if (Send() != 0) return 1;
            Thread.Sleep(30);
            return 0;
        }

        private byte NimReset()
        {
            byte e = GpioHigh(0, false);
            Thread.Sleep(10);
            if (e != 0) return 1;
            GpioHigh(0, true);
            Thread.Sleep(10);
            return 0;
        }

        private byte GpioHigh(int pin, bool on)
        {
            lock (_i2cLock)
            {
                if (on) _gpioHigh |= (byte)(1 << pin); else _gpioHigh &= (byte)~(1 << pin);
                _n = 0; Put(0x82); Put(_gpioHigh); Put(_gpioHighDir);
                return Send();
            }
        }

        private byte GpioLow(int pin, bool on)
        {
            lock (_i2cLock)
            {
                if (on) _gpioLow |= (byte)(1 << pin); else _gpioLow &= (byte)~(1 << pin);
                _n = 0; Put(0x80); Put(_gpioLow); Put(_gpioLowDir);
                return Send();
            }
        }

        // I2C bit-banging through MPSSE: SDA/SCL on low byte bits 1/0. The FTDI
        // module keeps its LNB B outputs on low bits 4-7 (direction 0xF_).
        private byte DirHigh => (byte)(_ftdi ? 0xF0 : 0x10);
        private byte Low(byte bits) { return (byte)(bits | (_ftdi ? _gpioLow : 0)); }

        private void Start()
        {
            for (int c = 0; c < 4; c++) { Put(0x80); Put(Low(0x03)); Put((byte)(DirHigh | 0x03)); }
            for (int c = 0; c < 4; c++) { Put(0x80); Put(Low(0x01)); Put((byte)(DirHigh | 0x03)); }
        }

        private void Stop()
        {
            for (int c = 0; c < 4; c++) { Put(0x80); Put(Low(0x01)); Put((byte)(DirHigh | 0x03)); }
            for (int c = 0; c < 4; c++) { Put(0x80); Put(Low(0x03)); Put((byte)(DirHigh | 0x03)); }
            Put(0x80); Put(Low(0x03)); Put(DirHigh);
        }

        private byte SendByteCheckAck(byte b)
        {
            Put(0x80); Put(Low(0x00)); Put((byte)(DirHigh | 0x03));
            Put(0x11); Put(0x00); Put(0x00); Put(b);              // clock 1 byte out
            Put(0x80); Put(Low(0x00)); Put((byte)(DirHigh | 0x01));
            Put(0x27); Put(0x00); Put(0x87);                      // clock 1 bit in (ACK), send immediate
            byte e = Send();
            if (e == 0) e = Receive(1);
            if (e == 0 && (_in[0] & 0x01) != 0) e = 18;           // NAK
            return e;
        }

        private byte ReadByteSendNak(ref byte b)
        {
            Put(0x80); Put(Low(0x00)); Put((byte)(DirHigh | 0x03));
            Put(0x80); Put(Low(0x00)); Put((byte)(DirHigh | 0x01));
            Put(0x25); Put(0x00); Put(0x00); Put(0x87);           // clock 1 byte in, send immediate
            byte e = Send();
            if (e == 0) e = Receive(1);
            b = _in[0];
            return e;
        }

        private byte Output() { return Send(); }

        private void CheckStop()
        {
            if (Stopping) throw new OperationCanceledException("MiniTiouner disconnecting");
        }

        public override byte nim_read_reg8(byte addr, byte reg, ref byte val)
        {
            lock (_i2cLock)
            {
                byte err = 0;
                for (int timeout = 0; timeout < 100; timeout++)
                {
                    CheckStop();
                    for (int i = 0; i < 10; i++)
                    {
                        _n = 0; Start();
                        err = SendByteCheckAck(addr);
                        err |= SendByteCheckAck(reg);
                        Stop(); err |= Output();
                        if (err == 0) break;
                    }
                    if (err == 0)
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            _n = 0; Start();
                            err = SendByteCheckAck((byte)(addr | 0x01));
                            err |= ReadByteSendNak(ref val);
                            Stop(); err |= Output();
                            if (err == 0) break;
                        }
                    }
                    if (err == 0) break;
                }
                return err;
            }
        }

        public override byte nim_write_reg8(byte addr, byte reg, byte val)
        {
            lock (_i2cLock)
            {
                byte err = 0;
                for (int timeout = 0; timeout < 100; timeout++)
                {
                    CheckStop();
                    for (int i = 0; i < 10; i++)
                    {
                        _n = 0; Start();
                        err = SendByteCheckAck(addr);
                        err |= SendByteCheckAck(reg);
                        err |= SendByteCheckAck(val);
                        Stop(); err |= Output();
                        if (err == 0) break;
                    }
                    if (err == 0) break;
                }
                return err;
            }
        }

        public override byte nim_write_reg16(byte addr, ushort reg, byte val)
        {
            lock (_i2cLock)
            {
                byte err = 0;
                for (int timeout = 0; timeout < 100; timeout++)
                {
                    CheckStop();
                    for (int i = 0; i < 10; i++)
                    {
                        _n = 0; Start();
                        err = SendByteCheckAck(addr);
                        err |= SendByteCheckAck((byte)(reg >> 8));
                        err |= SendByteCheckAck((byte)(reg & 0xFF));
                        err |= SendByteCheckAck(val);
                        Stop(); err |= Output();
                        if (err == 0) break;
                    }
                    if (err == 0) break;
                }
                return err;
            }
        }

        public override byte nim_read_reg16(byte addr, ushort reg, ref byte val)
        {
            lock (_i2cLock)
            {
                byte err = 0;
                for (int timeout = 0; timeout < 100; timeout++)
                {
                    CheckStop();
                    for (int i = 0; i < 10; i++)
                    {
                        _n = 0; Start();
                        err = SendByteCheckAck(addr);
                        err |= SendByteCheckAck((byte)(reg >> 8));
                        err |= SendByteCheckAck((byte)(reg & 0xFF));
                        if (err == 0) break;
                    }
                    if (err == 0)
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            _n = 0; Start();
                            err = SendByteCheckAck((byte)(addr | 0x01));
                            err |= ReadByteSendNak(ref val);
                            Stop(); err |= Output();
                            if (err == 0) break;
                        }
                    }
                    if (err == 0) break;
                }
                return err;
            }
        }

        // ------------------------------------------------------------ LNB, LEDs

        public override byte hw_set_polarization_supply(byte lnb_num, bool supply_enable, bool supply_horizontal)
        {
            if (Stopping || _main == IntPtr.Zero) return 1;
            if (_ftdi)
            {
                // LNB A on the high byte (VSEL 7, enable 4); LNB B (Pro 2) on the low byte (VSEL 4, enable 5).
                if (lnb_num == 0)
                {
                    GpioHigh(7, supply_enable && supply_horizontal);
                    GpioHigh(4, supply_enable);
                }
                else
                {
                    GpioLow(4, supply_enable && supply_horizontal);
                    GpioLow(5, supply_enable);
                }
            }
            else
            {
                // PicoTuner: LNB A = VSEL 6 / enable 5, LNB B = VSEL 7 / enable 4 (high byte).
                if (lnb_num == 0)
                {
                    GpioHigh(6, supply_enable && supply_horizontal);
                    GpioHigh(5, supply_enable);
                }
                else
                {
                    GpioHigh(7, supply_enable && supply_horizontal);
                    GpioHigh(4, supply_enable);
                }
            }
            Log.Information("USB NIM: LNB {Lnb} {State}", lnb_num == 0 ? "A" : "B",
                !supply_enable ? "off" : supply_horizontal ? "18 V (H)" : "13 V (V)");
            return 0;
        }

        public override byte hw_ts_led(int led, bool setting)
        {
            if (!_ftdi || Stopping || _main == IntPtr.Zero) return 0;
            return GpioHigh(led == 0 ? 5 : 6, !setting);
        }

        // ------------------------------------------------------------ transport stream

        /// <summary>Read TS for a receiver (0 = RX A, 1 = RX B); strips the USB packet status bytes.</summary>
        public int ReadTs(int rx, byte[] raw, byte[] output)
        {
            IntPtr h = _tsHandle[rx];
            if (h == IntPtr.Zero) return -1;
            int got;
            int r = LibUsb.libusb_bulk_transfer(h, _tsEp[rx], raw, raw.Length, out got, TsTimeout);
            if (r != 0 && r != LibUsb.ErrorTimeout) return r == LibUsb.ErrorNoDevice ? -2 : -1;
            int n = 0;
            for (int p = 0; p < got; p += UsbPacket)
            {
                int len = Math.Min(UsbPacket, got - p);
                if (len > 2) { Buffer.BlockCopy(raw, p + 2, output, n, len - 2); n += len - 2; }
            }
            return n;
        }

        public bool HasTs(int rx) { return rx >= 0 && rx < 2 && _tsHandle[rx] != IntPtr.Zero; }

        public override byte transport_read(int device, ref byte[] data, ref uint bytesRead)
        {
            // Windows numbering: TS2 (1) feeds RX A, TS1 (0) feeds RX B.
            var raw = new byte[16384];
            int n = ReadTs(device == 1 ? 0 : 1, raw, data);
            bytesRead = n > 0 ? (uint)n : 0;
            return n < 0 ? (byte)1 : (byte)0;
        }

        public override byte transport_flush(int device)
        {
            int rx = device == 1 ? 0 : 1;
            IntPtr h = _tsHandle[rx];
            if (h == IntPtr.Zero) return 1;
            if (_ftdi) Ctrl(h, 0x00, 0x0001, (ushort)((rx == 0 ? _tsIface0 : _tsIface1) + 1));
            return 0;
        }
    }

    /// <summary>Which interface owns each endpoint, from the raw configuration descriptor.</summary>
    internal static class UsbDescriptors
    {
        public static Dictionary<byte, int> EndpointInterfaces(IntPtr handle)
        {
            var map = new Dictionary<byte, int>();
            var buf = new byte[1024];
            // GET_DESCRIPTOR (configuration 0)
            int n = LibUsb.libusb_control_transfer(handle, 0x80, 0x06, 0x0200, 0, buf, (ushort)buf.Length, 1000);
            if (n <= 0) return map;
            int iface = -1;
            for (int i = 0; i + 1 < n && buf[i] > 0; i += buf[i])
            {
                byte type = buf[i + 1];
                if (type == 0x04 && i + 2 < n) iface = buf[i + 2];
                else if (type == 0x05 && i + 2 < n && iface >= 0) map[buf[i + 2]] = iface;
            }
            Log.Information("USB NIM: endpoints {Map}", string.Join(", ", EndpointList(map)));
            return map;
        }

        private static IEnumerable<string> EndpointList(Dictionary<byte, int> map)
        {
            foreach (var kv in map) yield return "0x" + kv.Key.ToString("x2", CultureInfo.InvariantCulture) + "->if" + kv.Value;
        }
    }
}
