using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using CadTranslate.Core;
using CadTranslate.Acad.UI;

static class Program
{
    static int failures;
    static void Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) failures++;
    }

    static void SetServices(MultiModelForm form, params ServiceConfig[] services)
    {
        var field = typeof(MultiModelForm).GetField("_services", BindingFlags.NonPublic | BindingFlags.Instance);
        var current = (List<ServiceConfig>)field.GetValue(form);
        current.Clear();
        current.AddRange(services);
        var checkedList = Field<CheckedListBox>(form, "_svcList");
        checkedList.Items.Clear();
        var itemType = typeof(MultiModelForm).GetNestedType("ServiceItem", BindingFlags.NonPublic);
        foreach (var service in services)
        {
            var item = Activator.CreateInstance(itemType, true);
            itemType.GetField("Service").SetValue(item, service);
            itemType.GetField("Caption").SetValue(item, service.Name);
            checkedList.Items.Add(item, true);
        }
    }

    static T Field<T>(MultiModelForm form, string name)
    {
        return (T)typeof(MultiModelForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
    }

    static void Accept(MultiModelForm form)
    {
        typeof(MultiModelForm).GetMethod("AcceptSelected", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, null);
    }

    static bool WaitForResults(DataGridView grid, params string[] statuses)
    {
        if (statuses.Length == 0) statuses = new[] { "完成", "完成" };
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            if (grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Cells[2].Value)).SequenceEqual(statuses)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    static bool WaitForStatus(DataGridView grid, int rowIndex, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            if (rowIndex < grid.Rows.Count &&
                string.Equals(Convert.ToString(grid.Rows[rowIndex].Cells[2].Value), status, StringComparison.Ordinal)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    static bool WaitForAcceptedBatch(MultiModelForm form)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            if (form.IsDisposed || form.SelectedTranslations != null) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        var settings = new AppSettings { TargetLanguage = "es", SourceLanguage = "en" };
        // 相同 Id 不应让两个模型互相覆盖结果行。
        var services = new List<ServiceConfig>
        {
            new ServiceConfig { Id = "same", Name = "Alpha", Type = ProviderTypes.OpenAiCompatible, BaseUrl = "http://127.0.0.1:18080", Model = "mock-chat" },
            new ServiceConfig { Id = "same", Name = "Beta", Type = ProviderTypes.OpenAiCompatible, BaseUrl = "http://127.0.0.1:18080", Model = "mock-chat-pro" }
        };
        using (var form = new MultiModelForm(settings, services, new List<string> { "FIRST", "SECOND", "THIRD" }))
        {
            form.Show();
            var grid = Field<DataGridView>(form, "_grid");
            var picker = Field<ComboBox>(form, "_cmbSourcePick");
            var keep = Field<CheckBox>(form, "_chkKeepOriginal");
            var sourceText = Field<TextBox>(form, "_txtSource");
            Application.DoEvents();
            Check("multimodel-original-choice-visible", keep.Visible && keep.Height <= 40 && keep.Width >= TextRenderer.MeasureText(keep.Text, keep.Font).Width);
            Check("multimodel-current-layout-label", keep.Text.Contains(settings.KeptTranslationLayoutName));
            Check("multimodel-source-text-visible", sourceText.Visible && sourceText.Height >= 50 && picker.Height >= 24);
            Check("saved-target-language-name-and-code", Field<ComboBox>(form, "_cmbTarget").Text == "西班牙语" && form.TargetLanguage == "es");
            Check("source-readonly", Field<TextBox>(form, "_txtSource").ReadOnly);
            // 明确构造待完成行，避免本地接口瞬间完成使测试依赖机器速度。
            grid.CurrentCell = grid.Rows[0].Cells[1];
            grid.Rows[0].Selected = true;
            grid.Rows[0].Cells[1].Value = "";
            grid.Rows[0].Cells[2].Value = "翻译中…";
            grid.Rows[0].Tag = null;
            Accept(form);
            Check("pending-cannot-be-applied", form.SelectedTranslation == null && form.Visible);
            picker.SelectedIndex = 1;
            picker.SelectedIndex = 2;
            Check("switch-results-complete", WaitForResults(grid));
            foreach (DataGridViewRow row in grid.Rows)
                Check("latest-source-only", Convert.ToString(row.Cells[1].Value) == "译[THIRD]");
            picker.SelectedIndex = 0;
            Check("switch-again-complete", WaitForResults(grid));
            grid.CurrentCell = grid.Rows[0].Cells[1];
            grid.Rows[0].Selected = true;
            using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size));
                bitmap.Save("multimodel-layout.png", System.Drawing.Imaging.ImageFormat.Png);
            }
            Accept(form);
            Check("accepted-correct-source", form.SelectedSource == "FIRST" && form.SelectedTranslation == "译[FIRST]" && form.DialogResult == DialogResult.OK);
        }
        using (var form = new MultiModelForm(settings, services, new List<string> { "FIRST", "SECOND", "THIRD" }))
        {
            form.Show();
            var grid = Field<DataGridView>(form, "_grid");
            var applyAll = Field<Button>(form, "_btnApplyAll");
            Check("multimodel-apply-all-waits-for-preview", !applyAll.Enabled);
            Check("multimodel-apply-all-preview-complete", WaitForResults(grid));
            Check("multimodel-apply-all-preview-enabled", applyAll.Enabled);
            grid.CurrentCell = grid.Rows[0].Cells[1];
            grid.Rows[0].Selected = true;
            Check("multimodel-all-is-default-accept-action", form.AcceptButton == applyAll);
            applyAll.PerformClick();
            Check("multimodel-apply-all-completes", WaitForAcceptedBatch(form));
            Check("multimodel-apply-all-keeps-each-source", form.SelectedTranslations != null &&
                form.SelectedTranslations.Count == 3 &&
                form.SelectedTranslations.ContainsKey("FIRST") &&
                form.SelectedTranslations.ContainsKey("SECOND") &&
                form.SelectedTranslations.ContainsKey("THIRD"));
            if (form.SelectedTranslations != null)
                Check("multimodel-apply-all-translates-each-source", form.SelectedTranslations["FIRST"] == "译[FIRST]" &&
                    form.SelectedTranslations["SECOND"] == "译[SECOND]" &&
                    form.SelectedTranslations["THIRD"] == "译[THIRD]");
        }
        settings = new AppSettings { TargetLanguage = "es", SourceLanguage = "en", Concurrency = 3, MaxRetries = 0 };
        using (var form = new MultiModelForm(settings, new List<ServiceConfig>(), new List<string> { "FIRST", "SECOND" }))
        {
            SetServices(form,
                new ServiceConfig { Id = "ok", Name = "Working service", Type = ProviderTypes.OpenAiCompatible, BaseUrl = "http://127.0.0.1:18080", Model = "mock-chat", TimeoutSeconds = 5 },
                new ServiceConfig { Id = "broken", Name = "Failing service", Type = ProviderTypes.OpenAiCompatible, BaseUrl = "http://127.0.0.1:18080", Model = "mock-fail", TimeoutSeconds = 5 });
            form.Show();
            var grid = Field<DataGridView>(form, "_grid");
            var status = Field<Label>(form, "_lblStatus");
            Check("mixed-service-results-settle", WaitForResults(grid, "完成", "失败"));
            Check("mixed-service-failure-is-visible", status.Text.Contains("1 个模型失败") &&
                Convert.ToString(grid.Rows[1].Cells[1].ToolTipText).Contains("intentional mock failure"));
            Check("working-result-remains-selectable-after-failure", grid.Rows[0].Tag != null &&
                Field<Button>(form, "_btnApplyAll").Enabled);
        }
        using (var form = new MultiModelForm(settings, new List<ServiceConfig>(), new List<string> { "FIRST", "SECOND" }))
        {
            SetServices(form,
                new ServiceConfig
                {
                    Id = "fast", Name = "Fast service", Type = ProviderTypes.OpenAiCompatible,
                    BaseUrl = "http://127.0.0.1:18080", Model = "mock-chat", TimeoutSeconds = 5
                },
                new ServiceConfig
                {
                    Id = "slow", Name = "Slow service", Type = ProviderTypes.OpenAiCompatible,
                    BaseUrl = "http://127.0.0.1:18080", Model = "mock-slow", TimeoutSeconds = 5
                });
            form.Show();
            var grid = Field<DataGridView>(form, "_grid");
            Check("fast-preview-appears-while-slow-model-is-pending", WaitForStatus(grid, 0, "完成") &&
                Convert.ToString(grid.Rows[1].Cells[2].Value) == "翻译中…");
            grid.CurrentCell = grid.Rows[0].Cells[1];
            var applyAll = Field<Button>(form, "_btnApplyAll");
            Check("fast-preview-all-button-enables-before-slow-result", applyAll.Enabled);
            applyAll.PerformClick();
            Check("slow-preview-translates-both-sources", WaitForAcceptedBatch(form) &&
                form.SelectedTranslations != null && form.SelectedTranslations.Count == 2 &&
                form.SelectedTranslations["FIRST"] == "译[FIRST]" && form.SelectedTranslations["SECOND"] == "译[SECOND]");
        }
        using (var form = new MultiModelForm(settings, services, new List<string> { "CLOSE" }))
        {
            form.Show();
            form.Close();
            Application.DoEvents();
            Check("close-during-request", form.IsDisposed);
        }
        settings = new AppSettings { SourceLanguage = "auto", TargetLanguage = "zh-CN" };
        const string camera = "带云台的网络摄像机";
        services[0].Model = "mock-echo";
        using (var form = new MultiModelForm(settings, services, new List<string> { camera }))
        {
            form.Show();
            var target = Field<ComboBox>(form, "_cmbTarget");
            var grid = Field<DataGridView>(form, "_grid");
            var run = Field<Button>(form, "_btnRun");
            var list = Field<CheckedListBox>(form, "_svcList");
            var status = Field<Label>(form, "_lblStatus");
            Check("same-language-can-keep-text", WaitForResults(grid));
            Check("target-options-use-full-names", target.Text == "简体中文" && target.Items.Cast<string>().SequenceEqual(
                new[] { "简体中文", "繁体中文", "英语", "日语", "韩语", "德语", "法语", "俄语" }));
            target.SelectedItem = "英语";
            Check("target-switch-detects-untranslated-result", WaitForResults(grid, "原文未译", "完成"));
            Check("target-switch-uses-english", form.TargetLanguage == "en" && Convert.ToString(grid.Rows[1].Cells[1].Value) == "Network camera with pan/tilt");
            Check("select-first-usable-result", grid.CurrentRow == grid.Rows[1] && grid.Rows[1].Selected);
            grid.CurrentCell = grid.Rows[0].Cells[1];
            Accept(form);
            Check("untranslated-result-cannot-be-applied", form.SelectedTranslation == null && form.Visible);
            list.SetItemChecked(1, false);
            run.PerformClick();
            Check("no-usable-results", WaitForResults(grid, "原文未译") && grid.CurrentRow == null && status.Text.Contains("没有可采用"));

            using (var untranslatedBatch = new MultiModelForm(settings, services,
                new List<string> { "带云台的网络摄像机", "另一条中文原文" }))
            {
                var batchGrid = Field<DataGridView>(untranslatedBatch, "_grid");
                var batchButton = Field<Button>(untranslatedBatch, "_btnApplyAll");
                var previewRow = batchGrid.Rows.Add("Mock service", "带云台的网络摄像机", "原文未译");
                batchGrid.Rows[previewRow].Selected = true;
                batchGrid.CurrentCell = batchGrid.Rows[previewRow].Cells[1];
                typeof(MultiModelForm).GetMethod("UpdateApplyAllButton", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(untranslatedBatch, null);
                Check("untranslated-preview-cannot-start-batch", !batchButton.Enabled);
                Check("identical-batch-result-is-excluded", TranslationEngine.IsSuspectTranslation("同语种原文", "同语种原文"));
            }

            using (var largerFont = new System.Drawing.Font(form.Font.FontFamily, 14))
            {
                form.Font = largerFont;
                form.Size = form.MinimumSize;
                Application.DoEvents();
                var label = target.Parent.Controls.OfType<Label>().Single(x => x.Text == "目标语言");
                Check("target-label-fits-at-larger-font", label.Visible && label.Width >= label.PreferredWidth &&
                    label.Height >= label.PreferredHeight && label.Right <= target.Left);
                Check("run-button-fits-at-larger-font", run.Width >= run.PreferredSize.Width &&
                    run.Height >= run.PreferredSize.Height && run.Right <= run.Parent.ClientSize.Width);
                Check("list-and-grid-below-headings", list.Top >= list.Parent.Controls.OfType<Label>().Single().Bottom &&
                    grid.Top >= grid.Parent.Controls.OfType<Label>().Single().Bottom);
            }
        }
        Console.WriteLine("MultiModel failures=" + failures);
        Environment.Exit(failures == 0 ? 0 : 1);
    }
}
