using System;

using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadTranslate.Acad
{
    /// <summary>把“CAD图纸翻译”面板添加到 AutoCAD 功能区（Runtime API，不依赖 CUI 文件）。</summary>
    public static class RibbonBuilder
    {
        private const string TabId = "CadTranslate.Tab";
        private static bool _built;
        private static RibbonTab _tab;
        private static RibbonPanel _panel;

        public static void BuildAsync()
        {
            if (_built) return;
            try
            {
                if (ComponentManager.Ribbon == null)
                {
                    // 功能区可能尚未创建（AutoCAD 极简启动/无界面）；稍后再试
                    var doc = Application.DocumentManager.MdiActiveDocument;
                    if (doc != null) doc.Editor.WriteMessage("\n[CadTranslate] 功能区尚未就绪，请用 TRANSGUI 命令打开窗口。");
                    return;
                }
                Build();
            }
            catch (Exception ex)
            {
                try
                {
                    var doc = Application.DocumentManager.MdiActiveDocument;
                    if (doc != null) doc.Editor.WriteMessage("\n[CadTranslate] 创建功能区面板失败：" + ex.Message + "（可继续用 TRANSGUI 命令）");
                    System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cadtranslate_ribbon.log"), DateTime.Now + " " + ex + "\n");
                }
                catch { }
            }
        }

        public static void Build()
        {
            var ribbon = ComponentManager.Ribbon;
            if (ribbon == null || _built) return;
            var panelSource = new RibbonPanelSource { Title = "CAD 图纸翻译" };
            panelSource.Items.Add(MakeButton("设置 / 服务", "打开 CAD 图纸翻译窗口：添加 API 服务、设置语言、术语表、批量翻译", "TRANSGUI", "T", MakeIcon(System.Drawing.Color.FromArgb(0x1E, 0x88, 0xE5), "译")));
            panelSource.Items.Add(MakeButton("翻译选中", "翻译已选对象，或框选要翻译的对象", "TRANS", "S", MakeIcon(System.Drawing.Color.FromArgb(0x2E, 0x7D, 0x32), "选")));
            panelSource.Items.Add(MakeButton("全文翻译", "慎用：扫描整张图纸，保留原文并按原文字色添加译文；大图可能卡顿", "TRANSFULL", "F", MakeIcon(System.Drawing.Color.FromArgb(0xC6, 0x28, 0x28), "全")));


            var tab = new RibbonTab { Title = "CAD翻译", Id = TabId, IsContextualTab = false };
            _tab = tab;
            _panel = new RibbonPanel { Source = panelSource };
            tab.Panels.Add(_panel);
            try
            {
                var tabs = ribbon.Tabs;
                bool exists = false;
                foreach (RibbonTab t in tabs) { if (t.Id == TabId || t.Title == "CAD翻译") { exists = true; break; } }
                if (!exists) tabs.Add(tab);
            }
            catch { }
            _built = true;
        }

        public static void Remove()
        {
            try
            {
                if (_tab != null && ComponentManager.Ribbon != null)
                {
                    try { ComponentManager.Ribbon.Tabs.Remove(_tab); } catch { }
                }
            }
            catch { }
            _tab = null; _panel = null; _built = false;
        }

        private static RibbonButton MakeButton(string text, string tooltip, string command, string keyTip, ImageSource icon)
        {
            var btn = new RibbonButton
            {
                Text = text,
                ShowText = true,
                ShowImage = true,
                ShowToolTipOnDisabled = true,
                ToolTip = tooltip,
                KeyTip = keyTip,
                Size = RibbonItemSize.Large,
                Orientation = System.Windows.Controls.Orientation.Vertical,
                LargeImage = icon,
                Image = icon,
                CommandHandler = new RelayCommand(() => ExecuteCommand(command)),
            };
            return btn;
        }

        private static void ExecuteCommand(string command)
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                // 直接通过文档命令执行，避免 SendStringToExecute 在模态/非模态窗口间的问题
                doc.SendStringToExecute("_" + command + " ", true, false, false);
            }
            catch (Exception ex)
            {
                try { Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n[CadTranslate] 执行命令失败：" + ex.Message); } catch { }
            }
        }

        private static ImageSource MakeIcon(System.Drawing.Color bg, string glyph)
        {
            try
            {
                // 用 System.Drawing 画一个 32x32 的圆形底 + 文字，再转成 WPF ImageSource
                using (var bmp = new System.Drawing.Bitmap(32, 32))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);
                    using (var brush = new System.Drawing.SolidBrush(bg)) g.FillEllipse(brush, 1, 1, 30, 30);
                    using (var f = new System.Drawing.Font("Microsoft YaHei UI", glyph.Length > 1 ? 9f : 13f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel))
                    using (var sf = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center })
                    using (var white = new System.Drawing.SolidBrush(System.Drawing.Color.White))
                        g.DrawString(glyph, f, white, new System.Drawing.RectangleF(0, 0, 32, 32), sf);
                    var hBitmap = bmp.GetHbitmap();
                    try
                    {
                        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { DeleteObject(hBitmap); }
                }
            }
            catch { return null; }
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>WPF ICommand 包装。</summary>
        private class RelayCommand : ICommand
        {
            private readonly Action _action;
            public RelayCommand(Action action) { _action = action; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) { return true; }
            public void Execute(object parameter) { try { _action(); } catch { } }
        }
    }
}
