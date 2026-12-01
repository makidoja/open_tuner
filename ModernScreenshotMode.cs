using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace opentuner
{
    /// <summary>
    /// opentuner.exe --screenshot &lt;folder&gt;: CI draws the main window at
    /// 1920 x 1080 with 2 and then 4 receivers, saves PNGs and exits. No
    /// hardware is needed; dialogs and the update check are skipped.
    /// </summary>
    internal static class ModernScreenshotMode
    {
        public static string Folder;
        public static bool Active => Folder != null;

        public static bool Parse(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--screenshot") { Folder = args[i + 1]; break; }
            return Active;
        }

        public static void Attach(ModernConceptForm form)
        {
            if (!Active) return;
            Directory.CreateDirectory(Folder);
            Serilog.Log.Information("Screenshot mode: saving to {Folder}", Folder);
            form.Shown += delegate
            {
                // Windows normally caps a window at the screen size (CI screens are small).
                form.WindowState = FormWindowState.Normal;
                form.AllowOversize = true;
                form.Bounds = new Rectangle(0, 0, 1920, 1080);
                var steps = new Action[]
                {
                    () => { form.ScreenshotReceivers = 2; form.RefreshReceiverLayoutForScreenshot(); },
                    () => Save(form, "windows-main-2rx"),
                    () => { form.ScreenshotReceivers = 4; form.RefreshReceiverLayoutForScreenshot(); },
                    () => Save(form, "windows-main-4rx"),
                    () => { form.Bounds = new Rectangle(0, 0, 1500, 900); },
                    () => Save(form, "windows-main-4rx-1500"),
                    () => { form.ScreenshotReceivers = 2; form.RefreshReceiverLayoutForScreenshot(); form.Bounds = new Rectangle(0, 0, 1280, 800); },
                    () => Save(form, "windows-main-2rx-1280"),
                    () => Application.Exit()
                };
                int step = 0;
                var timer = new Timer { Interval = 2500 };
                timer.Tick += delegate
                {
                    try { steps[step](); }
                    catch (Exception ex) { Serilog.Log.Error(ex, "Screenshot step {Step} failed", step); }
                    step++;
                    if (step >= steps.Length) timer.Stop();
                };
                timer.Start();
            };
        }

        private static void Save(Form form, string name)
        {
            form.Refresh();
            Application.DoEvents();
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                string path = Path.Combine(Folder, name + ".png");
                bmp.Save(path, ImageFormat.Png);
                Serilog.Log.Information("Screenshot saved: {Path} ({W}x{H})", path, form.Width, form.Height);
            }
        }
    }
}
