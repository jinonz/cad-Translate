using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    static class Program
    {
        private static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }

        private static void CheckServiceRows(CadTranslate.Acad.UI.ServiceEditForm form)
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var labels = (Dictionary<Control, Label>)form.GetType().GetField("_rowLabels", flags).GetValue(form);
            var tables = (Dictionary<Control, TableLayoutPanel>)form.GetType().GetField("_rowTables", flags).GetValue(form);
            var indexes = (Dictionary<Control, int>)form.GetType().GetField("_rowIndexes", flags).GetValue(form);
            foreach (var pair in labels)
            {
                var control = pair.Key;
                if (!control.Visible) continue;
                var table = tables[control];
                int row = indexes[control];
                int[] heights = table.GetRowHeights();
                int top = table.Padding.Top + heights.Take(row).Sum();
                var rowBounds = new Rectangle(table.Padding.Left, top, table.ClientSize.Width - table.Padding.Horizontal, heights[row]);
                if (heights[row] < 40 || !table.ClientRectangle.Contains(rowBounds) || !rowBounds.Contains(control.Bounds) || !rowBounds.Contains(pair.Value.Bounds))
                    throw new Exception("Service row clipped: " + pair.Value.Text + " row=" + rowBounds + " control=" + control.Bounds + " label=" + pair.Value.Bounds);
                if (pair.Value.Text.Length > 0 && TextRenderer.MeasureText(pair.Value.Text, pair.Value.Font).Width > pair.Value.ClientSize.Width - pair.Value.Padding.Horizontal)
                    throw new Exception("Service label truncated: " + pair.Value.Text);
                foreach (Control child in control.Controls)
                    if (child.Visible && !control.ClientRectangle.Contains(child.Bounds))
                        throw new Exception("Service input clipped: " + pair.Value.Text + " " + child.Bounds);
            }
        }

        private static void CheckVisibleLabelHeights(Control root)
        {
            foreach (var label in Descendants(root).OfType<Label>())
            {
                if (!label.Visible || string.IsNullOrWhiteSpace(label.Text)) continue;
                var measured = TextRenderer.MeasureText(label.Text, label.Font, new Size(Math.Max(1, label.ClientSize.Width), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                if (measured.Height > label.ClientSize.Height + 1)
                    throw new Exception("Label height clipped: " + label.Text + " measured=" + measured.Height + " actual=" + label.ClientSize.Height);
            }
        }

        private static void SaveScreenshot(Form form, string name)
        {
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(name, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            var failures = new List<string>();
            try
            {
                PluginState.Loaded = true;
                PluginState.Settings = new AppSettings();
                using (var fullDrawing = new CadTranslate.Acad.UI.TranslateForm())
                {
                    var fullButton = (Button)typeof(CadTranslate.Acad.UI.TranslateForm)
                        .GetField("_btnFullDrawing", BindingFlags.NonPublic | BindingFlags.Instance)
                        .GetValue(fullDrawing);
                    var warning = (Label)typeof(CadTranslate.Acad.UI.TranslateForm)
                        .GetField("_lblFullDrawingWarning", BindingFlags.NonPublic | BindingFlags.Instance)
                        .GetValue(fullDrawing);
                    if (fullButton.Text != "全文翻译" || fullButton.Enabled == false || warning.ForeColor != Color.Firebrick ||
                        !warning.Text.Contains("慎用") || !warning.Text.Contains("卡顿"))
                        throw new Exception("Full drawing translation warning is missing or is not red");
                    Console.WriteLine("OK full-drawing-warning");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL full-drawing-warning :: " + ex);
                failures.Add("full-drawing-warning");
            }
            foreach (var type in ProviderTypes.All)
            {
                try
                {
                    var cfg = new ServiceConfig { Type = type, Name = "test-" + type, BaseUrl = "", ApiKey = "", Model = "", Enabled = true };
                    var form = new CadTranslate.Acad.UI.ServiceEditForm(cfg, true);
                    form.Show();
                    // 逐项切换类型
                    var cmb = (ComboBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_cmbType", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                    for (int i = 0; i < cmb.Items.Count; i++)
                    {
                        cmb.SelectedIndex = i;
                        System.Windows.Forms.Application.DoEvents();
                        var modelRow = (Panel)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_pnlOpenAi", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                        var labels = (Dictionary<Control, Label>)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_rowLabels", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                        var modelLabel = labels[modelRow];
                        var modelsButton = (Button)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_btnModels", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                        var langMap = (TextBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_txtLangMap", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                        var modelText = (TextBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_txtModel", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                        bool expectLlm = ProviderTypes.IsLlm(ProviderTypes.All[i]);
                        bool expectModels = expectLlm || ProviderTypes.All[i] == ProviderTypes.CustomTemplate;
                        if (modelLabel.Visible != expectModels || modelRow.Visible != expectModels || modelsButton.Visible != expectModels || modelText.Visible != expectModels || langMap.Parent.Visible != expectLlm)
                            throw new Exception("Model controls visibility mismatch for " + ProviderTypes.All[i]);
                        if (expectModels && modelText.Width < 180)
                            throw new Exception("Model input too narrow for " + ProviderTypes.All[i]);
                        CheckServiceRows(form);
                        if (ProviderTypes.All[i] == ProviderTypes.CustomTemplate)
                        {
                            modelText.Text = "manually-entered-model";
                            var modelListUrl = (TextBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_txtModelListUrl", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                            var fetchModels = typeof(CadTranslate.Acad.UI.ServiceEditForm).GetMethod("FetchModels", BindingFlags.NonPublic | BindingFlags.Instance);
                            var modelStatus = (Label)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_lblStatus", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                            modelListUrl.Text = "";
                            fetchModels.Invoke(form, null);
                            if (!modelsButton.Enabled || !modelStatus.Text.Contains("无需获取") || !modelStatus.Text.Contains("请求体模板") || modelStatus.ForeColor != Color.DimGray)
                                throw new Exception("Incomplete custom POST must explain the missing body without treating manual model input as a list error");
                            var requestBody = (TextBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_txtBody", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                            requestBody.Text = "{\"text\":$contentJson,\"model\":\"$model\"}";
                            fetchModels.Invoke(form, null);
                            if (!modelStatus.Text.Contains("无需获取列表") || modelStatus.ForeColor != Color.DimGray)
                                throw new Exception("Manual model input should not require a model-list URL");
                            var readForm = typeof(CadTranslate.Acad.UI.ServiceEditForm).GetMethod("ReadForm", BindingFlags.NonPublic | BindingFlags.Instance);
                            var manual = (ServiceConfig)readForm.Invoke(form, null);
                            if (manual.Model != "manually-entered-model" || !string.IsNullOrEmpty(manual.ModelListUrl))
                                throw new Exception("Manual custom model input was not preserved without a list URL");
                            modelListUrl.Text = "http://127.0.0.1:18080/custom/models";
                            var saved = (ServiceConfig)readForm.Invoke(form, null);
                            if (saved.Model != "manually-entered-model" || saved.ModelListUrl != modelListUrl.Text)
                                throw new Exception("Custom model input was not saved");
                            using (var bitmap = new Bitmap(form.Width, form.Height))
                            {
                                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                                bitmap.Save("service-custom-template.png", System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    form.Close();
                    form.Dispose();
                    Console.WriteLine("OK " + type);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL " + type + " :: " + ex.GetType().Name + " :: " + ex.Message + "\n" + ex.StackTrace);
                    failures.Add(type);
                }
            }
            foreach (var type in new[] { ProviderTypes.CustomTemplate, ProviderTypes.OpenAiCompatible })
            {
                try
                {
                    var cfg = new ServiceConfig
                    {
                        Type = type, Name = "Manual model regression", Model = "mock-chat",
                        BaseUrl = "http://127.0.0.1:18080", ModelListUrl = "",
                        RequestBody = "{\"text\":$contentJson,\"model\":\"$model\"}"
                    };
                    using (var form = new CadTranslate.Acad.UI.ServiceEditForm(cfg, true))
                    {
                        form.Show();
                        Application.DoEvents();
                        ((Button)form.AcceptButton).PerformClick();
                        if (form.DialogResult != DialogResult.OK || form.Result == null || form.Result.Model != "mock-chat" || !string.IsNullOrEmpty(form.Result.ModelListUrl))
                            throw new Exception("Manual model could not be saved without fetching a list");
                    }
                    Console.WriteLine("OK manual-model-save-" + type);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL manual-model-save-" + type + " :: " + ex);
                    failures.Add("manual-model-save-" + type);
                }
            }
            try
            {
                // 使用插件本身的 PluginState，主窗体测试不读取或写入用户设置。
                PluginState.Settings = AppSettings.CreateDefault();
                PluginState.Loaded = true;
                using (var form = new CadTranslate.Acad.UI.TranslateForm())
                {
                    form.Show();
                    Application.DoEvents();
                    var mode = Descendants(form).OfType<ComboBox>().Single(c => c.Name == "TranslationMode");
                    var apply = form.GetType().GetMethod("ApplySettings", BindingFlags.NonPublic | BindingFlags.Instance);
                    var target = (ComboBox)form.GetType().GetField("_cmbTarget", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                    if (target.Text != "简体中文") throw new Exception("Main window did not display the saved target language name");
                    target.SelectedItem = "英语";
                    apply.Invoke(form, null);
                    if (PluginState.Settings.TargetLanguage != "en") throw new Exception("Main window did not apply the English language code");
                    if (mode.Items.Count != 2 || mode.Width > 440 || mode.DropDownHeight > 56 || Descendants(form).Any(c => c.Text == "天正对象处理" || c.Text == "普通文字回填方式" || c.Text == "翻译范围" || c.Text.Contains("翻译整个图纸")))
                        throw new Exception("Duplicate writeback controls remain");
                    foreach (var size in new[] { form.MinimumSize, new Size(1280, 900) })
                    {
                        form.Size = size;
                        Application.DoEvents();
                        if (!mode.Visible || mode.Width < 300 || !mode.Parent.ClientRectangle.Contains(mode.Bounds))
                            throw new Exception("Translation choice clipped at " + size);
                    }
                    foreach (bool keep in new[] { true, false })
                    {
                        mode.SelectedIndex = keep ? 1 : 0;
                        apply.Invoke(form, null);
                        if (PluginState.Settings.KeepOriginal != keep || PluginState.Settings.TianzhengMode != (keep ? "overlay" : "managed"))
                            throw new Exception("Main window did not apply unified selection");
                        using (var advanced = new CadTranslate.Acad.UI.AdvancedSettingsForm(PluginState.Settings))
                        {
                            advanced.Show();
                            Application.DoEvents();
                            if (Descendants(advanced).OfType<CheckBox>().Any(c => c.Text.Contains("保留原文") || c.Text.Contains("追加译文")))
                                throw new Exception("Advanced settings duplicates writeback choice");
                            var offset = (NumericUpDown)advanced.GetType().GetField("_numOverlayFactor", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(advanced);
                            if (offset.Enabled != keep) throw new Exception("Overlay offset enabled for replacement mode");
                            var layout = (ComboBox)advanced.GetType().GetField("_cmbKeepLayout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(advanced);
                            int loadedLayoutIndex = PluginState.Settings.KeptTranslationLayoutName == "同行并列" ? 0 : PluginState.Settings.KeptTranslationLayoutName == "换行" ? 1 : 2;
                            if (layout.Items.Count != 3 || !layout.Enabled || layout.SelectedIndex != loadedLayoutIndex)
                                throw new Exception("Original/translation layout setting did not load");
                            foreach (var size in new[] { advanced.MinimumSize, new Size(900, 760) })
                            {
                                advanced.Size = size;
                                Application.DoEvents();
                                CheckVisibleLabelHeights(advanced);
                            }
                            int layoutIndex = keep ? 0 : 1;
                            layout.SelectedIndex = layoutIndex;
                            if (keep) SaveScreenshot(advanced, "advanced-settings.png");
                            ((Button)advanced.AcceptButton).PerformClick();
                            string expectedLayout = layoutIndex == 0 ? "inline" : "newline";
                            if (PluginState.Settings.KeepOriginal != keep || PluginState.Settings.KeepOriginalLayout != expectedLayout)
                                throw new Exception("Advanced save did not persist writeback/layout settings");
                        }
                    }
                    form.Size = form.MinimumSize;
                    Application.DoEvents();
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                        bitmap.Save("unified-settings.png", System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                Console.WriteLine("OK unified-writeback-ui");
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL unified-writeback-ui :: " + ex);
                failures.Add("unified-writeback-ui");
            }
            Console.WriteLine(failures.Count == 0 ? "ALL OK" : "FAILED: " + string.Join(",", failures));
            Environment.Exit(failures.Count == 0 ? 0 : 1);
        }
    }
}
