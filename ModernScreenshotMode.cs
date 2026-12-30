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
                    () => { form.ToggleInfo(1); form.ToggleInfo(2); },
                    () => Save(form, "windows-main-4rx-info-hidden"),
                    () => { form.ToggleInfo(1); form.ToggleInfo(2); },
                    () => { form.ScreenshotReceivers = 8; form.RefreshReceiverLayoutForScreenshot(); },
                    () => Save(form, "windows-main-8rx"),
                    () => { form.ScreenshotReceivers = 4; form.RefreshReceiverLayoutForScreenshot(); },
                    () => { form.Bounds = new Rectangle(0, 0, 1500, 900); },
                    () => Save(form, "windows-main-4rx-1500"),
                    () => { form.ScreenshotReceivers = 2; form.RefreshReceiverLayoutForScreenshot(); form.Bounds = new Rectangle(0, 0, 1280, 800); },
                    () => Save(form, "windows-main-2rx-1280"),
                    // Dialogs, to check the rounded style there too.
                    () => OpenDialog(() => { var w = new MediaSources.WinterHill.WinterHillSettings(); w.DefaultInterface = 2; return new MediaSources.WinterHill.WinterHillSettingsForm(w); }),
                    () => SaveDialog("windows-dialog-winterhill"),
                    () => OpenDialog(() => { var w = new MediaSources.WinterHill.WinterHillSettings(); w.DefaultInterface = 4; w.SdrReceivers = 2; w.SdrMoreEnabled[0] = true; return new MediaSources.WinterHill.WinterHillSettingsForm(w); }),
                    () => SaveDialog("windows-dialog-sdr"),
                    () => OpenDialog(() => { var m = new MainSettings(); return new settingsForm(ref m); }),
                    () => SaveDialog("windows-dialog-media-settings"),
                    () => OpenDialog(() => { var m = new MediaSources.Minitiouner.MinitiounerSettings(); return new MediaSources.Minitiouner.MinitiounerSettingsForm(ref m); }),
                    () => SaveDialog("windows-dialog-minitiouner"),
                    () => OpenDialog(() => { var l = new MediaSources.Longmynd.LongmyndSettings(); return new MediaSources.Longmynd.LongmyndSettingsForm(ref l); }),
                    () => SaveDialog("windows-dialog-longmynd"),
                    () => OpenDialog(() => { var c = new ExtraFeatures.BATCWebchat.WebChatSettings(); var f = new WebChatForm(c, null); ModernBatcChatEnhancements.Attach(f, c); f.Size = new Size(1120, 640); return f; }),
                    () => SaveDialog("windows-dialog-batc-chat"),
                    () => OpenDialog(() => new MediaSources.Network.StreamBrowserForm(new MediaSources.Network.NetworkStreamSource())),
                    () => { },   // the BATC list is fetched on open
                    () => SaveDialog("windows-dialog-stream-browser"),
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

        private static Form dialog;

        private static void OpenDialog(Func<Form> make)
        {
            dialog = make();
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(40, 40);
            dialog.Show();
        }

        private static void SaveDialog(string name)
        {
            if (dialog == null) return;
            try { Save(dialog, name); }
            finally { try { dialog.Close(); dialog.Dispose(); } catch { } dialog = null; }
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
