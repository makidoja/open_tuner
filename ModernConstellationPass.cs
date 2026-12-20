using System;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using opentuner.MediaSources;

namespace opentuner
{
    // Keep diagnostics out of the native video renderer's host.
    internal static class ModernConstellationPass
    {
        private static readonly ModernConstellationControl[] displays = new ModernConstellationControl[GlobalDefines.MaxReceivers];
        private static readonly CheckBox[] toggles = new CheckBox[GlobalDefines.MaxReceivers];
        private static readonly Panel[] statusHosts = new Panel[GlobalDefines.MaxReceivers];
        private static readonly bool[] currentPageResizeHooked = new bool[GlobalDefines.MaxReceivers];
        private static bool attached;
        private static ModernConceptForm attachedForm;
        // False when a narrow 2-RX Current tab has no room for the plot beside
        // the frequency and MER/Margin readings (small or highly scaled screens).
        private static readonly bool[] roomForPlot = System.Linq.Enumerable.Repeat(true, GlobalDefines.MaxReceivers).ToArray();

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;
            attachedForm = form;
            form.Shown += delegate
            {
                MainForm backend = GetBackend(form);
                Panel[] videos = GetVideoHosts(form);
                if (backend == null || videos == null) return;

                for (int tuner = 0; tuner < GlobalDefines.MaxReceivers; tuner++)
                {
                    int index = tuner;
                    Panel video = videos[tuner];
                    if (video == null || video.Parent == null) continue;
                    Panel status = null;
                    foreach (Control sibling in video.Parent.Controls)
                    {
                        Panel candidate = sibling as Panel;
                        if (candidate != null && candidate != video && candidate.Dock == DockStyle.Bottom)
                        {
                            status = candidate;
                            break;
                        }
                    }
                    if (status == null) continue;
                    statusHosts[tuner] = status;
                    ModernConstellationControl plot = new ModernConstellationControl
                    {
                        Name = "ModernConstellation" + tuner,
                        Size = new Size(108, 108),
                        Visible = false
                    };
                    CheckBox toggle = new CheckBox
                    {
                        Name = "ModernShowConstellation" + tuner,
                        Text = "Constellation",
                        Checked = true,
                        AutoSize = false,
                        Size = new Size(113, 19),
                        ForeColor = Color.FromArgb(220, 230, 242),
                        BackColor = status.BackColor,
                        Font = new Font("Segoe UI", 8f)
                    };
                    status.Controls.Add(plot);
                    status.Controls.Add(toggle);
                    displays[tuner] = plot;
                    toggles[tuner] = toggle;
                    toggle.CheckedChanged += delegate { plot.Visible = toggle.Checked && plot.HasPoints && roomForPlot[index]; };
                    status.Resize += delegate { Position(index); };
                    Position(index);
                }

                // Hide unsupported constellation controls when WinterHill
                // (including PicoTuner in WinterHill mode) is selected.
                Timer sourceTimer = new Timer { Interval = 500 };
                sourceTimer.Tick += delegate
                {
                    if (form.IsDisposed) { sourceTimer.Stop(); sourceTimer.Dispose(); return; }
                    RefreshSourceAvailability(backend);
                };
                RefreshSourceAvailability(backend);
                sourceTimer.Start();

                backend.BackendSourceData += delegate(int tuner, OTSourceData data, string description)
                {
                    if (tuner < 0 || tuner >= GlobalDefines.MaxReceivers || form.IsDisposed) return;
                    byte[,] constellation = data != null && data.demod_locked ? data.constellation : null;
                    string mode = data == null ? "" : data.delivery_system;
                    if (data != null && !string.IsNullOrWhiteSpace(data.modcode))
                        mode = string.IsNullOrWhiteSpace(mode) ? data.modcode : mode + "  " + data.modcode;
                    try
                    {
                        form.BeginInvoke((MethodInvoker)delegate
                        {
                            if (form.IsDisposed) return;
                            ModernConstellationControl plot = displays[tuner];
                            if (plot == null || plot.IsDisposed) return;
                            bool supported = !IsWinterHillSelected(backend);
                            plot.UpdateData(supported ? constellation : null, mode);
                            if (toggles[tuner] != null) toggles[tuner].Visible = supported && roomForPlot[tuner];
                            plot.Visible = supported && roomForPlot[tuner] && toggles[tuner] != null &&
                                toggles[tuner].Checked && plot.HasPoints;
                        });
                    }
                    catch (InvalidOperationException) { }
                };
            };
        }

        private static bool IsWinterHillSelected(MainForm backend)
        {
            if (backend == null) return false;
            string[] names = backend.BackendSourceNames();
            int selected = backend.BackendSelectedSourceIndex;
            return names != null && selected >= 0 && selected < names.Length &&
                names[selected].IndexOf("WinterHill", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void RefreshSourceAvailability(MainForm backend)
        {
            bool supported = !IsWinterHillSelected(backend);
            for (int i = 0; i < toggles.Length; i++)
            {
                CheckBox toggle = toggles[i];
                ModernConstellationControl plot = displays[i];
                if (toggle == null || toggle.IsDisposed) continue;
                toggle.Visible = supported && roomForPlot[i];
                if ((!supported || !roomForPlot[i]) && plot != null && !plot.IsDisposed)
                {
                    plot.UpdateData(null, "");
                    plot.Visible = false;
                }
            }
        }

        private static void Position(int tuner)
        {
            Panel host = statusHosts[tuner];
            ModernConstellationControl plot = displays[tuner];
            CheckBox toggle = toggles[tuner];
            if (host == null || plot == null || toggle == null || host.IsDisposed) return;
            // The Current tab owns the constellation. Do not leave the
            // plot floating between the telemetry and tuner control panels.
            Control[] matches = host.Controls.Find("ModernReceiverInfoTabs" + tuner, true);
            Panel tabs = matches.Length > 0 ? matches[0] as Panel : null;
            Control[] pages = tabs == null ? new Control[0] :
                tabs.Controls.Find("ModernReceiverInfoPage0_" + tuner, true);
            if (pages.Length > 0)
            {
                Panel current = pages[0] as Panel;
                if (plot.Parent != current) current.Controls.Add(plot);
                if (toggle.Parent != current) current.Controls.Add(toggle);
                if (!currentPageResizeHooked[tuner])
                {
                    currentPageResizeHooked[tuner] = true;
                    int index = tuner;
                    current.Resize += delegate { Position(index); };
                }
                // Put the checkbox beside the frequency and dedicate the
                // full available Current-tab height to the constellation plot.
                bool compact4 = current.ClientSize.Width < 330 || current.ClientSize.Height < 105;
                int plotHeight = compact4 ? Math.Max(58, Math.Min(110, current.ClientSize.Height - 8)) : Math.Max(90, current.ClientSize.Height - 12);
                // Box sized so the plot inside is square (the control keeps
                // 20 px horizontal and 22 px vertical margins for its label).
                int plotWidth = plotHeight - 2;
                int plotLeft = compact4 ? Math.Max(143, current.ClientSize.Width - plotWidth - 5) :
                    Math.Max(270, current.ClientSize.Width - plotWidth - 10);
                Rectangle shared;
                bool fourRx = attachedForm != null && attachedForm.ModernReceiverCount >= 4;
                bool room = true;
                if (ModernSignalMeterPanel.ConstellationBox(current.ClientSize, out shared))
                    plot.Bounds = shared;   // same box as the Signal tab
                else if (fourRx)
                {
                    plot.Size = new Size(plotWidth, plotHeight);
                    plot.Location = new Point(plotLeft, 5);
                }
                else
                {
                    // 2-RX panel too narrow for a plot beside the readings: the
                    // compact 4-RX placement would sit on the MER/Margin rows.
                    room = false;
                }
                // The 500 ms source check shows the checkbox again once there is room.
                roomForPlot[tuner] = room;
                if (!room)
                {
                    plot.Visible = false;
                    toggle.Visible = false;
                }
                // 4-RX compact layout keeps its own checkbox position; otherwise
                // use the 2-RX position beside the frequency.
                compact4 = compact4 && fourRx;
                toggle.AutoSize = false;
                toggle.Size = compact4 ? new Size(104, 16) : new Size(118, 20);
                // Align the end of the 'Constellation' label with the ends
                // of the MER/Margin signal bars, rather than the plot edge.
                toggle.Location = compact4 ? new Point(6, 77) : new Point(210, 10);
                toggle.Font = new Font("Segoe UI", compact4 ? 7f : 8f);
                toggle.BackColor = current.BackColor;
                plot.BackColor = current.BackColor;
            }
            else
            {
                // Keep the original layout available for non-modern panels.
                Control tunerBox = null;
                foreach (Control child in host.Controls)
                    if (child.Name == "ModernTunerControlBox" + tuner) { tunerBox = child; break; }
                int metricsRight = 236 + 92;
                int tunerLeft = tunerBox == null ? host.ClientSize.Width - 354 : tunerBox.Left;
                int available = tunerLeft - metricsRight;
                int plotLeft = metricsRight + (available - plot.Width) / 2;
                plot.Location = new Point(Math.Max(metricsRight + 2, plotLeft), 40);
                toggle.Location = new Point(
                    plot.Left + (plot.Width - toggle.Width) / 2,
                    plot.Bottom + 1);
            }
            plot.BringToFront();
            toggle.BringToFront();
        }

        private static MainForm GetBackend(ModernConceptForm form)
        {
            return form.Backend;
        }

        private static Panel[] GetVideoHosts(ModernConceptForm form)
        {
            return form.VideoHosts;
        }
    }
}
