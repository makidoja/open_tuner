using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Serilog;

namespace OpenTuner.Linux.Core.Usb
{
    /// <summary>
    /// Minimal libusb-1.0 binding (installed by default on Ubuntu / Debian /
    /// Fedora as libusb-1.0.so.0). Enough for the MiniTiouner FTDI module and
    /// the PicoTuner USB mode: open by bus/address, claim interfaces, detach
    /// the kernel ftdi_sio driver, bulk and vendor control transfers.
    /// </summary>
    internal static class LibUsb
    {
        private const string Lib = "libusb-1.0";

        public const int Success = 0;
        public const int ErrorAccess = -3;
        public const int ErrorNoDevice = -4;
        public const int ErrorBusy = -6;
        public const int ErrorTimeout = -7;

        [DllImport(Lib)] public static extern int libusb_init(out IntPtr ctx);
        [DllImport(Lib)] public static extern void libusb_exit(IntPtr ctx);
        [DllImport(Lib)] public static extern IntPtr libusb_get_device_list(IntPtr ctx, out IntPtr list);
        [DllImport(Lib)] public static extern void libusb_free_device_list(IntPtr list, int unrefDevices);
        [DllImport(Lib)] public static extern byte libusb_get_bus_number(IntPtr dev);
        [DllImport(Lib)] public static extern byte libusb_get_device_address(IntPtr dev);
        [DllImport(Lib)] public static extern int libusb_get_device_descriptor(IntPtr dev, byte[] desc);
        [DllImport(Lib)] public static extern int libusb_open(IntPtr dev, out IntPtr handle);
        [DllImport(Lib)] public static extern void libusb_close(IntPtr handle);
        [DllImport(Lib)] public static extern int libusb_set_auto_detach_kernel_driver(IntPtr handle, int enable);
        [DllImport(Lib)] public static extern int libusb_kernel_driver_active(IntPtr handle, int iface);
        [DllImport(Lib)] public static extern int libusb_detach_kernel_driver(IntPtr handle, int iface);
        [DllImport(Lib)] public static extern int libusb_claim_interface(IntPtr handle, int iface);
        [DllImport(Lib)] public static extern int libusb_release_interface(IntPtr handle, int iface);
        [DllImport(Lib)] public static extern int libusb_get_string_descriptor_ascii(IntPtr handle, byte index, byte[] data, int length);
        [DllImport(Lib)] public static extern int libusb_bulk_transfer(IntPtr handle, byte endpoint, byte[] data, int length, out int transferred, uint timeoutMs);
        [DllImport(Lib)] public static extern int libusb_control_transfer(IntPtr handle, byte requestType, byte request, ushort value, ushort index, byte[] data, ushort length, uint timeoutMs);
        [DllImport(Lib)] public static extern IntPtr libusb_strerror(int code);

        private static bool _resolver;

        /// <summary>Ubuntu ships libusb-1.0.so.0 only (no dev symlink): map the name.
        /// libmpv goes to Mpv.TryResolve (bundled copy first); others fall through to the default.</summary>
        public static void RegisterResolver()
        {
            if (_resolver) return;
            _resolver = true;
            try { NativeLibrary.SetDllImportResolver(typeof(LibUsb).Assembly, Resolve); }
            catch (InvalidOperationException) { }
        }

        public static IntPtr TryResolve(string name)
        {
            if (name != Lib) return IntPtr.Zero;
            foreach (var candidate in new[] { "libusb-1.0.so.0", "libusb-1.0.so", "libusb-1.0" })
            {
                IntPtr h;
                if (NativeLibrary.TryLoad(candidate, out h)) return h;
            }
            return IntPtr.Zero;
        }

        private static IntPtr Resolve(string name, Assembly asm, DllImportSearchPath? path)
        {
            IntPtr h = TryResolve(name);
            if (h == IntPtr.Zero) h = OpenTuner.Linux.Player.Mpv.TryResolve(name);   // bundled libmpv first
            return h;
        }

        public static string Error(int code)
        {
            try { return Marshal.PtrToStringAnsi(libusb_strerror(code)) + " (" + code + ")"; }
            catch { return code.ToString(CultureInfo.InvariantCulture); }
        }

        private static IntPtr _ctx;
        private static readonly object Sync = new object();

        public static IntPtr Context
        {
            get
            {
                lock (Sync)
                {
                    if (_ctx == IntPtr.Zero)
                    {
                        int r = libusb_init(out _ctx);
                        if (r != 0) throw new IOException("libusb could not start: " + Error(r) + ". Install libusb: sudo apt install libusb-1.0-0");
                    }
                    return _ctx;
                }
            }
        }

        /// <summary>Open the device at bus/address (from sysfs), or null with the reason.</summary>
        public static IntPtr Open(int bus, int address, out string error)
        {
            error = null;
            IntPtr list;
            long count = (long)libusb_get_device_list(Context, out list);
            if (count < 0) { error = Error((int)count); return IntPtr.Zero; }
            try
            {
                for (int i = 0; i < count; i++)
                {
                    IntPtr dev = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (libusb_get_bus_number(dev) != bus || libusb_get_device_address(dev) != address) continue;
                    IntPtr handle;
                    int r = libusb_open(dev, out handle);
                    if (r == 0) return handle;
                    error = r == ErrorAccess
                        ? "no permission to open the USB device (SETTINGS > MiniTiouner > SET UP ACCESS, then replug it)"
                        : Error(r);
                    return IntPtr.Zero;
                }
                error = "device not found on bus " + bus + " address " + address;
                return IntPtr.Zero;
            }
            finally { libusb_free_device_list(list, 1); }
        }

        /// <summary>Claim an interface, detaching the kernel driver (ftdi_sio) first.</summary>
        public static int Claim(IntPtr handle, int iface)
        {
            libusb_set_auto_detach_kernel_driver(handle, 1);
            if (libusb_kernel_driver_active(handle, iface) == 1)
            {
                int d = libusb_detach_kernel_driver(handle, iface);
                if (d != 0) Log.Warning("USB: detach kernel driver from interface {If}: {Err}", iface, Error(d));
            }
            return libusb_claim_interface(handle, iface);
        }
    }

    /// <summary>A USB device as seen in /sys/bus/usb/devices (readable without permission).</summary>
    public sealed class UsbDeviceInfo
    {
        public int Bus, Address;
        public int Vendor, Product;
        public string Manufacturer = "", ProductName = "", Serial = "", SysPath = "";
        public readonly List<string> InterfaceNames = new List<string>();
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:x4}:{1:x4} '{2}' bus {3} addr {4}{5}", Vendor, Product, ProductName, Bus, Address,
                InterfaceNames.Count > 0 ? " [" + string.Join(", ", InterfaceNames) + "]" : "");
        }

        public static List<UsbDeviceInfo> List()
        {
            var result = new List<UsbDeviceInfo>();
            const string root = "/sys/bus/usb/devices";
            if (!Directory.Exists(root)) return result;
            foreach (var dir in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(dir);
                if (name.Contains(":") || !File.Exists(Path.Combine(dir, "idVendor"))) continue;
                try
                {
                    var d = new UsbDeviceInfo
                    {
                        SysPath = dir,
                        Vendor = Hex(Read(dir, "idVendor")),
                        Product = Hex(Read(dir, "idProduct")),
                        Bus = Int(Read(dir, "busnum")),
                        Address = Int(Read(dir, "devnum")),
                        Manufacturer = Read(dir, "manufacturer"),
                        ProductName = Read(dir, "product"),
                        Serial = Read(dir, "serial")
                    };
                    foreach (var sub in Directory.GetDirectories(dir, name + ":*"))
                    {
                        string iname = Read(sub, "interface");
                        if (iname.Length > 0) d.InterfaceNames.Add(iname);
                    }
                    result.Add(d);
                }
                catch { }
            }
            result.Sort((a, b) => a.Bus != b.Bus ? a.Bus.CompareTo(b.Bus) : a.Address.CompareTo(b.Address));
            return result;
        }

        private static string Read(string dir, string file)
        {
            try { string p = Path.Combine(dir, file); return File.Exists(p) ? File.ReadAllText(p).Trim() : ""; }
            catch { return ""; }
        }
        private static int Hex(string s) { int v; return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0; }
        private static int Int(string s) { int v; return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0; }
    }
}
