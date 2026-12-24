using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    public class PluginState
    {
        public static AppSettings Settings = AppSettings.CreateDefault();
        public static TranslationCache Cache = new TranslationCache();
        public static bool Loaded = true;
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            var failures = new List<string>();
            foreach (var type in ProviderTypes.All)
            {
                try
                {
                    var cfg = new ServiceConfig { Type = type, Name = "test-" + type, BaseUrl = "", ApiKey = "", Model = "", Enabled = true };
                    var form = new CadTranslate.Acad.UI.ServiceEditForm(cfg, true);
                    form.Show();
                    form.Hide();
                    // 逐项切换类型
                    var cmb = (ComboBox)typeof(CadTranslate.Acad.UI.ServiceEditForm).GetField("_cmbType", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                    for (int i = 0; i < cmb.Items.Count; i++)
                    {
                        cmb.SelectedIndex = i;
                        System.Windows.Forms.Application.DoEvents();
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
            Console.WriteLine(failures.Count == 0 ? "ALL OK" : "FAILED: " + string.Join(",", failures));
            Environment.Exit(failures.Count == 0 ? 0 : 1);
        }
    }
}
