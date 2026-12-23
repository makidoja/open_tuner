using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using OpenTuner.Linux.Core;
using OpenTuner.Linux.UI;
using Serilog;

namespace OpenTuner.Linux
{
    public static class Program
    {
        public static string Version
        {
            get
            {
                var a = Assembly.GetEntryAssembly() ?? typeof(Program).Assembly;
                var v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                string s = v != null ? v.InformationalVersion : "0.0.0";
                int plus = s.IndexOf('+');
                return plus > 0 ? s.Substring(0, plus) : s;
            }
        }

        public static string LogFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "opentuner-m0cke", "logs");

        [STAThread]
        public static int Main(string[] args)
        {
            // opentuner --selftest [log]     : protocol parser tests (no display needed)
            // opentuner --screenshot <dir>   : render the windows headless to PNG files (CI)
            if (args.Length > 0 && args[0] == "--selftest")
                return SelfTest.Run(args.Length > 1 ? args[1] : "selftest.log");
            // opentuner --av1-test <in.ts> <out.mkv> [--expect-ts] [--audio aac|opus|...] : AV1-in-TS conversion and bundled-mpv playback check (CI)
            if (args.Length > 2 && args[0] == "--av1-test")
            {
                int ai = Array.IndexOf(args, "--audio");
                return Core.SelfTest.Av1File(args[1], args[2], Array.IndexOf(args, "--expect-ts") > 2,
                                             ai > 2 && ai + 1 < args.Length ? args[ai + 1] : "aac");
            }
            // opentuner --chat-probe <room>   : connect to a BATC chat room and wait for its history
            if (args.Length > 1 && args[0] == "--chat-probe")
                return UI.ChatWindow.Probe(args[1]);
            if (args.Length > 1 && args[0] == "--screenshot")
                return Screenshots(args[1]);

            Directory.CreateDirectory(LogFolder);
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(Path.Combine(LogFolder, "opentuner_.txt"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 10)
                .WriteTo.Console()
                .CreateLogger();
            Log.Information("DATV-OT {Version} for Linux starting on {Os}", Version, Environment.OSVersion);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception");

            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "OpenTuner stopped");
                return 1;
            }
            finally
            {
                Log.CloseAndFlush();
            }
            return 0;
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            // WM_CLASS matches StartupWMClass in the menu entry, so the dock / taskbar
            // shows the OpenTuner icon and groups the window with its launcher.
            var x11 = new X11PlatformOptions { WmClass = "opentuner-m0cke" };
            // Software drawing: for graphics drivers where the window flickers or parts of it
            // (dials, buttons, text) vanish. A setting, or OPENTUNER_SOFTWARE_RENDER=1.
            bool software = Environment.GetEnvironmentVariable("OPENTUNER_SOFTWARE_RENDER") == "1";
            try { software |= Core.LinuxSettings.Load().SoftwareRendering; } catch { }
            if (software)
            {
                x11.RenderingMode = new[] { X11RenderingMode.Software };
                Log.Information("Drawing: software (no OpenGL)");
            }
            return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace().With(x11);
        }

        private static int Screenshots(string dir)
        {
            Directory.CreateDirectory(dir);
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont()
                .SetupWithoutStarting();

            void Shot(Window w, string name)
            {
                w.Show();
                for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                var frame = w.CaptureRenderedFrame();
                if (frame != null) frame.Save(Path.Combine(dir, name + ".png"));
                Console.WriteLine("screenshot " + name + (frame != null ? " OK" : " FAILED"));
            }

            var main = new MainWindow(demo: true) { Width = 1500, Height = 900 };
            Shot(main, "main-idle");
            main.DemoLocked(); Shot(main, "main-locked");
            main.SelectTunerDataForScreenshot(0); Shot(main, "main-tunerdata");
            main.SelectTabForScreenshot(0, 1); Shot(main, "main-tsinfo");
            main.DemoIpReceiver();
            main.SelectTabForScreenshot(0, 3); main.SelectTabForScreenshot(1, 3);
            for (int i = 0; i < 60; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); System.Threading.Thread.Sleep(16); }
            Shot(main, "main-signal");
            main.SelectTabForScreenshot(0, 0); main.SelectTabForScreenshot(1, 0);
            main.ScreenshotFullScreen(1, true); Shot(main, "fullscreen-rxb");
            main.ScreenshotFullScreen(1, false); Shot(main, "main-after-fullscreen");
            main.Width = 1100; main.Height = 760; Shot(main, "main-narrow");
            var quad = new MainWindow(demo: true) { Width = 1920, Height = 1080 };
            quad.DemoQuad(); Shot(quad, "main-quad-1080");
            quad.Width = 1500; quad.Height = 900; Shot(quad, "main-quad-900");
            quad.Width = 1920; quad.Height = 1080;
            for (int rx = 0; rx < 4; rx++) quad.SelectTabForScreenshot(rx, 1);
            Shot(quad, "main-quad-tsinfo");
            for (int rx = 0; rx < 4; rx++) quad.SelectTabForScreenshot(rx, 0);
            for (int page = 0; page < 3; page++)
            {
                var eight = new MainWindow(demo: true) { Width = 1920, Height = 1080 };
                eight.DemoEight(page);
                Shot(eight, page == 0 ? "main-8rx" : page == 1 ? "main-8rx-signal" : "main-8rx-info");
            }
            Shot(new SettingsWindow(new LinuxSettings { SecondPicoTuner = true, ThirdUnitKind = 2 }) { Height = 1400 }, "settings-8rx");
            var hidden = new MainWindow(demo: true) { Width = 1920, Height = 1080 };
            hidden.DemoQuad(); hidden.DemoInfoHidden(1); hidden.DemoInfoHidden(2);
            Shot(hidden, "main-quad-info-hidden");
            var chatWin = quad.DemoChat(); chatWin.Width = 1400; Shot(chatWin, "chat");
            var settings = new SettingsWindow(new LinuxSettings());
            Shot(settings, "settings");
            // Network streams: the browser (sample list) and the settings for that receiver type.
            BatcDirectory.UseForDemo(BatcDirectory.Parse(
                "{\"repeaters\":[{\"stream_title\":\"GB3FV\",\"stream_output_url\":\"gb3fv\",\"active\":\"90\",\"stream_listed\":\"1\",\"stream_description\":\"<h1>GB3FV Fareham ATV repeater</h1>\"}," +
                "{\"stream_title\":\"GB3EN\",\"stream_output_url\":\"gb3en\",\"active\":\"60\",\"stream_listed\":\"1\",\"stream_description\":\"GB3EN repeater\"}]," +
                "\"members\":[{\"stream_title\":\"G8GKQ\",\"stream_output_url\":\"g8gkq\",\"stream_listed\":\"1\",\"stream_description\":\"Mainly Portsdown testing\"}],\"events\":[]}"));
            var streamSettings = new LinuxSettings { ReceiverType = 4, StreamLiveOnly = false };
            Shot(new StreamBrowserWindow(streamSettings, new NetworkStreamSource { SaveSettings = () => { } }, () => true), "streams");
            Shot(new SettingsWindow(streamSettings), "settings-streams");
            var dualSettings = new LinuxSettings { SecondPicoTuner = true, SecondHost = "192.168.1.92" };
            Shot(new SettingsWindow(dualSettings), "settings-dual");
            var usbSettings = new LinuxSettings { ReceiverType = 1, UsbDefaultLnbVolts = new[] { 18, 0 }, UsbDefaultRfInput = 1 };
            Shot(new SettingsWindow(usbSettings) { Height = 900 }, "settings-usb");
            var pico = new PicoTunerIp();
            var tools = new PicoTunerToolsWindow(pico, u => u == 0 ? 9900 : 10000, (u, ip, port) => { });
            tools.Demo();
            Shot(tools, "picotuner-tools");
            return 0;
        }
    }

    public sealed class App : Application
    {
        public override void Initialize()
        {
            RequestedThemeVariant = ThemeVariant.Dark;
            var fluent = new FluentTheme();
            fluent.Palettes[ThemeVariant.Dark] = LTheme.Palette();
            Styles.Add(fluent);
            LTheme.AddStyles(Styles);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = new MainWindow();
            base.OnFrameworkInitializationCompleted();
        }
    }
}
