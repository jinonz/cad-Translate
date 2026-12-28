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
        private TextBox _txtName, _txtUrl, _txtKey, _txtModel, _txtModelListUrl, _txtPath, _txtHeaders, _txtExtraBody, _txtSystemPrompt, _txtUserPrompt, _txtLangMap, _txtAppId, _txtBody, _txtRespPath;
        private NumericUpDown _numTemp, _numTimeout;
        private RadioButton _rdoFree, _rdoPro;
        private CheckBox _chkEnabled;
        private Button _btnModels, _btnTest, _btnOk, _btnCancel;
        private readonly ToolTip _toolTip = new ToolTip();
        private Label _lblStatus, _lblTypeHint;
        private Panel _pnlOpenAi, _pnlDeepL, _pnlBaidu, _pnlPath;
        private readonly Dictionary<Control, Label> _rowLabels = new Dictionary<Control, Label>();
        private readonly Dictionary<Control, TableLayoutPanel> _rowTables = new Dictionary<Control, TableLayoutPanel>();
        private readonly Dictionary<Control, int> _rowIndexes = new Dictionary<Control, int>();
        private readonly Dictionary<Control, float> _rowHeights = new Dictionary<Control, float>();
        private List<string> _models = new List<string>();
        private string _lastTypeName = "";

        public ServiceEditForm(ServiceConfig cfg, bool isNew)
        {
            _cfg = cfg != null ? cfg.Clone() : new ServiceConfig();
            if (string.IsNullOrEmpty(_cfg.Name)) _cfg.Name = "新服务";
            Text = isNew ? "添加翻译服务" : "编辑翻译服务";
            Width = 860; Height = 840;
            MinimumSize = new Size(760, 640);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;

            var scrollHost = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var tbl = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoScroll = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), GrowStyle = TableLayoutPanelGrowStyle.AddRows };
            scrollHost.Controls.Add(tbl);
            scrollHost.Resize += (s, e) =>
            {
                tbl.Width = Math.Max(500, scrollHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            };
            Controls.Add(scrollHost);
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // 类型
            AddRow(tbl, "服务类型", _cmbType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill });
            foreach (var t in ProviderTypes.All) _cmbType.Items.Add(ProviderTypes.DisplayName(t));
            _cmbType.SelectedIndex = Math.Max(0, Array.IndexOf(ProviderTypes.All, _cfg.Type));

            // 名称
            var namePanel = new Panel { Dock = DockStyle.Fill, Height = 26 };
            _txtName = new TextBox { Dock = DockStyle.Fill, Text = _cfg.Name };
            namePanel.Controls.Add(_txtName);
            AddRow(tbl, "服务名称*", namePanel);

            _lblTypeHint = new Label { AutoSize = false, Dock = DockStyle.Fill, Height = 26, ForeColor = Color.DimGray, Padding = new Padding(0, 0, 0, 4), AutoEllipsis = true };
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
            var modelPanel = new Panel { Dock = DockStyle.Fill, Height = 36 };
            var modelInputGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            modelInputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            modelInputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
            modelInputGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _txtModel = new TextBox { Dock = DockStyle.Fill, Text = _cfg.Model, MinimumSize = new Size(180, 24), Margin = new Padding(0, 2, 5, 2) };
            _btnModels = new Button { Text = "获取模型列表", Dock = DockStyle.Fill, MinimumSize = new Size(140, 30), Margin = new Padding(1) };
            modelInputGrid.Controls.Add(_txtModel, 0, 0);
            modelInputGrid.Controls.Add(_btnModels, 1, 0);
            modelPanel.Controls.Add(modelInputGrid);
            _pnlOpenAi = AddRow(tbl, "模型*", modelPanel);
            _toolTip.SetToolTip(_txtModel, "可以直接手动输入模型名，也可以点击右侧获取模型列表。");
            _btnModels.Visible = true;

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

            // 自定义字段与普通字段共用主表格，避免嵌套面板隐藏后缩成一行。
            AddRow(tbl, "请求方式", _cmbMethod = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, IntegralHeight = false, Anchor = AnchorStyles.Left });
            _cmbMethod.Items.AddRange(new object[] { "POST", "GET" });
            _cmbMethod.SelectedItem = (_cfg.HttpMethod ?? "POST").ToUpperInvariant() == "GET" ? "GET" : "POST";
            AddRow(tbl, "模型列表 URL", _txtModelListUrl = new TextBox { Dock = DockStyle.Fill, Text = _cfg.ModelListUrl ?? "" });
            _toolTip.SetToolTip(_txtModelListUrl, "可留空。填写返回 data[].id、models[].name 或 items[] 的 HTTP GET 地址；可用 $apiKey 占位符。");
            AddRow(tbl, "请求头模板", _txtReqHeaders = new TextBox { Multiline = true, Height = 72, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = _cfg.RequestHeaders ?? "" });
            _toolTip.SetToolTip(_cmbMethod, "模型列表地址使用 GET；这里选择的是翻译请求方式。");
            AddRow(tbl, "请求体模板", _txtBody = new TextBox { Multiline = true, Height = 112, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f), Text = _cfg.RequestBody ?? "" });
            AddRow(tbl, "响应字段路径", _txtRespPath = new TextBox { Dock = DockStyle.Fill, Text = _cfg.ResponsePath ?? "" });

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
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 64 };
            _lblStatus = new Label { AutoSize = false, Left = 12, Top = 8, Height = 48, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            _btnTest = new Button { Text = "测试连接", Width = 90, Height = 32, Top = 10, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            _btnOk = new Button { Text = "保存", Width = 90, Height = 32, Top = 10, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            _btnCancel = new Button { Text = "取消", Width = 90, Height = 32, Top = 10, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            bottom.Resize += (s, e) =>
            {
                _btnCancel.Left = bottom.ClientSize.Width - 102;
                _btnOk.Left = _btnCancel.Left - 98;
                _btnTest.Left = _btnOk.Left - 98;
                _lblStatus.Width = Math.Max(100, _btnTest.Left - 24);
            };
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
            float height = Math.Max(44, ctl.Height + 18);
            var l = new Label { Text = label, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Padding = new Padding(0, 2, 2, 2) };
            var row = tbl.RowCount; tbl.RowCount++;
            tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            tbl.Controls.Add(l, 0, row);
            tbl.Controls.Add(ctl, 1, row);
            _rowLabels[ctl] = l;
            _rowTables[ctl] = tbl;
            _rowIndexes[ctl] = row;
            // 隐藏后 Dock=Fill 控件会缩小；恢复时不能再用其当前高度推算行高。
            _rowHeights[ctl] = height;
            tbl.PerformLayout();
            return ctl as Panel;
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            base.ScaleControl(factor, specified);
            if (_rowHeights != null)
                foreach (var control in _rowHeights.Keys.ToArray())
                    _rowHeights[control] *= factor.Height;
        }

        private void SetRowVisible(Control control, bool visible)
        {
            if (control == null) return;
            control.Visible = visible;
            Label label;
            TableLayoutPanel table;
            int row;
            if (_rowLabels.TryGetValue(control, out label)) label.Visible = visible;
            if (_rowTables.TryGetValue(control, out table) && _rowIndexes.TryGetValue(control, out row))
            {
                table.RowStyles[row].SizeType = SizeType.Absolute;
                table.RowStyles[row].Height = visible ? _rowHeights[control] : 0;
            }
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

            SetRowVisible(_pnlOpenAi, isLlm || isCustom);
            SetRowVisible(_pnlPath, isOpenAi);
            SetRowVisible(_pnlExtraBody, isOpenAi);
            SetRowVisible(_pnlDeepL, isDeepL);
            SetRowVisible(_pnlBaidu, isBaidu);
            SetRowVisible(_cmbMethod, isCustom);
            SetRowVisible(_txtModelListUrl, isCustom);
            SetRowVisible(_txtReqHeaders, isCustom);
            SetRowVisible(_txtBody, isCustom);
            SetRowVisible(_txtRespPath, isCustom);
            SetRowVisible(_txtHeaders.Parent, !isFree);
            SetRowVisible(_txtLangMap.Parent, isLlm);
            _txtSystemPrompt.Enabled = isLlm || isCustom;
            _txtUserPrompt.Enabled = isLlm;
            SetRowVisible(_pnlUserPrompt, isLlm);
            _btnModels.Visible = isLlm || isCustom;
            SetRowVisible(_numTemp, isLlm);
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
                    _lblTypeHint.Text = "需自行配置请求模板；OpenAI 兼容接口请选“大模型 · OpenAI 兼容”。";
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
            s.Model = _txtModel.Text.Trim();
            s.ModelListUrl = _txtModelListUrl.Text.Trim();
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
                if (cfg.Type == ProviderTypes.CustomTemplate && string.IsNullOrWhiteSpace(cfg.ModelListUrl))
                {
                    _btnModels.Enabled = true;
                    _lblStatus.ForeColor = Color.DimGray;
                    if (string.IsNullOrWhiteSpace(cfg.Model))
                        _lblStatus.Text = "可手动填写模型名；自动获取需填模型列表 URL。";
                    else if (cfg.HttpMethod == "POST" && string.IsNullOrWhiteSpace(cfg.RequestBody))
                        _lblStatus.Text = "模型名已填写，无需获取；自定义 POST 还需请求体模板。";
                    else
                        _lblStatus.Text = "模型名已填写，无需获取列表；补齐其他必填项后保存。";
                    return;
                }
                if (cfg.Type != ProviderTypes.CustomTemplate && string.IsNullOrWhiteSpace(cfg.BaseUrl))
                {
                    _lblStatus.Text = "请先填写 API 地址";
                    return;
                }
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
                            _lblStatus.ForeColor = Color.DimGray;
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
            if (cfg.Type == ProviderTypes.OpenAiCompatible || cfg.Type == ProviderTypes.Anthropic || cfg.Type == ProviderTypes.CustomTemplate)
            {
                if (string.IsNullOrWhiteSpace(cfg.Model)) { MessageBox.Show(this, "请手动填写模型名，或点击“获取模型列表”选择模型。", "提示"); return; }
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
        private ComboBox _cmbKeepLayout;
        private CheckBox _chkChinese, _chkNumeric, _chkCache, _chkGlossaryLlm, _chkMText, _chkDim, _chkLeader, _chkWidth, _chkLayer;
        private TextBox _txtPrompt, _txtLayer;
        private readonly ToolTip _layoutTip = new ToolTip();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _layoutTip.Dispose();
            base.Dispose(disposing);
        }

        public AdvancedSettingsForm(AppSettings s)
        {
            _s = s;
            Text = "高级设置";
            Width = 900; Height = 760;
            MinimumSize = new Size(820, 620);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;
            MinimizeBox = false; MaximizeBox = true;
            FormBorderStyle = FormBorderStyle.Sizable;

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(2), GrowStyle = TableLayoutPanelGrowStyle.AddRows };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            scroll.Controls.Add(grid);
            scroll.Resize += (s2, e2) => grid.Width = Math.Max(520, scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6);

            void Section(string title)
            {
                var label = new Label { Text = title, Dock = DockStyle.Fill, Height = 30, Font = new Font(Font, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
                int row = grid.RowCount++;
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
                grid.Controls.Add(label, 0, row);
                grid.SetColumnSpan(label, 2);
            }
            void Add(string title, Control value, int height = 36)
            {
                int row = grid.RowCount++;
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                var label = new Label { Text = title, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(3, 2, 10, 2) };
                value.Dock = DockStyle.Fill;
                value.Margin = new Padding(3, 3, 6, 3);
                grid.Controls.Add(label, 0, row);
                grid.Controls.Add(value, 1, row);
            }
            NumericUpDown N(decimal v, decimal min, decimal max) { return new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, v)), Width = 120, Anchor = AnchorStyles.Left }; }
            CheckBox C(string t, bool v) { return new CheckBox { Text = t, Checked = v, AutoSize = true, Anchor = AnchorStyles.Left }; }

            Section("批量处理");
            Add("每次请求最多条数", _numBatch = N(s.BatchSize, 1, 200));
            Add("每批最大字符数", _numChars = N(s.BatchMaxChars, 200, 100000));
            Add("并发请求数", _numConc = N(s.Concurrency, 1, 16));
            Add("失败重试次数", _numRetry = N(s.MaxRetries, 0, 10));
            Add("短文本阈值（单行）", _numShort = N(s.ShortTextLength, 10, 500));

            Section("过滤与翻译范围");
            Add("过滤中文", _chkChinese = C("跳过已含中文的文字", s.SkipChinese));
            Add("过滤数字", _chkNumeric = C("跳过纯数字或符号", s.SkipNumeric));
            Add("多行文字", _chkMText = C("翻译多行文字（MTEXT）", s.TranslateMText));
            Add("标注文字", _chkDim = C("翻译标注覆盖文字", s.TranslateDimensionText));
            Add("多重引线", _chkLeader = C("翻译多重引线文字", s.TranslateLeaderText));

            Section("缓存与术语");
            Add("译文缓存", _chkCache = C("启用缓存，重复原文复用译文", s.UseCache));
            Add("术语表", _chkGlossaryLlm = C("将术语表随请求发送给大模型", s.SendGlossaryToLlm));

            Section("普通 CAD 文字排版");
            Add("宽度调整", _chkWidth = C("译文较长时缩小单行文字宽度因子", s.ApplyWidthAdjustEnabled));
            _cmbKeepLayout = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbKeepLayout.Items.AddRange(new object[] { "同行并列", "换行", "斜杠分隔" });
            _cmbKeepLayout.SelectedIndex = s.KeptTranslationLayoutName == "同行并列" ? 0 : s.KeptTranslationLayoutName == "换行" ? 1 : 2;
            _cmbKeepLayout.Enabled = true;
            Add("原文与译文显示方式", _cmbKeepLayout);
            var layerPanel = new Panel { Dock = DockStyle.Fill };
            _chkLayer = new CheckBox { Text = "移动到图层", Checked = !string.IsNullOrEmpty(s.TranslatedLayerName), AutoSize = true, Dock = DockStyle.Left };
            _txtLayer = new TextBox { Text = s.TranslatedLayerName ?? "", Dock = DockStyle.Fill, Enabled = _chkLayer.Checked };
            layerPanel.Controls.Add(_txtLayer); layerPanel.Controls.Add(_chkLayer);
            _chkLayer.CheckedChanged += (s2, e2) => _txtLayer.Enabled = _chkLayer.Checked;
            Add("目标图层", layerPanel);
            _layoutTip.SetToolTip(_cmbKeepLayout, "保留原文时生效：同行并列沿文字方向接排；换行时单行文字会在下方新增译文；斜杠显示为“ / ”。");

            Section("天正译文位置（仅保留原文时）");
            Add("新增译文下移（字高倍数）", _numOverlayFactor = N((decimal)s.TianzhengOverlayOffsetFactor, 0.5M, 10M));
            _numOverlayFactor.Enabled = s.KeepOriginal;

            Section("大模型");
            _txtPrompt = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Text = s.PromptTemplate ?? "", Dock = DockStyle.Fill };
            Add("系统提示词（$source / $target / $content）", _txtPrompt, 130);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48 };
            var ok = new Button { Text = "保存", Width = 90, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Top, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Width = 90, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Top, DialogResult = DialogResult.Cancel };
            bottom.Resize += (s2, e2) => { ok.Left = bottom.ClientSize.Width - 196; ok.Top = 8; cancel.Left = bottom.ClientSize.Width - 98; cancel.Top = 8; };
            ok.Left = bottom.ClientSize.Width - 196; ok.Top = 8; cancel.Left = bottom.ClientSize.Width - 98; cancel.Top = 8;
            bottom.Controls.AddRange(new Control[] { ok, cancel });
            Controls.Add(scroll);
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
                s.KeepOriginalLayout = _cmbKeepLayout.SelectedIndex == 0 ? "inline" : _cmbKeepLayout.SelectedIndex == 1 ? "newline" : "slash";
                s.KeepOriginalSeparator = s.KeptTranslationSeparator;
                s.TranslatedLayerName = _chkLayer.Checked ? _txtLayer.Text.Trim() : "";
                s.TianzhengOverlayOffsetFactor = (double)_numOverlayFactor.Value;
                s.PromptTemplate = _txtPrompt.Text;
            };
        }
    }
    #endregion
}