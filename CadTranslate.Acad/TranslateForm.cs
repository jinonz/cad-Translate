using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Font = System.Drawing.Font;
using FlowDirection = System.Windows.Forms.FlowDirection;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadTranslate.Core;

namespace CadTranslate.Acad.UI
{
    public class TranslateForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static TranslateForm _instance;

        public static TranslateForm ShowSingleton(IntPtr mainWindowHandle)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new TranslateForm();
            }
            if (!_instance.Visible)
            {
                // 用 AutoCAD 官方 API 显示无模态窗口：窗体以 AutoCAD 主窗口为 Owner，
                // 不会被 AutoCAD 抢到后面（这是解决"窗口一闪就跑到 CAD 后面"的关键）。
                try
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(mainWindowHandle, _instance);
                }
                catch
                {
                    _instance.Show(mainWindowHandle == IntPtr.Zero ? null : (IWin32Window)new WindowWrapper(mainWindowHandle));
                }
            }
            else
            {
                try
                {
                    if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal;
                    _instance.Activate();
                    SetForegroundWindow(_instance.Handle);
                    _instance.BringToFront();
                }
                catch { }
            }
            return _instance;
        }

        /// <summary>把 HWND 包成 IWin32Window，作为窗体 Owner 使用。</summary>
        private sealed class WindowWrapper : IWin32Window
        {
            private readonly IntPtr _h;
            public WindowWrapper(IntPtr h) { _h = h; }
            public IntPtr Handle { get { return _h; } }
        }

        private readonly ListView _lvServices;
        private readonly ComboBox _cmbTarget, _cmbSource, _cmbScope;
        private readonly Label _lblServiceInfo, _lblStatus, _lblCount, _lblProgress;
        private readonly Button _btnAdd, _btnEdit, _btnDel, _btnUp, _btnDown, _btnSetActive, _btnGlossary, _btnSettings;
        private readonly Button _btnSaveSel, _btnSaveAll, _btnCancel;
        private readonly TrackBar _progressBar;
        private readonly TextBox _txtLog;
        private readonly CheckBox _chkSub;
        private ComboBox _cmbKeepMode;

        private CancellationTokenSource _cts;
        private volatile bool _cancelRequested;
        private bool _running;
        private AppSettings _settings;
        private List<ServiceConfig> _services;

        private readonly string[] _langCodes = { "auto", "en", "zh-CN", "zh-TW", "ja", "ko", "ru", "de", "fr", "es", "pt", "it", "ar", "nl", "pl", "tr", "vi", "th", "id" };
        private readonly string[] _langNames =
        {
            "自动检测", "英语", "简体中文", "繁体中文", "日语", "韩语", "俄语", "德语", "法语", "西班牙语",
            "葡萄牙语", "意大利语", "阿拉伯语", "荷兰语", "波兰语", "土耳其语", "越南语", "泰语", "印尼语"
        };

        public TranslateForm()
        {
            Text = "CAD 图纸翻译";
            Width = 1080; Height = 800;
            MinimumSize = new Size(1040, 720);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            KeyPreview = true;

            _settings = PluginState.Loaded ? PluginState.Settings : SettingsStore.LoadSettings();
            if (_settings == null) _settings = AppSettings.CreateDefault();
            PluginState.Settings = _settings;
            PluginState.Loaded = true;
            _services = _settings.Services ?? (_settings.Services = new List<ServiceConfig>());

            // ============ 可自适应布局：TableLayoutPanel + FlowLayoutPanel ============
            // 行：服务 / 语言与范围 / 操作按钮 / 日志 ；底部固定进度条
            AutoScaleMode = AutoScaleMode.Font;
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(10, 8, 10, 4),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 31));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 33));

            // ---- ① 翻译服务 ----
            var svcBox = new GroupBox { Text = "  ① 翻译服务", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 6) };
            var svcLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            svcLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            svcLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            svcLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            svcLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));

            _lvServices = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
                HideSelection = false, GridLines = false, AllowColumnReorder = false
            };
            _lvServices.Columns.Add("", 26);
            _lvServices.Columns.Add("服务名称", 190);
            _lvServices.Columns.Add("类型", 210);
            _lvServices.Columns.Add("模型 / 说明", 200);
            _lvServices.SelectedIndexChanged += (s2, e2) => UpdateServiceInfo();
            _lvServices.DoubleClick += (s2, e2) => EditService();
            svcLayout.Controls.Add(_lvServices, 0, 0);

            var svcBtns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
            svcBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            svcBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            svcBtns.Padding = new Padding(4, 0, 0, 0);
            for (int i = 0; i < 4; i++) svcBtns.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            _btnAdd = MakeBtn("＋ 添加"); _btnEdit = MakeBtn("编辑");
            _btnDel = MakeBtn("删除"); _btnSetActive = MakeBtn("设为当前", 96);
            _btnUp = MakeBtn("↑ 上移"); _btnDown = MakeBtn("↓ 下移");
            _btnGlossary = MakeBtn("术语表…");
            svcBtns.Controls.Add(_btnAdd, 0, 0); svcBtns.Controls.Add(_btnEdit, 1, 0);
            svcBtns.Controls.Add(_btnDel, 0, 1); svcBtns.Controls.Add(_btnSetActive, 1, 1);
            svcBtns.Controls.Add(_btnUp, 0, 2); svcBtns.Controls.Add(_btnDown, 1, 2);
            svcBtns.Controls.Add(_btnGlossary, 0, 3);
            svcLayout.Controls.Add(svcBtns, 1, 0);

            _lblServiceInfo = new Label { Dock = DockStyle.Fill, ForeColor = Color.DimGray, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "" };
            svcLayout.SetColumnSpan(_lblServiceInfo, 2);
            svcLayout.Controls.Add(_lblServiceInfo, 0, 1);

            svcBox.Controls.Add(svcLayout);
            root.Controls.Add(svcBox, 0, 0);

            // ---- ② 语言与范围（FlowLayoutPanel 自动换行，窗口变宽不会挤压文字） ----
            var optBox = new GroupBox { Text = "  ② 语言与范围", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 6) };
            var optFlow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(0, 2, 0, 0) };
            optFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            optFlow.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            optFlow.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            optFlow.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            optFlow.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            optFlow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var line1 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            line1.Controls.Add(NewLabel("源语言"));
            _cmbSource = new ComboBox { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 0, 14, 0) };
            for (int i = 0; i < _langCodes.Length; i++) _cmbSource.Items.Add(_langNames[i] + " (" + _langCodes[i] + ")");
            line1.Controls.Add(_cmbSource);
            line1.Controls.Add(NewLabel("目标语言"));
            _cmbTarget = new ComboBox { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 0, 14, 0) };
            for (int i = 1; i < _langCodes.Length; i++) _cmbTarget.Items.Add(_langNames[i] + " (" + _langCodes[i] + ")");
            line1.Controls.Add(_cmbTarget);
            line1.Controls.Add(NewLabel("翻译范围"));
            _cmbScope = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 0, 0, 0) };
            _cmbScope.Items.AddRange(new object[] { "选中的对象（手动选择）", "整个图纸（模型空间+属性+块）", "整个图纸（含布局）" });
            line1.Controls.Add(_cmbScope);

            var writebackRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 2, 0, 2) };
            writebackRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            writebackRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            writebackRow.Height = 34;
            writebackRow.Controls.Add(NewLabel("翻译选项"), 0, 0);
            _cmbKeepMode = new ComboBox { Name = "TranslationMode", Width = 420, Height = 30, Anchor = AnchorStyles.Left, DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false, DropDownHeight = 52, MaxDropDownItems = 2, Margin = new Padding(2, 0, 8, 0) };
            _cmbKeepMode.Items.AddRange(new object[] { "替换原文（直接翻译）", "保留原文 + 按高级设置排版" });
            writebackRow.Controls.Add(_cmbKeepMode, 1, 0);
            var writebackHint = new Label
            {
                Text = "保留时按高级设置选择同行并列、换行或斜杠分隔；天正保留原对象、不炸开，译文按所选方式放置。",
                Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, 2)
            };
            var blockRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            _chkSub = new CheckBox { Text = "翻译块定义内文字与块参照属性", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            blockRow.Controls.Add(_chkSub);

            _lblCount = new Label { Dock = DockStyle.Fill, AutoSize = false, ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleLeft, Text = "" };

            optFlow.Controls.Add(line1, 0, 0);
            optFlow.Controls.Add(writebackRow, 0, 1);
            optFlow.Controls.Add(writebackHint, 0, 2);
            optFlow.Controls.Add(blockRow, 0, 3);
            optFlow.Controls.Add(_lblCount, 0, 4);
            optBox.Controls.Add(optFlow);
            root.Controls.Add(optBox, 0, 1);

            // ---- 操作按钮 ----
            var ops = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(0, 6, 0, 6) };
            _btnSaveSel = MakeBigBtn("翻译选中对象", 156);
            _btnSaveAll = MakeBigBtn("翻译整个图纸", 156);
            _btnCancel = MakeBigBtn("取消", 88); _btnCancel.Enabled = false;
            _btnSettings = MakeBtn("高级设置…", 170);
            _btnSettings.Dock = DockStyle.None;
            _btnSettings.Size = new Size(170, 38);
            _lblProgress = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(12, 12, 0, 0), Text = "" };
            ops.Controls.Add(_btnSaveSel);
            ops.Controls.Add(_btnSaveAll);
            ops.Controls.Add(new Panel { Width = 8, Height = 10 });
            ops.Controls.Add(_btnCancel);
            ops.Controls.Add(_btnSettings);
            ops.Controls.Add(_lblProgress);
            root.Controls.Add(ops, 0, 2);

            // ---- ③ 日志 ----
            var logBox = new GroupBox { Text = "  ③ 处理日志", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 6) };
            _txtLog = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(250, 250, 250), Font = new Font("Consolas", 9.5f)
            };
            logBox.Controls.Add(_txtLog);
            root.Controls.Add(logBox, 0, 3);

            Controls.Add(root);

            // ===== 底部进度 =====
            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 40, ColumnCount = 2, Padding = new Padding(10, 6, 10, 6) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            _progressBar = new TrackBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, SmallChange = 1, LargeChange = 10 };
            _lblStatus = new Label { Dock = DockStyle.Fill, Text = "", TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.DimGray };
            bottom.Controls.Add(_progressBar, 0, 0);
            bottom.Controls.Add(_lblStatus, 1, 0);
            Controls.Add(bottom);

            // 事件
            _btnAdd.Click += (s, e) => AddService();
            _btnEdit.Click += (s, e) => EditService();
            _btnDel.Click += (s, e) => DeleteService();
            _btnUp.Click += (s, e) => MoveService(-1);
            _btnDown.Click += (s, e) => MoveService(1);
            _btnSetActive.Click += (s, e) => { _settings.ActiveServiceId = SelectedServiceId ?? _settings.ActiveServiceId; RefreshServices(); SaveSettings(); };
            _btnGlossary.Click += (s, e) => OpenGlossary();
            _btnSettings.Click += (s, e) => OpenAdvancedSettings();
            _btnSaveSel.Click += (s, e) => StartTranslate(true);
            _btnSaveAll.Click += (s, e) => StartTranslate(false);
            _btnCancel.Click += (s, e) => RequestCancel();
            FormClosing += (s, e) => { if (_running) { e.Cancel = true; RequestCancel(); } };
            FormClosed += (s, e) => { if (ReferenceEquals(_instance, this)) _instance = null; };

            LoadSettingsToUi();
            ApplySettings();
            Log("就绪。请先在服务列表中添加需要使用的翻译服务。");
        }

        private string SelectedServiceId
        {
            get { return _lvServices.SelectedItems.Count > 0 ? Convert.ToString(_lvServices.SelectedItems[0].Tag) : null; }
            set
            {
                foreach (ListViewItem it in _lvServices.Items)
                {
                    if (Convert.ToString(it.Tag) == value) { it.Selected = true; it.EnsureVisible(); break; }
                }
            }
        }

        private Label NewLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
        }

        /// <summary>普通按钮：Dock=Fill，随容器伸缩，文字不换行不压缩。</summary>
        private Button MakeBtn(string text, int minWidth = 0)
        {
            var b = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                AutoSize = false,
                Height = 32,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(2),
                AutoEllipsis = true,
            };
            if (minWidth > 0) b.MinimumSize = new Size(minWidth, 26);
            return b;
        }

        /// <summary>主操作按钮：固定高度、按文字自适应宽度。</summary>
        private Button MakeBigBtn(string text, int width)
        {
            return new Button
            {
                Text = text,
                Size = new Size(width, 38),
                AutoSize = false,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(0, 2, 8, 2),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
            };
        }

        private void LoadSettingsToUi()
        {
            RefreshServices();
            SelectCombo(_cmbSource, _settings.SourceLanguage);
            SelectCombo(_cmbTarget, _settings.TargetLanguage);
            _chkSub.Checked = _settings.TranslateBlockDefinitions || _settings.TranslateAttributes;
            if (_cmbKeepMode != null) _cmbKeepMode.SelectedIndex = _settings.KeepOriginal ? 1 : 0;
            _cmbScope.SelectedIndex = 0;
        }

        private void SelectCombo(ComboBox cb, string code)
        {
            int idx = Array.IndexOf(_langCodes, code);
            if (cb == _cmbTarget) idx = Math.Max(0, idx - 1);
            cb.SelectedIndex = Math.Max(0, Math.Min(cb.Items.Count - 1, idx));
        }

        private string ComboCode(ComboBox cb)
        {
            if (cb.SelectedIndex < 0) return "auto";
            int idx = cb == _cmbTarget ? cb.SelectedIndex + 1 : cb.SelectedIndex;
            return _langCodes[Math.Max(0, Math.Min(_langCodes.Length - 1, idx))];
        }

        private void ApplySettings()
        {
            if (_cmbSource.SelectedIndex >= 0) _settings.SourceLanguage = ComboCode(_cmbSource);
            if (_cmbTarget.SelectedIndex >= 0) _settings.TargetLanguage = ComboCode(_cmbTarget);
            bool sub = _chkSub.Checked;
            _settings.TranslateBlockDefinitions = sub;
            _settings.TranslateAttributes = sub;
            if (_cmbKeepMode != null) _settings.KeepOriginal = _cmbKeepMode.SelectedIndex == 1;
            _settings.TianzhengMode = _settings.EffectiveTianzhengMode;
        }

        private void SaveSettings()
        {
            ApplySettings();
            try { SettingsStore.SaveSettings(_settings); }
            catch (Exception ex) { Log("保存设置失败：" + ex.Message); }
        }

        private void RefreshServices()
        {
            _lvServices.BeginUpdate();
            _lvServices.Items.Clear();
            foreach (var svc in _services)
            {
                var active = svc.Id == _settings.ActiveServiceId;
                var it = new ListViewItem(active ? "●" : "");
                it.Tag = svc.Id;
                it.SubItems.Add(svc.Name);
                it.SubItems.Add(ShortType(svc.Type));
                it.SubItems.Add(ShortModel(svc));
                it.ForeColor = svc.Enabled ? Color.Black : Color.Gray;
                _lvServices.Items.Add(it);
            }
            _lvServices.EndUpdate();
            if (!string.IsNullOrEmpty(_settings.ActiveServiceId)) SelectedServiceId = _settings.ActiveServiceId;
            UpdateServiceInfo();
        }

        private static string ShortType(string type)
        {
            switch (type)
            {
                case ProviderTypes.OpenAiCompatible: return "大模型 · OpenAI 兼容";
                case ProviderTypes.Anthropic: return "大模型 · Claude";
                case ProviderTypes.DeepL: return "机器翻译 · DeepL";
                case ProviderTypes.GoogleCloud: return "机器翻译 · Google";
                case ProviderTypes.Baidu: return "机器翻译 · 百度";
                case ProviderTypes.LibreTranslate: return "机器翻译 · LibreTranslate";
                case ProviderTypes.CustomTemplate: return "自定义模板";
                case ProviderTypes.GoogleFree: return "免费 · Google 翻译";
                case ProviderTypes.MyMemoryFree: return "免费 · MyMemory";
                case ProviderTypes.BingFree: return "免费 · Bing 必应";
                default: return type;
            }
        }

        private static string ShortModel(ServiceConfig svc)
        {
            if (ProviderTypes.IsFree(svc.Type)) return "无需 Key";
            if (!string.IsNullOrEmpty(svc.Model)) return svc.Model;
            try { var u = new Uri(svc.BaseUrl); return u.Host; } catch { return svc.BaseUrl ?? ""; }
        }

        private void UpdateServiceInfo()
        {
            var svc = SelectedService;
            if (svc == null) { _lblServiceInfo.Text = ""; return; }
            _lblServiceInfo.Text = svc.Name + "  |  " + svc.BaseUrl;
        }

        private ServiceConfig SelectedService
        {
            get
            {
                var id = SelectedServiceId;
                if (id == null) return null;
                return _services.FirstOrDefault(s => s.Id == id);
            }
        }

        private void AddService()
        {
            var preset = new ServiceConfig { Type = ProviderTypes.GoogleFree, Name = ProviderTypes.DefaultServiceName(ProviderTypes.GoogleFree) };
            using (var f = new ServiceEditForm(preset, true))
            {
                if (f.ShowDialog(this) == DialogResult.OK && f.Result != null)
                {
                    f.Result.Id = Guid.NewGuid().ToString("N");
                    _services.Add(f.Result);
                    if (string.IsNullOrEmpty(_settings.ActiveServiceId)) _settings.ActiveServiceId = f.Result.Id;
                    RefreshServices();
                    SelectedServiceId = f.Result.Id;
                    SaveSettings();
                    Log("已添加服务：" + f.Result.Name);
                }
            }
        }

        private void EditService()
        {
            var svc = SelectedService;
            if (svc == null) { MessageBox.Show(this, "请先选择一个服务", "提示"); return; }
            using (var f = new ServiceEditForm(svc, false))
            {
                if (f.ShowDialog(this) == DialogResult.OK && f.Result != null)
                {
                    f.Result.Id = svc.Id;
                    int idx = _services.IndexOf(svc);
                    _services[idx] = f.Result;
                    RefreshServices();
                    SelectedServiceId = f.Result.Id;
                    SaveSettings();
                    Log("已更新服务：" + f.Result.Name);
                }
            }
        }

        private void DeleteService()
        {
            var svc = SelectedService;
            if (svc == null) { MessageBox.Show(this, "请先选择一个服务", "提示"); return; }
            if (MessageBox.Show(this, "确定删除服务“" + svc.Name + "”？", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _services.Remove(svc);
            if (_settings.ActiveServiceId == svc.Id) _settings.ActiveServiceId = _services.Count > 0 ? _services[0].Id : "";
            RefreshServices();
            SaveSettings();
        }

        private void MoveService(int delta)
        {
            var svc = SelectedService;
            if (svc == null) return;
            int i = _services.IndexOf(svc);
            int j = i + delta;
            if (j < 0 || j >= _services.Count) return;
            _services.RemoveAt(i);
            _services.Insert(j, svc);
            RefreshServices();
            SelectedServiceId = svc.Id;
            SaveSettings();
        }

        private void OpenGlossary()
        {
            using (var f = new GlossaryForm(_settings))
            {
                if (f.ShowDialog(this) == DialogResult.OK) { SaveSettings(); Log("术语表已保存，共 " + _settings.Glossary.Count + " 条"); }
            }
        }

        /// <summary>
        /// 多模型对比翻译：先把选中对象的文字收集起来（多选时可按条切换），
        /// 弹出窗口用多个模型各翻一遍，用户挑一个译文按回车/空格采用后写回图纸。
        /// </summary>
        /// <summary>不显示主设置窗体，直接打开选区对应的多模型结果窗口。</summary>
        public static void OpenMultiModelDialogForSelection(List<ObjectId> ids, List<string> sources, List<ServiceConfig> services, Document doc)
        {
            using (var host = new TranslateForm())
            {
                host.OpenMultiModelForSelection(ids, sources, services, false, doc);
            }
        }

        /// <summary>从命令行选区直接打开多模型对比（选区已完成，不再提示选取）。</summary>
        public void OpenMultiModelForSelection(List<ObjectId> ids, List<string> sources, List<ServiceConfig> services, bool restoreWindow = true, Document doc = null)
        {
            if (ids == null || ids.Count == 0 || sources == null || sources.Count == 0) return;
            _pendingMultiObjectIds = new List<ObjectId>(ids);
            _pendingMultiDoc = doc ?? Application.DocumentManager.MdiActiveDocument;
            var targetSettings = _settings;
            HideForSelection();
            try
            {
                using (var f = new MultiModelForm(targetSettings, services ?? _services.Where(s => s.Enabled).ToList(), sources))
                {
                    var r = f.ShowDialog(this);
                    if (r != DialogResult.OK || string.IsNullOrEmpty(f.SelectedTranslation)) return;
                    _settings.TargetLanguage = f.TargetLanguage;
                    ApplyMultiModelResult(_pendingMultiDoc ?? Application.DocumentManager.MdiActiveDocument, _pendingMultiObjectIds, f.SelectedSource, f.SelectedTranslation, f.KeepOriginal);
                }
            }
            finally
            {
                if (restoreWindow) RestoreAfterSelection();
            }
        }

        private Document _pendingMultiDoc;
        private List<ObjectId> _pendingMultiObjectIds;
        private void OpenMultiModel()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { MessageBox.Show(this, "没有打开的图纸", "提示"); return; }
            var enabled = _services.Where(Commands.IsServiceUsable).ToList();
            if (enabled.Count == 0)
            {
                MessageBox.Show(this, "还没有启用的翻译服务，请先添加（免费的 Google/MyMemory 可立即使用）。", "提示");
                return;
            }

            // 1) 选择对象，收集所有待翻译文字（去重保序）
            List<ObjectId> ids = new List<ObjectId>();
            var texts = new List<string>();
            HideForSelection();
            try
            {
                doc.Editor.WriteMessage("\n请选择要翻译的对象（文字/多行文字/属性/标注）…");
                var ss = TranslationExecutor.PromptSelection(doc.Editor);
                if (ss == null || ss.Count == 0) { Log("未选择对象，已取消。"); return; }
                foreach (SelectedObject so in ss) ids.Add(so.ObjectId);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                    {
                        var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        string t = null;
                        var dt = ent as DBText;
                        if (dt != null) t = dt.TextString;
                        if (t == null) { var mt = ent as MText; if (mt != null) t = mt.Text; }
                        if (t == null) { var ar = ent as AttributeReference; if (ar != null) t = ar.TextString; }
                        if (t == null) { var dm = ent as Dimension; if (dm != null) t = dm.DimensionText; }
                        if (t == null) { var ml = ent as MLeader; if (ml != null && ml.MText != null) t = ml.MText.Text; }
                        if (string.IsNullOrWhiteSpace(t)) continue;
                        if (seen.Add(t)) texts.Add(t);
                    }
                    tr.Commit();
                }
            }
            finally { RestoreAfterSelection(); }

            if (texts.Count == 0) { MessageBox.Show(this, "选中的对象里没有可翻译的文字。", "提示"); return; }

            // 2) 弹出多模型对比窗口（打开即自动翻译），暂时隐藏主设置窗体避免同时出现两个界面。
            HideForSelection();
            try
            {
                using (var f = new MultiModelForm(_settings, enabled, texts))
                {
                    var r = f.ShowDialog(this);
                    if (r != DialogResult.OK || string.IsNullOrEmpty(f.SelectedTranslation)) return;
                    _settings.TargetLanguage = f.TargetLanguage;
                    ApplyMultiModelResult(doc, ids, f.SelectedSource, f.SelectedTranslation, f.KeepOriginal);
                }
            }
            finally { RestoreAfterSelection(); }
        }

        /// <summary>把选中的译文写回文字与所选原文一致的对象。</summary>
        private void ApplyMultiModelResult(Document doc, List<ObjectId> ids, string source, string translation, bool keepOriginal)
        {
            int changed = 0;
            try
            {
                var src = (source ?? "").Trim();
                using (var docLock = doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                    {
                        var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                        if (ent == null) continue;

                        string cur = null;
                        var dt = ent as DBText;
                        var ar = ent as AttributeReference;
                        if (ar != null) cur = ar.TextString;
                        else if (dt != null) cur = dt.TextString;
                        var mt = ent as MText;
                        if (mt != null) cur = mt.Text;
                        var dm = ent as Dimension;
                        if (dm != null) cur = dm.DimensionText;
                        var ml = ent as MLeader;
                        if (ml != null && ml.MText != null) cur = ml.MText.Text;
                        if (cur == null) continue;
                        // 只在文字与所选原文一致时替换，避免把不同的文字都改成同一句
                        if (src.Length > 0 && !string.Equals(cur.Trim(), src, StringComparison.Ordinal)) continue;

                        if (ar != null)
                        {
                            if (keepOriginal) CadTranslate.Acad.TranslationExecutor.ApplyKeptAttribute(ar, cur, translation, _settings);
                            else ar.TextString = translation;
                            changed++; continue;
                        }
                        if (dt != null)
                        {
                            if (keepOriginal) CadTranslate.Acad.TranslationExecutor.ApplyKeptDbText(dt, cur, translation, tr, _settings);
                            else dt.TextString = translation;
                            changed++; continue;
                        }
                        if (mt != null)
                        {
                            mt.Contents = keepOriginal
                                ? CadTranslate.Acad.TranslationExecutor.AppendKeptMTextContents(mt.Contents, translation, _settings)
                                : EscapeMText(translation);
                            changed++; continue;
                        }
                        if (ml != null)
                        {
                            using (var leaderText = ml.MText)
                            {
                                leaderText.Contents = keepOriginal
                                    ? CadTranslate.Acad.TranslationExecutor.AppendKeptMTextContents(leaderText.Contents, translation, _settings)
                                    : EscapeMText(translation);
                                ml.MText = leaderText;
                            }
                            changed++; continue;
                        }
                        if (dm != null)
                        {
                            dm.DimensionText = keepOriginal ? CadTranslate.Acad.TranslationExecutor.FormatKeptDimensionOverride(_settings, cur, translation) : translation;
                            changed++;
                        }
                    }
                    tr.Commit();
                }
                _settings.KeepOriginal = keepOriginal;
                SelectCombo(_cmbTarget, _settings.TargetLanguage);
                _cmbKeepMode.SelectedIndex = keepOriginal ? 1 : 0;
                SaveSettings();
                Log("多模型对比：选定译文已写回 " + changed + " 个对象" + (keepOriginal ? "（保留原文并追加译文）" : "（替换原文）"));
                if (changed > 0)
                {
                    try { doc.SendStringToExecute("_.REGENALL ", true, false, false); } catch { }
                }
                else
                {
                    MessageBox.Show(this, "没有找到与所选原文一致的对象，未做修改。", "提示");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "写回失败：" + ex.Message, "错误");
            }
        }

        private static string EscapeMText(string text)
        {
            return (text ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\P");
        }

        private void OpenAdvancedSettings()
        {
            // 先同步主窗口的唯一翻译选项，高级设置不得带入或覆盖旧选择。
            ApplySettings();
            using (var f = new AdvancedSettingsForm(_settings))
            {
                if (f.ShowDialog(this) == DialogResult.OK) { SaveSettings(); Log("高级设置已保存"); }
            }
        }

        private void RequestCancel()
        {
            if (!_running) return;
            _cancelRequested = true;
            try { if (_cts != null) _cts.Cancel(); } catch { }
            _lblProgress.Text = "正在取消…";
        }

        private void StartTranslate(bool forceSelect)
        {
            if (_running) return;
            // 选择模式：先在 UI 线程上完成“选择对象”交互，再进入后台翻译，避免跨线程调用编辑器的选择提示
            SaveSettings();
            var settings = _settings;
            // 已启用多个有效服务时，“翻译选中对象”直接进入多模型结果选择流程，不先单独调用默认服务。
            if (forceSelect && _services != null)
            {
                var validServices = _services.Where(Commands.IsServiceUsable).ToList();
                if (validServices.Count >= 2) { OpenMultiModel(); return; }
            }
            var svc = Commands.FindActiveService(settings);
            if (svc == null)
            {
                // 无有效服务（未选服务或没有 Key/模型）：直接弹出设置窗口，而不是让用户在命令行盲选对象
                Log("当前没有可用的翻译服务。请先在服务列表中选择或添加一个有效服务（填写 API 地址、Key、模型；免费服务直接保存即可）。");
                RefreshServices(); // 确保列表已刷新
                _lvServices.Focus();
                MessageBox.Show(this, "当前没有可用的翻译服务。请先选中一个服务（右侧“设为当前”）或在列表中添加服务并填写 API 地址/Key/模型。\n\n如果你刚添加了免费服务，点击“设为当前”即可使用。", "先配置翻译服务", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) { MessageBox.Show(this, "没有打开的图纸", "提示"); return; }

            HashSet<ObjectId> selection = null;
            bool includeLayouts = _cmbScope.SelectedIndex == 2;
            bool selectMode = forceSelect || _cmbScope.SelectedIndex == 0;
            if (selectMode)
            {
                // 先隐藏翻译主窗口，否则会遮挡 AutoCAD 的“选择对象”交互与选择提示
                HideForSelection();
                try
                {
                    doc.Editor.WriteMessage("\n请选择要翻译的对象（文字/多行文字/属性块/标注/引线）…");
                    var ss = TranslationExecutor.PromptSelection(doc.Editor);
                    if (ss == null || ss.Count == 0) { Log("未选择对象，已取消。"); RestoreAfterSelection(); return; }
                    selection = new HashSet<ObjectId>();
                    foreach (SelectedObject so in ss) selection.Add(so.ObjectId);
                }
                catch (Exception ex) { Log("选择对象失败：" + ex.Message); RestoreAfterSelection(); return; }
            }

            RestoreAfterSelection();
            _running = true;
            _cancelRequested = false;
            _cts = new CancellationTokenSource();
            _btnSaveSel.Enabled = false; _btnSaveAll.Enabled = false; _btnCancel.Enabled = true;
            SetProgress(0, "正在采集…");
            Log("──────────────────────────────");
            Log((selection != null ? "翻译选中对象 " : "翻译整个图纸 ") + "→ " + Languages.NameOf(settings.TargetLanguage) + " ，服务：" + svc.Name);

            var ctx = new EngineContext
            {
                Settings = settings,
                Service = svc,
                Cache = PluginState.Cache,
                Collect = Commands.BuildCollectOptions(settings),
            };
            ctx.Collect.ModelSpaceOnly = !includeLayouts;
            // 免费接口适合逐条请求，避免被限流（也可在高级设置里改回批量）
            if (ProviderTypes.IsFree(svc.Type)) { settings.BatchSize = 1; settings.Concurrency = 1; }

            var localForm = this;
            var cts = _cts;

            Task.Run(() =>
            {
                try
                {
                    var exec = new TranslationExecutor(doc, ctx);
                    var result = exec.RunFromIds(selection, settings, svc, () => _cancelRequested, AppendLog, SetProgressInternal);
                    InvokeOnUi(() =>
                    {
                        Finish();
                        Log("完成：" + result.Summary());
                        foreach (var e in result.Errors.Take(30)) Log("  ! " + e);
                        foreach (var w in result.Warnings.Take(15)) Log("  - " + w);
                        PluginState.LastMessage = result.Summary();
                        _lblStatus.Text = result.Summary();
                        if (result.Applied > 0)
                        {
                            try { doc.SendStringToExecute("_.REGENALL ", true, false, false); } catch { }
                        }
                        MessageBox.Show(localForm, result.Summary() + (result.Cancelled ? "\n（任务已取消，已完成的译文已回填）" : ""), "翻译完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    });
                }
                catch (Exception ex)
                {
                    InvokeOnUi(() =>
                    {
                        Finish();
                        Log("出错：" + ex.Message);
                        MessageBox.Show(localForm, "翻译出错：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                }
            });
        }

        private void HideForSelection()
        {
            try { if (Visible) Hide(); } catch { }
        }

        private void RestoreAfterSelection()
        {
            try
            {
                if (!Visible) Show();
                WindowState = FormWindowState.Normal;
                Activate();
                BringToFront();
                // 让 AutoCAD 主窗口拿回焦点，方便继续绘图
                try { if (Application.MainWindow != null) { Application.MainWindow.Focus(); } } catch { }
            }
            catch { }
        }
        private void Finish()
        {
            _running = false;
            _btnSaveSel.Enabled = true; _btnSaveAll.Enabled = true; _btnCancel.Enabled = false;
            try { _cts.Dispose(); } catch { }
            _cts = null;
        }

        private void InvokeOnUi(Action a)
        {
            try
            {
                if (IsDisposed) return;
                if (InvokeRequired) BeginInvoke(a); else a();
            }
            catch { }
        }

        private void AppendLog(string s)
        {
            InvokeOnUi(() => Log(s));
        }

        private void Log(string s)
        {
            try
            {
                if (IsDisposed) return;
                if (_txtLog.TextLength > 200000) _txtLog.Text = _txtLog.Text.Substring(_txtLog.TextLength - 100000);
                _txtLog.AppendText((s.EndsWith("\n") ? s : s + Environment.NewLine));
                _txtLog.SelectionStart = _txtLog.TextLength;
                _txtLog.ScrollToCaret();
            }
            catch { }
        }

        private void SetProgress(int percent, string status)
        {
            try
            {
                _progressBar.Value = Math.Max(0, Math.Min(1000, percent * 10));
                _lblProgress.Text = status;
            }
            catch { }
        }

        private void SetProgressInternal(int percent, string status)
        {
            InvokeOnUi(() => SetProgress(percent, status));
        }
    }

    /// <summary>高级设置窗体：批处理、过滤、回填与提示词。</summary>
}