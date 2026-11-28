// 主界面：选音源 -> 勾选设备 -> 每设备独立延时/音量 -> 开始播放。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;
using AudioSync.Core;
using AudioSync.Interop;

namespace AudioSync
{
    public sealed class MainForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color PageBg = Color.FromArgb(244, 245, 248);
        private static readonly Color LineColor = Color.FromArgb(224, 227, 233);
        private static readonly Color MutedText = Color.FromArgb(110, 116, 128);

        private readonly AudioEngine _engine = new AudioEngine();
        private readonly List<DeviceRow> _rows = new List<DeviceRow>();
        private readonly List<SourceItem> _sources = new List<SourceItem>();
        private Dictionary<string, string> _settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private ComboBox _sourceCombo;
        private Button _btnRefresh;
        private Button _btnStart;
        private Button _btnAlign;
        private Button _btnCalibrate;

        private TrackBar _master;
        private Label _masterVal;
        private Label _hint;
        private FlowLayoutPanel _list;
        private Label _status;
        private CheckBox _chkLink;
        private Timer _tick;
        private readonly ToolTip _tips2 = new ToolTip();

        private bool _running;
        private bool _wasRunningBeforeCalibration;
        private string _calibrationMicId;
        private string _calibrationMicName;
        private List<DeviceSink> _calibrationTargets;
        private bool _wasRunningBeforeAlignment;
        private string _alignmentMicId;
        private string _alignmentMicName;
        private List<DeviceSink> _alignmentTargets;
        private bool _suppress;
        private Timer _saveTimer;
        private string _lastStateSignature = "";

        public MainForm()
        {
            Text = "AudioSync · 多设备同步播放";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = PageBg;
            ClientSize = new Size(1020, 700);
            MinimumSize = new Size(1040, 560);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (Exception) { }

            BuildUi();

            _settings = Settings.Load();
            RefreshDevices();
            RestoreSettings();
            RestoreWindow();

            _tick = new Timer();
            _tick.Interval = 50;
            _tick.Tick += OnTick;
            _tick.Start();

            // 改动后 0.9 秒自动落盘：不依赖"关窗口时保存"，任务管理器杀掉也不丢
            _saveTimer = new Timer();
            _saveTimer.Interval = 900;
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                try { SaveSettings(); } catch (Exception) { }
            };
        }

        // ------------------------------------------------------------ 界面搭建

        private void BuildUi()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 108;
            header.BackColor = Color.White;
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(LineColor)) e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            Label title = new Label();
            title.Text = "AudioSync";
            title.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(32, 36, 44);
            title.AutoSize = true;
            title.Location = new Point(16, 10);
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "同一路声音同时输出到多个声卡 / 耳机 / 音箱，每个设备单独调延时";
            subtitle.ForeColor = MutedText;
            subtitle.AutoSize = true;
            subtitle.Location = new Point(18, 44);
            header.Controls.Add(subtitle);

            Label lblSource = new Label();
            lblSource.Text = "音源";
            lblSource.ForeColor = Color.FromArgb(60, 66, 76);
            lblSource.AutoSize = true;
            lblSource.Location = new Point(18, 80);
            header.Controls.Add(lblSource);

            _sourceCombo = new ComboBox();
            _sourceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _sourceCombo.Location = new Point(58, 76);
            _sourceCombo.Width = 420;
            _sourceCombo.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _sourceCombo.SelectedIndexChanged += delegate
            {
                ApplySourceExclusion();
                if (_running) RestartIfSourceChanged();
            };
            header.Controls.Add(_sourceCombo);

            _btnRefresh = new Button();
            _btnRefresh.Text = "刷新设备";
            _btnRefresh.Location = new Point(488, 74);
            _btnRefresh.Size = new Size(88, 28);
            _btnRefresh.FlatStyle = FlatStyle.System;
            _btnRefresh.Click += delegate { RefreshDevices(); };
            header.Controls.Add(_btnRefresh);

            _btnStart = new Button();
            _btnStart.Text = "开始播放";
            _btnStart.Location = new Point(586, 70);
            _btnStart.Size = new Size(126, 36);
            _btnStart.FlatStyle = FlatStyle.Flat;
            _btnStart.FlatAppearance.BorderSize = 0;
            _btnStart.BackColor = Accent;
            _btnStart.ForeColor = Color.White;
            _btnStart.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            _btnStart.Click += delegate { ToggleRunning(); };
            header.Controls.Add(_btnStart);

            _btnAlign = new Button();
            _btnAlign.Text = "自动延时";
            _btnAlign.Location = new Point(726, 76);
            _btnAlign.Size = new Size(96, 26);
            _btnAlign.FlatStyle = FlatStyle.System;
            _tips2.SetToolTip(_btnAlign, "自动补齐延时：可以用麦克风精确测量（±2ms），也可以不用麦克风按设备类型估算");
            _btnAlign.Click += delegate { StartAlignment(); };
            header.Controls.Add(_btnAlign);

            _btnCalibrate = new Button();
            _btnCalibrate.Text = "自动平衡";
            _btnCalibrate.Location = new Point(830, 76);
            _btnCalibrate.Size = new Size(96, 26);
            _btnCalibrate.FlatStyle = FlatStyle.System;
            _tips2.SetToolTip(_btnCalibrate, "用麦克风测量每台设备的实际响度，把音量调到听起来一样大");
            _btnCalibrate.Click += delegate { StartCalibration(); };
            header.Controls.Add(_btnCalibrate);

            Panel body = new Panel();
            body.Dock = DockStyle.Fill;
            body.BackColor = PageBg;
            Controls.Add(body);
            Controls.Add(header);   // 后加的控先布局，Fill 的 body 最后拿到剩余空间

            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 64;
            footer.BackColor = Color.White;
            footer.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(LineColor)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
            };
            body.Controls.Add(footer);

            _list = new FlowLayoutPanel();
            _list.Dock = DockStyle.Fill;
            _list.FlowDirection = FlowDirection.TopDown;
            _list.WrapContents = false;
            _list.AutoScroll = true;
            _list.Padding = new Padding(14, 12, 14, 12);
            _list.BackColor = PageBg;
            _list.Resize += delegate { LayoutRows(); };
            body.Controls.Add(_list);
            body.Controls.Add(footer);   // 后加的控先布局，_list 最后拿到剩余空间

            _status = new Label();
            _status.Text = "已停止";
            _status.ForeColor = MutedText;
            _status.AutoSize = true;
            _status.Location = new Point(16, 12);
            footer.Controls.Add(_status);

            _chkLink = new CheckBox();
            _chkLink.Text = "音量联动";
            _chkLink.AutoSize = false;
            _chkLink.Location = new Point(560, 10);
            _chkLink.Size = new Size(110, 22);
            _chkLink.ForeColor = Color.FromArgb(60, 66, 76);
            _tips2.SetToolTip(_chkLink, "打开后拖动任意一台设备的音量，所有已勾选的设备一起变");
            _chkLink.CheckedChanged += delegate { OnLinkChanged(); };
            footer.Controls.Add(_chkLink);

            _hint = new Label();
            _hint.Text = "延时越大该设备播放越晚，改动实时生效、无爆音。";
            _hint.ForeColor = MutedText;
            _hint.AutoSize = true;
            _hint.Location = new Point(16, 38);
            footer.Controls.Add(_hint);

            Panel masterPanel = new Panel();
            masterPanel.Dock = DockStyle.Right;
            masterPanel.Width = 330;
            masterPanel.BackColor = Color.White;
            footer.Controls.Add(masterPanel);

            Label lblMaster = new Label();
            lblMaster.Text = "总音量";
            lblMaster.ForeColor = Color.FromArgb(60, 66, 76);
            lblMaster.AutoSize = true;
            lblMaster.Location = new Point(0, 22);
            masterPanel.Controls.Add(lblMaster);

            _master = new TrackBar();
            _master.Minimum = 0;
            _master.Maximum = 100;
            _master.Value = 100;
            _master.TickStyle = TickStyle.None;
            _master.SmallChange = 1;
            _master.LargeChange = 10;
            _master.Width = 200;
            _master.Height = 34;
            _master.Location = new Point(56, 8);
            _master.ValueChanged += delegate
            {
                _engine.MasterGain = _master.Value / 100f;
                _masterVal.Text = _master.Value + "%";
            };
            masterPanel.Controls.Add(_master);

            _masterVal = new Label();
            _masterVal.Text = "100%";
            _masterVal.ForeColor = MutedText;
            _masterVal.AutoSize = false;
            _masterVal.TextAlign = ContentAlignment.MiddleLeft;
            _masterVal.Location = new Point(262, 22);
            _masterVal.Size = new Size(50, 20);
            masterPanel.Controls.Add(_masterVal);
        }

        private void LayoutRows()
        {
            int w = _list.ClientSize.Width - _list.Padding.Horizontal - 18;
            if (w < 960) w = 960;
            foreach (DeviceRow row in _rows) row.Width = w;
        }

        // ------------------------------------------------------------ 设备列表

        private void RefreshDevices()
        {
            if (_running) StopAll();

            _list.SuspendLayout();
            foreach (DeviceRow row in _rows)
            {
                try { row.Sink.StopThread(); } catch (Exception) { }
                _list.Controls.Remove(row);
                row.Dispose();
            }
            _rows.Clear();

            _suppress = true;

            List<DeviceInfo> render = DeviceCatalog.Enumerate(EDataFlow.Render, true);
            BuildSources(render);

            int w = _list.ClientSize.Width - _list.Padding.Horizontal - 18;
            if (w < 960) w = 960;

            foreach (DeviceInfo info in render)
            {
                DeviceRow row = new DeviceRow(info, _engine);
                row.Width = w;
                row.SetFromSettings(_settings);
                row.EnableChanged += OnRowEnableChanged;
                row.DelayChanged += OnRowDelayChanged;
                row.VolumeChanged += OnRowVolumeChanged;
                row.MuteChanged += OnRowMuteChanged;
                _rows.Add(row);
                _list.Controls.Add(row);
            }

            _suppress = false;

            if (_sourceCombo.Items.Count > 0 && _sourceCombo.SelectedIndex < 0) _sourceCombo.SelectedIndex = 0;
            ApplySourceExclusion();
            UpdateStatus();
            _list.ResumeLayout();
        }

        private void BuildSources(List<DeviceInfo> render)
        {
            SourceItem keep = _sourceCombo.SelectedItem as SourceItem;

            _suppress = true;
            _sourceCombo.Items.Clear();
            _sources.Clear();

            SourceItem tone = new SourceItem();
            tone.Text = "内置测试音（1kHz + 每秒咔哒）";
            tone.Kind = SourceKind.Tone;
            tone.Id = "tone";
            tone.DeviceId = null;
            AddSource(tone);

            foreach (DeviceInfo d in render)
            {
                if (d.State != DeviceState.Active) continue;
                SourceItem s = new SourceItem();
                s.Text = "系统声音 · " + d.DisplayName;
                s.Kind = SourceKind.Loopback;
                s.Id = d.Id;
                s.DeviceId = d.Id;
                AddSource(s);
            }

            List<DeviceInfo> capture = DeviceCatalog.Enumerate(EDataFlow.Capture, true);
            foreach (DeviceInfo d in capture)
            {
                SourceItem s = new SourceItem();
                s.Text = "麦克风 · " + d.Name;
                s.Kind = SourceKind.Input;
                s.Id = d.Id;
                s.DeviceId = d.Id;
                AddSource(s);
            }

            if (keep != null)
            {
                foreach (SourceItem s in _sources)
                {
                    if (s.Id == keep.Id && s.Kind == keep.Kind)
                    {
                        _sourceCombo.SelectedItem = s;
                        _suppress = false;
                        return;
                    }
                }
            }

            if (_sourceCombo.Items.Count > 0) _sourceCombo.SelectedIndex = 0;
            _suppress = false;
        }

        private void AddSource(SourceItem item)
        {
            _sources.Add(item);
            _sourceCombo.Items.Add(item);
        }

        private SourceItem CurrentSource
        {
            get { return _sourceCombo.SelectedItem as SourceItem; }
        }

        /// <summary>被采集的设备不能再作为输出（否则会自激啸叫）。</summary>
        private void ApplySourceExclusion()
        {
            SourceItem src = CurrentSource;
            foreach (DeviceRow row in _rows)
            {
                bool blocked = src != null && src.DeviceId != null && src.Kind != SourceKind.Tone &&
                               string.Equals(src.DeviceId, row.Info.Id, StringComparison.OrdinalIgnoreCase);
                row.SetSourceBlocked(blocked);
            }
        }

        // ------------------------------------------------------------ 开始 / 停止

        private void ToggleRunning()
        {
            if (_running) StopAll();
            else StartAll();
        }

        private void StartAll()
        {
            SourceItem src = CurrentSource;
            if (src == null)
            {
                MessageBox.Show(this, "请先选择音源。", "AudioSync", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            List<DeviceSink> sinks = new List<DeviceSink>();
            foreach (DeviceRow row in _rows)
            {
                if (!row.Enabled2) continue;
                row.Sink.RequestedEnabled = true;
                row.Sink.DelayMs = row.DelayValue;
                row.Sink.VolumePercent = row.VolumeValue;
                row.Sink.Muted = row.Muted;
                sinks.Add(row.Sink);
            }
            if (sinks.Count == 0)
            {
                MessageBox.Show(this, "请至少勾选一个输出设备。", "AudioSync", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _btnStart.Enabled = false;
            try
            {
                _engine.MasterGain = _master.Value / 100f;
                _engine.Start(src.Id, src.Kind, sinks);
                _running = true;
                _btnStart.Text = "停止";
                _btnStart.BackColor = Color.FromArgb(212, 64, 64);
                _sourceCombo.Enabled = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "启动失败：" + ex.Message, "AudioSync", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _running = false;
            }
            finally
            {
                _btnStart.Enabled = true;
                UpdateStatus();
            }
        }

        private void StopAll()
        {
            _running = false;
            try { _engine.Stop(); }
            catch (Exception) { }
            foreach (DeviceRow row in _rows)
            {
                try { row.Sink.StopThread(); } catch (Exception) { }
            }

            _btnStart.Text = "开始播放";
            _btnStart.BackColor = Accent;
            _sourceCombo.Enabled = true;
            UpdateStatus();
        }

        private void RestartIfSourceChanged()
        {
            StopAll();
            StartAll();
        }

        // ------------------------------------------------------------ 自动补齐延时

        /// <summary>用麦克风测各设备实际出声时刻，自动把延时补齐到"同时响"。</summary>
        private void StartAlignment()
        {
            List<DeviceSink> targets = new List<DeviceSink>();
            foreach (DeviceRow row in _rows) if (row.Enabled2) targets.Add(row.Sink);
            if (targets.Count < 2)
            {
                MessageBox.Show(this, "请先勾选至少两台要对齐的设备。", "自动延时",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int btMs = 180;
            string btSetting;
            if (_settings.TryGetValue("bt", out btSetting))
            {
                int parsed;
                if (int.TryParse(btSetting, out parsed) && parsed >= 0 && parsed <= 1000) btMs = parsed;
            }

            DialogResult mode = MessageBox.Show(this,
                "自动延时有两种做法：\n\n"
                + "【是】用麦克风精确测量\n"
                + "　　每台设备轮流咔哒，误差约 ±2ms。需要麦克风能同时听到所有设备。\n\n"
                + "【否】不用麦克风，按设备类型估算\n"
                + "　　蓝牙按 " + btMs + "ms、USB≈12ms、HDMI≈25ms……1 秒完成。\n"
                + "　　误差可能有几十毫秒，之后用每行的 5ms 步进按听感微调。\n\n"
                + "用哪种？",
                "自动延时", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);

            if (mode == DialogResult.Cancel) return;
            if (mode == DialogResult.No)
            {
                AlignmentByEstimate(targets, btMs);
                return;
            }

            List<DeviceInfo> caps = DeviceCatalog.Enumerate(EDataFlow.Capture, true);
            DeviceInfo mic = LoudnessCalibration.PickMic(caps);
            if (mic == null)
            {
                MessageBox.Show(this, "没有可用的录音设备。\n可以改用\"否\"（不用麦克风，按设备类型估算）。",
                                "自动延时", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int secs = (targets.Count - 1) * 4 + 4;
            string msg = "自动延时会让每台设备轮流咔哒一声，用麦克风测出它们各自晚了多少，再自动补齐。\n\n"
                       + "麦克风：" + mic.DisplayName + "\n"
                       + "• 麦克风要能同时听到所有设备：放房间中间，耳机把耳罩贴近它\n"
                       + "• 每台设备响 2 次，每次约 1.5 秒，请保持安静、不要动设备\n"
                       + "• 全程约 " + secs + " 秒，结束后会重新开始播放\n\n现在开始吗？";
            if (MessageBox.Show(this, msg, "自动延时", MessageBoxButtons.OKCancel,
                                MessageBoxIcon.Information) != DialogResult.OK) return;

            _wasRunningBeforeAlignment = _running;
            if (_running) StopAll();

            _alignmentTargets = targets;
            _alignmentMicId = mic.Id;
            _alignmentMicName = mic.DisplayName;

            SetBusy(true, "正在测延时… 准备中");

            Thread worker = new Thread(AlignmentBody);
            worker.IsBackground = true;
            worker.Name = "Align";
            worker.Start();
        }

        /// <summary>不用麦克风：按设备类型 + 驱动上报延迟估算，瞬间给出各设备延时。</summary>
        private void AlignmentByEstimate(List<DeviceSink> targets, int btMs)
        {
            EstimateReport rep = LatencyEstimate.Run(targets, btMs, null);
            foreach (DeviceRow row in _rows) row.SyncDelayFromSink();

            if (!rep.Ok)
            {
                MessageBox.Show(this, "估算失败：" + (rep.Error == null ? "未知错误" : rep.Error),
                                "自动延时", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string text = "已按设备类型估算延时（没有用麦克风）\n\n";
            foreach (EstimateEntry e in rep.Entries)
            {
                string kind = string.IsNullOrEmpty(e.Enumerator) ? "未知" : e.Enumerator;
                text += "  " + e.Name + "\n";
                text += "      类型 " + kind + " · 估算延迟 " + e.TotalMs + "ms · 延时 " + e.NewDelayMs + "ms\n";
            }
            text += "\n蓝牙按 " + btMs + "ms 算的。这是估算值，可能差几十毫秒：\n";
            text += "• 音源选\"内置测试音\"，听每秒的咔哒，哪台明显超前就给它 +5ms，直到重合；\n";
            text += "• 蓝牙的真实延迟跟编解码有关（aptX LL / LE Audio 会小很多），\n";
            text += "  可在 settings.ini 里加 bt=120（或 bt=60）再点一次自动延时。";

            SaveSettings();
            UpdateStatus();
            MessageBox.Show(this, text, "自动延时（估算）", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void AlignmentBody()
        {
            AlignReport rep = DelayAlignment.Run(_alignmentTargets, _alignmentMicId, _alignmentMicName,
                delegate(int done, int total)
                {
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _status.Text = "正在测延时… " + done + "/" + total;
                        }));
                    }
                    catch (Exception) { }
                });

            try { BeginInvoke(new Action(delegate { FinishAlignment(rep); })); }
            catch (Exception) { }
        }

        private void FinishAlignment(AlignReport rep)
        {
            foreach (DeviceRow row in _rows) row.SyncDelayFromSink();
            SetBusy(false, null);

            if (rep == null || !rep.Ok)
            {
                MessageBox.Show(this, "自动延时失败：" + (rep != null && rep.Error != null ? rep.Error : "未知错误"),
                                "自动延时", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateStatus();
                return;
            }

            string text = "延时已补齐（麦克风：" + rep.MicName + "）\n\n";
            foreach (AlignEntry e in rep.Entries)
            {
                text += "  " + e.Name + "   延时 " + e.NewDelayMs + "ms";
                if (e.NewDelayMs != e.OldDelayMs) text += "（原 " + e.OldDelayMs + "ms）";
                if (e.Note.Length > 0) text += "   " + e.Note;
                text += "\n";
            }
            if (rep.ResidualMs >= 0)
            {
                text += "\n补齐后复测：各设备出声时刻最大偏差 " + rep.ResidualMs.ToString("0") + " ms";
                text += "（≤10ms 基本听不出前后）";
            }

            SaveSettings();
            UpdateStatus();
            MessageBox.Show(this, text, "自动延时", MessageBoxButtons.OK, MessageBoxIcon.Information);

            if (_wasRunningBeforeAlignment) StartAll();
        }

        // ------------------------------------------------------------ 自动平衡（响度校准）

        /// <summary>用麦克风逐台测响度，把各设备音量调到"耳朵听起来一样大"。</summary>
        private void StartCalibration()
        {
            List<DeviceSink> targets = new List<DeviceSink>();
            foreach (DeviceRow row in _rows) if (row.Enabled2) targets.Add(row.Sink);
            if (targets.Count < 2)
            {
                MessageBox.Show(this, "请先勾选至少两台要对比的设备。", "自动平衡音量",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            List<DeviceInfo> caps = DeviceCatalog.Enumerate(EDataFlow.Capture, true);
            if (caps.Count == 0)
            {
                MessageBox.Show(this, "没有可用的录音设备，无法自动平衡音量。\n请先插好麦克风（手机耳机线也可）。",
                                "自动平衡音量", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DeviceInfo mic = LoudnessCalibration.PickMic(caps);
            if (mic == null)
            {
                MessageBox.Show(this, "没有找到可用的录音设备。", "自动平衡音量",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string msg = "自动平衡会逐台测量实际响度，再把音量调到听起来一样大。\n\n"
                       + "麦克风：" + mic.DisplayName + "\n"
                       + (LoudnessCalibration.IsStereoMix(mic) ? "  ⚠ 这是立体声混音设备，只能听到本机板载声卡；若测不到声音请换真麦克风\n" : "• 请把麦克风放在你平时听音的位置；用耳机时把耳罩贴近麦克风\n")
                       + "• 每台设备轮流播放约 1 秒测试音，请保持环境安静\n"
                       + "• 音量只能往下压，所以以最轻的那台为基准，其余设备会被压低\n"
                       + "• 全程约 " + (targets.Count * 2 + 3) + " 秒\n\n现在开始吗？";
            if (MessageBox.Show(this, msg, "自动平衡音量", MessageBoxButtons.OKCancel,
                                MessageBoxIcon.Information) != DialogResult.OK) return;

            _wasRunningBeforeCalibration = _running;
            if (_running) StopAll();

            if (_chkLink != null && _chkLink.Checked)
            {
                bool old = _suppress;
                _suppress = true;
                _chkLink.Checked = false;
                _suppress = old;
            }

            _calibrationTargets = targets;
            SetBusy(true, "正在校准… 准备中");
            _calibrationMicId = mic.Id;
            _calibrationMicName = mic.DisplayName;

            Thread worker = new Thread(CalibrationBody);
            worker.IsBackground = true;
            worker.Name = "Calibrate";
            worker.Start();
        }

        private void CalibrationBody()
        {
            CalibrationReport rep = LoudnessCalibration.Run(_calibrationTargets, _calibrationMicId, _calibrationMicName,
                delegate(int done, int total)
                {
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _status.Text = "正在校准… " + done + "/" + total;
                        }));
                    }
                    catch (Exception) { }
                });

            try { BeginInvoke(new Action(delegate { FinishCalibration(rep); })); }
            catch (Exception) { }
        }

        private void FinishCalibration(CalibrationReport rep)
        {
            foreach (DeviceRow row in _rows) row.SyncVolumeFromSink();
            SetBusy(false, null);

            if (rep == null || !rep.Ok)
            {
                MessageBox.Show(this, "自动平衡失败：" + (rep != null && rep.Error != null ? rep.Error : "未知错误"),
                                "自动平衡音量", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateStatus();
                return;
            }

            string text = "校准完成（麦克风：" + rep.MicName + "）\n\n";
            foreach (CalibrationEntry e in rep.Entries)
            {
                text += "  " + e.Name + "   音量 " + e.NewVolume + "%";
                if (e.Note.Length > 0) text += "   " + e.Note;
                text += "\n";
            }
            text += "\n校准后各设备响度最大偏差 " + rep.SpreadDb.ToString("0.0") + " dB（越小越接近一样大）";
            text += "\n基准是最轻的那台，整体响度由它决定；想更响就把系统音量调大。";

            SaveSettings();
            UpdateStatus();
            MessageBox.Show(this, text, "自动平衡音量", MessageBoxButtons.OK, MessageBoxIcon.Information);

            if (_wasRunningBeforeCalibration) StartAll();
        }

        private void SetBusy(bool busy, string statusText)
        {
            _btnStart.Enabled = !busy;
            _btnAlign.Enabled = !busy;
            _btnCalibrate.Enabled = !busy;
            _btnRefresh.Enabled = !busy;
            _sourceCombo.Enabled = !busy;
            if (statusText != null)
            {
                _status.Text = statusText;
                _status.ForeColor = MutedText;
            }
        }


        // ------------------------------------------------------------ 行事件

        private void OnRowEnableChanged(DeviceRow row)
        {
            if (_suppress) return;
            if (!_running)
            {
                UpdateStatus();
                return;
            }
            if (row.Enabled2)
            {
                // 联动模式下，新启用的设备直接采用当前统一音量
                if (_chkLink != null && _chkLink.Checked)
                {
                    foreach (DeviceRow other in _rows)
                    {
                        if (other == row || !other.Enabled2) continue;
                        row.VolumeValue = other.VolumeValue;
                        break;
                    }
                    row.Sink.VolumePercent = row.VolumeValue;
                }
                row.Sink.RequestedEnabled = true;
                row.Sink.DelayMs = row.DelayValue;
                row.Sink.VolumePercent = row.VolumeValue;
                row.Sink.Muted = row.Muted;
                _engine.AddSinkLive(row.Sink);
            }
            else
            {
                row.Sink.RequestedEnabled = false;
                _engine.RemoveSinkLive(row.Sink);
                try { row.Sink.StopThread(); } catch (Exception) { }
            }
            UpdateStatus();
        }

        private void OnRowDelayChanged(DeviceRow row)
        {
            if (_suppress) return;
            row.Sink.DelayMs = row.DelayValue;
        }

        private void OnRowVolumeChanged(DeviceRow row)
        {
            if (_suppress) return;
            row.Sink.VolumePercent = row.VolumeValue;

            // 音量联动：拖动任意一台，其他已勾选的设备跟着走
            if (_chkLink == null || !_chkLink.Checked) return;
            int v = row.VolumeValue;
            foreach (DeviceRow other in _rows)
            {
                if (other == row || !other.Enabled2) continue;
                other.VolumeValue = v;
                other.Sink.VolumePercent = v;
            }
        }

        /// <summary>勾选"音量联动"时，把所有已勾选设备对齐到同一音量。</summary>
        private void OnLinkChanged()
        {
            if (_suppress) return;
            if (_chkLink == null || !_chkLink.Checked) return;

            int v = -1;
            foreach (DeviceRow r in _rows)
            {
                if (r.Enabled2) { v = r.VolumeValue; break; }
            }
            if (v < 0) return;

            foreach (DeviceRow r in _rows)
            {
                if (!r.Enabled2) continue;
                r.VolumeValue = v;
                r.Sink.VolumePercent = v;
            }
        }

        private void OnRowMuteChanged(DeviceRow row)
        {
            if (_suppress) return;
            row.Sink.Muted = row.Muted;
        }

        // ------------------------------------------------------------ 状态刷新

        private void OnTick(object sender, EventArgs e)
        {
            foreach (DeviceRow row in _rows)
            {
                if (_running && row.Enabled2)
                {
                    row.Meter.SetLevel(row.Sink.Peak);
                    row.SetDetail(row.Sink.FormatText, row.Sink.Status, row.Sink.BufferMs, row.DelayValue);
                }
                else
                {
                    row.Meter.SetLevel(0f);
                    row.SetDetail(row.Sink.FormatText, _running ? "未启用" : "已停止", -1, row.DelayValue);
                }
            }

            // 任何设置一变，就安排 0.9 秒后自动保存（防抖：拖动滑条时不会每帧写盘）
            string sig = StateSignature();
            if (sig != _lastStateSignature)
            {
                _lastStateSignature = sig;
                if (_saveTimer != null)
                {
                    _saveTimer.Stop();
                    _saveTimer.Start();
                }
            }
        }

        private void UpdateStatus()
        {
            if (_running)
            {
                int n = 0;
                foreach (DeviceRow row in _rows) if (row.Enabled2) n++;
                SourceItem src = CurrentSource;
                _status.Text = "正在播放 · " + n + " 个设备 · 音源：" + (src != null ? src.Text : "无");
                _status.ForeColor = Color.FromArgb(0, 120, 60);
            }
            else
            {
                _status.Text = "已停止";
                _status.ForeColor = MutedText;
            }
        }

        // ------------------------------------------------------------ 配置读写

        private void RestoreSettings()
        {
            string srcVal;
            if (_settings.TryGetValue("source", out srcVal) && srcVal != null)
            {
                foreach (SourceItem s in _sources)
                {
                    string key = SourceKey(s);
                    if (string.Equals(key, srcVal, StringComparison.OrdinalIgnoreCase))
                    {
                        _sourceCombo.SelectedItem = s;
                        break;
                    }
                }
            }

            string mv;
            int v;
            if (_settings.TryGetValue("master", out mv) && int.TryParse(mv, out v))
            {
                _master.Value = Math.Max(0, Math.Min(100, v));
            }

            string lv;
            if (_settings.TryGetValue("link", out lv))
            {
                bool old = _suppress;
                _suppress = true;
                _chkLink.Checked = lv == "1";
                _suppress = old;
            }

            ApplySourceExclusion();
        }

        private static string SourceKey(SourceItem s)
        {
            if (s.Kind == SourceKind.Tone) return "tone";
            if (s.Kind == SourceKind.Loopback) return "loop|" + s.Id;
            return "in|" + s.Id;
        }

        /// <summary>供 --shot --run 使用：选中测试音、勾选全部设备、静音启动，便于无人值守截图。</summary>
        internal void DemoRun()
        {
            if (_sourceCombo.Items.Count > 0) _sourceCombo.SelectedIndex = 0;
            int i = 0;
            foreach (DeviceRow row in _rows)
            {
                if (row.Info.State != DeviceState.Active) continue;
                row.DelayValue = i * 60;
                row.VolumeValue = 100;
                row.SetChecked(true);
                i++;
            }
            // 演示音量联动：打开联动后把第一台的音量拉到 65%，其余设备应一起变
            _chkLink.Checked = true;
            if (_rows.Count > 0)
            {
                _rows[0].VolumeValue = 65;
                OnRowVolumeChanged(_rows[0]);
            }

            _master.Value = 100;
            StartAll();
        }

        /// <summary>供 --shot --volumes 使用：每台设备给不同音量，验证电平表跟着音量变。</summary>
        internal void DemoVolumes()
        {
            if (_sourceCombo.Items.Count > 0) _sourceCombo.SelectedIndex = 0;
            int i = 0;
            foreach (DeviceRow row in _rows)
            {
                if (row.Info.State != DeviceState.Active) continue;
                row.SetChecked(true);
                row.DelayValue = 0;
                row.VolumeValue = Math.Max(10, 100 - i * 22);
                i++;
            }
            if (_chkLink != null) _chkLink.Checked = false;
            _master.Value = 100;
            StartAll();
        }

        private void SaveSettings()
        {
            // 从旧配置起步，保留我们不管的键（比如手工加的 bt=120）
            Dictionary<string, string> map = new Dictionary<string, string>(_settings, StringComparer.OrdinalIgnoreCase);

            SourceItem src = CurrentSource;
            if (src != null) map["source"] = SourceKey(src);
            map["master"] = _master.Value.ToString();
            map["link"] = (_chkLink != null && _chkLink.Checked) ? "1" : "0";

            bool maxed = WindowState == FormWindowState.Maximized;
            map["win.max"] = maxed ? "1" : "0";
            Rectangle b = maxed ? RestoreBounds : Bounds;
            map["win.x"] = b.X.ToString();
            map["win.y"] = b.Y.ToString();
            map["win.w"] = b.Width.ToString();
            map["win.h"] = b.Height.ToString();

            foreach (DeviceRow row in _rows)
            {
                string k = "dev." + Wasapi.SafeName(row.Info.Id);
                map[k + ".on"] = row.Enabled2 ? "1" : "0";
                map[k + ".delay"] = row.DelayValue.ToString();
                map[k + ".vol"] = row.VolumeValue.ToString();
                map[k + ".mute"] = row.Muted ? "1" : "0";
            }

            Settings.Save(map);
            _settings = map;
        }

        /// <summary>恢复上次的窗口大小与位置（跑出屏幕外就丢掉，用默认位置）。</summary>
        private void RestoreWindow()
        {
            string sx, sy, sw, sh, smax;
            int x, y, w, h;
            if (!_settings.TryGetValue("win.w", out sw) || !int.TryParse(sw, out w)) return;
            if (!_settings.TryGetValue("win.h", out sh) || !int.TryParse(sh, out h)) return;
            if (w < 900 || h < 520) return;

            x = Left;
            y = Top;
            if (_settings.TryGetValue("win.x", out sx)) int.TryParse(sx, out x);
            if (_settings.TryGetValue("win.y", out sy)) int.TryParse(sy, out y);

            Rectangle want = new Rectangle(x, y, w, h);
            bool visible = false;
            foreach (Screen s in Screen.AllScreens)
            {
                if (s.WorkingArea.IntersectsWith(want)) { visible = true; break; }
            }
            if (!visible) return;

            StartPosition = FormStartPosition.Manual;
            Bounds = want;

            if (_settings.TryGetValue("win.max", out smax) && smax == "1") WindowState = FormWindowState.Maximized;
        }

        /// <summary>当前界面状态的指纹：一变就安排一次自动保存。</summary>
        private string StateSignature()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
            SourceItem src = CurrentSource;
            sb.Append(src == null ? "-" : SourceKey(src)).Append('|');
            sb.Append(_master == null ? 0 : _master.Value).Append('|');
            sb.Append(_chkLink != null && _chkLink.Checked ? '1' : '0').Append('|');
            sb.Append(WindowState == FormWindowState.Maximized ? '1' : '0').Append('|');
            sb.Append(Bounds.Width).Append('x').Append(Bounds.Height).Append('|');
            foreach (DeviceRow row in _rows)
            {
                sb.Append(row.Enabled2 ? '1' : '0');
                sb.Append(',').Append(row.DelayValue);
                sb.Append(',').Append(row.VolumeValue);
                sb.Append(',').Append(row.Muted ? '1' : '0');
                sb.Append(';');
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ 生命周期

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try { if (_saveTimer != null) _saveTimer.Stop(); SaveSettings(); } catch (Exception) { }
            try
            {
                if (_tick != null) _tick.Stop();
                StopAll();
                _engine.Dispose();
            }
            catch (Exception) { }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------ 内部类型

        private sealed class SourceItem
        {
            public string Text;
            public string Id;
            public string DeviceId;
            public SourceKind Kind;

            public override string ToString()
            {
                return Text;
            }
        }
    }

    // ------------------------------------------------------------------ 设备行

    internal sealed class DeviceRow : Panel
    {
        private static readonly Color MutedColor = Color.FromArgb(110, 116, 128);

        public readonly DeviceInfo Info;
        public readonly DeviceSink Sink;

        private readonly CheckBox _check;
        private readonly Label _name;
        private readonly Label _detail;
        private readonly NumericUpDown _delay;
        private readonly TrackBar _vol;
        private readonly Label _volVal;
        private readonly Button _mute;
        private readonly ToolTip _tips = new ToolTip();

        private bool _suppress;
        private bool _sourceBlocked;
        private bool _muted;
        private readonly bool _active;
        private string _lastDetail = "";

        public event Action<DeviceRow> EnableChanged;
        public event Action<DeviceRow> DelayChanged;
        public event Action<DeviceRow> VolumeChanged;
        public event Action<DeviceRow> MuteChanged;

        public LevelMeter Meter { get; private set; }

        public DeviceRow(DeviceInfo info, AudioEngine engine)
        {
            Info = info;
            Sink = new DeviceSink(info.Id, info.Name, engine);

            Height = 68;
            Margin = new Padding(0, 0, 0, 8);
            BackColor = Color.White;
            _active = info.State == DeviceState.Active;

            Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(226, 229, 235))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            };

            _check = new CheckBox();
            _check.Location = new Point(10, 24);
            _check.Size = new Size(18, 18);
            _check.Enabled = _active;
            _check.CheckedChanged += delegate
            {
                if (_suppress) return;
                if (EnableChanged != null) EnableChanged(this);
            };
            Controls.Add(_check);

            _name = new Label();
            // 默认设备把星号放前面：名字长被截断时也能一眼看出哪台是系统默认
            _name.Text = info.IsDefault ? "★ " + info.Name : info.Name;
            _name.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            _name.ForeColor = _active ? Color.FromArgb(32, 36, 44) : MutedColor;
            _name.AutoSize = false;
            _name.AutoEllipsis = true;
            _name.Location = new Point(34, 10);
            _name.Size = new Size(350, 22);
            _tips.SetToolTip(_name, info.DisplayName);
            Controls.Add(_name);

            _detail = new Label();
            _detail.Text = info.MixFormat != null ? info.MixFormat.ToString() : "未连接";
            _detail.ForeColor = MutedColor;
            _detail.AutoSize = false;
            _detail.AutoEllipsis = true;
            _detail.Location = new Point(34, 38);
            _detail.Size = new Size(350, 20);
            Controls.Add(_detail);

            Label lblDelayCap = new Label();
            lblDelayCap.Text = "延时 (ms)";
            lblDelayCap.ForeColor = MutedColor;
            lblDelayCap.AutoSize = true;
            lblDelayCap.Location = new Point(406, 8);
            Controls.Add(lblDelayCap);

            _delay = new NumericUpDown();
            _delay.Minimum = 0;
            _delay.Maximum = 2000;
            _delay.Increment = 5;
            _delay.Value = 0;
            _delay.Location = new Point(406, 28);
            _delay.Size = new Size(76, 26);
            _delay.ValueChanged += delegate
            {
                if (_suppress) return;
                if (DelayChanged != null) DelayChanged(this);
            };
            Controls.Add(_delay);

            Label lblVolCap = new Label();
            lblVolCap.Text = "音量";
            lblVolCap.ForeColor = MutedColor;
            lblVolCap.AutoSize = true;
            lblVolCap.Location = new Point(500, 8);
            Controls.Add(lblVolCap);

            _vol = new TrackBar();
            _vol.Minimum = 0;
            _vol.Maximum = 100;
            _vol.Value = 100;
            _vol.TickStyle = TickStyle.None;
            _vol.SmallChange = 1;
            _vol.LargeChange = 10;
            _vol.Location = new Point(494, 22);
            _vol.Size = new Size(146, 34);
            _vol.ValueChanged += delegate
            {
                _volVal.Text = _vol.Value + "%";
                if (_suppress) return;
                if (VolumeChanged != null) VolumeChanged(this);
            };
            Controls.Add(_vol);

            _volVal = new Label();
            _volVal.Text = "100%";
            _volVal.ForeColor = MutedColor;
            _volVal.AutoSize = false;
            _volVal.TextAlign = ContentAlignment.MiddleLeft;
            _volVal.Location = new Point(644, 26);
            _volVal.Size = new Size(44, 20);
            Controls.Add(_volVal);

            Meter = new LevelMeter();
            Meter.Location = new Point(694, 18);
            Meter.Size = new Size(152, 30);
            Controls.Add(Meter);

            _mute = new Button();
            _mute.Text = "静音";
            _mute.Location = new Point(858, 20);
            _mute.Size = new Size(64, 28);
            _mute.FlatStyle = FlatStyle.System;
            _mute.Click += delegate
            {
                _muted = !_muted;
                _mute.Text = _muted ? "已静音" : "静音";
                if (MuteChanged != null) MuteChanged(this);
            };
            Controls.Add(_mute);
        }

        public bool Enabled2
        {
            get { return _check.Checked && !_sourceBlocked && _active; }
        }

        public int DelayValue
        {
            get { return (int)_delay.Value; }
            set
            {
                bool old = _suppress;
                _suppress = true;
                _delay.Value = Math.Max(_delay.Minimum, Math.Min(_delay.Maximum, value));
                _suppress = old;
            }
        }

        public int VolumeValue
        {
            get { return _vol.Value; }
            set
            {
                bool old = _suppress;
                _suppress = true;
                _vol.Value = Math.Max(_vol.Minimum, Math.Min(_vol.Maximum, value));
                _volVal.Text = _vol.Value + "%";
                _suppress = old;
            }
        }

        public bool Muted
        {
            get { return _muted; }
        }

        public void SetChecked(bool on)
        {
            _check.Checked = on;
        }

        /// <summary>恢复静音状态（点按钮走的是另一条路径，这里只改显示与字段，不触发事件）。</summary>
        public void SetMuted(bool muted)
        {
            _muted = muted;
            _mute.Text = _muted ? "已静音" : "静音";
        }

        /// <summary>把 Sink 里当前的音量同步回界面（自动平衡之后用）。</summary>
        public void SyncVolumeFromSink()
        {
            VolumeValue = Sink.VolumePercent;
        }

        /// <summary>把 Sink 里当前的延时同步回界面（自动延时之后用）。</summary>
        public void SyncDelayFromSink()
        {
            DelayValue = Sink.DelayMs;
        }

        public void SetSourceBlocked(bool blocked)
        {
            if (_sourceBlocked == blocked) return;
            _sourceBlocked = blocked;
            if (blocked)
            {
                bool old = _suppress;
                _suppress = true;
                _check.Checked = false;
                _suppress = old;
                _check.Enabled = false;
                _name.ForeColor = MutedColor;
            }
            else
            {
                _check.Enabled = _active;
                _name.ForeColor = _active ? Color.FromArgb(32, 36, 44) : MutedColor;
            }
        }

        public void SetFromSettings(Dictionary<string, string> map)
        {
            string k = "dev." + Wasapi.SafeName(Info.Id);
            string on, delay, vol;
            bool old = _suppress;
            _suppress = true;
            _check.Checked = _active && map.TryGetValue(k + ".on", out on) && on == "1";
            if (map.TryGetValue(k + ".delay", out delay))
            {
                int d;
                if (int.TryParse(delay, out d)) _delay.Value = Math.Max(0, Math.Min(2000, d));
            }
            if (map.TryGetValue(k + ".vol", out vol))
            {
                int v;
                if (int.TryParse(vol, out v)) _vol.Value = Math.Max(0, Math.Min(100, v));
            }
            string mute;
            if (map.TryGetValue(k + ".mute", out mute) && mute == "1")
            {
                _muted = true;
                _mute.Text = "已静音";
            }
            _volVal.Text = _vol.Value + "%";
            _suppress = old;

            if (!_active) _detail.Text = "设备未连接 / 已禁用";
        }

        public void SetDetail(string format, string status, int measuredDelayMs, int requestedDelayMs)
        {
            if (!_active)
            {
                if (_lastDetail != "off") { _detail.Text = "设备未连接 / 已禁用"; _lastDetail = "off"; }
                return;
            }

            string text = status;
            if (measuredDelayMs >= 0) text += "   ·   实测 " + measuredDelayMs + "ms / 设定 " + requestedDelayMs + "ms";
            if (text != _lastDetail)
            {
                _detail.Text = text;
                _lastDetail = text;
                _tips.SetToolTip(_detail, (string.IsNullOrEmpty(format) ? "—" : format) + "   ·   " + text);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { Sink.StopThread(); } catch (Exception) { }
            }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------ 电平表

    internal sealed class LevelMeter : Control
    {
        private const float FloorDb = -60f;      // 表头下限
        private const int HoldTicksMax = 6;      // 峰值保持约 0.3s（50ms 一拍）

        private float _db = FloorDb;             // 平滑后的显示电平
        private float _holdDb = FloorDb;         // 峰值保持
        private int _holdTicks;

        private static readonly Font DbFont = new Font("Segoe UI", 7.5F, FontStyle.Regular);

        public LevelMeter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetLevel(float peak)
        {
            float db = peak <= 0.00001f ? FloorDb : (float)(20.0 * Math.Log10(peak));
            if (db < FloorDb) db = FloorDb;
            if (db > 0f) db = 0f;

            if (db > _db) _db = db;                        // 快起
            else if (db < _db - 15f) _db = db;             // 一把拖到很小/静音：立刻跟上，别慢慢掉
            else _db += (db - _db) * 0.25f;                // 其余情况慢落

            if (db >= _holdDb)
            {
                _holdDb = db;
                _holdTicks = HoldTicksMax;
            }
            else if (_holdTicks > 0)
            {
                _holdTicks--;
            }
            else
            {
                _holdDb -= 2.5f;
                if (_holdDb < FloorDb) _holdDb = FloorDb;
            }

            Invalidate();
        }

        private static float ToFraction(float db)
        {
            float v = (db - FloorDb) / (0f - FloorDb);
            if (v < 0f) v = 0f;
            if (v > 1f) v = 1f;
            return v;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = ClientRectangle;
            int textW = 34;
            int barW = r.Width - textW - 2;
            int barH = r.Height - 2;
            if (barW < 10) barW = 10;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(238, 240, 245)))
            {
                g.FillRectangle(bg, 0, 0, barW + 1, r.Height);
            }

            // 刻度参考线（-40 / -20 / -6 dB）
            using (Pen tick = new Pen(Color.FromArgb(214, 219, 227)))
            {
                float[] marks = new float[] { -40f, -20f, -6f };
                for (int i = 0; i < marks.Length; i++)
                {
                    int x = 1 + (int)((barW - 2) * ToFraction(marks[i]));
                    g.DrawLine(tick, x, 1, x, barH);
                }
            }

            float v = ToFraction(_db);
            int w = (int)((barW - 2) * v);
            if (w > 0)
            {
                Color c = _db > -6f ? Color.FromArgb(214, 60, 60)
                        : (_db > -18f ? Color.FromArgb(232, 165, 30) : Color.FromArgb(0, 158, 92));
                using (SolidBrush b = new SolidBrush(c))
                {
                    g.FillRectangle(b, 1, 1, w, barH);
                }
            }

            int hx = 1 + (int)((barW - 2) * ToFraction(_holdDb));
            if (_holdDb > FloorDb && hx < barW)
            {
                using (Pen p = new Pen(Color.FromArgb(70, 74, 84)))
                {
                    g.DrawLine(p, hx, 1, hx, barH);
                }
            }

            using (Pen p = new Pen(Color.FromArgb(210, 214, 222)))
            {
                g.DrawRectangle(p, 0, 0, barW, r.Height - 1);
            }

            string label;
            Color tc;
            if (_holdDb > FloorDb)
            {
                label = _holdDb >= -0.5f ? "0" : _holdDb.ToString("0");
                tc = _holdDb > -6f ? Color.FromArgb(190, 40, 40) : Color.FromArgb(96, 102, 112);
            }
            else
            {
                label = "-";
                tc = Color.FromArgb(190, 195, 204);
            }
            using (SolidBrush tb = new SolidBrush(tc))
            {
                g.DrawString(label, DbFont, tb, new RectangleF(barW + 3, 0, textW - 2, r.Height), Align());
            }
        }

        private static StringFormat Align()
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = StringAlignment.Far;
            sf.LineAlignment = StringAlignment.Center;
            return sf;
        }
    }
}
