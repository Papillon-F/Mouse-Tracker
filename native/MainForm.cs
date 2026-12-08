using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MouseHeatmapApp
{
    internal sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    public sealed class MainForm : Form
    {
        private readonly TraceSessionStore _store = new TraceSessionStore();
        private readonly Win32Hook _hook;
        private readonly HeatmapRenderer _renderer = new HeatmapRenderer();
        private readonly RenderOptions _opts = new RenderOptions();

        private List<MonitorRect> _monitors;
        private Rectangle _bounds;
        private QueryResult _currentData = new QueryResult { Clicks = new List<ClickEvent>(), Drags = new List<DragEvent>(), Moves = new List<MoveEvent>(), Wheels = new List<WheelEvent>() };
        private QueryResult _slicedData = new QueryResult { Clicks = new List<ClickEvent>(), Drags = new List<DragEvent>(), Moves = new List<MoveEvent>(), Wheels = new List<WheelEvent>() };
        private Bitmap _backdrop;
        private long _lastRenderedRev = -1;
        private bool _heatDirty = true;

        private string _range = "all";
        private string _buttonFilter = "all";

        // Viewport transform
        private double _scale = 1.0;
        private double _offsetX;
        private double _offsetY;
        private bool _viewInitialized;
        private bool _panning;
        private Point _panStartMouse;
        private double _panStartOx;
        private double _panStartOy;
        private HitItem _hovered;

        // Playback
        private bool _playing;
        private int _playSpeed = 500;

        // Controls
        private NotifyIcon _trayIcon;
        private Label _lblStatus;
        private Button _btnStart;
        private Button _btnPause;
        private Button _btnStopReset;
        private Button _btnHideTray;
        private Button _btnSnap;
        private Button _btnExport;
        private Label _lblStats;
        private Label _lblBreakdown;
        private Label _lblZoom;
        private ComboBox _cmbMode;
        private ComboBox _cmbRange;
        private ComboBox _cmbButton;
        private ComboBox _cmbPalette;
        private TrackBar _trkRadius;
        private TrackBar _trkIntensity;
        private TrackBar _trkOpacity;
        private TrackBar _trkBackdrop;
        private CheckBox _chkHeat;
        private CheckBox _chkDrags;
        private CheckBox _chkClicks;
        private CheckBox _chkTypingClicks;
        private CheckBox _chkMoves;
        private CheckBox _chkWheels;
        private CheckBox _chkMonitors;
        private Button _btnPlay;
        private ComboBox _cmbSpeed;
        private TrackBar _trkTimeline;
        private Label _lblTimeline;
        private DoubleBufferedPanel _canvas;
        private ToolTip _hoverTip;
        private Timer _refreshTimer;
        private Timer _playTimer;
        private bool _allowRealClose;

        private static readonly Color BgDark = Color.FromArgb(11, 14, 20);
        private static readonly Color PanelDark = Color.FromArgb(18, 23, 34);
        private static readonly Color SurfaceDark = Color.FromArgb(26, 34, 50);
        private static readonly Color BorderDark = Color.FromArgb(40, 52, 76);
        private static readonly Color TextLight = Color.FromArgb(232, 238, 249);
        private static readonly Color MutedText = Color.FromArgb(148, 163, 184);

        public MainForm()
        {
            _hook = new Win32Hook(_store);
            _monitors = Win32Hook.GetMonitors();
            _bounds = Win32Hook.GetVirtualBounds(_monitors);

            Text = "Mouse Heatmap — Click & Drag Tracer";
            Width = 1320;
            Height = 840;
            MinimumSize = new Size(960, 620);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextLight;
            ShowInTaskbar = true;

            Icon appIcon = CreateThermalIcon();
            Icon = appIcon;

            BuildTray(appIcon);
            BuildLayout();

            _hoverTip = new ToolTip();
            _hoverTip.InitialDelay = 50;
            _hoverTip.ReshowDelay = 50;

            _refreshTimer = new Timer();
            _refreshTimer.Interval = 350;
            _refreshTimer.Tick += delegate { PollData(false); };
            _refreshTimer.Start();

            _playTimer = new Timer();
            _playTimer.Interval = 33;
            _playTimer.Tick += OnPlayTick;
            _playTimer.Start();

            // Auto-start background tracing on launch
            StartTracing();
            PollData(true);
        }

        public void BringToFrontFromExternal()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(BringToFrontFromExternal));
                return;
            }
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
        }

        private void BuildTray(Icon appIcon)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("Open Visualizer Window");
            openItem.Click += delegate { BringToFrontFromExternal(); };

            ToolStripMenuItem startItem = new ToolStripMenuItem("Start / Resume Tracing");
            startItem.Click += delegate { StartTracing(); };

            ToolStripMenuItem pauseItem = new ToolStripMenuItem("Pause Tracing");
            pauseItem.Click += delegate { PauseTracing(); };

            ToolStripMenuItem stopItem = new ToolStripMenuItem("Stop Tracing & Reset Dataset");
            stopItem.Click += delegate { StopAndResetTracing(); };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit App (Reset Dataset)");
            exitItem.Click += delegate
            {
                _allowRealClose = true;
                Close();
            };

            menu.Items.Add(openItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(startItem);
            menu.Items.Add(pauseItem);
            menu.Items.Add(stopItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = appIcon;
            _trayIcon.Text = "Mouse Heatmap — Tracing Active";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { BringToFrontFromExternal(); };
            _trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) BringToFrontFromExternal();
            };
        }

        private void BuildLayout()
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;

            // Top bar using TableLayoutPanel so items never overlap
            TableLayoutPanel topBar = new TableLayoutPanel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 68;
            topBar.BackColor = PanelDark;
            topBar.Padding = new Padding(12, 8, 12, 8);
            topBar.ColumnCount = 3;
            topBar.RowCount = 1;
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            FlowLayoutPanel brandPanel = new FlowLayoutPanel();
            brandPanel.FlowDirection = FlowDirection.TopDown;
            brandPanel.WrapContents = false;
            brandPanel.AutoSize = true;
            brandPanel.Margin = new Padding(0, 0, 12, 0);

            Label title = new Label();
            title.Text = "Mouse Heatmap";
            title.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            title.AutoSize = true;
            title.Margin = new Padding(0);
            brandPanel.Controls.Add(title);

            _lblStatus = new Label();
            _lblStatus.Text = "● Tracing Active";
            _lblStatus.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _lblStatus.ForeColor = Color.FromArgb(34, 197, 94);
            _lblStatus.AutoSize = true;
            _lblStatus.Margin = new Padding(0, 1, 0, 0);
            brandPanel.Controls.Add(_lblStatus);

            _lblStats = new Label();
            _lblStats.Text = "Clicks: 0   |   Drags: 0   |   Drag Distance: 0 px";
            _lblStats.Font = new Font("Segoe UI", 9.2f, FontStyle.Regular);
            _lblStats.ForeColor = TextLight;
            _lblStats.Dock = DockStyle.Fill;
            _lblStats.TextAlign = ContentAlignment.MiddleLeft;
            _lblStats.AutoEllipsis = true;
            _lblStats.Margin = new Padding(8, 0, 8, 0);

            FlowLayoutPanel rightButtons = new FlowLayoutPanel();
            rightButtons.AutoSize = true;
            rightButtons.WrapContents = false;
            rightButtons.FlowDirection = FlowDirection.LeftToRight;
            rightButtons.BackColor = Color.Transparent;
            rightButtons.Anchor = AnchorStyles.Right;
            rightButtons.Margin = new Padding(0, 6, 0, 0);

            _btnStart = MakeButton("Start Tracing", Color.FromArgb(20, 83, 45), Color.FromArgb(187, 247, 208));
            _btnStart.Click += delegate { StartTracing(); };

            _btnPause = MakeButton("Pause", SurfaceDark, TextLight);
            _btnPause.Click += delegate { PauseTracing(); };

            _btnStopReset = MakeButton("Stop & Reset", Color.FromArgb(127, 29, 29), Color.FromArgb(254, 202, 202));
            _btnStopReset.Click += delegate { StopAndResetTracing(); };

            _btnSnap = MakeButton("Snap Screen", SurfaceDark, TextLight);
            _btnSnap.Click += delegate { CaptureBackdrop(); };

            _btnExport = MakeButton("Export JSON", SurfaceDark, TextLight);
            _btnExport.Click += delegate { ExportJson(); };

            _btnHideTray = MakeButton("Minimize to Tray", SurfaceDark, Color.FromArgb(125, 211, 252));
            _btnHideTray.Click += delegate { Hide(); };

            rightButtons.Controls.Add(_btnStart);
            rightButtons.Controls.Add(_btnPause);
            rightButtons.Controls.Add(_btnStopReset);
            rightButtons.Controls.Add(_btnSnap);
            rightButtons.Controls.Add(_btnExport);
            rightButtons.Controls.Add(_btnHideTray);

            topBar.Controls.Add(brandPanel, 0, 0);
            topBar.Controls.Add(_lblStats, 1, 0);
            topBar.Controls.Add(rightButtons, 2, 0);

            // Left sidebar container with FlowLayoutPanel for zero-overlap vertical stacking
            Panel sidebarHost = new Panel();
            sidebarHost.Dock = DockStyle.Left;
            sidebarHost.Width = 310;
            sidebarHost.BackColor = PanelDark;
            sidebarHost.Padding = new Padding(10, 8, 6, 10);

            FlowLayoutPanel sidebar = new FlowLayoutPanel();
            sidebar.Dock = DockStyle.Fill;
            sidebar.FlowDirection = FlowDirection.TopDown;
            sidebar.WrapContents = false;
            sidebar.AutoScroll = true;
            sidebar.BackColor = PanelDark;
            sidebarHost.Controls.Add(sidebar);

            AddSectionHeader(sidebar, "FOCUS & FILTERS");
            AddCombo(sidebar, "Focus Mode", new string[] { "Drags & Clicks", "Drags Only", "Clicks Only", "Click + Typing Only", "All Movement" }, 0, out _cmbMode);
            _cmbMode.SelectedIndexChanged += delegate
            {
                int idx = _cmbMode.SelectedIndex;
                _opts.Mode = idx == 1 ? "drags" : (idx == 2 ? "clicks" : (idx == 3 ? "typing_clicks" : (idx == 4 ? "all" : "drags_clicks")));
                if (_opts.Mode == "all") { _opts.ShowMoves = true; _chkMoves.Checked = true; }
                PollData(true);
            };

            AddCombo(sidebar, "Time Range", new string[] { "All Session", "Last 15m", "Last 1h", "Last 6h" }, 0, out _cmbRange);
            _cmbRange.SelectedIndexChanged += delegate
            {
                int idx = _cmbRange.SelectedIndex;
                _range = idx == 1 ? "15m" : (idx == 2 ? "1h" : (idx == 3 ? "6h" : "all"));
                PollData(true);
            };

            AddCombo(sidebar, "Mouse Button", new string[] { "All", "Left", "Right", "Middle" }, 0, out _cmbButton);
            _cmbButton.SelectedIndexChanged += delegate
            {
                _buttonFilter = _cmbButton.SelectedItem.ToString().ToLowerInvariant();
                PollData(true);
            };

            AddSectionHeader(sidebar, "HEATMAP STYLE");
            AddCombo(sidebar, "Palette", new string[] { "Inferno", "Thermal", "Viridis", "Neon Cyber" }, 0, out _cmbPalette);
            _cmbPalette.SelectedIndexChanged += delegate
            {
                int idx = _cmbPalette.SelectedIndex;
                _opts.Palette = idx == 1 ? "thermal" : (idx == 2 ? "viridis" : (idx == 3 ? "cyber" : "inferno"));
                _heatDirty = true;
                RedrawCanvas();
            };

            Label lblRadVal;
            AddSlider(sidebar, "Radius", "32 px", 10, 80, 32, out _trkRadius, out lblRadVal);
            _trkRadius.ValueChanged += delegate
            {
                _opts.Radius = _trkRadius.Value;
                lblRadVal.Text = string.Format("{0} px", _trkRadius.Value);
                _heatDirty = true;
                RedrawCanvas();
            };

            Label lblIntVal;
            AddSlider(sidebar, "Intensity", "0.55", 10, 150, 55, out _trkIntensity, out lblIntVal);
            _trkIntensity.ValueChanged += delegate
            {
                _opts.Intensity = _trkIntensity.Value / 100f;
                lblIntVal.Text = string.Format("{0:0.00}", _opts.Intensity);
                _heatDirty = true;
                RedrawCanvas();
            };

            Label lblOpVal;
            AddSlider(sidebar, "Heatmap Opacity", "85%", 10, 100, 85, out _trkOpacity, out lblOpVal);
            _trkOpacity.ValueChanged += delegate
            {
                _opts.HeatmapOpacity = _trkOpacity.Value / 100f;
                lblOpVal.Text = string.Format("{0}%", _trkOpacity.Value);
                RedrawCanvas();
            };

            AddSectionHeader(sidebar, "LAYERS");
            AddCheck(sidebar, "Heatmap Glow", true, out _chkHeat);
            _chkHeat.CheckedChanged += delegate { _opts.ShowHeatmap = _chkHeat.Checked; _heatDirty = true; RedrawCanvas(); };

            AddCheck(sidebar, "Drag Trails & Arrows", true, out _chkDrags);
            _chkDrags.CheckedChanged += delegate { _opts.ShowDrags = _chkDrags.Checked; _heatDirty = true; RedrawCanvas(); };

            AddCheck(sidebar, "Normal Clicks", true, out _chkClicks);
            _chkClicks.CheckedChanged += delegate { _opts.ShowClicks = _chkClicks.Checked; _heatDirty = true; RedrawCanvas(); };

            AddCheck(sidebar, "Click + Typing (Yellow)", true, out _chkTypingClicks);
            _chkTypingClicks.CheckedChanged += delegate { _opts.ShowTypingClicks = _chkTypingClicks.Checked; _heatDirty = true; RedrawCanvas(); };

            AddCheck(sidebar, "Background Move Path", false, out _chkMoves);
            _chkMoves.CheckedChanged += delegate { _opts.ShowMoves = _chkMoves.Checked; PollData(true); };

            AddCheck(sidebar, "Wheel Events", true, out _chkWheels);
            _chkWheels.CheckedChanged += delegate { _opts.ShowWheels = _chkWheels.Checked; _heatDirty = true; RedrawCanvas(); };

            AddCheck(sidebar, "Monitor Frames", true, out _chkMonitors);
            _chkMonitors.CheckedChanged += delegate { _opts.ShowMonitors = _chkMonitors.Checked; RedrawCanvas(); };

            Label lblBgVal;
            AddSlider(sidebar, "Screen Backdrop", "35%", 0, 90, 35, out _trkBackdrop, out lblBgVal);
            _trkBackdrop.ValueChanged += delegate
            {
                _opts.BackdropOpacity = _trkBackdrop.Value / 100f;
                lblBgVal.Text = string.Format("{0}%", _trkBackdrop.Value);
                RedrawCanvas();
            };

            AddSectionHeader(sidebar, "TIMELINE REPLAY");
            TableLayoutPanel playRow = new TableLayoutPanel();
            playRow.Width = 268;
            playRow.Height = 36;
            playRow.ColumnCount = 3;
            playRow.RowCount = 1;
            playRow.Margin = new Padding(0, 2, 0, 4);
            playRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
            playRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
            playRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));

            _btnPlay = MakeButton("Play", Color.FromArgb(14, 165, 233), Color.FromArgb(3, 21, 33));
            _btnPlay.AutoSize = false;
            _btnPlay.Dock = DockStyle.Fill;
            _btnPlay.Margin = new Padding(0, 2, 4, 2);
            _btnPlay.Click += delegate
            {
                _playing = !_playing;
                if (_playing && _opts.PlaybackProgress >= 0.999) _opts.PlaybackProgress = 0.0;
                _btnPlay.Text = _playing ? "Pause" : "Play";
            };

            _cmbSpeed = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = SurfaceDark,
                ForeColor = TextLight,
                Dock = DockStyle.Fill,
                Margin = new Padding(2, 4, 4, 2)
            };
            _cmbSpeed.Items.AddRange(new object[] { "x500", "x1000", "x2000" });
            _cmbSpeed.SelectedIndex = 0;
            _cmbSpeed.SelectedIndexChanged += delegate
            {
                int idx = _cmbSpeed.SelectedIndex;
                _playSpeed = idx == 1 ? 1000 : (idx == 2 ? 2000 : 500);
            };

            Button btnFull = MakeButton("Full", SurfaceDark, TextLight);
            btnFull.AutoSize = false;
            btnFull.Dock = DockStyle.Fill;
            btnFull.Margin = new Padding(2, 2, 0, 2);
            btnFull.Click += delegate
            {
                _playing = false;
                _btnPlay.Text = "Play";
                _opts.PlaybackProgress = 1.0;
                _trkTimeline.Value = 1000;
                _lblTimeline.Text = "Showing 100%";
                _heatDirty = true;
                RedrawCanvas();
            };

            playRow.Controls.Add(_btnPlay, 0, 0);
            playRow.Controls.Add(_cmbSpeed, 1, 0);
            playRow.Controls.Add(btnFull, 2, 0);
            sidebar.Controls.Add(playRow);

            _trkTimeline = new TrackBar
            {
                Minimum = 0,
                Maximum = 1000,
                Value = 1000,
                TickStyle = TickStyle.None,
                AutoSize = false,
                Width = 268,
                Height = 26,
                Margin = new Padding(0, 2, 0, 2)
            };
            _trkTimeline.Scroll += delegate
            {
                _playing = false;
                _btnPlay.Text = "Play";
                _opts.PlaybackProgress = _trkTimeline.Value / 1000.0;
                _lblTimeline.Text = string.Format("Showing {0}%", Math.Round(_opts.PlaybackProgress * 100));
                _heatDirty = true;
                RedrawCanvas();
            };
            sidebar.Controls.Add(_trkTimeline);

            _lblTimeline = new Label { Text = "Showing 100%", ForeColor = MutedText, AutoSize = true, Margin = new Padding(2, 0, 0, 6) };
            sidebar.Controls.Add(_lblTimeline);

            _lblBreakdown = new Label { Text = "Left: 0   Right: 0   Middle: 0", ForeColor = MutedText, AutoSize = true, Margin = new Padding(2, 4, 0, 10) };
            sidebar.Controls.Add(_lblBreakdown);

            // Stage wrap (toolbar + canvas)
            Panel stageWrap = new Panel();
            stageWrap.Dock = DockStyle.Fill;
            stageWrap.BackColor = BgDark;

            TableLayoutPanel stageBar = new TableLayoutPanel();
            stageBar.Dock = DockStyle.Top;
            stageBar.Height = 42;
            stageBar.BackColor = Color.FromArgb(15, 20, 30);
            stageBar.Padding = new Padding(10, 4, 10, 4);
            stageBar.ColumnCount = 3;
            stageBar.RowCount = 1;
            stageBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stageBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            stageBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64f));
            stageBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            Label legend = new Label();
            legend.Text = "Blue = Left  |  Pink = Right  |  Purple = Middle  |  Yellow = Click + Typing (<=5s)  |  Scroll: Zoom  |  Drag: Pan";
            legend.ForeColor = MutedText;
            legend.Dock = DockStyle.Fill;
            legend.TextAlign = ContentAlignment.MiddleLeft;
            legend.AutoEllipsis = true;

            Button btnFit = MakeButton("Fit Screen", SurfaceDark, TextLight);
            btnFit.Anchor = AnchorStyles.None;
            btnFit.Margin = new Padding(6, 2, 6, 2);
            btnFit.Click += delegate { FitViewToBounds(); RedrawCanvas(); };

            _lblZoom = new Label();
            _lblZoom.Text = "100%";
            _lblZoom.ForeColor = MutedText;
            _lblZoom.Dock = DockStyle.Fill;
            _lblZoom.TextAlign = ContentAlignment.MiddleRight;

            stageBar.Controls.Add(legend, 0, 0);
            stageBar.Controls.Add(btnFit, 1, 0);
            stageBar.Controls.Add(_lblZoom, 2, 0);

            _canvas = new DoubleBufferedPanel();
            _canvas.Dock = DockStyle.Fill;
            _canvas.BackColor = BgDark;
            _canvas.Paint += OnCanvasPaint;
            _canvas.MouseWheel += OnCanvasWheel;
            _canvas.MouseDown += OnCanvasMouseDown;
            _canvas.MouseMove += OnCanvasMouseMove;
            _canvas.MouseUp += OnCanvasMouseUp;
            _canvas.Resize += delegate { if (_viewInitialized) _canvas.Invalidate(); };

            stageWrap.Controls.Add(_canvas);
            stageWrap.Controls.Add(stageBar);

            Controls.Add(stageWrap);
            Controls.Add(sidebarHost);
            Controls.Add(topBar);
            ResumeLayout(true);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitViewToBounds();
            RedrawCanvas();
        }

        private Button MakeButton(string text, Color bg, Color fg)
        {
            Button b = new Button();
            b.Text = text;
            b.UseMnemonic = false;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = BorderDark;
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Font = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            b.AutoSize = true;
            b.Padding = new Padding(6, 3, 6, 3);
            b.Margin = new Padding(4, 2, 0, 2);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void AddSectionHeader(FlowLayoutPanel parent, string text)
        {
            Label lbl = new Label
            {
                Text = text,
                ForeColor = MutedText,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(2, 10, 0, 4)
            };
            parent.Controls.Add(lbl);
        }

        private void AddCombo(FlowLayoutPanel parent, string label, string[] items, int defaultIdx, out ComboBox combo)
        {
            TableLayoutPanel row = new TableLayoutPanel();
            row.Width = 268;
            row.Height = 32;
            row.ColumnCount = 2;
            row.RowCount = 1;
            row.Margin = new Padding(0, 2, 0, 3);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));

            Label lbl = new Label { Text = label, ForeColor = TextLight, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            combo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = SurfaceDark,
                ForeColor = TextLight,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 0)
            };
            combo.Items.AddRange(items);
            combo.SelectedIndex = defaultIdx;
            row.Controls.Add(lbl, 0, 0);
            row.Controls.Add(combo, 1, 0);
            parent.Controls.Add(row);
        }

        private void AddSlider(FlowLayoutPanel parent, string label, string initialValue, int min, int max, int val, out TrackBar trk, out Label valLabel)
        {
            TableLayoutPanel header = new TableLayoutPanel();
            header.Width = 268;
            header.Height = 20;
            header.ColumnCount = 2;
            header.RowCount = 1;
            header.Margin = new Padding(0, 4, 0, 0);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

            Label lbl = new Label { Text = label, ForeColor = TextLight, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            valLabel = new Label { Text = initialValue, ForeColor = MutedText, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
            header.Controls.Add(lbl, 0, 0);
            header.Controls.Add(valLabel, 1, 0);
            parent.Controls.Add(header);

            trk = new TrackBar
            {
                Minimum = min,
                Maximum = max,
                Value = val,
                TickStyle = TickStyle.None,
                AutoSize = false,
                Width = 268,
                Height = 26,
                Margin = new Padding(0, 0, 0, 2)
            };
            parent.Controls.Add(trk);
        }

        private void AddCheck(FlowLayoutPanel parent, string label, bool checkedState, out CheckBox chk)
        {
            chk = new CheckBox
            {
                Text = label,
                UseMnemonic = false,
                Checked = checkedState,
                ForeColor = TextLight,
                AutoSize = true,
                Margin = new Padding(4, 2, 0, 2)
            };
            parent.Controls.Add(chk);
        }

        private void StartTracing()
        {
            _hook.Start();
            UpdateTracingUi();
        }

        private void PauseTracing()
        {
            _hook.Pause();
            UpdateTracingUi();
        }

        private void StopAndResetTracing()
        {
            _hook.StopAndReset();
            _hovered = null;
            _heatDirty = true;
            PollData(true);
            UpdateTracingUi();
        }

        private void UpdateTracingUi()
        {
            if (_hook.IsRunning)
            {
                _lblStatus.Text = "● Tracing Active";
                _lblStatus.ForeColor = Color.FromArgb(34, 197, 94);
                _trayIcon.Text = "Mouse Heatmap — Tracing Active";
                _btnStart.Enabled = false;
                _btnPause.Enabled = true;
                _btnStopReset.Enabled = true;
            }
            else if (_hook.IsPaused)
            {
                _lblStatus.Text = "● Tracing Paused";
                _lblStatus.ForeColor = Color.FromArgb(245, 158, 11);
                _trayIcon.Text = "Mouse Heatmap — Paused";
                _btnStart.Enabled = true;
                _btnPause.Enabled = false;
                _btnStopReset.Enabled = true;
            }
            else
            {
                _lblStatus.Text = "● Stopped · Dataset Reset";
                _lblStatus.ForeColor = MutedText;
                _trayIcon.Text = "Mouse Heatmap — Stopped";
                _btnStart.Enabled = true;
                _btnPause.Enabled = false;
                _btnStopReset.Enabled = false;
            }
        }

        private void PollData(bool force)
        {
            long rev = _store.Revision;
            if (!force && rev == _lastRenderedRev) return;
            _lastRenderedRev = rev;

            long? sinceMs = null;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_range == "15m") sinceMs = now - 15L * 60 * 1000;
            else if (_range == "1h") sinceMs = now - 60L * 60 * 1000;
            else if (_range == "6h") sinceMs = now - 6L * 60 * 60 * 1000;

            bool incMoves = _opts.Mode == "all" || _opts.ShowMoves;
            _currentData = _store.Query(sinceMs, _buttonFilter, incMoves);
            _heatDirty = true;

            string distStr = _currentData.TotalDragPx >= 10000
                ? string.Format("{0:0.0}k px", _currentData.TotalDragPx / 1000.0)
                : string.Format("{0:N0} px", Math.Round(_currentData.TotalDragPx));
            _lblStats.Text = string.Format(
                "Normal Clicks: {0:N0}   |   Click+Typing: {1:N0}   |   Drags: {2:N0}   |   Wheels: {3:N0}   |   Drag: {4}",
                _currentData.NormalClickCount,
                _currentData.TypingClickCount,
                _currentData.Drags.Count,
                _currentData.WheelCount,
                distStr);
            _lblBreakdown.Text = string.Format(
                "Left: {0:N0}   Right: {1:N0}   Middle: {2:N0}",
                _currentData.LeftCount,
                _currentData.RightCount,
                _currentData.MiddleCount);

            RedrawCanvas();
        }

        private QueryResult SliceForTimeline()
        {
            if (_opts.PlaybackProgress >= 0.999) return _currentData;

            long minTs = long.MaxValue;
            long maxTs = long.MinValue;
            for (int i = 0; i < _currentData.Clicks.Count; i++)
            {
                long t = _currentData.Clicks[i].TsMs;
                if (t < minTs) minTs = t;
                if (t > maxTs) maxTs = t;
            }
            for (int i = 0; i < _currentData.Drags.Count; i++)
            {
                DragEvent d = _currentData.Drags[i];
                if (d.TsStartMs < minTs) minTs = d.TsStartMs;
                if (d.TsEndMs > maxTs) maxTs = d.TsEndMs;
            }
            for (int i = 0; i < _currentData.Wheels.Count; i++)
            {
                long t = _currentData.Wheels[i].TsMs;
                if (t < minTs) minTs = t;
                if (t > maxTs) maxTs = t;
            }
            for (int i = 0; i < _currentData.Moves.Count; i++)
            {
                long t = _currentData.Moves[i].TsMs;
                if (t < minTs) minTs = t;
                if (t > maxTs) maxTs = t;
            }
            if (minTs == long.MaxValue || maxTs <= minTs) return _currentData;

            long cutoff = minTs + (long)((maxTs - minTs) * _opts.PlaybackProgress);
            QueryResult s = new QueryResult
            {
                Clicks = new List<ClickEvent>(),
                Drags = new List<DragEvent>(),
                Moves = new List<MoveEvent>(),
                Wheels = new List<WheelEvent>()
            };
            for (int i = 0; i < _currentData.Clicks.Count; i++)
                if (_currentData.Clicks[i].TsMs <= cutoff) s.Clicks.Add(_currentData.Clicks[i]);
            for (int i = 0; i < _currentData.Drags.Count; i++)
                if (_currentData.Drags[i].TsStartMs <= cutoff) s.Drags.Add(_currentData.Drags[i]);
            for (int i = 0; i < _currentData.Moves.Count; i++)
                if (_currentData.Moves[i].TsMs <= cutoff) s.Moves.Add(_currentData.Moves[i]);
            for (int i = 0; i < _currentData.Wheels.Count; i++)
                if (_currentData.Wheels[i].TsMs <= cutoff) s.Wheels.Add(_currentData.Wheels[i]);
            return s;
        }

        private void RedrawCanvas()
        {
            _slicedData = SliceForTimeline();
            if (_heatDirty && _opts.ShowHeatmap)
            {
                _renderer.RebuildHeatmap(_slicedData, _bounds, _opts);
                _heatDirty = false;
            }
            _canvas.Invalidate();
        }

        private void FitViewToBounds()
        {
            int w = Math.Max(100, _canvas.Width);
            int h = Math.Max(100, _canvas.Height);
            int pad = 28;
            _scale = Math.Min((double)(w - pad * 2) / _bounds.Width, (double)(h - pad * 2) / _bounds.Height);
            _offsetX = (w - _bounds.Width * _scale) / 2.0 - _bounds.X * _scale;
            _offsetY = (h - _bounds.Height * _scale) / 2.0 - _bounds.Y * _scale;
            _viewInitialized = true;
            _lblZoom.Text = string.Format("{0}%", Math.Round(_scale * 100));
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            if (!_viewInitialized) FitViewToBounds();
            _renderer.DrawScene(e.Graphics, _canvas.ClientSize, _monitors, _bounds, _slicedData, _opts, _backdrop, _scale, _offsetX, _offsetY, _hovered);
        }

        private void OnCanvasWheel(object sender, MouseEventArgs e)
        {
            double wx = (e.X - _offsetX) / _scale;
            double wy = (e.Y - _offsetY) / _scale;
            double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
            double nextScale = Math.Min(8.0, Math.Max(0.08, _scale * factor));
            _scale = nextScale;
            _offsetX = e.X - wx * nextScale;
            _offsetY = e.Y - wy * nextScale;
            _lblZoom.Text = string.Format("{0}%", Math.Round(_scale * 100));
            _canvas.Invalidate();
        }

        private void OnCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle)
            {
                _panning = true;
                _panStartMouse = e.Location;
                _panStartOx = _offsetX;
                _panStartOy = _offsetY;
                _canvas.Cursor = Cursors.SizeAll;
            }
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (_panning)
            {
                _offsetX = _panStartOx + (e.X - _panStartMouse.X);
                _offsetY = _panStartOy + (e.Y - _panStartMouse.Y);
                _canvas.Invalidate();
                return;
            }
            UpdateHover(e.X, e.Y);
        }

        private void OnCanvasMouseUp(object sender, MouseEventArgs e)
        {
            _panning = false;
            _canvas.Cursor = Cursors.Default;
        }

        private void UpdateHover(int cx, int cy)
        {
            HitItem best = null;
            double bestDist = 10.0;

            if (_opts.Mode != "drags")
            {
                bool hitNormal = _opts.ShowClicks && _opts.Mode != "typing_clicks";
                bool hitTyping = _opts.ShowTypingClicks || _opts.Mode == "typing_clicks";
                for (int i = _slicedData.Clicks.Count - 1; i >= 0; i--)
                {
                    ClickEvent c = _slicedData.Clicks[i];
                    if (c.IsTypingClick && !hitTyping) continue;
                    if (!c.IsTypingClick && !hitNormal) continue;
                    double px = c.X * _scale + _offsetX;
                    double py = c.Y * _scale + _offsetY;
                    double d = Math.Sqrt((cx - px) * (cx - px) + (cy - py) * (cy - py));
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = new HitItem { IsDrag = false, Click = c };
                    }
                }
            }

            if (_opts.ShowDrags && _opts.Mode != "clicks" && _opts.Mode != "typing_clicks")
            {
                for (int i = _slicedData.Drags.Count - 1; i >= 0; i--)
                {
                    DragEvent dg = _slicedData.Drags[i];
                    List<DragPoint> pts = dg.Path;
                    if (pts == null) continue;
                    for (int j = 0; j < pts.Count; j++)
                    {
                        double px = pts[j].X * _scale + _offsetX;
                        double py = pts[j].Y * _scale + _offsetY;
                        double d = Math.Sqrt((cx - px) * (cx - px) + (cy - py) * (cy - py));
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = new HitItem { IsDrag = true, Drag = dg };
                        }
                    }
                }
            }

            long oldId = _hovered == null ? -1 : (_hovered.IsDrag ? _hovered.Drag.Id : _hovered.Click.Id);
            long newId = best == null ? -1 : (best.IsDrag ? best.Drag.Id : best.Click.Id);
            _hovered = best;

            if (oldId != newId)
            {
                if (best == null)
                {
                    _hoverTip.Hide(_canvas);
                }
                else if (!best.IsDrag)
                {
                    ClickEvent ck = best.Click;
                    string when = DateTimeOffset.FromUnixTimeMilliseconds(ck.TsMs).ToLocalTime().ToString("HH:mm:ss");
                    string tip = ck.IsTypingClick
                        ? string.Format("{0} CLICK + TYPING ({1})\nPos: ({2}, {3}) | Typing after: {4} ms | Keys: {5}",
                            ck.Button.ToUpperInvariant(), when, ck.X, ck.Y, ck.FirstKeyDelayMs, ck.KeyCount)
                        : string.Format("{0} CLICK ({1})\nPos: ({2}, {3}) | Hold: {4} ms",
                            ck.Button.ToUpperInvariant(), when, ck.X, ck.Y, ck.DurationMs);
                    _hoverTip.Show(tip, _canvas, cx + 14, Math.Max(8, cy - 12));
                }
                else
                {
                    DragEvent d = best.Drag;
                    string when = DateTimeOffset.FromUnixTimeMilliseconds(d.TsStartMs).ToLocalTime().ToString("HH:mm:ss");
                    string tip = string.Format("{0} DRAG ({1})\n({2},{3}) -> ({4},{5})\nPath: {6} px | Direct: {7} px | {8} ms",
                        d.Button.ToUpperInvariant(), when, d.StartX, d.StartY, d.EndX, d.EndY, d.PathLengthPx, d.DistancePx, Math.Max(0, d.TsEndMs - d.TsStartMs));
                    _hoverTip.Show(tip, _canvas, cx + 14, Math.Max(8, cy - 12));
                }
                _canvas.Invalidate();
            }
        }

        private double GetSessionSpanMs()
        {
            long minTs = long.MaxValue;
            long maxTs = long.MinValue;
            for (int i = 0; i < _currentData.Clicks.Count; i++)
            {
                long t = _currentData.Clicks[i].TsMs;
                if (t < minTs) minTs = t;
                if (t > maxTs) maxTs = t;
            }
            for (int i = 0; i < _currentData.Drags.Count; i++)
            {
                DragEvent d = _currentData.Drags[i];
                if (d.TsStartMs < minTs) minTs = d.TsStartMs;
                if (d.TsEndMs > maxTs) maxTs = d.TsEndMs;
            }
            for (int i = 0; i < _currentData.Moves.Count; i++)
            {
                long t = _currentData.Moves[i].TsMs;
                if (t < minTs) minTs = t;
                if (t > maxTs) maxTs = t;
            }
            if (minTs == long.MaxValue || maxTs <= minTs) return 0;
            return (double)(maxTs - minTs);
        }

        private void OnPlayTick(object sender, EventArgs e)
        {
            if (!_playing) return;
            double effectiveSpanMs = Math.Max(GetSessionSpanMs(), 3000000.0);
            _opts.PlaybackProgress += (33.0 * _playSpeed) / effectiveSpanMs;
            if (_opts.PlaybackProgress >= 1.0)
            {
                _opts.PlaybackProgress = 1.0;
                _playing = false;
                _btnPlay.Text = "Play";
            }
            _trkTimeline.Value = (int)Math.Round(_opts.PlaybackProgress * 1000);
            _lblTimeline.Text = string.Format("Showing {0}%", Math.Round(_opts.PlaybackProgress * 100));
            _heatDirty = true;
            RedrawCanvas();
        }

        private void CaptureBackdrop()
        {
            if (_backdrop != null) _backdrop.Dispose();
            _backdrop = Win32Hook.CaptureVirtualScreen(_bounds);
            RedrawCanvas();
        }

        private void ExportJson()
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "JSON files (*.json)|*.json";
                dlg.FileName = "mouse-trace-export.json";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    File.WriteAllText(dlg.FileName, _store.ExportJson(_monitors));
                }
            }
        }

        private static Icon CreateThermalIcon()
        {
            int size = 32;
            using (Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                double cx = (size - 1) / 2.0;
                double cy = (size - 1) / 2.0;
                double radius = size * 0.47;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (dist > radius)
                        {
                            bmp.SetPixel(x, y, Color.Transparent);
                            continue;
                        }
                        double t = Math.Max(0.0, 1.0 - dist / radius);
                        int r, g, b;
                        if (t < 0.22) { r = 18; g = 22; b = 34; }
                        else if (t < 0.50) { double k = (t - 0.22) / 0.28; r = (int)(28 + k * 195); g = (int)(20 + k * 45); b = (int)(95 - k * 50); }
                        else if (t < 0.78) { double k = (t - 0.50) / 0.28; r = (int)(223 + k * 32); g = (int)(65 + k * 150); b = (int)(45 - k * 25); }
                        else { double k = (t - 0.78) / 0.22; r = 255; g = (int)(215 + k * 40); b = (int)(20 + k * 190); }
                        int alpha = dist <= radius - 1.0 ? 255 : (int)Math.Max(0, (radius - dist) * 255);
                        bmp.SetPixel(x, y, Color.FromArgb(alpha, r, g, b));
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowRealClose && e.CloseReason == CloseReason.UserClosing && _hook.IsRunning)
            {
                DialogResult ans = MessageBox.Show(
                    this,
                    "Stop tracing and reset the dataset? Click 'No' to keep tracing in the system tray.",
                    "Mouse Heatmap",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (ans == DialogResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
                if (ans == DialogResult.No)
                {
                    e.Cancel = true;
                    Hide();
                    return;
                }
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _refreshTimer.Stop();
            _playTimer.Stop();
            _hook.Dispose();
            _renderer.Dispose();
            if (_backdrop != null) _backdrop.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            base.OnFormClosed(e);
        }
    }
}
