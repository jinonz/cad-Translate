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
using Exception = System.Exception;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadTranslate.Core;

namespace CadTranslate.Acad.UI
{
    #region 模型列表窗体
    public class ModelListForm : Form
    {
        public string SelectedModel { get; private set; }
        private readonly ListBox _list;
        public ModelListForm(List<string> models, string current)
        {
            Text = "选择模型";
            Width = 460; Height = 480;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            _list = new ListBox { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 10f) };
            foreach (var m in models) _list.Items.Add(m);
            if (!string.IsNullOrEmpty(current)) _list.SelectedItem = current;
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44 };
            var ok = new Button { Text = "确定", Width = 90, Height = 30, Left = 10, Top = 7, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Width = 90, Height = 30, Left = 110, Top = 7, DialogResult = DialogResult.Cancel };
            var count = new Label { Text = models.Count + " 个模型", AutoSize = true, Left = 230, Top = 13, ForeColor = Color.Gray };
            bottom.Controls.AddRange(new Control[] { ok, cancel, count });
            Controls.Add(_list);
            Controls.Add(bottom);
            AcceptButton = ok; CancelButton = cancel;
            _list.DoubleClick += (s, e) => { if (_list.SelectedItem != null) { DialogResult = DialogResult.OK; Close(); } };
            FormClosing += (s, e) => { if (DialogResult == DialogResult.OK && _list.SelectedItem != null) SelectedModel = _list.SelectedItem.ToString(); };
        }
    }
    #endregion

    #region 添加/编辑服务窗体
    public class ServiceEditForm : Form
    {
        private readonly ServiceConfig _cfg;
        public ServiceConfig Result { get; private set; }
        private ComboBox _cmbType;
        private TextBox _txtName, _txtUrl, _txtKey, _txtModel, _txtPath, _txtHeaders, _txtExtraBody, _txtSystemPrompt, _txtUserPrompt, _txtLangMap, _txtAppId, _txtBody, _txtRespPath;
        private NumericUpDown _numTemp, _numTimeout;
        private RadioButton _rdoFree, _rdoPro;
        private CheckBox _chkEnabled;
        private Button _btnModels, _btnTest, _btnOk, _btnCancel;
        private Label _lblStatus, _lblTypeHint;
        private Panel _pnlOpenAi, _pnlDeepL, _pnlBaidu, _pnlCustom, _pnlPath, _rowCustom;
        private List<string> _models = new List<string>();
        private string _lastTypeName = "";

        public ServiceEditForm(ServiceConfig cfg, bool isNew)
        {
            _cfg = cfg != null ? cfg.Clone() : new ServiceConfig();
            if (string.IsNullOrEmpty(_cfg.Name)) _cfg.Name = "新服务";
            Text = isNew ? "添加翻译服务" : "编辑翻译服务";
            Width = 720; Height = 760;
            MinimumSize = new Size(640, 560);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScroll = true;

            var tbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(12) };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(tbl);

            // 类型
            AddRow(tbl, "服务类型", _cmbType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill });
            foreach (var t in ProviderTypes.All) _cmbType.Items.Add(ProviderTypes.DisplayName(t));
            _cmbType.SelectedIndex = Math.Max(0, Array.IndexOf(ProviderTypes.All, _cfg.Type));

            // 名称
            var namePanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtName = new TextBox { Dock = DockStyle.Fill, Text = _cfg.Name };
            namePanel.Controls.Add(_txtName);
            AddRow(tbl, "服务名称*", namePanel);

            _lblTypeHint = new Label { AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 0, 0, 4) };
            AddRow(tbl, "", _lblTypeHint);

            // API 地址
            var urlPanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtUrl = new TextBox { Dock = DockStyle.Fill, Text = _cfg.BaseUrl };
            urlPanel.Controls.Add(_txtUrl);
            AddRow(tbl, "API 地址*", urlPanel);

            // OpenAI 路径（用 Panel 包一层，便于整行显示/隐藏）
            var pathPanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtPath = new TextBox { Dock = DockStyle.Fill, Text = _cfg.ApiPath };
            pathPanel.Controls.Add(_txtPath);
            _pnlPath = AddRow(tbl, "接口路径", pathPanel);
            // Anthropic 无需路径

            // API Key
            var keyPanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtKey = new TextBox { Dock = DockStyle.Fill, Text = _cfg.ApiKey, UseSystemPasswordChar = true };
            keyPanel.Controls.Add(_txtKey);
            AddRow(tbl, "API Key", keyPanel);
            // 百度 AppId
            var appIdPanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtAppId = new TextBox { Dock = DockStyle.Fill, Text = _cfg.AppId };
            appIdPanel.Controls.Add(_txtAppId);
            _pnlBaidu = AddRow(tbl, "百度 AppId", appIdPanel);

            // 模型行
            var modelPanel = new Panel { Dock = DockStyle.Fill, Height = 30 };
            _txtModel = new TextBox { Dock = DockStyle.Fill, Text = _cfg.Model };
            _btnModels = new Button { Text = "获取模型列表", Dock = DockStyle.Right, Width = 110 };
            modelPanel.Controls.Add(_txtModel);
            modelPanel.Controls.Add(_btnModels);
            _pnlOpenAi = AddRow(tbl, "模型*", modelPanel);

            // DeepL 版本
            var deepLPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 28 };
            _rdoFree = new RadioButton { Text = "Free", AutoSize = true, Checked = _cfg.DeepLFree };
            _rdoPro = new RadioButton { Text = "Pro", AutoSize = true, Checked = !_cfg.DeepLFree };
            deepLPanel.Controls.Add(_rdoFree); deepLPanel.Controls.Add(_rdoPro);
            _pnlDeepL = AddRow(tbl, "版本", deepLPanel);

            // 采样温度
            _numTemp = new NumericUpDown { DecimalPlaces = 2, Increment = 0.1M, Minimum = 0, Maximum = 2, Value = (decimal)Math.Max(0, Math.Min(2, _cfg.Temperature)), Width = 100 };
            AddRow(tbl, "温度", _numTemp);

            // 超时
            _numTimeout = new NumericUpDown { Minimum = 3, Maximum = 600, Value = Math.Max(3, Math.Min(600, _cfg.TimeoutSeconds)), Width = 100 };
            AddRow(tbl, "超时(秒)", _numTimeout);

            // 自定义表单
            _pnlCustom = new Panel { Dock = DockStyle.Fill, Height = 236 };
            var ctbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
            ctbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            ctbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _pnlCustom.Controls.Add(ctbl);
            AddRow(ctbl, "请求方法", _cmbMethod = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 });
            _cmbMethod.Items.AddRange(new object[] { "POST", "GET" });
            _cmbMethod.SelectedItem = (_cfg.HttpMethod ?? "POST").ToUpperInvariant() == "GET" ? "GET" : "POST";
            AddRow(ctbl, "请求头模板", _txtReqHeaders = new TextBox { Multiline = true, Height = 66, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = _cfg.RequestHeaders ?? "", });
            AddRow(ctbl, "请求体模板", _txtBody = new TextBox { Multiline = true, Height = 90, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f), Text = _cfg.RequestBody ?? "", });
            AddRow(ctbl, "响应字段路径", _txtRespPath = new TextBox { Dock = DockStyle.Fill, Text = _cfg.ResponsePath ?? "", });
            _rowCustom = AddRow(tbl, "", _pnlCustom);

            // 额外请求头
            var headersPanel = new Panel { Dock = DockStyle.Fill, Height = 52 };
            _txtHeaders = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = _cfg.ExtraHeaders ?? "" };
            headersPanel.Controls.Add(_txtHeaders);
            AddRow(tbl, "额外请求头", headersPanel);
            // OpenAI 额外请求体
            var extraBodyPanel = new Panel { Dock = DockStyle.Fill, Height = 52 };
            _txtExtraBody = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f), Text = _cfg.ExtraBody ?? "" };
            extraBodyPanel.Controls.Add(_txtExtraBody);
            _pnlExtraBody = AddRow(tbl, "额外请求体 JSON", extraBodyPanel);
            // 语言映射
            var langMapPanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtLangMap = new TextBox { Dock = DockStyle.Fill, Text = _cfg.LanguageMapJson ?? "" };
            langMapPanel.Controls.Add(_txtLangMap);
            AddRow(tbl, "语言名映射", langMapPanel);

            // 系统提示词
            var sysPromptPanel = new Panel { Dock = DockStyle.Fill, Height = 96 };
            _txtSystemPrompt = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = _cfg.SystemPrompt ?? "" };
            sysPromptPanel.Controls.Add(_txtSystemPrompt);
            AddRow(tbl, "系统提示词", sysPromptPanel);
            // 用户提示词
            var userPromptPanel = new Panel { Dock = DockStyle.Fill, Height = 58 };
            _txtUserPrompt = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = _cfg.UserPrompt ?? "" };
            userPromptPanel.Controls.Add(_txtUserPrompt);
            _pnlUserPrompt = AddRow(tbl, "用户提示词", userPromptPanel);

            // 启用
            AddRow(tbl, "", _chkEnabled = new CheckBox { Text = "启用此服务", Checked = _cfg.Enabled, AutoSize = true });

            // 底部按钮
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56 };
            _lblStatus = new Label { AutoSize = true, Left = 12, Top = 18, ForeColor = Color.DimGray, MaximumSize = new Size(320, 0) };
            _btnTest = new Button { Text = "测试连接", Width = 90, Height = 32, Left = 350, Top = 10 };
            _btnOk = new Button { Text = "保存", Width = 90, Height = 32, Left = 450, Top = 10 };
            _btnCancel = new Button { Text = "取消", Width = 90, Height = 32, Left = 550, Top = 10 };
            bottom.Controls.AddRange(new Control[] { _lblStatus, _btnTest, _btnOk, _btnCancel });
            Controls.Add(bottom);

            _cmbType.SelectedIndexChanged += (s, e) =>
            {
                var oldTypeName = _lastTypeName;
                UpdateVisibility();
                // 名称仍为某类型的默认名（用户没自定义）时，跟随切换后的类型自动改名
                var nm = _txtName.Text.Trim();
                bool isDefaultName = nm.Length == 0 || nm == "新服务" || nm == oldTypeName;
                if (isDefaultName) _txtName.Text = ProviderTypes.DefaultServiceName(CurrentType);
                _lastTypeName = ProviderTypes.DefaultServiceName(CurrentType);
            };
            _lastTypeName = ProviderTypes.DefaultServiceName(CurrentType);
            _btnModels.Click += (s, e) => FetchModels();
            _btnTest.Click += (s, e) => TestConnection();
            _btnOk.Click += (s, e) => Save();
            _btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            AcceptButton = _btnOk; CancelButton = _btnCancel;
            UpdateVisibility();
        }

        private ComboBox _cmbMethod;
        private TextBox _txtReqHeaders;
        private Panel _pnlExtraBody, _pnlUserPrompt;

        private Panel AddRow(TableLayoutPanel tbl, string label, Control ctl)
        {
            var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 5, 0, 0) };
            var row = tbl.RowCount; tbl.RowCount++;
            tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tbl.Controls.Add(l, 0, row);
            tbl.Controls.Add(ctl, 1, row);
            var p = ctl as Panel;
            return p;
        }

        private string CurrentType { get { return ProviderTypes.All[Math.Max(0, _cmbType.SelectedIndex)]; } }

        private void UpdateVisibility()
        {
            var t = CurrentType;
            bool isOpenAi = t == ProviderTypes.OpenAiCompatible;
            bool isClaude = t == ProviderTypes.Anthropic;
            bool isLlm = ProviderTypes.IsLlm(t);
            bool isDeepL = t == ProviderTypes.DeepL;
            bool isBaidu = t == ProviderTypes.Baidu;
            bool isCustom = t == ProviderTypes.CustomTemplate;
            bool isFree = ProviderTypes.IsFree(t);

            _pnlOpenAi.Visible = isOpenAi;
            _pnlPath.Visible = isOpenAi;
            _pnlExtraBody.Visible = isOpenAi;
            _pnlDeepL.Visible = isDeepL;
            _pnlBaidu.Visible = isBaidu;
            _pnlCustom.Visible = isCustom;
            if (_rowCustom != null) _rowCustom.Visible = isCustom;
            _txtSystemPrompt.Enabled = isLlm || isCustom;
            _txtUserPrompt.Enabled = isLlm;
            _pnlUserPrompt.Visible = isLlm;
            _btnModels.Visible = isLlm;
            _txtLangMap.Visible = isLlm;
            _numTemp.Visible = isLlm;
            _txtHeaders.Visible = !isFree;
            _txtUrl.Enabled = !isFree;
            _txtKey.Enabled = !isFree;
            _txtUrl.BackColor = isFree ? SystemColors.Control : SystemColors.Window;
            _txtKey.BackColor = isFree ? SystemColors.Control : SystemColors.Window;

            switch (t)
            {
                case ProviderTypes.OpenAiCompatible:
                    _lblTypeHint.Text = "OpenAI 兼容接口；填写 BaseUrl、API Key 和模型名。";
                    if (string.IsNullOrWhiteSpace(_txtUrl.Text)) _txtUrl.Text = "https://api.deepseek.com";
                    if (string.IsNullOrWhiteSpace(_txtModel.Text)) _txtModel.Text = "deepseek-chat";
                    break;
                case ProviderTypes.Anthropic:
                    _lblTypeHint.Text = "Claude Messages API；填写 BaseUrl、API Key 和模型名。";
                    if (string.IsNullOrWhiteSpace(_txtUrl.Text)) _txtUrl.Text = "https://api.anthropic.com";
                    break;
                case ProviderTypes.DeepL:
                    _lblTypeHint.Text = "DeepL API v2；填写地址和 API Key。";
                    break;
                case ProviderTypes.GoogleCloud:
                    _lblTypeHint.Text = "Google Cloud Translation；填写 API 地址和 API Key。";
                    break;
                case ProviderTypes.Baidu:
                    _lblTypeHint.Text = "百度翻译；填写 AppId 和 API Key。";
                    break;
                case ProviderTypes.LibreTranslate:
                    _lblTypeHint.Text = "LibreTranslate 自建接口；Key 可留空。";
                    break;
                case ProviderTypes.CustomTemplate:
                    _lblTypeHint.Text = "自定义 HTTP 模板；填写请求体和响应字段路径。";
                    break;
                case ProviderTypes.GoogleFree:
                    _lblTypeHint.Text = "Google 免费接口；无需 Key，可能偶尔限流。";
                    _txtUrl.Text = ""; _txtKey.Text = "";
                    break;
                case ProviderTypes.MyMemoryFree:
                    _lblTypeHint.Text = "MyMemory 免费接口；无需 Key，适合小批量。";
                    _txtUrl.Text = ""; _txtKey.Text = "";
                    break;
                case ProviderTypes.BingFree:
                    _lblTypeHint.Text = "Bing 免费接口；无需 Key，可能受网页风控影响。";
                    _txtUrl.Text = ""; _txtKey.Text = "";
                    break;
            }
        }

        private ServiceConfig ReadForm()
        {
            var s = _cfg.Clone();
            s.Type = CurrentType;
            s.Name = _txtName.Text.Trim();
            s.BaseUrl = _txtUrl.Text.Trim();
            s.ApiKey = _txtKey.Text.Trim();
            s.Model = string.IsNullOrWhiteSpace(_txtModel.Text) ? _cfg.Model : _txtModel.Text.Trim();
            s.ApiPath = _txtPath.Text.Trim();
            s.ExtraHeaders = _txtHeaders.Text;
            s.ExtraBody = _txtExtraBody.Text.Trim();
            s.SystemPrompt = _txtSystemPrompt.Text;
            s.UserPrompt = _txtUserPrompt.Text;
            s.LanguageMapJson = _txtLangMap.Text.Trim();
            s.AppId = _txtAppId.Text.Trim();
            s.Temperature = (double)_numTemp.Value;
            s.TimeoutSeconds = (int)_numTimeout.Value;
            s.DeepLFree = _rdoFree.Checked;
            s.HttpMethod = _cmbMethod.SelectedItem != null ? _cmbMethod.SelectedItem.ToString() : "POST";
            s.RequestHeaders = _txtReqHeaders.Text;
            s.RequestBody = _txtBody.Text;
            s.ResponsePath = _txtRespPath.Text.Trim();
            s.Enabled = _chkEnabled.Checked;
            return s;
        }

        private void FetchModels()
        {
            try
            {
                var cfg = ReadForm();
                if (string.IsNullOrWhiteSpace(cfg.BaseUrl)) { _lblStatus.Text = "请先填写 API 地址"; return; }
                _btnModels.Enabled = false; _lblStatus.Text = "正在获取模型列表…";
                var ctx = new System.Threading.SynchronizationContext();
                Task.Run(() =>
                {
                    try
                    {
                        var settings = PluginState.Settings ?? AppSettings.CreateDefault();
                        var client = ClientFactory.Create(cfg, settings);
                        var models = client.ListModels();
                        Invoke(new Action(() =>
                        {
                            _btnModels.Enabled = true;
                            if (models == null || models.Count == 0)
                            {
                                _lblStatus.Text = "该服务没有返回模型列表，请手动填写模型名。";
                                return;
                            }
                            using (var f = new ModelListForm(models, _txtModel.Text.Trim()))
                            {
                                if (f.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(f.SelectedModel))
                                {
                                    _txtModel.Text = f.SelectedModel;
                                    _lblStatus.Text = "已选择模型：" + f.SelectedModel;
                                }
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        Invoke(new Action(() => { _btnModels.Enabled = true; _lblStatus.Text = "获取失败：" + ex.Message; _lblStatus.ForeColor = Color.Firebrick; }));
                    }
                });
            }
            catch (Exception ex) { _lblStatus.Text = "获取失败：" + ex.Message; }
        }

        private void TestConnection()
        {
            try
            {
                var cfg = ReadForm();
                var settings = PluginState.Settings ?? AppSettings.CreateDefault();
                var tempSettings = new AppSettings
                {
                    TargetLanguage = settings.TargetLanguage, SourceLanguage = settings.SourceLanguage,
                    Glossary = settings.Glossary, PromptTemplate = settings.PromptTemplate, SendGlossaryToLlm = false,
                    SkipChinese = settings.SkipChinese, SkipNumeric = settings.SkipNumeric
                };
                _btnTest.Enabled = false; _lblStatus.ForeColor = Color.DimGray; _lblStatus.Text = "正在测试连接…";
                Task.Run(() =>
                {
                    try
                    {
                        var client = ClientFactory.Create(cfg, tempSettings);
                        var r = client.TestConnection();
                        Invoke(new Action(() => { _btnTest.Enabled = true; _lblStatus.ForeColor = Color.SeaGreen; _lblStatus.Text = "连接成功，返回：" + Short(r, 90); }));
                    }
                    catch (Exception ex)
                    {
                        Invoke(new Action(() => { _btnTest.Enabled = true; _lblStatus.ForeColor = Color.Firebrick; _lblStatus.Text = "连接失败：" + Short(ex.Message, 140); }));
                    }
                });
            }
            catch (Exception ex) { _btnTest.Enabled = true; _lblStatus.Text = ex.Message; }
        }

        private static string Short(string s, int n) { if (s == null) return ""; s = s.Replace("\r", " ").Replace("\n", " "); return s.Length > n ? s.Substring(0, n) + "..." : s; }

        private void Save()
        {
            var cfg = ReadForm();
            if (string.IsNullOrWhiteSpace(cfg.Name)) { MessageBox.Show(this, "请填写服务名称", "提示"); return; }
            bool free = cfg.Type == ProviderTypes.GoogleFree || cfg.Type == ProviderTypes.MyMemoryFree || cfg.Type == ProviderTypes.BingFree;
            if (!free && string.IsNullOrWhiteSpace(cfg.BaseUrl)) { MessageBox.Show(this, "请填写 API 地址", "提示"); return; }
            if (cfg.Type == ProviderTypes.OpenAiCompatible || cfg.Type == ProviderTypes.Anthropic)
            {
                if (string.IsNullOrWhiteSpace(cfg.Model)) { MessageBox.Show(this, "请填写或获取模型名", "提示"); return; }
            }
            if (cfg.Type == ProviderTypes.CustomTemplate && string.IsNullOrWhiteSpace(cfg.RequestBody) && cfg.HttpMethod == "POST") { MessageBox.Show(this, "自定义模板请填写请求体模板", "提示"); return; }
            Result = cfg;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
    #endregion

    #region 术语表导入
    public class GlossaryForm : Form
    {
        private readonly AppSettings _settings;
        private DataGridView _grid;
        public GlossaryForm(AppSettings settings)
        {
            _settings = settings;
            Text = "术语表"; Width = 640; Height = 520;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersWidth = 30, BackgroundColor = SystemColors.Window,
            };
            _grid.Columns.Add("Source", "原文（英文等）");
            _grid.Columns.Add("Target", "译文（中文）");
            foreach (var e in settings.Glossary ?? new List<DictionaryEntry>()) _grid.Rows.Add(e.Source, e.Target);
            Controls.Add(_grid);
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46 };
            var btnImport = new Button { Text = "从 CSV/TSV 导入", Width = 130, Height = 30, Left = 10, Top = 8 };
            var btnCsv = new Button { Text = "从 CSV/TSV 导出", Width = 130, Height = 30, Left = 150, Top = 8 };
            var btnOk = new Button { Text = "保存", Width = 80, Height = 30, Left = 300, Top = 8, DialogResult = DialogResult.OK };
            var btnCancel = new Button { Text = "取消", Width = 80, Height = 30, Left = 390, Top = 8, DialogResult = DialogResult.Cancel };
            bottom.Controls.AddRange(new Control[] { btnImport, btnCsv, btnOk, btnCancel });
            Controls.Add(bottom);
            btnImport.Click += (s, e) => ImportCsv();
            btnCsv.Click += (s, e) => ExportCsv();
            AcceptButton = btnOk; CancelButton = btnCancel;
            FormClosing += (s, e) =>
            {
                if (DialogResult != DialogResult.OK) return;
                var list = new List<DictionaryEntry>();
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    var src = Convert.ToString(row.Cells[0].Value ?? "").Trim();
                    var dst = Convert.ToString(row.Cells[1].Value ?? "").Trim();
                    if (src.Length == 0) continue;
                    list.Add(new DictionaryEntry { Source = src, Target = dst });
                }
                settings.Glossary = list;
            };
        }

        private void ImportCsv()
        {
            using (var ofd = new OpenFileDialog { Filter = "文本表格 (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt" })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var lines = File.ReadAllLines(ofd.FileName, Encoding.UTF8);
                    int added = 0;
                    foreach (var raw in lines)
                    {
                        var line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        var parts = line.Split(new[] { '\t', ',' }, 2);
                        if (parts.Length < 2) continue;
                        if (parts[0].Trim().Equals("Source", StringComparison.OrdinalIgnoreCase)) continue;
                        _grid.Rows.Add(CleanCsv(parts[0]), CleanCsv(parts[1]));
                        added++;
                    }
                    MessageBox.Show(this, "已导入 " + added + " 条术语", "提示");
                }
                catch (Exception ex) { MessageBox.Show(this, "导入失败：" + ex.Message, "提示"); }
            }
        }

        private static string CleanCsv(string s)
        {
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') s = s.Substring(1, s.Length - 2).Replace("\"\"", "\"");
            return s;
        }

        private void ExportCsv()
        {
            using (var sfd = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "术语表.csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Source,Target");
                    foreach (DataGridViewRow row in _grid.Rows)
                    {
                        var src = Convert.ToString(row.Cells[0].Value ?? "").Trim();
                        var dst = Convert.ToString(row.Cells[1].Value ?? "").Trim();
                        if (src.Length == 0) continue;
                        sb.AppendLine(CsvField(src) + "," + CsvField(dst));
                    }
                    File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                    MessageBox.Show(this, "已导出", "提示");
                }
                catch (Exception ex) { MessageBox.Show(this, "导出失败：" + ex.Message, "提示"); }
            }
        }

        private static string CsvField(string s)
        {
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
    #endregion
    #region 高级设置窗体
    public class AdvancedSettingsForm : Form
    {
        private readonly AppSettings _s;
        private NumericUpDown _numBatch, _numChars, _numConc, _numRetry, _numShort, _numOverlayFactor;
        private CheckBox _chkChinese, _chkNumeric, _chkCache, _chkGlossaryLlm, _chkMText, _chkDim, _chkLeader, _chkWidth, _chkLayer, _chkKeep;
        private TextBox _txtPrompt, _txtLayer;

        public AdvancedSettingsForm(AppSettings s)
        {
            _s = s;
            Text = "高级设置";
            Width = 700; Height = 650;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            MinimizeBox = false; MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;

            var p = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
            int y = 10;

            Label L(string t, int yy) { var l = new Label { Text = t, Location = new Point(14, yy + 4), AutoSize = true }; p.Controls.Add(l); return l; }
            NumericUpDown N(decimal v, decimal min, decimal max, int yy) { var n = new NumericUpDown { Location = new Point(320, yy), Width = 90, Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, v)) }; p.Controls.Add(n); return n; }
            CheckBox C(string t, bool v, int yy) { var c = new CheckBox { Text = t, Location = new Point(320, yy), AutoSize = true, Checked = v }; p.Controls.Add(c); return c; }

            L("批量条数（每次请求最多几条）", y); _numBatch = N(s.BatchSize, 1, 200, y); y += 34;
            L("批量最大字符数", y); _numChars = N(s.BatchMaxChars, 200, 100000, y); y += 34;
            L("并发请求数", y); _numConc = N(s.Concurrency, 1, 16, y); y += 34;
            L("失败重试次数", y); _numRetry = N(s.MaxRetries, 0, 10, y); y += 34;
            L("短文本阈值（≤此长度的单行参与批量）", y); _numShort = N(s.ShortTextLength, 10, 500, y); y += 34;

            L("过滤与范围", y); _chkChinese = C("跳过已含中文的文字", s.SkipChinese, y); y += 28;
            L("", y); _chkNumeric = C("跳过纯数字/符号", s.SkipNumeric, y); y += 28;
            L("", y); _chkMText = C("翻译多行文字 MTEXT", s.TranslateMText, y); y += 28;
            L("", y); _chkDim = C("翻译标注覆盖文字（生成方式）", s.TranslateDimensionText, y); y += 28;
            L("", y); _chkLeader = C("翻译多重引线文字", s.TranslateLeaderText, y); y += 28;

            L("缓存与术语", y); _chkCache = C("启用译文缓存（相同原文不重复请求）", s.UseCache, y); y += 28;
            L("", y); _chkGlossaryLlm = C("把术语表随请求发给大模型", s.SendGlossaryToLlm, y); y += 28;

            L("回填方式", y); _chkKeep = C("保留原文（在同一文字对象中追加译文，不替换原文）", s.KeepOriginal, y); y += 28;
            L("", y); _chkWidth = C("单行文字译文较长时缩小宽度因子", s.ApplyWidthAdjustEnabled, y); y += 28;
            L("", y); _chkLayer = C("回填后移动到图层：", !string.IsNullOrEmpty(s.TranslatedLayerName), y);
            _txtLayer = new TextBox { Location = new Point(490, y), Width = 160, Text = s.TranslatedLayerName ?? "" };
            p.Controls.Add(_txtLayer); y += 30;
            L("天正叠加译文偏移（字高倍数）", y); _numOverlayFactor = N((decimal)s.TianzhengOverlayOffsetFactor, 0.5M, 10M, y); y += 34;

            L("大模型系统提示词（支持 $source $target $content）", y); y += 24;
            _txtPrompt = new TextBox { Location = new Point(14, y), Size = new Size(640, 100), Multiline = true, ScrollBars = ScrollBars.Vertical, Text = s.PromptTemplate ?? "" };
            p.Controls.Add(_txtPrompt); y += 108;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46 };
            var ok = new Button { Text = "保存", Width = 90, Height = 30, Left = 500, Top = 8, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Width = 90, Height = 30, Left = 600, Top = 8, DialogResult = DialogResult.Cancel };
            bottom.Controls.AddRange(new Control[] { ok, cancel });
            Controls.Add(p);
            Controls.Add(bottom);
            AcceptButton = ok; CancelButton = cancel;

            ok.Click += (e, a) =>
            {
                s.BatchSize = (int)_numBatch.Value; s.BatchMaxChars = (int)_numChars.Value; s.Concurrency = (int)_numConc.Value;
                s.MaxRetries = (int)_numRetry.Value; s.ShortTextLength = (int)_numShort.Value;
                s.SkipChinese = _chkChinese.Checked; s.SkipNumeric = _chkNumeric.Checked; s.TranslateMText = _chkMText.Checked;
                s.TranslateDimensionText = _chkDim.Checked; s.TranslateLeaderText = _chkLeader.Checked;
                s.UseCache = _chkCache.Checked; s.SendGlossaryToLlm = _chkGlossaryLlm.Checked;
                s.ApplyWidthAdjustEnabled = _chkWidth.Checked;
                s.KeepOriginal = _chkKeep.Checked;
                s.TranslatedLayerName = _chkLayer.Checked ? _txtLayer.Text.Trim() : "";
                s.TianzhengOverlayOffsetFactor = (double)_numOverlayFactor.Value;
                s.PromptTemplate = _txtPrompt.Text;
            };
        }
    }
    #endregion
}