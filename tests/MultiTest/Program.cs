using System;
using System.Collections.Generic;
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

    static T Field<T>(MultiModelForm form, string name)
    {
        return (T)typeof(MultiModelForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
    }

    static void Accept(MultiModelForm form)
    {
        typeof(MultiModelForm).GetMethod("AcceptSelected", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, null);
    }

    static bool WaitForResults(DataGridView grid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            bool done = grid.Rows.Count == 2;
            foreach (DataGridViewRow row in grid.Rows)
                if (Convert.ToString(row.Cells[2].Value) != "完成") done = false;
            if (done) return true;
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
            Check("custom-target-language", form.TargetLanguage == "es");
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
        using (var form = new MultiModelForm(settings, services, new List<string> { "CLOSE" }))
        {
            form.Show();
            form.Close();
            Application.DoEvents();
            Check("close-during-request", form.IsDisposed);
        }
        Console.WriteLine("MultiModel failures=" + failures);
        Environment.Exit(failures == 0 ? 0 : 1);
    }
}
