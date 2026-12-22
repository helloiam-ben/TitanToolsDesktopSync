using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TitanToolsDesktopSync {
    internal sealed class Setup : Form {
        private static readonly bool HighContrast = SystemInformation.HighContrast;
        private static readonly Color Canvas = HighContrast ? SystemColors.Window : Color.FromArgb(31, 27, 23);
        private static readonly Color Header = HighContrast ? SystemColors.Window : Color.FromArgb(22, 19, 16);
        private static readonly Color Surface = HighContrast ? SystemColors.Control : Color.FromArgb(48, 40, 33);
        private static readonly Color Border = HighContrast ? SystemColors.WindowText : Color.FromArgb(98, 81, 62);
        private static readonly Color Ink = HighContrast ? SystemColors.WindowText : Color.FromArgb(243, 234, 220);
        private static readonly Color Muted = HighContrast ? SystemColors.WindowText : Color.FromArgb(198, 186, 170);
        private static readonly Color Gold = HighContrast ? SystemColors.WindowText : Color.FromArgb(251, 208, 131);
        private static readonly Color Green = HighContrast ? SystemColors.WindowText : Color.FromArgb(136, 200, 139);

        private readonly TableLayoutPanel intro = Column(), pairing = Column(), dashboard = Column();
        private readonly TableLayoutPanel setupPage = Column(), reportPage = Column(), settingsPage = Column();
        private readonly TableLayoutPanel body = Column(), pairAccount = Column(), setupDetails = Column();
        private readonly TableLayoutPanel keySummary = Column(), keyEditor = Column();
        private readonly ComboBox account = Picker("WoW account"), character = Picker("Character");
        private readonly TextBox firstKey = KeyField("Device key"), newKey = KeyField("New device key");
        private readonly CheckBox collector = new CheckBox {
            Text = "Include guild reports (collector keys)", AutoSize = true, ForeColor = Muted, BackColor = Canvas
        };
        private readonly Label state = Caption("", Ink), stateHint = Caption("", Muted), checkSummary = Caption("", Muted), notice = Caption("", Gold);
        private readonly TableLayoutPanel characterRow = new TableLayoutPanel {
            ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty
        };
        private readonly TextBox report = new TextBox {
            AccessibleName = "Last sync report", Multiline = true, ReadOnly = true, WordWrap = false,
            BackColor = Canvas, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Top, TabStop = true
        };
        private readonly Button prevReport = ActionButton("Previous"), nextReport = ActionButton("Next");
        private readonly Label reportPosition = Caption("", Muted), reportTime = Caption("", Muted);
        private readonly Button start = ActionButton("Start Background Sync", true), stop = ActionButton("Stop Background Sync", true);
        private readonly Button changeSetup = ActionButton("Change Setup"), reportToggle = ActionButton("Last sync report");
        private readonly Button openSettings = ActionButton("Settings"), introSettings = ActionButton("Settings");
        private readonly Button pair = ActionButton("Pair this PC", true), saveAccount = ActionButton("Save account");
        private readonly Button enterKey = ActionButton("Enter a new key"), saveKey = ActionButton("Save", true);
        private readonly Timer reportTimer = new Timer { Interval = 15000 };
        private readonly Timer syncTimer = new Timer { Interval = 300000 };
        private readonly NotifyIcon tray = new NotifyIcon { Text = "TitanTools Desktop Sync" };
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem trayStart = new ToolStripMenuItem("Start background sync");
        private readonly ToolStripMenuItem trayStop = new ToolStripMenuItem("Stop background sync");
        private readonly CheckBox launchAtStartup = PreferenceBox("Launch TitanTools Desktop Sync with Windows startup");
        private readonly CheckBox startMinimised = PreferenceBox("Start minimised in tray");
        private readonly CheckBox startOnLaunch = PreferenceBox("Start Background Sync automatically when TitanTools Desktop Sync launches");
        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        private readonly PictureBox helmet = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill };
        private readonly Control windowHeader;
        private readonly TableLayoutPanel accountFields;
        private readonly Font headingFont;
        private string[] reportLines = new string[0];
        private string reportText;
        private int reportIndex;
        private int reportPageSize = 8;
        private Settings settings;
        private bool sourcesLoaded, busy, accountReadable, fitQueued, loadingPreferences, closing;
        private bool sessionInitialised;
        private bool restartSync;
        private System.Threading.CancellationTokenSource syncCancellation;
        private Task activeSync;
        private TrayNotice trayNotice;

        internal Setup() {
            Text = "TitanTools Desktop Sync";
            AccessibleName = Text;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10F);
            headingFont = new Font(Font.FontFamily, 16F, FontStyle.Bold);
            ForeColor = Ink;
            BackColor = Canvas;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(568, 380);
            body.Padding = new Padding(20, 10, 20, 14);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            viewport.Controls.Add(body);
            windowHeader = BuildWindowHeader();
            Controls.Add(viewport);
            Controls.Add(windowHeader);
            Add(body, notice);
            foreach (var page in Pages()) {
                page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Add(body, page);
            }
            ShowPage(intro);
            notice.Visible = false;
            accountFields = BuildAccountFields();
            BuildIntro();
            BuildPairing();
            BuildDashboard();
            BuildSettings();
            BuildTray();
            report.Height = Font.Height * reportPageSize + 8;
            body.SizeChanged += delegate { QueueFit(); };
            Load += delegate {
                if (Icon != null) helmet.Image = Icon.ToBitmap();
                tray.Icon = Icon;
                FitWindow();
            };

            try { settings = ReadPairing(); }
            catch (Exception error) { Tell(error.Message); }
            if (settings != null) ShowDashboard();
            reportTimer.Tick += delegate { if (!busy && settings != null) RefreshDashboard(); };
            syncTimer.Tick += delegate { BeginSync(); };
            Shown += delegate { InitialiseSession(); };
        }

        internal void Run(bool startInTray) {
            if (!startInTray) {
                Application.Run(this);
                return;
            }
            using (var lifetime = new ApplicationContext()) {
                FormClosed += delegate { lifetime.ExitThread(); };
                StartInTray();
                Application.Run(lifetime);
            }
        }

        private void StartInTray() {
            if (!IsHandleCreated) CreateHandle();
            tray.Icon = Icon;
            tray.Visible = true;
            BeginInvoke((Action)InitialiseSession);
        }

        private void InitialiseSession() {
            if (sessionInitialised || closing) return;
            sessionInitialised = true;
            reportTimer.Start();
            if (settings == null) return;
            bool autoStart = false;
            RunAction(delegate {
                LegacySchedule.Disable();
                RecipeSync.UpdateInstalledApp();
                autoStart = RecipeSync.ReadPreferences().autoSync;
            }, delegate {
                if (autoStart) SetBackgroundSync(true);
            });
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                reportTimer.Dispose();
                syncTimer.Dispose();
                tray.Dispose();
                trayMenu.Dispose();
                if (helmet.Image != null) helmet.Image.Dispose();
                headingFont.Dispose();
            }
            base.Dispose(disposing);
        }

        private Control BuildWindowHeader() {
            var header = new TableLayoutPanel {
                ColumnCount = 4, Dock = DockStyle.Top, AutoSize = true, BackColor = Header,
                Padding = new Padding(12, 2, 5, 2), Margin = Padding.Empty
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 29));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var title = Caption(Text, Gold);
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;
            helmet.Margin = new Padding(0, 4, 6, 4);
            var minimise = WindowButton("−", "Minimise to notification tray", MinimiseToTray);
            var close = WindowButton("×", "Close", Close);
            header.Controls.Add(helmet, 0, 0);
            header.Controls.Add(title, 1, 0);
            header.Controls.Add(minimise, 2, 0);
            header.Controls.Add(close, 3, 0);
            header.MouseDown += DragWindow;
            title.MouseDown += DragWindow;
            helmet.MouseDown += DragWindow;
            return header;
        }

        private static Button WindowButton(string glyph, string name, Action action) {
            var button = ActionButton(glyph);
            button.AccessibleName = name;
            button.BackColor = Header;
            button.ForeColor = Gold;
            button.FlatAppearance.BorderSize = 0;
            button.MinimumSize = new Size(32, 31);
            button.Margin = Padding.Empty;
            button.Click += delegate { action(); };
            return button;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        private static readonly int OpenMessage = RegisterWindowMessage("TitanToolsDesktopSync.Open.356E1ADB");

        internal static void ShowExistingWindow() {
            if (OpenMessage != 0) PostMessage(new IntPtr(0xffff), OpenMessage, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void WndProc(ref Message message) {
            if (OpenMessage != 0 && message.Msg == OpenMessage) OpenWindow();
            base.WndProc(ref message);
        }

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized && IsHandleCreated && Visible) MinimiseToTray();
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            closing = true;
            syncTimer.Stop();
            if (syncCancellation != null) syncCancellation.Cancel();
            DismissTrayNotice();
            tray.Visible = false;
        }

        private void BuildTray() {
            trayMenu.Items.Add("Open window", null, delegate { OpenWindow(); });
            trayMenu.Items.Add(trayStart);
            trayMenu.Items.Add(trayStop);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Exit TitanTools Desktop Sync", null, delegate { Close(); });
            trayStart.Click += delegate { SetBackgroundSync(true); };
            trayStop.Click += delegate { SetBackgroundSync(false); };
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate { OpenWindow(); };
            RefreshBackgroundState();
        }

        private void MinimiseToTray() {
            if (closing || !Visible || tray.Icon == null) return;
            tray.Visible = true;
            Hide();
            DismissTrayNotice();
            trayNotice = new TrayNotice(Icon, Font);
            trayNotice.Show();
        }

        private void OpenWindow() {
            if (closing) return;
            DismissTrayNotice();
            WindowState = FormWindowState.Normal;
            Show();
            tray.Visible = false;
            Activate();
        }

        private void DismissTrayNotice() {
            if (trayNotice == null) return;
            trayNotice.Dispose();
            trayNotice = null;
        }

        private sealed class TrayNotice : Form {
            private readonly Timer timeout = new Timer { Interval = 3500 };
            private readonly Bitmap picture;

            internal TrayNotice(Icon icon, Font font) {
                const string message = "TitanTools Desktop Sync has been minimised to the tray.";
                Text = message;
                AccessibleName = message;
                Font = font;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                BackColor = Border;
                Padding = new Padding(1);
                var card = new TableLayoutPanel {
                    ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, BackColor = Canvas,
                    Padding = new Padding(11, 8, 11, 8)
                };
                int iconSize = Font.Height * 2;
                card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, iconSize));
                card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                picture = icon.ToBitmap();
                var iconView = new PictureBox { Image = picture, Width = iconSize - 6, Height = iconSize - 6,
                    SizeMode = PictureBoxSizeMode.Zoom, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
                card.Controls.Add(iconView, 0, 0);
                var description = Caption(message, Ink);
                int width = Font.Height * 17;
                description.MaximumSize = new Size(width - iconSize - 30, 0);
                card.Controls.Add(description, 1, 0);
                Controls.Add(card);
                ClientSize = new Size(width, card.GetPreferredSize(new Size(width - 2, 0)).Height + 2);
                var screen = Screen.PrimaryScreen;
                var work = screen.WorkingArea;
                int edge = 12;
                Location = new Point(work.Left > screen.Bounds.Left ? work.Left + edge : work.Right - Width - edge,
                    work.Top > screen.Bounds.Top ? work.Top + edge : work.Bottom - Height - edge);
                foreach (Control surface in new Control[] { this, card, iconView, description })
                    surface.MouseUp += delegate(object sender, MouseEventArgs mouse) {
                        if (mouse.Button == MouseButtons.Right) Close();
                    };
                timeout.Tick += delegate { Close(); };
                Shown += delegate { timeout.Start(); };
            }

            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams {
                get {
                    var parameters = base.CreateParams;
                    const int noActivate = 0x08000000, toolWindow = 0x00000080;
                    parameters.ExStyle |= noActivate | toolWindow;
                    return parameters;
                }
            }

            protected override void Dispose(bool disposing) {
                if (disposing) {
                    timeout.Dispose();
                    picture.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private void DragWindow(object sender, MouseEventArgs mouse) {
            if (mouse.Button != MouseButtons.Left) return;
            const int nonClientLeftButtonDown = 0x00A1, caption = 2;
            ReleaseCapture();
            SendMessage(Handle, nonClientLeftButtonDown, new IntPtr(caption), IntPtr.Zero);
        }

        private void BuildIntro() {
            Add(intro, Heading("Set up Desktop Sync"));
            Add(intro, Caption("Keep guild recipes and loot history up to date while you’re signed in to Windows.", Muted));
            AddStep("1. Save your TitanTools data", "Log out of WoW or type /reload in game.");
            AddStep("2. Get a device key", "Sign in to the Tracker with Discord and open Settings → Misc → TitanTools Desktop Sync.");
            AddStep("3. Pair this PC", "Choose your WoW account and enter your key. Start background sync when you’re ready.");
            var next = ActionButton("Continue to setup", true);
            next.Click += delegate {
                Add(pairAccount, accountFields, 0);
                ReadAccounts();
                ShowPage(pairing);
                account.Focus();
            };
            Add(intro, Actions(next));
            AddNavigation(intro, introSettings, settingsPage, LoadPreferences);
        }

        private void AddStep(string title, string detail) {
            var step = Caption(title, Gold);
            step.Margin = new Padding(0, 7, 0, 0);
            Add(intro, step);
            Add(intro, Caption(detail, Muted));
        }

        private TableLayoutPanel BuildAccountFields() {
            var fields = Column();
            Add(fields, Caption("WoW account", Ink));
            var browse = ActionButton("Browse…");
            var accountRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
            accountRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            accountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            accountRow.Controls.Add(account, 0, 0);
            accountRow.Controls.Add(browse, 1, 0);
            Add(fields, accountRow);
            characterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            characterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var characterLabel = Caption("Character", Ink);
            characterLabel.Margin = new Padding(0, 4, 12, 0);
            characterRow.Controls.Add(characterLabel, 0, 0);
            characterRow.Controls.Add(character, 1, 0);
            Add(fields, characterRow);
            characterRow.Visible = false;
            Add(fields, collector);
            collector.Checked = settings == null || settings.includeGuildCache;
            browse.Click += delegate {
                using (var picker = new FolderBrowserDialog { Description = "Choose your WoW account folder.", ShowNewFolderButton = false }) {
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    string file = Path.Combine(picker.SelectedPath, @"SavedVariables\TitanTools.lua");
                    if (File.Exists(file)) account.SelectedItem = AddAccount(file);
                    else Tell("No TitanTools data was found for that account. Log out of WoW and try again.");
                }
            };
            account.SelectedIndexChanged += delegate { ReadCharacters(); };
            character.SelectedIndexChanged += delegate { UpdateButtons(); };
            return fields;
        }

        private void BuildPairing() {
            Add(pairing, Heading("Pair this PC"));
            Add(pairing, pairAccount);
            Add(pairing, Caption("Device key", Ink));
            Add(pairing, firstKey);
            var link = new LinkLabel {
                Text = "Get a device key from the Tracker", AutoSize = true, Dock = DockStyle.Top,
                LinkColor = Gold, ActiveLinkColor = Ink, VisitedLinkColor = Gold, Margin = new Padding(0, 4, 0, 5)
            };
            link.LinkClicked += delegate {
                try { using (Process.Start(new ProcessStartInfo(RecipeSync.Website + "#profession-sync") { UseShellExecute = true })) {} }
                catch (Exception error) { Tell(error.Message); }
            };
            Add(pairing, link);
            var back = ActionButton("Back");
            back.Click += delegate { firstKey.Clear(); ShowPage(intro); intro.SelectNextControl(null, true, true, true, true); };
            Add(pairing, Actions(back, pair));
            firstKey.TextChanged += delegate { UpdateButtons(); };
            pair.Click += delegate {
                var selected = (SaveAccount)account.SelectedItem;
                string owner = CurrentCharacter(), key = firstKey.Text.Trim();
                bool guild = collector.Checked;
                RunAction(delegate { RecipeSync.Pair(selected.Path, owner, key, guild); }, delegate {
                    firstKey.Clear();
                    ShowDashboard();
                    start.Focus();
                });
            };
            UpdateButtons();
        }

        private void BuildDashboard() {
            state.Font = headingFont;
            state.ForeColor = Gold;
            Add(dashboard, state);
            Add(dashboard, stateHint);
            checkSummary.Visible = false;
            Add(dashboard, checkSummary);
            var background = new TableLayoutPanel {
                ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, Height = 48, Margin = new Padding(0, 13, 0, 16)
            };
            background.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            background.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            background.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            start.AutoSize = stop.AutoSize = false;
            start.Margin = new Padding(0, 3, 3, 3);
            stop.Margin = new Padding(3, 3, 0, 3);
            start.TextAlign = stop.TextAlign = ContentAlignment.MiddleCenter;
            start.Dock = stop.Dock = DockStyle.Fill;
            background.Controls.Add(start, 0, 0);
            background.Controls.Add(stop, 1, 0);
            Add(dashboard, background);
            start.Click += delegate { SetBackgroundSync(true); stop.Focus(); };
            stop.Click += delegate { SetBackgroundSync(false); start.Focus(); };
            AddNavigation(dashboard, reportToggle, reportPage);
            AddNavigation(dashboard, openSettings, settingsPage, LoadPreferences);
            BuildReportPage();
            BuildSetupPage();
        }

        private void BuildReportPage() {
            Add(reportPage, Heading("Last sync report"));
            reportTime.TextAlign = ContentAlignment.MiddleCenter;
            reportTime.Visible = false;
            Add(reportPage, reportTime);
            Add(reportPage, report);
            var pagination = Actions(prevReport, nextReport);
            pagination.Controls.Add(reportPosition);
            Add(reportPage, pagination);
            prevReport.Click += delegate { reportIndex--; ShowReportPage(); };
            nextReport.Click += delegate { reportIndex++; ShowReportPage(); };
            var syncNow = ActionButton("Sync now");
            syncNow.Click += delegate { BeginSync(); };
            Add(reportPage, Actions(BackToDashboard(reportToggle), syncNow));
            reportToggle.Click += delegate { reportIndex = 0; ShowReportPage(); };
        }

        private void BuildSetupPage() {
            Add(setupPage, Heading("Change Setup"));
            Add(setupPage, setupDetails);
            Add(setupDetails, accountFields);
            var back = ActionButton("Back");
            back.Click += delegate { HideKeyEditor(); Tell(null); ShowPage(settingsPage); changeSetup.Focus(); };
            Add(setupDetails, Actions(back, saveAccount));
            Add(setupDetails, Caption("Device key", Gold));
            Add(setupDetails, keySummary);
            Add(keySummary, Caption("Device key is already set", Muted));
            Add(keySummary, Actions(enterKey));
            Add(setupDetails, keyEditor);
            Add(keyEditor, newKey);
            var cancel = ActionButton("Cancel");
            cancel.Click += delegate { HideKeyEditor(); enterKey.Focus(); };
            Add(keyEditor, Actions(cancel, saveKey));
            keyEditor.Visible = false;
            newKey.TextChanged += delegate { UpdateButtons(); };
            enterKey.Click += delegate {
                HideKeyEditor();
                if (!ConfirmReplacement()) return;
                keySummary.Visible = false;
                keyEditor.Visible = true;
                FitWindow();
                newKey.Focus();
            };
            saveAccount.Click += delegate {
                var selected = (SaveAccount)account.SelectedItem;
                string owner = CurrentCharacter();
                bool guild = collector.Checked;
                RunAction(delegate { RecipeSync.SaveAccount(selected.Path, owner, guild); }, delegate { Tell("Account settings saved."); });
            };
            saveKey.Click += delegate {
                string token = newKey.Text.Trim();
                RunAction(delegate { RecipeSync.ReplaceKey(token); }, delegate {
                    HideKeyEditor();
                    Tell("Device key saved.");
                    enterKey.Focus();
                });
            };
        }

        private void BuildSettings() {
            Add(settingsPage, Heading("Settings"));
            Add(settingsPage, launchAtStartup);
            startMinimised.Margin = new Padding(22, 1, 0, 7);
            startMinimised.Visible = false;
            Add(settingsPage, startMinimised);
            Add(settingsPage, startOnLaunch);
            AddNavigation(settingsPage, changeSetup, setupPage, delegate {
                HideKeyEditor();
                ReadAccounts();
                SelectSavedAccount();
            });
            var wipe = ActionButton("Wipe Config");
            var back = ActionButton("Back");
            Add(settingsPage, Actions(back, wipe));
            back.Click += delegate {
                Tell(null);
                if (settings != null) { ShowDashboard(); openSettings.Focus(); }
                else { ShowPage(intro); introSettings.Focus(); }
            };
            launchAtStartup.CheckedChanged += delegate {
                SavePreference(launchAtStartup, Startup.SetEnabled);
                startMinimised.Visible = launchAtStartup.Checked;
            };
            startMinimised.CheckedChanged += delegate {
                SavePreference(startMinimised, RecipeSync.SetStartMinimised);
            };
            startOnLaunch.CheckedChanged += delegate {
                SavePreference(startOnLaunch, RecipeSync.SetAutoSync);
            };
            wipe.Click += delegate {
                if (!Confirm("Wipe Config?", "This clears this PC’s pairing, sync preferences and local report. You’ll return to first-time setup.", "Wipe Config")) return;
                SetBackgroundSync(false);
                var running = activeSync;
                RunAction(delegate {
                    if (running != null) {
                        try { running.GetAwaiter().GetResult(); }
                        catch (Exception) { } // The sync has stopped even if it failed.
                    }
                    RecipeSync.WipeConfig();
                }, delegate {
                    HideKeyEditor();
                    firstKey.Clear();
                    account.Items.Clear();
                    collector.Checked = true;
                    sourcesLoaded = false;
                    reportIndex = 0;
                    UpdateReport("No sync report yet.");
                    SetReportTime(null);
                    ShowPage(intro);
                    Tell("Desktop Sync has been reset.");
                });
            };
        }

        private void SavePreference(CheckBox option, Action<bool> save) {
            if (loadingPreferences) return;
            try { save(option.Checked); }
            catch (Exception error) {
                loadingPreferences = true;
                try { option.Checked = !option.Checked; }
                finally { loadingPreferences = false; }
                Tell("Could not save this setting. " + error.Message);
            }
        }

        private void LoadPreferences() {
            loadingPreferences = true;
            try {
                launchAtStartup.Checked = Startup.IsEnabled();
                startMinimised.Visible = launchAtStartup.Checked;
                var preferences = RecipeSync.ReadPreferences();
                startMinimised.Checked = preferences.startMinimised;
                startOnLaunch.Checked = preferences.autoSync;
                changeSetup.Enabled = settings != null;
            } catch (Exception error) { Tell(error.Message); }
            finally { loadingPreferences = false; }
        }

        private static CheckBox PreferenceBox(string text) {
            return new CheckBox { Text = text, AutoSize = true, Dock = DockStyle.Top, ForeColor = Ink,
                BackColor = Canvas, Margin = new Padding(0, 7, 0, 7) };
        }

        private bool ConfirmReplacement() {
            return Confirm("Are you sure?", "Your current key stays in use until you save a new one.", "Yes");
        }

        private bool Confirm(string title, string message, string confirm) {
            using (var dialog = new Form {
                Text = title, AccessibleName = title, FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
                BackColor = Border, Font = Font, Padding = new Padding(1)
            }) {
                int width = Math.Min(ClientSize.Width - 24, (int)(360 * CurrentAutoScaleDimensions.Width / 96));
                var content = Column();
                content.BackColor = Canvas;
                content.Padding = new Padding(16);
                var no = ActionButton("No");
                var yes = ActionButton(confirm, true);
                no.DialogResult = DialogResult.No;
                yes.DialogResult = DialogResult.Yes;
                dialog.AcceptButton = no;
                dialog.CancelButton = no;
                Add(content, Heading(title));
                var detail = Caption(message, Muted);
                detail.MaximumSize = new Size(width - 36, 0);
                Add(content, detail);
                Add(content, Actions(no, yes));
                dialog.Controls.Add(content);
                dialog.ClientSize = new Size(width, content.GetPreferredSize(new Size(width - 2, 0)).Height + 2);
                return dialog.ShowDialog(this) == DialogResult.Yes;
            }
        }

        private Button BackToDashboard(Button focus) {
            var back = ActionButton("Back");
            back.Click += delegate { HideKeyEditor(); Tell(null); ShowDashboard(); focus.Focus(); };
            return back;
        }

        private void HideKeyEditor() {
            newKey.Clear();
            keyEditor.Visible = false;
            keySummary.Visible = true;
        }

        private void ShowDashboard() {
            if (accountFields.Parent != setupDetails) Add(setupDetails, accountFields, 0);
            ShowPage(dashboard);
            RefreshDashboard();
        }

        private void ShowPage(TableLayoutPanel page) {
            body.SuspendLayout();
            try {
                foreach (var view in Pages()) view.Visible = view == page;
                AcceptButton = page == pairing ? pair : null;
            } finally { body.ResumeLayout(); }
            if (Visible) FitWindow();
        }

        private TableLayoutPanel[] Pages() {
            return new[] { intro, pairing, dashboard, reportPage, setupPage, settingsPage };
        }

        private void ReadAccounts() {
            if (sourcesLoaded) return;
            try {
                foreach (string root in new[] {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                }.Where(path => !String.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase)) {
                    string folder = Path.Combine(root, @"World of Warcraft\_forever_\WTF\Account");
                    if (!Directory.Exists(folder)) continue;
                    foreach (string dir in Directory.EnumerateDirectories(folder)) {
                        string file = Path.Combine(dir, @"SavedVariables\TitanTools.lua");
                        if (File.Exists(file)) AddAccount(file);
                    }
                }
                sourcesLoaded = true;
                if (settings == null && account.Items.Count > 0) account.SelectedIndex = 0;
                if (account.Items.Count == 0 && settings == null)
                    Tell("No saved WoW accounts found. Log out of WoW, then use Browse to find your account folder.");
            } catch (Exception error) { Tell(error.Message); }
        }

        private void SelectSavedAccount() {
            collector.Checked = settings.includeGuildCache;
            if (!String.IsNullOrEmpty(settings.source)) account.SelectedItem = AddAccount(settings.source);
            foreach (RecipeCache.Character option in character.Items) {
                if (option.Id != settings.owner) continue;
                character.SelectedItem = option;
                break;
            }
        }

        private SaveAccount AddAccount(string path) {
            var item = account.Items.Cast<SaveAccount>().FirstOrDefault(option => String.Equals(option.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item != null) return item;
            item = new SaveAccount(path);
            account.Items.Add(item);
            return item;
        }

        private void ReadCharacters() {
            character.Items.Clear();
            characterRow.Visible = false;
            accountReadable = false;
            var selected = account.SelectedItem as SaveAccount;
            if (selected != null) {
                try {
                    var choices = new RecipeCache(selected.Path, false).Characters();
                    character.Items.AddRange(choices);
                    characterRow.Visible = choices.Length > 1;
                    if (choices.Length == 1) character.SelectedIndex = 0;
                    accountReadable = true;
                    Tell(null);
                } catch (Exception error) { Tell(error.Message); }
            }
            UpdateButtons();
        }

        private string CurrentCharacter() {
            var selected = character.SelectedItem as RecipeCache.Character;
            return selected == null ? null : selected.Id;
        }

        private void UpdateButtons() {
            bool validAccount = accountReadable && (character.Items.Count <= 1 || character.SelectedIndex >= 0);
            pair.Enabled = validAccount && RecipeSync.ValidKey(firstKey.Text.Trim());
            saveAccount.Enabled = validAccount;
            saveKey.Enabled = RecipeSync.ValidKey(newKey.Text.Trim());
        }

        private void RunAction(Action action, Action success = null) {
            if (busy || closing) return;
            busy = true;
            viewport.Enabled = false;
            Tell("Working…");
            Task.Run(action).ContinueWith(work => {
                try {
                    work.GetAwaiter().GetResult();
                    PostToWindow(delegate { FinishAction(null, success); });
                } catch (Exception error) {
                    PostToWindow(delegate { FinishAction(error, null); });
                }
            }, TaskScheduler.Default);
        }

        private void FinishAction(Exception error, Action success) {
            try {
                if (error != null) throw error;
                settings = ReadPairing();
                Tell(null);
                if (settings != null) RefreshDashboard();
            } catch (Exception failure) {
                Tell(failure.Message);
                success = null;
            } finally {
                busy = false;
                viewport.Enabled = true;
                RefreshBackgroundState();
                if (success != null) success();
            }
        }

        private void PostToWindow(Action action) {
            if (closing || IsDisposed) return;
            try {
                BeginInvoke((Action)delegate { if (!closing && !IsDisposed) action(); });
            } catch (InvalidOperationException) {
                if (!closing && !IsDisposed) throw;
            }
        }

        private static Settings ReadPairing() {
            var value = RecipeSync.ReadSettings();
            return value != null && !String.IsNullOrEmpty(value.protectedKey) ? value : null;
        }

        private void SetBackgroundSync(bool enabled) {
            if (closing || enabled && (busy || settings == null)) return;
            if (enabled) {
                if (syncTimer.Enabled) return;
                syncTimer.Start();
                if (activeSync != null && syncCancellation.IsCancellationRequested) restartSync = true;
                else BeginSync();
            } else {
                syncTimer.Stop();
                restartSync = false;
                if (syncCancellation != null) syncCancellation.Cancel();
            }
            RefreshBackgroundState();
        }

        private void BeginSync() {
            if (closing || busy || settings == null || activeSync != null) return;
            syncCancellation = new System.Threading.CancellationTokenSource();
            var cancellation = syncCancellation;
            activeSync = Task.Run(() => RecipeSync.Run(cancellation.Token));
            activeSync.ContinueWith(work => {
                Exception failure = null;
                try { work.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                catch (Exception error) { failure = error; }
                PostToWindow(delegate { CompleteSync(cancellation, failure); });
            }, TaskScheduler.Default);
        }

        private void CompleteSync(System.Threading.CancellationTokenSource cancellation, Exception failure) {
            activeSync = null;
            syncCancellation = null;
            cancellation.Dispose();
            if (failure != null) Tell(failure.Message);
            RefreshDashboard();
            if (restartSync && syncTimer.Enabled) {
                restartSync = false;
                BeginSync();
            }
        }

        private void RefreshBackgroundState() {
            bool running = syncTimer.Enabled;
            state.Text = running ? "●  Background sync is running" : "●  Background sync is stopped";
            state.ForeColor = running ? Green : Gold;
            stateHint.Text = running
                ? "Checks every five minutes while Desktop Sync is open or in the notification tray."
                : "Start background sync when you’re ready to upload recipes and guild loot history.";
            trayStart.Enabled = start.Enabled = settings != null && !busy && !running;
            trayStop.Enabled = stop.Enabled = running;
        }

        private void RefreshDashboard() {
            RefreshBackgroundState();
            try {
                var latest = RecipeSync.ReadReport();
                SetCheckSummary(LastCheckSummary(latest));
                SetReportTime(latest);
                UpdateReport(FormatReport(latest));
            } catch (Exception error) {
                SetCheckSummary(null);
                SetReportTime(null);
                UpdateReport("The last sync report could not be read. " + error.Message);
            }
        }

        private void SetCheckSummary(string summary) {
            checkSummary.Text = summary ?? "";
            checkSummary.Visible = summary != null;
        }

        internal static string LastCheckSummary(Report latest) {
            DateTimeOffset checkedAt;
            if (latest == null || !DateTimeOffset.TryParse(latest.lastCheck, CultureInfo.InvariantCulture, DateTimeStyles.None, out checkedAt)) return null;
            string summary = "Last checked " + checkedAt.ToLocalTime().ToString("g");
            if (latest.CheckFailed) return summary + " · See sync report";
            if (latest.SkillUploadsUnavailable) return summary + " · Skill uploads unavailable";
            return latest.checkedNoChanges ? summary + " · No changes to upload" : summary;
        }

        private void SetReportTime(Report latest) {
            reportToggle.Text = ReportHeader(latest);
            string lastSuccess = LastSuccessfulSync(latest);
            reportTime.Text = lastSuccess == null ? "" : "Last successful upload   ·   " + lastSuccess;
            reportTime.Visible = lastSuccess != null;
        }

        internal static string ReportHeader(Report latest) {
            var check = latest == null ? null : latest.LatestSuccessfulCheckTime();
            return check.HasValue ? "Last sync report   ·   " + check.Value.ToLocalTime().ToString("g") : "Last sync report";
        }

        internal static string LastSuccessfulSync(Report latest) {
            var upload = latest == null ? null : latest.LatestUploadTime();
            return upload.HasValue ? upload.Value.ToLocalTime().ToString("g") : null;
        }

        private void UpdateReport(string text, bool reflow = false) {
            if (!reflow && reportText == text) return;
            reportText = text;
            var lines = new List<string>();
            int width = Math.Max(70, ClientSize.Width - body.Padding.Horizontal - 15);
            foreach (string logicalLine in text.TrimEnd().Split('\n'))
                AddReportLine(lines, logicalLine.TrimEnd('\r'), width);
            reportLines = lines.ToArray();
            ShowReportPage();
        }

        private void AddReportLine(List<string> lines, string line, int width) {
            if (line.Length == 0) {
                lines.Add("");
                return;
            }
            for (int offset = 0; offset < line.Length;) {
                int low = 1, high = Math.Min(line.Length - offset, width);
                while (low < high) {
                    int guess = (low + high + 1) / 2;
                    if (TextRenderer.MeasureText(line.Substring(offset, guess), Font).Width <= width) low = guess;
                    else high = guess - 1;
                }
                int length = low;
                if (offset + length < line.Length && line[offset + length] != ' ') {
                    int space = line.LastIndexOf(' ', offset + length - 1, length) - offset;
                    if (space > 0 && space >= length / 2) length = space;
                }
                lines.Add(line.Substring(offset, length));
                offset += length;
                while (offset < line.Length && line[offset] == ' ') offset++;
            }
        }

        private void ShowReportPage() {
            int count = Math.Max(1, (reportLines.Length + reportPageSize - 1) / reportPageSize);
            reportIndex = Math.Max(0, Math.Min(reportIndex, count - 1));
            string text = String.Join(Environment.NewLine, reportLines.Skip(reportIndex * reportPageSize).Take(reportPageSize));
            if (report.Text != text) report.Text = text;
            reportPosition.Text = count > 1 ? "Page " + (reportIndex + 1) + " of " + count : "";
            prevReport.Visible = nextReport.Visible = count > 1;
            prevReport.Enabled = reportIndex > 0;
            nextReport.Enabled = reportIndex < count - 1;
        }

        private static string FormatReport(Report latest) {
            if (latest == null) return "No sync report yet.";
            var text = new StringBuilder();
            string check = LastCheckSummary(latest);
            if (check != null) text.AppendLine(check);
            if (!String.IsNullOrEmpty(latest.error)) text.AppendLine(latest.error);
            if (latest.result != null) {
                AppendTime(text, "Last recipe upload ", latest.lastSuccess);
                text.AppendLine(latest.result.saved + " saved, " + latest.result.unchanged + " unchanged, " + latest.result.held + " held for review.");
                foreach (var row in latest.result.skipped ?? new Skip[0])
                    text.AppendLine(row.character + " · " + ProfessionName(row.profession) + " · " + row.reason);
            }
            var skills = latest.skills;
            if (skills != null && !String.IsNullOrEmpty(skills.error)) text.AppendLine("Profession skills: " + skills.error);
            if (skills != null && skills.unavailableUntil != 0) text.AppendLine("Profession skill uploads are unavailable on the Tracker.");
            if (skills != null && skills.result != null) {
                text.AppendLine("Profession skills: " + skills.result.saved + " saved, " + skills.result.unchanged + " unchanged.");
                AppendTime(text, "Last skill upload ", skills.lastSuccess);
                foreach (var row in skills.result.skipped ?? new Skip[0])
                    text.AppendLine(row.character + " · " + ProfessionName(row.profession) + " · " + row.reason);
            }
            var loot = latest.loot;
            if (loot != null && !String.IsNullOrEmpty(loot.error)) text.AppendLine("Loot history: " + loot.error);
            if (loot != null && loot.result != null) {
                text.AppendLine("Loot history: " + loot.result.added + " added, " + loot.result.duplicates + " already on the site.");
                if (loot.result.awaitingReview > 0) text.AppendLine(loot.result.awaitingReview + " loot awards awaiting officer review.");
                if (loot.result.dismissed > 0) text.AppendLine(loot.result.dismissed + " loot awards previously dismissed.");
                AppendTime(text, "Last loot upload ", loot.lastSuccess);
            } else if (loot == null || String.IsNullOrEmpty(loot.error)) text.AppendLine("Loot history is waiting for an upload.");
            return text.ToString();
        }

        private static void AppendTime(StringBuilder text, string label, string stamp) {
            DateTimeOffset date;
            if (DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                text.AppendLine(label + date.ToLocalTime().ToString("g"));
        }

        private static string ProfessionName(int id) {
            switch (id) {
                case 129: return "First Aid";
                case 164: return "Blacksmithing";
                case 165: return "Leatherworking";
                case 171: return "Alchemy";
                case 182: return "Herbalism";
                case 185: return "Cooking";
                case 186: return "Mining";
                case 197: return "Tailoring";
                case 202: return "Engineering";
                case 333: return "Enchanting";
                case 356: return "Fishing";
                case 393: return "Skinning";
                default: return "Profession " + id;
            }
        }

        private void Tell(string text) {
            notice.Text = text ?? "";
            notice.Visible = !String.IsNullOrEmpty(text);
        }

        private void QueueFit() {
            if (fitQueued || !IsHandleCreated || IsDisposed) return;
            fitQueued = true;
            BeginInvoke((Action)delegate {
                fitQueued = false;
                FitWindow();
            });
        }

        private void FitWindow() {
            if (IsDisposed || WindowState != FormWindowState.Normal) return;
            Rectangle available = Screen.FromControl(this).WorkingArea;
            float scale = CurrentAutoScaleDimensions.Width / 96;
            int width = Math.Min(available.Width - 16, (int)(568 * scale));
            int linesPerPage = available.Height / scale < 440 ? 6 : 8;
            if (reportPageSize != linesPerPage) {
                reportIndex = reportIndex * reportPageSize / linesPerPage;
                reportPageSize = linesPerPage;
                report.Height = Font.Height * reportPageSize + 8;
                ShowReportPage();
            }
            int lineWidth = width - body.Padding.Horizontal - 5;
            foreach (Label label in intro.Controls.OfType<Label>().Concat(new[] { notice, state, stateHint, checkSummary }))
                label.MaximumSize = new Size(lineWidth, 0);
            launchAtStartup.MaximumSize = startOnLaunch.MaximumSize = new Size(lineWidth, 0);
            startMinimised.MaximumSize = new Size(Math.Max(1, lineWidth - startMinimised.Margin.Left), 0);
            if (ClientSize.Width != width) {
                ClientSize = new Size(width, ClientSize.Height);
                if (reportText != null) UpdateReport(reportText, true);
            }
            int height = windowHeader.GetPreferredSize(new Size(width, 0)).Height + body.GetPreferredSize(new Size(width, 0)).Height;
            if (ClientSize.Height != height) ClientSize = new Size(width, height);
            if (Visible && Bottom > available.Bottom) Top = Math.Max(available.Top, available.Bottom - Height);
        }

        private void AddNavigation(TableLayoutPanel parent, Button heading, TableLayoutPanel page, Action prepare = null) {
            heading.AccessibleName = heading.Text;
            heading.TextAlign = ContentAlignment.MiddleCenter;
            heading.Dock = DockStyle.Top;
            heading.Margin = new Padding(0, 3, 0, 3);
            heading.ForeColor = Gold;
            Add(parent, heading);
            heading.Click += delegate {
                if (prepare != null) prepare();
                ShowPage(page);
                page.SelectNextControl(null, true, true, true, false);
            };
        }

        private Label Heading(string text) {
            var label = Caption(text, Gold);
            label.Font = headingFont;
            return label;
        }

        private static TableLayoutPanel Column() {
            return new TableLayoutPanel {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Margin = Padding.Empty, GrowStyle = TableLayoutPanelGrowStyle.AddRows
            };
        }

        private static void Add(TableLayoutPanel target, Control control, int row = -1) {
            if (row < 0) row = target.RowCount++;
            target.Controls.Add(control, 0, row);
        }

        private static Label Caption(string text, Color colour) {
            return new Label { Text = text, ForeColor = colour, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 5) };
        }

        private static Button ActionButton(string text, bool primary = false) {
            var button = new ThemedButton {
                Text = text, AutoSize = true, MinimumSize = new Size(0, 37), FlatStyle = FlatStyle.Flat,
                BackColor = primary && !HighContrast ? Color.FromArgb(228, 182, 109) : Surface,
                ForeColor = primary && !HighContrast ? Color.FromArgb(33, 23, 12) : Ink,
                Margin = new Padding(0, 3, 6, 3), Padding = new Padding(9, 2, 9, 2), UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = Border;
            button.EnabledChanged += delegate {
                if (!primary || HighContrast) return;
                button.BackColor = button.Enabled ? Color.FromArgb(228, 182, 109) : Surface;
                button.ForeColor = button.Enabled ? Color.FromArgb(33, 23, 12) : Muted;
            };
            return button;
        }

        private sealed class ThemedButton : Button {
            protected override void OnPaint(PaintEventArgs e) {
                if (Enabled || HighContrast) { base.OnPaint(e); return; }
                e.Graphics.Clear(BackColor);
                using (var outline = new Pen(FlatAppearance.BorderColor))
                    e.Graphics.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        private static FlowLayoutPanel Actions(params Button[] buttons) {
            var row = new FlowLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Margin = new Padding(0, 4, 0, 5)
            };
            row.Controls.AddRange(buttons);
            return row;
        }

        private static ComboBox Picker(string name) {
            return new ComboBox {
                AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
                ForeColor = Ink, BackColor = Surface, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 3, 7, 3)
            };
        }

        private static TextBox KeyField(string name) {
            return new TextBox {
                AccessibleName = name, UseSystemPasswordChar = true, Dock = DockStyle.Top, MaxLength = 100,
                BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
            };
        }

        private sealed class SaveAccount {
            internal readonly string Path;
            internal SaveAccount(string path) { Path = path; }
            public override string ToString() { return Directory.GetParent(Path).Parent.Name; }
        }
    }
}
