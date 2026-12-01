using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Serilog;

namespace OpenTuner.Linux.Core.Usb
{
    /// <summary>
    /// Linux only lets root open USB devices unless a udev rule allows it.
    /// One rule (installed once, with the system password) lets the
    /// logged-in user open the MiniTiouner FTDI module and the PicoTuner.
    /// </summary>
    public static class UsbAccess
    {
        public const string RulePath = "/etc/udev/rules.d/70-opentuner-m0cke.rules";

        public static string DevicePath(UsbDeviceInfo d)
        {
            return string.Format(CultureInfo.InvariantCulture, "/dev/bus/usb/{0:000}/{1:000}", d.Bus, d.Address);
        }

        /// <summary>True if this user may open the device (read/write on its /dev/bus/usb node).</summary>
        public static bool CanOpen(UsbDeviceInfo d)
        {
            try
            {
                using (new FileStream(DevicePath(d), FileMode.Open, FileAccess.ReadWrite)) { }
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return true; }   // busy etc.: permission is not the problem
            catch { return false; }
        }

        public static bool RuleInstalled => File.Exists(RulePath);

        public static string RuleText(UsbNimDetection found)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# OpenTuner (M0CKE): let the logged-in user use the MiniTiouner on USB.");
            sb.AppendLine("# FTDI FT2232H module (MiniTiouner Express, S, Pro 2, BATC V2)");
            sb.AppendLine("SUBSYSTEM==\"usb\", ATTR{idVendor}==\"0403\", ATTR{idProduct}==\"6010\", MODE=\"0666\", TAG+=\"uaccess\"");
            sb.AppendLine("# PicoTuner in USB mode");
            sb.AppendLine("SUBSYSTEM==\"usb\", ATTR{product}==\"*PicoTuner*\", MODE=\"0666\", TAG+=\"uaccess\"");
            if (found != null && found.Kind == UsbNimKind.PicoTuner)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "SUBSYSTEM==\"usb\", ATTR{{idVendor}}==\"{0:x4}\", ATTR{{idProduct}}==\"{1:x4}\", MODE=\"0666\", TAG+=\"uaccess\"",
                    found.Main.Vendor, found.Main.Product));
            return sb.ToString();
        }

        /// <summary>The same thing as a command to paste into a terminal.</summary>
        public static string Command(UsbNimDetection found)
        {
            var sb = new StringBuilder();
            sb.Append("sudo tee ").Append(RulePath).Append(" >/dev/null <<'EOF'\n").Append(RuleText(found)).Append("EOF\n");
            sb.Append("sudo udevadm control --reload-rules && sudo udevadm trigger");
            return sb.ToString();
        }

        /// <summary>Install the rule through pkexec (asks for the password); false with a reason if not possible.</summary>
        public static bool Install(UsbNimDetection found, out string message)
        {
            try
            {
                string temp = Path.Combine(Path.GetTempPath(), "opentuner-m0cke-udev.rules");
                File.WriteAllText(temp, RuleText(found));
                string script = "install -m 0644 '" + temp + "' " + RulePath + " && udevadm control --reload-rules && udevadm trigger --subsystem-match=usb";
                var psi = new ProcessStartInfo("pkexec", "/bin/sh -c \"" + script + "\"")
                {
                    UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) { message = "pkexec is not available: use the terminal command instead."; return false; }
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(120000);
                    if (p.ExitCode == 0)
                    {
                        message = "USB access set up. Unplug the MiniTiouner and plug it back in.";
                        Log.Information("USB access rule installed at {Path}", RulePath);
                        return true;
                    }
                    message = p.ExitCode == 126 || p.ExitCode == 127 ? "Cancelled." : "Could not install the rule: " + err.Trim();
                    return false;
                }
            }
            catch (Exception ex)
            {
                message = "pkexec is not available (" + ex.Message + "): use the terminal command instead.";
                return false;
            }
        }
    }
}
