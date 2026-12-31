using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CadTranslate.Core;

namespace CadTranslate.Acad.UI
{
    /// <summary>
    /// 多模型翻译选择窗口：同一段文字用多个模型/服务各翻一遍，结果按模型列出。
    /// 选中一行后可采用当前译文，也可用该服务翻译整个选区。
    /// 顶部可切换原文（多选对象时按条切换），打开窗口即自动开始翻译。
    /// </summary>
    public class MultiModelForm : Form
    {
        private readonly AppSettings _settings;
        private readonly List<ServiceConfig> _services;
        private readonly List<string> _sources;
        private readonly DataGridView _grid;
        private readonly CheckedListBox _svcList;
        private readonly Button _btnApply, _btnApplyAll, _btnClose, _btnRun;
        private readonly CheckBox _chkKeepOriginal;
        private readonly ComboBox _cmbSourcePick;
        private readonly TextBox _txtSource;
        private readonly ComboBox _cmbTarget;
        private readonly List<string> _targetCodes = new List<string> { "zh-CN", "zh-TW", "en", "ja", "ko", "de", "fr", "ru" };
        private readonly Label _lblStatus;

        private bool _suppressSourceChange;
        private bool _applyingAll;
        private CancellationTokenSource _cts;

        /// <summary>用户采用的译文。空表示未采用。</summary>
        public string SelectedTranslation { get; private set; }
        /// <summary>该译文对应的原文（用于回填时匹配对象）。空表示对第 1 条原文。</summary>
        public string SelectedSource { get; private set; }
        public IDictionary<string, string> SelectedTranslations { get; private set; }
        public bool KeepOriginal { get { return _chkKeepOriginal.Checked; } }
        public string TargetLanguage { get { return _cmbTarget.SelectedIndex < 0 ? _settings.TargetLanguage : _targetCodes[_cmbTarget.SelectedIndex]; } }

        public MultiModelForm(AppSettings settings, List<ServiceConfig> services, List<string> sources)
        {
            _settings = settings;
            _services = services ?? new List<ServiceConfig>();
            _sources = (sources ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal).ToList();

            Text = "多模型翻译";
            Width = 960; Height = 640;
            MinimumSize = new Size(680, 460);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            MinimizeBox = false;
            KeyPreview = true;

            // ===== 顶部：原文 + 目标语言（用 TableLayoutPanel，窗口变宽时自适应） =====
            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 168,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(10, 8, 10, 4),
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(top);

            var lineTop = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
            lineTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lineTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            lineTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lineTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lineTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lineTop.Controls.Add(new Label { Text = "原文", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            _cmbSourcePick = new ComboBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList };
            lineTop.Controls.Add(_cmbSourcePick, 1, 0);
            lineTop.Controls.Add(new Label { Text = "目标语言", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(10, 0, 3, 0) }, 2, 0);
            _cmbTarget = new ComboBox { Width = 144, Anchor = AnchorStyles.Left, DropDownStyle = ComboBoxStyle.DropDownList };
            var targetCode = string.IsNullOrEmpty(settings.TargetLanguage) ? "zh-CN" : settings.TargetLanguage;
            var targetName = Languages.NameOf(targetCode);
            int targetIndex = _targetCodes.FindIndex(code => Languages.NameOf(code) == targetName);
            if (targetIndex == -1)
            {
                targetIndex = _targetCodes.Count;
                _targetCodes.Add(targetCode);
            }
            else
            {
                _targetCodes[targetIndex] = targetCode;
            }
            foreach (var code in _targetCodes)
            {
                var name = Languages.NameOf(code);
                _cmbTarget.Items.Add(name == code ? "自定义语言" : name);
            }
            _cmbTarget.SelectedIndex = targetIndex;
            lineTop.Controls.Add(_cmbTarget, 3, 0);
            _btnRun = new Button { Text = "重新翻译", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0), Padding = new Padding(8, 0, 8, 0) };
            lineTop.Controls.Add(_btnRun, 4, 0);
            top.Controls.Add(lineTop, 0, 0);

            _txtSource = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
            top.Controls.Add(_txtSource, 0, 1);

            var keepTip = new ToolTip();
            _chkKeepOriginal = new CheckBox
            {
                Text = "保留原文（" + settings.KeptTranslationLayoutName + "）",
                AutoSize = true, Checked = settings.KeepOriginal, Margin = new Padding(0, 4, 0, 0)
            };
            keepTip.SetToolTip(_chkKeepOriginal, "勾选后按高级设置的同行并列、换行或斜杠方式写回。取消勾选则替换原文。");
            top.Controls.Add(_chkKeepOriginal, 0, 2);

            // ===== 左侧：参与翻译的服务 =====
            var left = new Panel { Dock = DockStyle.Left, Width = 268, Padding = new Padding(10, 4, 4, 4) };
            Controls.Add(left);
            var lsvc = new Label { Text = "参与的模型/服务（可多选）", Dock = DockStyle.Top, Height = 22, ForeColor = Color.FromArgb(40, 60, 90) };
            left.Controls.Add(lsvc);
            _svcList = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
            _svcList.Format += (s, e) =>
            {
                var it = e.ListItem as ServiceItem;
                if (it != null) e.Value = it.Caption;
            };
            foreach (var svc in _services)
            {
                var item = new ServiceItem { Service = svc, Caption = svc.Name + (string.IsNullOrEmpty(svc.Model) ? "" : " · " + svc.Model) };
                _svcList.Items.Add(item, true);
            }
            left.Controls.Add(_svcList);
            _svcList.BringToFront();

            // ===== 右侧：结果 =====
            // 注意：Dock=Fill 的控件必须在 z-order 最前（index 0），否则会把 Top/Left 挤成 0 尺寸
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 4, 10, 4) };
            Controls.Add(right);
            var lres = new Label { Text = _sources.Count > 1 ? "选择一个译文服务，按回车或双击翻译选区全部文字" : "选中译文后按回车采用", Dock = DockStyle.Top, Height = 22, ForeColor = Color.FromArgb(40, 60, 90) };
            right.Controls.Add(lres);
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = true,
                RowHeadersWidth = 28,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                BackgroundColor = SystemColors.Window,
            };
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "模型/服务", FillWeight = 24 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "译文", FillWeight = 62 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "状态", MinimumWidth = 96, FillWeight = 14 });
            _grid.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    await ApplyDefaultAsync();
                }
            };
            _grid.CellDoubleClick += async (s, e) =>
            {
                if (e.RowIndex >= 0) await ApplyDefaultAsync();
            };
            right.Controls.Add(_grid);
            _grid.BringToFront();

            // ===== 底部 =====
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(10, 6, 10, 6) };
            Controls.Add(bottom);
            _btnApply = new Button { Text = "仅采用当前译文", Width = 142, Height = 32, Dock = DockStyle.Right };
            _btnApplyAll = new Button { Text = "翻译选中全部", Width = 150, Height = 32, Dock = DockStyle.Right, Visible = _sources.Count > 1, Enabled = false };
            _btnClose = new Button { Text = "关闭", Width = 90, Height = 32, Dock = DockStyle.Right };
            _lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.DimGray };
            bottom.Controls.Add(_lblStatus);
            bottom.Controls.Add(_btnApplyAll);
            bottom.Controls.Add(_btnApply);
            bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
            bottom.Controls.Add(_btnClose);
            AcceptButton = _sources.Count > 1 ? _btnApplyAll : _btnApply;

            _btnApply.Click += (s, e) => AcceptSelected();
            _btnApplyAll.Click += async (s, e) => await ApplyDefaultAsync();
            _grid.SelectionChanged += (s, e) => UpdateApplyAllButton();
            _grid.CurrentCellChanged += (s, e) => UpdateApplyAllButton();
            _btnClose.Click += (s, e) => Close();
            _btnRun.Click += (s, e) => RunTranslate();
            _cmbSourcePick.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressSourceChange) return;
                if (_cmbSourcePick.SelectedIndex >= 0 && _cmbSourcePick.SelectedIndex < _sources.Count)
                {
                    _txtSource.Text = _sources[_cmbSourcePick.SelectedIndex];
                    RunTranslate();      // 切原文后自动重译
                }
            };

            _cmbTarget.SelectedIndexChanged += (s, e) => RunTranslate();

            // 全局按键：仅结果表格或采用按钮响应回车/空格；Esc 关闭
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { Close(); return; }
            };

            // 填充原文下拉
            _suppressSourceChange = true;
            if (_sources.Count == 0)
            {
                _sources.Add("");
            }
            foreach (var s in _sources)
            {
                var one = s.Replace("\r", " ").Replace("\n", " ");
                _cmbSourcePick.Items.Add(one.Length > 60 ? one.Substring(0, 60) + "…" : one);
            }
            _cmbSourcePick.SelectedIndex = 0;
            _txtSource.Text = _sources[0];
            _suppressSourceChange = false;

            Load += (s, e) =>
            {
                try { Activate(); } catch { }
                // 打开即自动翻译，用户只需挑一个结果
                if (!string.IsNullOrWhiteSpace(_txtSource.Text)) RunTranslate();
            };

            // 修正停靠顺序：Dock=Fill 的面板放到 z-order 首位（最后参与停靠，占满剩余空间）
            try { Controls.SetChildIndex(right, 0); } catch { }
            try { Controls.SetChildIndex(bottom, Controls.Count - 1); } catch { }

            if (_services.Count == 0)
            {
                _btnRun.Enabled = false;
                _lblStatus.Text = "没有可用的翻译服务，请先在主窗口添加。";
            }
        }

        private class ServiceItem
        {
            public ServiceConfig Service;
            public string Caption;
            public override string ToString() { return Caption; }
        }

        private sealed class PreviewResult
        {
            public string Source;
            public string Translation;
            public ServiceConfig Service;
            public string Error;
        }

        private string CurrentSource
        {
            get { return _cmbSourcePick.SelectedIndex < 0 ? null : _sources[_cmbSourcePick.SelectedIndex]; }
        }

        private List<ServiceConfig> CheckedServices()
        {
            var list = new List<ServiceConfig>();
            foreach (var o in _svcList.CheckedItems)
            {
                var it = o as ServiceItem;
                if (it != null) list.Add(it.Service);
            }
            return list;
        }

        /// <summary>并行调用每个勾选的服务翻译当前原文，逐行显示结果。</summary>
        private async void RunTranslate()
        {
            CancelTranslation();
            _grid.Rows.Clear();
            UpdateApplyAllButton();
            _btnRun.Enabled = _services.Count > 0;
            var services = CheckedServices();
            if (services.Count == 0) { _lblStatus.Text = "请至少勾选一个模型/服务。"; return; }
            var text = CurrentSource;
            if (string.IsNullOrWhiteSpace(text)) { _lblStatus.Text = "原文为空。"; return; }
            var source = _settings.SourceLanguage;
            var target = TargetLanguage;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var rows = new Dictionary<ServiceConfig, DataGridViewRow>();
            foreach (var svc in services)
            {
                var label = string.IsNullOrWhiteSpace(svc.Model) ? svc.Name : (svc.Name + " / " + svc.Model);
                var index = _grid.Rows.Add(label, "", "翻译中…");
                rows[svc] = _grid.Rows[index];
            }
            _lblStatus.Text = "正在用 " + services.Count + " 个模型翻译…";

            var pending = services.Select(svc => Task.Run(() =>
            {
                var attempt = new PreviewResult { Source = text, Service = svc };
                try
                {
                    var client = ClientFactory.Create(svc, _settings);
                    var result = client.Translate(text, source, target);
                    attempt.Translation = result == null ? null : result.Trim();
                }
                catch (Exception ex) { attempt.Error = ex.Message; }
                return attempt;
            }, token)).ToList();
            int completed = 0;
            int failures = 0;
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                PreviewResult result;
                try { result = await finished.ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    if (token.IsCancellationRequested) return;
                    throw;
                }
                if (!string.IsNullOrEmpty(result.Error) || string.IsNullOrEmpty(result.Translation) ||
                    IsUntranslated(text, result.Translation, source, target)) failures++;
                completed++;
                bool isFinalResult = pending.Count == 0;
                int completedCount = completed;
                int failureCount = failures;
                DispatchPreviewCompletion(token, () => UpdatePreviewResult(
                    text, source, target, rows, result, failureCount, completedCount, services.Count, isFinalResult));
            }
        }

        private void DispatchPreviewCompletion(CancellationToken token, Action update)
        {
            if (token.IsCancellationRequested || IsDisposed || Disposing) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested || IsDisposed || Disposing) return;
                    try { update(); }
                    catch (Exception ex)
                    {
                        _btnRun.Enabled = true;
                        _lblStatus.Text = "显示译文结果失败。" + ex.Message;
                    }
                }));
            }
            catch (InvalidOperationException)
            {
                if (token.IsCancellationRequested || IsDisposed || Disposing || !IsHandleCreated) return;
                Invoke(new Action(() =>
                {
                    if (token.IsCancellationRequested || IsDisposed || Disposing) return;
                    try { update(); }
                    catch (Exception ex)
                    {
                        _btnRun.Enabled = true;
                        _lblStatus.Text = "显示译文结果失败。" + ex.Message;
                    }
                }));
            }
        }

        private void UpdatePreviewResult(string text, string source, string target,
            Dictionary<ServiceConfig, DataGridViewRow> rows, PreviewResult result,
            int failures, int completed, int total, bool isFinalResult)
        {
            var row = rows[result.Service];
            if (!string.IsNullOrEmpty(result.Error) || string.IsNullOrEmpty(result.Translation))
            {
                row.Cells[1].Value = "";
                row.Cells[2].Value = "失败";
                row.DefaultCellStyle.ForeColor = Color.Firebrick;
                row.Cells[1].ToolTipText = result.Error ?? "服务返回了空译文。";
            }
            else if (IsUntranslated(text, result.Translation, source, target))
            {
                row.Cells[1].Value = result.Translation;
                row.Cells[2].Value = "原文未译";
                row.DefaultCellStyle.ForeColor = Color.Firebrick;
                row.Cells[1].ToolTipText = "服务返回了原文。请重新翻译或选择其他服务的译文。";
            }
            else
            {
                row.Cells[1].Value = result.Translation;
                row.Cells[2].Value = "完成";
                row.Tag = result;
                if (SelectedPreview() == null)
                {
                    _grid.CurrentCell = row.Cells[1];
                    row.Selected = true;
                    _grid.Focus();
                }
            }

            UpdateApplyAllButton();
            if (!isFinalResult)
            {
                _lblStatus.Text = "模型翻译完成 " + completed + " / " + total + "。";
                return;
            }

            var first = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag != null);
            if (first == null)
            {
                _btnApplyAll.Enabled = false;
                _grid.CurrentCell = null;
                _lblStatus.Text = "没有可采用的译文，请查看各行状态中的失败原因。";
                return;
            }
            var status = _sources.Count > 1
                ? "已选 " + _sources.Count + " 条不同原文，可用此服务翻译全部。"
                : "选中译文后按回车或空格采用。";
            _lblStatus.Text = failures == 0 ? status : status + "另有 " + failures + " 个模型失败，悬停失败行查看原因。";
        }

        private static bool IsUntranslated(string text, string translation, string sourceLanguage, string targetLanguage)
        {
            var sourceCode = Languages.GoogleCode(sourceLanguage);
            var targetCode = Languages.GoogleCode(targetLanguage);
            return sourceCode != targetCode && TextFilter.ContainsChinese(text) &&
                !targetCode.StartsWith("zh", StringComparison.Ordinal) && targetCode != "ja" &&
                TranslationEngine.IsSuspectTranslation(text, translation);
        }

        private PreviewResult SelectedPreview()
        {
            var row = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0] : _grid.CurrentRow;
            if (row == null || !string.Equals(Convert.ToString(row.Cells[2].Value), "完成", StringComparison.Ordinal))
                return null;
            var result = row?.Tag as PreviewResult;
            return result != null && !string.IsNullOrWhiteSpace(result.Translation) &&
                string.Equals(Convert.ToString(row.Cells[1].Value), result.Translation, StringComparison.Ordinal) &&
                string.Equals(result.Source, CurrentSource, StringComparison.Ordinal) ? result : null;
        }

        private void UpdateApplyAllButton()
        {
            _btnApplyAll.Enabled = !_applyingAll && _sources.Count > 1 && SelectedPreview() != null;
        }

        private void AcceptSelected()
        {
            if (_applyingAll) return;
            var result = SelectedPreview();
            if (result == null)
            {
                _lblStatus.Text = "请选择状态为「完成」的译文。";
                return;
            }
            SelectedTranslation = result.Translation;
            SelectedSource = result.Source;
            DialogResult = DialogResult.OK;
            Close();
        }

        private Task ApplyDefaultAsync()
        {
            if (_sources.Count > 1) return ApplyAllAsync();
            AcceptSelected();
            return Task.CompletedTask;
        }

        private async Task ApplyAllAsync()
        {
            var preview = SelectedPreview();
            if (_applyingAll || _sources.Count < 2 || preview == null) return;

            CancelTranslation();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var items = _sources.Where(text => text != preview.Source)
                .Select(text => new TranslateItem { Tag = text, Source = text }).ToList();
            var options = new TranslateOptions
            {
                SourceLanguage = _settings.SourceLanguage,
                TargetLanguage = TargetLanguage,
                BatchSize = _settings.BatchSize,
                BatchMaxChars = _settings.BatchMaxChars,
                ShortTextLength = _settings.ShortTextLength,
                Concurrency = ProviderTypes.IsFree(preview.Service.Type) ? 1 : _settings.Concurrency,
                MaxRetries = _settings.MaxRetries,
                UseCache = false,
            };

            SetApplyingAll(true);
            _lblStatus.Text = "正在翻译其余 " + items.Count + " 条原文…";
            try
            {
                await Task.Run(() =>
                {
                    var engine = new TranslationEngine(preview.Service, _settings, options, new TranslationCache(), null);
                    engine.Run(items, token);
                }, token);
                if (token.IsCancellationRequested || IsDisposed || Disposing) return;

                var translations = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { preview.Source, preview.Translation }
                };
                foreach (var item in items)
                {
                    if (item.Error == null && !string.IsNullOrWhiteSpace(item.Translation) &&
                        !IsUntranslated(item.Tag, item.Translation, options.SourceLanguage, options.TargetLanguage) &&
                        !TranslationEngine.IsSuspectTranslation(item.Tag, item.Translation))
                        translations.Add(item.Tag, item.Translation);
                }

                int missing = _sources.Count - translations.Count;
                if (missing > 0)
                {
                    var message = missing + " 条原文未取得可用译文。写回其余 " + translations.Count + " 条吗？";
                    if (MessageBox.Show(this, message, "部分翻译完成", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        _lblStatus.Text = "有 " + missing + " 条原文未取得可用译文。";
                        return;
                    }
                }

                SelectedTranslations = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(translations);
                SelectedSource = preview.Source;
                SelectedTranslation = preview.Translation;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && !IsDisposed && !Disposing)
                    _lblStatus.Text = "翻译失败。" + ex.Message;
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    CancelTranslation();
                    SetApplyingAll(false);
                }
            }
        }

        private void SetApplyingAll(bool applying)
        {
            _applyingAll = applying;
            _cmbSourcePick.Enabled = _cmbTarget.Enabled = _svcList.Enabled = _grid.Enabled =
                _btnRun.Enabled = _btnApply.Enabled = !applying;
            UpdateApplyAllButton();
        }

        private void CancelTranslation()
        {
            if (_cts == null) return;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            _cts.Dispose();
            _cts = null;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CancelTranslation();
            base.OnFormClosed(e);
        }
    }
}
