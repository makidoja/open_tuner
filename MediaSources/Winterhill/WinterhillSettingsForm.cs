using System;
using System.Drawing;
using System.Net;
using System.Windows.Forms;

namespace opentuner.MediaSources.WinterHill
{
    public partial class WinterHillSettingsForm : Form
    {
        private WinterHillSettings _settings;
        private CheckBox chkSecondPico;
        private TextBox txtSecondPicoIp;
        private TextBox txtSecondPicoBasePort;
        private CheckBox chkAutoMoveSecondPort;
        private GroupBox secondPicoGroup;
        private GroupBox thirdUnitGroup;
        private ComboBox comboThirdKind, comboThirdRadio, comboThirdReceivers;
        private TextBox txtThirdIp, txtThirdBasePort, txtThirdLmWs, txtThirdLmTs;
        private GroupBox sdrGroup;
        private ComboBox comboSdrRadio;
        private TextBox txtSdrGain;
        private ComboBox comboSdrReceivers;
        private TextBox txtSdrBasePort;
        private TextBox txtSdrRate;
        private ComboBox comboSdrWhich;
        private readonly CheckBox[] chkMoreSdr = new CheckBox[WinterHillSettings.MoreSdrs];
        private readonly ComboBox[] comboMoreRadio = new ComboBox[WinterHillSettings.MoreSdrs];
        private readonly ComboBox[] comboMoreWhich = new ComboBox[WinterHillSettings.MoreSdrs];
        private readonly ComboBox[] comboMoreReceivers = new ComboBox[WinterHillSettings.MoreSdrs];
        private readonly TextBox[] txtMoreGain = new TextBox[WinterHillSettings.MoreSdrs];
        private static readonly object[] WhichOnes = { "1st", "2nd", "3rd", "4th" };

        // label shown, value sdrwh's --radio takes
        private static readonly string[,] SdrRadios =
        {
            { "SDRplay RSP", "sdrplay" }, { "RTL-SDR", "rtl" }, { "ADALM-Pluto", "pluto" },
            { "HackRF", "hackrf" }, { "LimeSDR", "lime" }, { "Airspy", "airspy" }, { "First SDR found", "" }
        };

        public WinterHillSettingsForm(WinterHillSettings Settings)
        {
            InitializeComponent();

            _settings = Settings;
            _settings.Normalize();

            comboDefaultInterface.SelectedIndex = _settings.DefaultInterface;
            txtWHWSIp.Text = _settings.WinterHillWSHost;
            txtWHWSPort.Text = _settings.WinterHillWSPort.ToString();
            txtWHWSBaseUdp.Text = _settings.WinterHillWSUdpBasePort.ToString();

            txtUDPBasePort.Text = _settings.WinterHillUdpBasePort.ToString();
            txtUDPIP.Text = _settings.WinterHillUdpHost.ToString();
            // Each UDP type's own address: the one in use for the selected type, the saved one for the other.
            _udpShownInterface = _settings.DefaultInterface;
            for (int t = 2; t <= 3; t++)
            {
                string h; int p;
                if (t == _settings.DefaultInterface) { _udpHost[t] = _settings.WinterHillUdpHost; _udpPort[t] = _settings.WinterHillUdpBasePort.ToString(); }
                else if (_settings.SavedUdpProfile(t, out h, out p)) { _udpHost[t] = h; _udpPort[t] = p.ToString(); }
                else { _udpHost[t] = _settings.WinterHillUdpHost; _udpPort[t] = _settings.WinterHillUdpBasePort.ToString(); }
            }
            BuildSecondPicoSettings();
            BuildSdrSettings();
            BuildThirdUnitSettings();
            // Wide enough for "Winter Hill UDP (BATC 4 RX)  ▼" (it was cut off, hiding the
            // arrow, so it did not look like a selector).
            comboDefaultInterface.Width = 262;
            groupBox2.Height = 112;
            groupBox2.Controls.Add(new Label
            {
                Text = "Only the selected interface's settings are shown. For one or two PicoTuners " +
                       "(up to 4 receivers, 8 with receivers 5-8) choose PicoTuner Ethernet (G4EWJ).",
                Location = new Point(24, 68), Size = new Size(440, 38),
                ForeColor = Color.FromArgb(140, 160, 180)
            });
            RefreshInterfaceSettingsLayout();

            Shown += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    ModernSelectorFixPass.StyleDialogSelectors(this);
                });
            };
        }

        // Two PicoTuner units provide four independently controlled receivers.
        private void BuildSecondPicoSettings()
        {
            AutoSize = false;
            groupBox3.Text = "PicoTuner 1 (Ethernet / WinterHill)";
            GroupBox second = new GroupBox
            {
                Name = "groupSecondPicoTuner", Text = "PicoTuner 2 (optional)",
                Location = new Point(12, 314), Size = new Size(471, 210)
            };
            chkSecondPico = new CheckBox
            {
                Name = "chkSecondPicoTuner",
                Text = "Enable second PicoTuner (four receivers)",
                AutoSize = true, Location = new Point(24, 25),
                Checked = _settings.SecondPicoTunerEnabled
            };
            second.Controls.Add(chkSecondPico);
            second.Controls.Add(new Label { Text = "IP Address:", AutoSize = true, Location = new Point(24, 58) });
            txtSecondPicoIp = new TextBox
            {
                Name = "txtSecondPicoIp", Location = new Point(191, 55),
                Size = new Size(206, 22), Text = _settings.SecondPicoTunerUdpHost ?? ""
            };
            second.Controls.Add(txtSecondPicoIp);
            second.Controls.Add(new Label { Text = "UDP Base Port:", AutoSize = true, Location = new Point(24, 87) });
            txtSecondPicoBasePort = new TextBox
            {
                Name = "txtSecondPicoBasePort", Location = new Point(191, 84),
                Size = new Size(113, 22), Text = _settings.SecondPicoTunerUdpBasePort.ToString()
            };
            second.Controls.Add(txtSecondPicoBasePort);
            chkAutoMoveSecondPort = new CheckBox
            {
                Name = "chkAutoMoveSecondPicoPort",
                Text = "If both start on the same base port (9900 at power-up),\nmove PicoTuner 2 to this base port automatically at CONNECT",
                AutoSize = false, Size = new Size(430, 40), Location = new Point(24, 114),
                Checked = _settings.AutoMoveSecondPicoBasePort
            };
            second.Controls.Add(chkAutoMoveSecondPort);
            second.Controls.Add(new Label
            {
                Text = "PicoTuner 1: RX A/B   |   PicoTuner 2: RX C/D",
                Location = new Point(24, 170), Size = new Size(430, 25),
                ForeColor = Color.DimGray
            });
            chkSecondPico.CheckedChanged += delegate
            {
                txtSecondPicoIp.Enabled = chkSecondPico.Checked;
                txtSecondPicoBasePort.Enabled = chkSecondPico.Checked;
                chkAutoMoveSecondPort.Enabled = chkSecondPico.Checked;
            };
            txtSecondPicoIp.Enabled = chkSecondPico.Checked;
            txtSecondPicoBasePort.Enabled = chkSecondPico.Checked;
            chkAutoMoveSecondPort.Enabled = chkSecondPico.Checked;
            groupBox1.Top = second.Bottom + 8;
            btnCancel.Top = groupBox1.Bottom + 16;
            btnSave.Top = btnCancel.Top;
            btnBroadcastListener.Top = btnCancel.Top;
            ClientSize = new Size(501, btnSave.Bottom + 14);
            Controls.Add(second);
            secondPicoGroup = second;
        }

        // SDR on this PC: sdrwh.exe, started and stopped with CONNECT.
        private void BuildSdrSettings()
        {
            GroupBox g = new GroupBox
            {
                Name = "groupSdr", Text = "SDR on this PC",
                Location = new Point(12, 314), Size = new Size(471, 296)
            };
            const int fieldX = 262;
            int y = 26;
            g.Controls.Add(new Label { Text = "Radio:", AutoSize = true, Location = new Point(24, y + 6) });
            comboSdrRadio = new ComboBox { Name = "comboSdrRadio", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX, y), Size = new Size(180, 24) };
            int pick = 0;
            for (int i = 0; i < SdrRadios.GetLength(0); i++)
            {
                comboSdrRadio.Items.Add(SdrRadios[i, 0]);
                if (string.Equals(SdrRadios[i, 1], _settings.SdrRadio ?? "", StringComparison.OrdinalIgnoreCase)) pick = i;
            }
            comboSdrRadio.SelectedIndex = pick;
            g.Controls.Add(comboSdrRadio);
            y += 34;
            g.Controls.Add(new Label { Text = "Which one (two of the same make):", AutoSize = true, Location = new Point(24, y + 6) });
            comboSdrWhich = new ComboBox { Name = "comboSdrWhich", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX, y), Size = new Size(60, 24) };
            comboSdrWhich.Items.AddRange(WhichOnes);
            comboSdrWhich.SelectedIndex = Math.Max(0, Math.Min(3, _settings.SdrRadioIndex));
            g.Controls.Add(comboSdrWhich);
            y += 34;
            g.Controls.Add(new Label { Text = "Receivers:", AutoSize = true, Location = new Point(24, y + 6) });
            comboSdrReceivers = new ComboBox { Name = "comboSdrReceivers", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX, y), Size = new Size(60, 24) };
            comboSdrReceivers.Items.AddRange(new object[] { "1", "2", "3", "4" });
            comboSdrReceivers.SelectedIndex = Math.Max(0, Math.Min(3, _settings.SdrReceivers - 1));
            g.Controls.Add(comboSdrReceivers);
            y += 34;
            g.Controls.Add(new Label { Text = "Gain (dB, blank = automatic):", AutoSize = true, Location = new Point(24, y + 3) });
            txtSdrGain = new TextBox { Location = new Point(fieldX, y), Size = new Size(60, 22), Text = _settings.SdrGainDb >= 0 ? _settings.SdrGainDb.ToString() : "" };
            g.Controls.Add(txtSdrGain);
            y += 34;
            g.Controls.Add(new Label { Text = "Sample rate (kS/s, blank = radio's):", AutoSize = true, Location = new Point(24, y + 3) });
            txtSdrRate = new TextBox { Location = new Point(fieldX, y), Size = new Size(80, 22), Text = _settings.SdrRateKsps > 0 ? _settings.SdrRateKsps.ToString() : "" };
            g.Controls.Add(txtSdrRate);
            y += 34;
            g.Controls.Add(new Label { Text = "UDP Base Port:", AutoSize = true, Location = new Point(24, y + 3) });
            txtSdrBasePort = new TextBox { Location = new Point(fieldX, y), Size = new Size(80, 22), Text = _settings.SdrBasePort.ToString() };
            g.Controls.Add(txtSdrBasePort);
            y += 36;
            // More SDRs, each on its own band: its own sdrwh on base + 100, + 200, + 300.
            g.Controls.Add(new Label { Text = "More SDRs, each on its own band (8 receivers in all):", AutoSize = true, Location = new Point(24, y), ForeColor = Color.FromArgb(200, 215, 230) });
            y += 22;
            Color dim = Color.FromArgb(140, 160, 180);
            g.Controls.Add(new Label { Text = "Radio", AutoSize = true, Location = new Point(100, y), ForeColor = dim });
            g.Controls.Add(new Label { Text = "Which", AutoSize = true, Location = new Point(246, y), ForeColor = dim });
            g.Controls.Add(new Label { Text = "RX", AutoSize = true, Location = new Point(314, y), ForeColor = dim });
            g.Controls.Add(new Label { Text = "Gain", AutoSize = true, Location = new Point(372, y), ForeColor = dim });
            y += 20;
            for (int i = 0; i < WinterHillSettings.MoreSdrs; i++)
            {
                int k = i;
                chkMoreSdr[i] = new CheckBox { Text = "SDR " + (i + 2), AutoSize = true, Location = new Point(24, y + 3), Checked = _settings.SdrMoreEnabled[i] };
                comboMoreRadio[i] = new ComboBox { Name = "comboMoreRadio" + i, DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(100, y), Size = new Size(140, 24) };
                int mp = 1;
                for (int r = 0; r < SdrRadios.GetLength(0); r++)
                {
                    comboMoreRadio[i].Items.Add(SdrRadios[r, 0]);
                    if (string.Equals(SdrRadios[r, 1], _settings.SdrMoreRadio[i] ?? "", StringComparison.OrdinalIgnoreCase)) mp = r;
                }
                comboMoreRadio[i].SelectedIndex = mp;
                comboMoreWhich[i] = new ComboBox { Name = "comboMoreWhich" + i, DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(246, y), Size = new Size(60, 24) };
                comboMoreWhich[i].Items.AddRange(WhichOnes);
                comboMoreWhich[i].SelectedIndex = Math.Max(0, Math.Min(3, _settings.SdrMoreIndex[i]));
                comboMoreReceivers[i] = new ComboBox { Name = "comboMoreReceivers" + i, DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(314, y), Size = new Size(50, 24) };
                comboMoreReceivers[i].Items.AddRange(new object[] { "1", "2", "3", "4" });
                comboMoreReceivers[i].SelectedIndex = Math.Max(0, Math.Min(3, _settings.SdrMoreReceivers[i] - 1));
                txtMoreGain[i] = new TextBox { Location = new Point(372, y), Size = new Size(50, 22), Text = _settings.SdrMoreGainDb[i] >= 0 ? _settings.SdrMoreGainDb[i].ToString() : "" };
                Action enable = () => { bool on = chkMoreSdr[k].Checked; comboMoreRadio[k].Enabled = comboMoreWhich[k].Enabled = comboMoreReceivers[k].Enabled = txtMoreGain[k].Enabled = on; };
                chkMoreSdr[i].CheckedChanged += delegate { enable(); };
                enable();
                g.Controls.Add(chkMoreSdr[i]); g.Controls.Add(comboMoreRadio[i]); g.Controls.Add(comboMoreWhich[i]);
                g.Controls.Add(comboMoreReceivers[i]); g.Controls.Add(txtMoreGain[i]);
                y += 30;
            }
            y += 6;
            g.Controls.Add(new Label
            {
                Text = "Each SDR's stations must sit within its bandwidth (about 8 MHz on an SDRplay at 10 MS/s, 2 MHz on an RTL-SDR). " +
                       "RX A onwards are SDR 1's, then SDR 2's and so on. Which: the 1st, 2nd ... of that make found (two RTL-SDRs). " +
                       "An LNB needs its own supply when the SDR has no bias-tee. " +
                       "Receiver based on OnAir by Kristijonas Adomaitis (on-air.dev); SDR-Tiouner by HB9IIU.",
                Location = new Point(24, y), Size = new Size(430, 106),
                ForeColor = dim
            });
            g.Height = y + 112;
            Controls.Add(g);
            sdrGroup = g;
        }

        // Receivers 5-8 with the PicoTuners (up to 8 receivers): a BATC Winter Hill or the SDR on this PC.
        private void BuildThirdUnitSettings()
        {
            GroupBox g = new GroupBox
            {
                Name = "groupThirdUnit", Text = "Receivers 5-8 (optional, with the PicoTuners)",
                Location = new Point(12, 314), Size = new Size(471, 266)
            };
            const int fieldX = 191;
            int y = 24;
            g.Controls.Add(new Label { Text = "Unit:", AutoSize = true, Location = new Point(24, y + 6) });
            comboThirdKind = new ComboBox { Name = "comboThirdKind", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX, y), Size = new Size(240, 24) };
            comboThirdKind.Items.AddRange(new object[] { "None", "BATC Winter Hill (4 RX)", "SDR on this PC", "Longmynd (1 RX, websocket)" });
            comboThirdKind.SelectedIndex = Math.Max(0, Math.Min(3, _settings.ThirdUnitKind));
            g.Controls.Add(comboThirdKind);
            y += 34;
            g.Controls.Add(new Label { Text = "WH / Longmynd IP:", AutoSize = true, Location = new Point(24, y + 3) });
            txtThirdIp = new TextBox { Name = "txtThirdIp", Location = new Point(fieldX, y), Size = new Size(160, 22), Text = _settings.ThirdUnitHost ?? "" };
            g.Controls.Add(txtThirdIp);
            y += 30;
            g.Controls.Add(new Label { Text = "UDP Base Port:", AutoSize = true, Location = new Point(24, y + 3) });
            txtThirdBasePort = new TextBox { Name = "txtThirdBasePort", Location = new Point(fieldX, y), Size = new Size(80, 22), Text = _settings.ThirdUnitBasePort.ToString() };
            g.Controls.Add(txtThirdBasePort);
            y += 30;
            g.Controls.Add(new Label { Text = "Longmynd WS / TS port:", AutoSize = true, Location = new Point(24, y + 3) });
            txtThirdLmWs = new TextBox { Name = "txtThirdLmWs", Location = new Point(fieldX, y), Size = new Size(60, 22), Text = _settings.ThirdUnitLongmyndWsPort.ToString() };
            txtThirdLmTs = new TextBox { Name = "txtThirdLmTs", Location = new Point(fieldX + 70, y), Size = new Size(60, 22), Text = _settings.ThirdUnitLongmyndTsPort.ToString() };
            g.Controls.Add(txtThirdLmWs); g.Controls.Add(txtThirdLmTs);
            y += 30;
            g.Controls.Add(new Label { Text = "SDR radio / receivers:", AutoSize = true, Location = new Point(24, y + 6) });
            comboThirdRadio = new ComboBox { Name = "comboThirdRadio", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX, y), Size = new Size(170, 24) };
            int pick = 0;
            for (int i = 0; i < SdrRadios.GetLength(0); i++)
            {
                comboThirdRadio.Items.Add(SdrRadios[i, 0]);
                if (string.Equals(SdrRadios[i, 1], _settings.SdrRadio ?? "", StringComparison.OrdinalIgnoreCase)) pick = i;
            }
            comboThirdRadio.SelectedIndex = pick;
            g.Controls.Add(comboThirdRadio);
            comboThirdReceivers = new ComboBox { Name = "comboThirdReceivers", DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(fieldX + 178, y), Size = new Size(52, 24) };
            comboThirdReceivers.Items.AddRange(new object[] { "1", "2", "3", "4" });
            comboThirdReceivers.SelectedIndex = Math.Max(0, Math.Min(3, _settings.ThirdUnitSdrReceivers - 1));
            g.Controls.Add(comboThirdReceivers);
            y += 32;
            g.Controls.Add(new Label
            {
                Text = "Its base port must be 100 or more from the PicoTuners' (e.g. 10100). The SDR uses the gain and " +
                       "sample rate of its own settings (Receiver type: SDR on this PC). A Longmynd is told to send its TS to this PC on the TS port.",
                Location = new Point(24, y), Size = new Size(430, 74),
                ForeColor = Color.FromArgb(140, 160, 180)
            });
            EventHandler kind = delegate
            {
                int k = comboThirdKind.SelectedIndex;
                txtThirdIp.Enabled = k == 1 || k == 3;
                txtThirdLmWs.Enabled = txtThirdLmTs.Enabled = k == 3;
                txtThirdBasePort.Enabled = k != 0;
                comboThirdRadio.Enabled = comboThirdReceivers.Enabled = k == 2;
            };
            comboThirdKind.SelectedIndexChanged += kind;
            kind(null, EventArgs.Empty);
            Controls.Add(g);
            thirdUnitGroup = g;
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            int wsport = 0;
            int baseport = 0;
            int udpbaseport = 0;

            if (comboDefaultInterface.SelectedIndex == 1 &&
                !int.TryParse(txtWHWSPort.Text, out wsport))
            {
                MessageBox.Show("WinterHill WS Port is not valid.");
                return;
            }

            if (comboDefaultInterface.SelectedIndex == 1 &&
                !int.TryParse(txtWHWSBaseUdp.Text, out baseport))
            {
                MessageBox.Show("WinterHill WS Base Port is not valid");
                return;
            }

            if ((comboDefaultInterface.SelectedIndex == 2 ||
                 comboDefaultInterface.SelectedIndex == 3) &&
                !int.TryParse(txtUDPBasePort.Text, out udpbaseport))
            {
                MessageBox.Show("WinterHill UDP Base Port is not valid");
                return;
            }

            if (comboDefaultInterface.SelectedIndex == 1)
            {
                _settings.WinterHillWSHost = txtWHWSIp.Text;
                _settings.WinterHillWSPort = wsport;
                _settings.WinterHillWSUdpBasePort = baseport;
            }

            if (comboDefaultInterface.SelectedIndex == 2 && chkSecondPico.Checked)
            {
                IPAddress firstAddress, secondAddress;
                if (!IPAddress.TryParse(txtSecondPicoIp.Text.Trim(), out secondAddress) ||
                    secondAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    MessageBox.Show("Enter a valid IPv4 address for PicoTuner 2.");
                    return;
                }
                if (IPAddress.TryParse(txtUDPIP.Text.Trim(), out firstAddress) &&
                    firstAddress.Equals(secondAddress))
                {
                    MessageBox.Show("PicoTuner 2 must have a different IP from PicoTuner 1.");
                    return;
                }
                int secondPort;
                if (!int.TryParse(txtSecondPicoBasePort.Text, out secondPort) ||
                    secondPort < 1024 || secondPort > 65490 ||
                    secondPort % 100 != 0 ||
                    Math.Abs(secondPort - udpbaseport) < 100)
                {
                    MessageBox.Show("PicoTuner 2 needs a separate UDP base port, a multiple of 100 (e.g. 10000).");
                    return;
                }
                _settings.SecondPicoTunerUdpHost = secondAddress.ToString();
                _settings.SecondPicoTunerUdpBasePort = secondPort;
                _settings.AutoMoveSecondPicoBasePort = chkAutoMoveSecondPort.Checked;
            }
            if (comboDefaultInterface.SelectedIndex == 2)
                _settings.SecondPicoTunerEnabled = chkSecondPico.Checked;
            if (comboDefaultInterface.SelectedIndex == 2 && thirdUnitGroup != null)
            {
                int kind = comboThirdKind.SelectedIndex;
                int thirdBase = 0;
                if (kind != 0 && (!int.TryParse(txtThirdBasePort.Text.Trim(), out thirdBase) || thirdBase < 1024 || thirdBase > 65400 ||
                    Math.Abs(thirdBase - udpbaseport) < 100 ||
                    (chkSecondPico.Checked && int.TryParse(txtSecondPicoBasePort.Text, out int p2) && Math.Abs(thirdBase - p2) < 100)))
                {
                    MessageBox.Show("Receivers 5-8 need their own UDP base port, 100 or more from the PicoTuners' (e.g. 10100).");
                    return;
                }
                IPAddress thirdAddress = null;
                if ((kind == 1 || kind == 3) && !IPAddress.TryParse(txtThirdIp.Text.Trim(), out thirdAddress))
                {
                    MessageBox.Show(kind == 3 ? "Enter the Longmynd's IPv4 address." : "Enter the Winter Hill's IPv4 address for receivers 5-8.");
                    return;
                }
                int lmWs = 0, lmTs = 0;
                if (kind == 3 && (!int.TryParse(txtThirdLmWs.Text.Trim(), out lmWs) || lmWs < 1 || lmWs > 65535 ||
                                  !int.TryParse(txtThirdLmTs.Text.Trim(), out lmTs) || lmTs < 1024 || lmTs > 65535 ||
                                  Math.Abs(lmTs - thirdBase - 41) == 0))
                {
                    MessageBox.Show("Enter the Longmynd's websocket port (e.g. 8080) and the UDP port it sends the TS to on this PC (e.g. 1234).");
                    return;
                }
                if (kind == 3) { _settings.ThirdUnitLongmyndWsPort = lmWs; _settings.ThirdUnitLongmyndTsPort = lmTs; }
                _settings.ThirdUnitKind = kind;
                if (kind != 0) _settings.ThirdUnitBasePort = thirdBase;
                if (kind == 1 || kind == 3) _settings.ThirdUnitHost = thirdAddress.ToString();
                if (kind == 2)
                {
                    _settings.SdrRadio = SdrRadios[Math.Max(0, comboThirdRadio.SelectedIndex), 1];
                    _settings.ThirdUnitSdrReceivers = comboThirdReceivers.SelectedIndex + 1;
                }
            }
            if (comboDefaultInterface.SelectedIndex == 2 ||
                comboDefaultInterface.SelectedIndex == 3)
            {
                _settings.WinterHillUdpBasePort = udpbaseport;
                _settings.WinterHillUdpHost = txtUDPIP.Text;
            }
            if (comboDefaultInterface.SelectedIndex == 4)
            {
                int gain = -1, rate = 0, sdrBase;
                if (txtSdrGain.Text.Trim().Length > 0 &&
                    (!int.TryParse(txtSdrGain.Text.Trim(), out gain) || gain < 0 || gain > 100))
                {
                    MessageBox.Show("SDR gain: a number of dB (0-100), or blank for automatic.");
                    return;
                }
                if (txtSdrRate.Text.Trim().Length > 0 &&
                    (!int.TryParse(txtSdrRate.Text.Trim(), out rate) || rate < 2000 || rate > 61440))
                {
                    MessageBox.Show("SDR sample rate: kS/s from 2000 to 61440, or blank for the radio's default.");
                    return;
                }
                if (!int.TryParse(txtSdrBasePort.Text.Trim(), out sdrBase) || sdrBase < 1024 || sdrBase > 65400)
                {
                    MessageBox.Show("SDR UDP base port is not valid (e.g. 9900).");
                    return;
                }
                int[] moreGain = new int[WinterHillSettings.MoreSdrs];
                int all = comboSdrReceivers.SelectedIndex + 1;
                for (int i = 0; i < WinterHillSettings.MoreSdrs; i++)
                {
                    moreGain[i] = -1;
                    if (!chkMoreSdr[i].Checked) continue;
                    string t = txtMoreGain[i].Text.Trim();
                    if (t.Length > 0 && (!int.TryParse(t, out moreGain[i]) || moreGain[i] < 0 || moreGain[i] > 100))
                    {
                        MessageBox.Show("SDR " + (i + 2) + " gain: a number of dB (0-100), or blank for automatic.");
                        return;
                    }
                    all += comboMoreReceivers[i].SelectedIndex + 1;
                }
                if (all > 8)
                {
                    MessageBox.Show("The SDRs have " + all + " receivers between them: 8 at most. Give some fewer receivers.");
                    return;
                }
                if (sdrBase > 65400 - 100 * WinterHillSettings.MoreSdrs)
                {
                    MessageBox.Show("SDR UDP base port: the more SDRs use base + 100, + 200 and + 300; choose a lower base (e.g. 9900).");
                    return;
                }
                for (int i = 0; i < WinterHillSettings.MoreSdrs; i++)
                {
                    _settings.SdrMoreEnabled[i] = chkMoreSdr[i].Checked;
                    _settings.SdrMoreRadio[i] = SdrRadios[Math.Max(0, comboMoreRadio[i].SelectedIndex), 1];
                    _settings.SdrMoreIndex[i] = Math.Max(0, comboMoreWhich[i].SelectedIndex);
                    _settings.SdrMoreReceivers[i] = comboMoreReceivers[i].SelectedIndex + 1;
                    if (chkMoreSdr[i].Checked) _settings.SdrMoreGainDb[i] = moreGain[i];
                }
                _settings.SdrRadioIndex = Math.Max(0, comboSdrWhich.SelectedIndex);
                _settings.SdrRadio = SdrRadios[Math.Max(0, comboSdrRadio.SelectedIndex), 1];
                _settings.SdrReceivers = comboSdrReceivers.SelectedIndex + 1;
                _settings.SdrGainDb = gain;
                _settings.SdrRateKsps = rate;
                _settings.SdrBasePort = sdrBase;
            }
            // Keep each UDP type's address and port (the other type's as edited here, if it was shown).
            {
                int sel = comboDefaultInterface.SelectedIndex;
                if (sel >= 2 && sel <= 3) { _udpHost[sel] = txtUDPIP.Text; _udpPort[sel] = txtUDPBasePort.Text; }
                for (int t = 2; t <= 3; t++)
                {
                    int p;
                    if (_udpHost[t] == null || !int.TryParse(_udpPort[t], out p) || p < 1024 || p > 65400) continue;
                    if (t == 2) { _settings.SavedPicoTunerUdpHost = _udpHost[t].Trim(); _settings.SavedPicoTunerUdpBasePort = p; }
                    else { _settings.SavedWinterHillUdpHost = _udpHost[t].Trim(); _settings.SavedWinterHillUdpBasePort = p; }
                }
            }
            _settings.DefaultInterface = (byte)comboDefaultInterface.SelectedIndex;
            
            DialogResult = DialogResult.OK;
            Close();
        }

        // Show only the settings that belong to the selected receiver type.
        // Preserve every field's value while switching; Save still persists
        // the appropriate backend configuration for later use.
        private void RefreshInterfaceSettingsLayout()
        {
            if (groupBox1 == null || groupBox3 == null ||
                secondPicoGroup == null || comboDefaultInterface == null) return;

            int mode = comboDefaultInterface.SelectedIndex;
            bool sdr = mode == 4;
            if (sdrGroup != null)
            {
                sdrGroup.Visible = sdr;
                // The dark selectors are made for visible lists only: the SDR section's
                // lists get theirs when it first shows (they keep their place in the rows).
                if (sdr && IsHandleCreated)
                    BeginInvoke((MethodInvoker)delegate { ModernSelectorFixPass.StyleDialogListSelectors(sdrGroup); });
            }
            bool pico = mode == 2;
            bool ws = mode == 1;
            bool udp = mode == 3;
            bool showNetwork = pico || udp;

            groupBox3.Visible = showNetwork;
            groupBox3.Text = pico ? "PicoTuner 1 (Ethernet / WinterHill)" :
                "WinterHill UDP (BATC 4 RX)";
            secondPicoGroup.Visible = pico;
            if (thirdUnitGroup != null)
            {
                thirdUnitGroup.Visible = pico;
                if (pico && IsHandleCreated)
                    BeginInvoke((MethodInvoker)delegate { ModernSelectorFixPass.StyleDialogListSelectors(thirdUnitGroup); });
            }
            groupBox1.Visible = ws;
            btnBroadcastListener.Visible = pico;
            btnBroadcastListener.Enabled = pico;

            int top = groupBox2.Bottom + 8;
            if (showNetwork)
            {
                groupBox3.Top = top;
                top = groupBox3.Bottom + 8;
            }
            if (pico)
            {
                secondPicoGroup.Top = top;
                top = secondPicoGroup.Bottom + 8;
                if (thirdUnitGroup != null) { thirdUnitGroup.Top = top; top = thirdUnitGroup.Bottom + 8; }
            }
            if (ws)
            {
                groupBox1.Top = top;
                top = groupBox1.Bottom + 8;
            }
            if (sdr && sdrGroup != null)
            {
                sdrGroup.Top = top;
                top = sdrGroup.Bottom + 8;
            }

            // Keep a compact dialog in single-interface modes.
            int footerTop = Math.Max(groupBox2.Bottom + 14, top + 8);
            btnSave.Top = footerTop;
            btnCancel.Top = footerTop;
            btnBroadcastListener.Top = footerTop;
            ClientSize = new Size(501, btnSave.Bottom + 14);
        }

        private readonly string[] _udpHost = new string[5];
        private readonly string[] _udpPort = new string[5];
        private int _udpShownInterface = -1;

        private void comboDefaultInterface_SelectedIndexChanged(object sender, EventArgs e)
        {
            // PicoTuner Ethernet and Winter Hill UDP each keep their own address and port.
            int now = comboDefaultInterface.SelectedIndex;
            if (_udpShownInterface >= 2 && _udpShownInterface <= 3 && now != _udpShownInterface)
            {
                _udpHost[_udpShownInterface] = txtUDPIP.Text;
                _udpPort[_udpShownInterface] = txtUDPBasePort.Text;
            }
            if (now >= 2 && now <= 3 && now != _udpShownInterface && _udpHost[now] != null)
            {
                txtUDPIP.Text = _udpHost[now];
                txtUDPBasePort.Text = _udpPort[now];
            }
            if (_udpShownInterface >= 0) _udpShownInterface = now;
            RefreshInterfaceSettingsLayout();
        }

        private void btnBroadcastListener_Click(object sender, EventArgs e)
        {
            PicoWHBroadcastListenerForm picoWHBroadcastListenerForm = new PicoWHBroadcastListenerForm(_settings);
            picoWHBroadcastListenerForm.Show();
        }
    }
}
