using System;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using FlyleafLib;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace opentuner
{
    internal static class Program
    {
        public static bool FFmpegEngineAvailable = false;
        public static string FFmpegStartupError = "";
        public static LoggingLevelSwitch levelSwitch = new LoggingLevelSwitch();

        [System.Runtime.InteropServices.DllImport("shcore.dll")]
        private static extern int GetProcessDpiAwareness(IntPtr hprocess, out int value);

        // 0 = unaware (Windows scales the window, expected), 1 = system aware,
        // 2 = per-monitor aware. Anything other than 0 means something switched
        // the process to DPI-aware and the layout will clip on scaled displays.
        private static void LogDpiAwareness(string when)
        {
            try
            {
                int awareness;
                if (GetProcessDpiAwareness(IntPtr.Zero, out awareness) == 0)
                {
                    string[] names = { "unaware (scaled by Windows)", "system aware", "per-monitor aware" };
                    string name = awareness >= 0 && awareness < names.Length ? names[awareness] : awareness.ToString();
                    if (awareness == 0) Log.Information("DPI awareness at " + when + ": " + name);
                    else Log.Warning("DPI awareness at " + when + ": " + name + " - layout may clip on scaled displays");
                }
            }
            catch (Exception ex)
            {
                Log.Information("DPI awareness at " + when + ": unavailable (" + ex.Message + ")");
            }
        }

        private static System.Threading.Timer loadTimer;

        // Once a minute: DATV-OT's CPU (100% = one core), memory and garbage collections, so a
        // change in load (a receiver, a player, a release) shows in the log.
        private static void StartLoadReadout()
        {
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            TimeSpan lastCpu = proc.TotalProcessorTime;
            DateTime lastTime = DateTime.UtcNow;
            int lastGc0 = GC.CollectionCount(0), lastGc2 = GC.CollectionCount(2);
            loadTimer = new System.Threading.Timer(delegate
            {
                try
                {
                    proc.Refresh();
                    TimeSpan cpu = proc.TotalProcessorTime;
                    DateTime now = DateTime.UtcNow;
                    double pct = (cpu - lastCpu).TotalMilliseconds / Math.Max(1, (now - lastTime).TotalMilliseconds) * 100;
                    int gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2);
                    Log.Information("Load: CPU {Cpu:0}% of a core, {Threads} threads, memory {Mb} MB, GC {Gc0} quick / {Gc2} full in the last minute",
                        pct, proc.Threads.Count, proc.WorkingSet64 / (1024 * 1024), gc0 - lastGc0, gc2 - lastGc2);
                    lastCpu = cpu; lastTime = now; lastGc0 = gc0; lastGc2 = gc2;
                }
                catch { }
            }, null, 60000, 60000);
        }

        [STAThread]
        static void Main(string[] args)
        {
            ModernScreenshotMode.Parse(args);
            int i = 0;

            levelSwitch.MinimumLevel = LogEventLevel.Debug;

            string logPath = AppDomain.CurrentDomain.BaseDirectory + "logs\\opentuner_.txt";

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.ControlledBy(levelSwitch)
                .WriteTo.Console()
                .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 10,
                    fileSizeLimitBytes: 50L * 1024 * 1024, rollOnFileSizeLimit: true)   // a new file every 50 MB (at 1 GB logging stopped)
                .CreateLogger();

            LogEventLevel lastMinimumLevel = levelSwitch.MinimumLevel;
            levelSwitch.MinimumLevel = LogEventLevel.Information;
            Log.Information("Starting OpenTuner Modern concept UI");
            levelSwitch.MinimumLevel = lastMinimumLevel;
            if (!ModernScreenshotMode.Active) ProcessCleanup.EndLeftovers();   // a hidden earlier DATV-OT / sdrwh holding the ports

            string logDirectory = AppDomain.CurrentDomain.BaseDirectory + "logs\\";
            if (Directory.Exists(logDirectory))
            {
                var logFiles = Directory.GetFiles(logDirectory, "*.txt")
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.CreationTime);
                int fileCount = logFiles.Count();
                if (fileCount > 10)
                {
                    i = 0;
                    foreach (var file in logFiles)
                    {
                        if (i > 9)
                        {
                            try { File.Delete(file.FullName); }
                            catch { Log.Warning("Log file for deletion not found: " + file.Name); }
                        }
                        i++;
                    }
                }
            }

            // Log anything that would otherwise close the app without a word.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                Log.Error(e.Exception, "Unhandled exception on the UI thread (the app carries on)");
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception: the app is closing");
                Log.CloseAndFlush();
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Log.Error(e.Exception, "Unobserved task exception");
                e.SetObserved();
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ModernWindowTheme.EnableGlobalStyling();

            try
            {
                Engine.Start(new EngineConfig()
                {
                    FFmpegPath = @"ffmpeg\\",
                    FFmpegDevices = false,
                });
                FFmpegEngineAvailable = true;
            }
            catch (Exception ex)
            {
                FFmpegEngineAvailable = false;
                FFmpegStartupError = ex.Message;
                Log.Error(ex, "FFmpeg/Flyleaf engine unavailable. Continuing with remaining media engines.");
            }

            try
            {
                ModernConceptForm mainForm = new ModernConceptForm(args);
                ModernBranding.Apply(mainForm);
                ModernConceptRuntimeFixes.Attach(mainForm);
                ModernFullscreenSupport.Attach(mainForm);
                ModernReceiverUiPass.Attach(mainForm);
                ModernCompactUiPass.Attach(mainForm);
                ModernHardwareUiPass.Attach(mainForm);
                ModernPresetUiSync.Attach(mainForm);
                ModernSelectorFixPass.Attach(mainForm);
                ModernFinalPolishPass.Attach(mainForm);
                ModernReceiverBottomLayoutPass.Attach(mainForm);
                ModernReceiverStatusPass.Attach(mainForm);
                ModernBatcSpectrumPass.Attach(mainForm);
                // The Current tab's Constellation tick box and plot are gone (1.8.3): the constellation
                // is on the Signal tab with the meters. ModernConstellationPass.Attach(mainForm);
                ModernRoundedStyle.Attach(mainForm);   // rounded buttons and fields, as the Linux version

                ModernScreenshotMode.Attach(mainForm);
                if (!FFmpegEngineAvailable && !ModernScreenshotMode.Active)
                {
                    mainForm.Shown += delegate
                    {
                        MessageBox.Show(
                            "The FFmpeg runtime was not found.\r\n\r\n" +
                            "DATV-OT will continue to run, but the FFmpeg/Flyleaf media-player option is unavailable. " +
                            "Use VLC for testing this build.\r\n\r\n" +
                            "Details: " + FFmpegStartupError,
                            "DATV-OT - FFmpeg runtime missing",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    };
                }

                LogDpiAwareness("startup");
                mainForm.Shown += delegate { LogDpiAwareness("main window shown"); };
                StartLoadReadout();
                Application.Run(mainForm);
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Program.Main: Uncaught Exception");
                MessageBox.Show(
                    "DATV-OT could not start.\r\n\r\n" + ex,
                    "DATV-OT startup error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                // Settings are saved by now: end the process, so no receiver / stream thread keeps a
                // hidden DATV-OT running (the next start could not open its ports).
                ProcessCleanup.ExitNow(0);
            }
        }
    }
}
