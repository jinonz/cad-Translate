using System;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.Runtime;

namespace CadTranslate.Acad
{
    /// <summary>插件加载入口：初始化设置，挂接 Idle 事件创建功能区面板，并在命令行给出提示。</summary>
    public class CadTranslateExtension : IExtensionApplication
    {
        public void Initialize()
        {
            try
            {
                Commands.EnsureInit();
                Application.Idle += OnIdle;
                RibbonBuilder.BuildAsync();
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    doc.Editor.WriteMessage("\n[CadTranslate] 图纸翻译插件已加载：功能区“CAD翻译”；命令 TRANS / TRANSALL / TRANSGUI。");
                }
            }
            catch (System.Exception ex)
            {
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cadtranslate_init.log"), DateTime.Now + " " + ex + "\n"); } catch { }
            }
        }

        public void Terminate()
        {
            try { Application.Idle -= OnIdle; } catch { }
            try { RibbonBuilder.Remove(); } catch { }
        }

        private void OnIdle(object sender, EventArgs e)
        {
            try
            {
                Application.Idle -= OnIdle;
                RibbonBuilder.BuildAsync();
            }
            catch { }
        }
    }
}
