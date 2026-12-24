using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using Exception = System.Exception;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    public class PluginState
    {
        public static AppSettings Settings = AppSettings.CreateDefault();
        public static TranslationCache Cache = new TranslationCache();
        public static bool Loaded;
        public static string LastMessage = "";
    }

    public class Commands
    {
        public const string Group = "CadTranslate";

        [CommandMethod(Group, "TRANS", CommandFlags.Session)]
        public static void Trans()
        {
            RunInteractive("select");
        }

        [CommandMethod(Group, "TRANSALL", CommandFlags.Session)]
        public static void TransAll()
        {
            RunInteractive("all");
        }

        [CommandMethod(Group, "TRANSGUI", CommandFlags.Session)]
        public static void TransGui()
        {
            try
            {
                EnsureInit();
                UI.TranslateForm.ShowSingleton(Application.MainWindow.Handle);

            }
            catch (Exception ex)
            {
                Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n打开窗口失败：" + ex.Message);
            }
        }

        [CommandMethod(Group, "TRANSHELP", CommandFlags.Session)]
        public static void Help()
        {
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            ed.WriteMessage("\n=== CAD 图纸翻译插件 ===");
            ed.WriteMessage("\nTRANS      - 选择文字对象翻译并原位回填");
            ed.WriteMessage("\nTRANSALL   - 翻译整个图纸（模型空间、属性、块定义、标注）");
            ed.WriteMessage("\nTRANSGUI   - 打开翻译设置与批量翻译窗口");
            ed.WriteMessage("\nTRANSHELP  - 显示本帮助");
            ed.WriteMessage("\n配置保存在：" + SettingsStore.SettingsPath);
        }

        public static void EnsureInit()
        {
            if (PluginState.Loaded) return;
            PluginState.Loaded = true;
            try
            {
                PluginState.Settings = SettingsStore.LoadSettings();
            }
            catch (Exception ex)
            {
                PluginState.LastMessage = ex.Message;
            }
        }

        private static void RunInteractive(string mode)
        {
            EnsureInit();
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            var settings = PluginState.Settings;

            // 多模型场景优先：即使当前默认服务没有 Key，只要有两个有效服务，也允许选中文本后进入结果选择器。
            if (mode == "select" && settings != null && settings.Services != null)
            {
                var validServices = settings.Services.Where(IsServiceUsable).ToList();
                if (validServices.Count >= 2)
                {
                    var multiSelection = TranslationExecutor.PromptSelection(ed);
                    if (multiSelection == null || multiSelection.Count == 0) { ed.WriteMessage("\n未选择对象，已取消。"); return; }
                    try
                    {
                        var multiIds = ToIds(multiSelection).ToList();
                        var texts = CollectSelectionTexts(doc, multiIds);
                        if (texts.Count > 0)
                        {
                            UI.TranslateForm.OpenMultiModelDialogForSelection(multiIds, texts, validServices, doc);
                            return;
                        }
                        ed.WriteMessage("\n所选对象中没有可翻译文字。");
                        return;
                    }
                    catch (Exception ex) { ed.WriteMessage("\n多模型结果窗口打开失败：" + ex.Message); return; }
                }
            }

            var svc = FindActiveService(settings);
            if (svc == null)
            {
                ed.WriteMessage("\n还没有可用的翻译服务，请先运行 TRANSGUI 添加并选择一个翻译服务（填写 API 地址和密钥）。");
                try
                {
                    UI.TranslateForm.ShowSingleton(Application.MainWindow.Handle);
                }
                catch { }
                return;
            }

            SelectionSet sel = null;
            if (mode == "select")
            {
                sel = TranslationExecutor.PromptSelection(ed);
                if (sel == null || sel.Count == 0)
                {
                    ed.WriteMessage("\n未选择对象，已取消。");
                    return;
                }
            }

            var ctx = new EngineContext
            {
                Settings = settings,
                Service = svc,
                Cache = PluginState.Cache,
                Collect = BuildCollectOptions(settings),
            };
            ctx.Collect.IncludeBlockDefinitions = settings.TranslateBlockDefinitions;
            ctx.Collect.IncludeAttributes = settings.TranslateAttributes;
            ctx.Collect.IncludeMText = settings.TranslateMText;
            ctx.Collect.IncludeDimensionText = settings.TranslateDimensionText;
            ctx.Collect.IncludeLeaderText = settings.TranslateLeaderText;
            ctx.Collect.TianzhengMode = settings.TianzhengMode;
            var exec = new TranslationExecutor(doc, ctx);

            // 按 Esc 取消：翻译期间启用低级键盘钩子
            CancelWatcher.Start(ed);
            try
            {
                ed.WriteMessage("\n[翻译] 正在处理，如要中止可按 Esc …");
                var result = exec.RunFromIds(sel != null ? ToIds(sel) : null, settings, svc, () => CancelWatcher.IsCancelled, msg => ed.WriteMessage("\n  " + msg), null);
                if (result.Cancelled)
                    ed.WriteMessage("\n[翻译] 已取消（已完成的译文会回填）。");
                ed.WriteMessage("\n[翻译] 完成：" + result.Summary());
                foreach (var e in result.Errors.Take(20)) ed.WriteMessage("\n  ! " + e);
                foreach (var w in result.Warnings.Take(10)) ed.WriteMessage("\n  - " + w);
                if (result.Applied > 0)
                {
                    try { doc.SendStringToExecute("_.REGENALL ", true, false, false); } catch { }
                }
                PluginState.LastMessage = result.Summary();
            }
            catch (Exception ex)
            {
                ed.WriteMessage("\n[翻译] 出错：" + ex.Message);
            }
            finally
            {
                CancelWatcher.Stop();
            }
        }

        private static HashSet<ObjectId> ToIds(SelectionSet ss)
        {
            var ids = new HashSet<ObjectId>();
            if (ss == null) return ids;
            foreach (SelectedObject so in ss) ids.Add(so.ObjectId);
            return ids;
        }

        private static List<string> CollectSelectionTexts(Document doc, List<ObjectId> ids)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    Entity ent = null;
                    try { ent = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { }
                    if (ent == null) continue;
                    string text = null;
                    var dt = ent as DBText; if (dt != null) text = dt.TextString;
                    var mt = ent as MText; if (text == null && mt != null) text = mt.Text;
                    var ar = ent as AttributeReference; if (text == null && ar != null) text = ar.TextString;
                    var dm = ent as Dimension; if (text == null && dm != null) text = dm.DimensionText;
                    var ml = ent as MLeader;
                    if (text == null && ml != null) { try { if (ml.MText != null) text = ml.MText.Text; } catch { } }
                    if (!string.IsNullOrWhiteSpace(text) && seen.Add(text)) result.Add(text);
                }
                tr.Commit();
            }
            return result;
        }
        public static ServiceConfig FindActiveService(AppSettings settings)
        {
            if (settings == null || settings.Services == null || settings.Services.Count == 0) return null;
            return settings.Services.FirstOrDefault(s => s.Id == settings.ActiveServiceId && IsServiceUsable(s))
                ?? settings.Services.FirstOrDefault(IsServiceUsable);
        }

        public static bool IsServiceUsable(ServiceConfig svc)
        {
            if (svc == null || !svc.Enabled) return false;
            if (ProviderTypes.IsFree(svc.Type)) return true;
            if (string.IsNullOrWhiteSpace(svc.BaseUrl)) return false;
            if (RequiresKey(svc) && string.IsNullOrWhiteSpace(svc.ApiKey)) return false;
            if (ProviderTypes.IsLlm(svc.Type) && string.IsNullOrWhiteSpace(svc.Model)) return false;
            return true;
        }

        public static bool RequiresKey(ServiceConfig svc)
        {
            if (svc.Type == ProviderTypes.LibreTranslate) return false;
            if (svc.Type == ProviderTypes.CustomTemplate) return false;
            if (ProviderTypes.IsFree(svc.Type)) return false;
            if (svc.Type == ProviderTypes.Baidu) return true;
            if (svc.Type == ProviderTypes.OpenAiCompatible)
            {
                var u = (svc.BaseUrl ?? "").ToLowerInvariant();
                if (u.Contains("localhost") || u.Contains("127.0.0.1")) return false;
            }
            return true;
        }

        public static CollectOptions BuildCollectOptions(AppSettings settings)
        {
            return new CollectOptions
            {
                Settings = settings,
                ModelSpaceOnly = true,
                IncludeBlockDefinitions = settings.TranslateBlockDefinitions,
                IncludeAttributes = settings.TranslateAttributes,
                IncludeMText = settings.TranslateMText,
                IncludeDimensionText = settings.TranslateDimensionText,
                IncludeLeaderText = settings.TranslateLeaderText,
                IncludeTianzheng = true,
                TianzhengMode = settings.TianzhengMode,
                OverlayLayer = settings.TianzhengOverlayLayer,
                OverlayOffsetEnabled = settings.TianzhengOverlayOffsetEnabled,
                OverlayOffsetFactor = settings.TianzhengOverlayOffsetFactor,
                ApplyWidthAdjust = settings.ApplyWidthAdjustEnabled,
            };
        }
    }

    /// <summary>按 Esc 取消当前翻译：翻译前订阅命令取消事件，Esc 被按下时置位。</summary>
    public static class CancelWatcher
    {
        private static volatile bool _cancel;
        private static bool _hooked;
        private static Document _doc;

        public static bool IsCancelled { get { return _cancel; } }

        public static void Start(Editor ed)
        {
            _cancel = false;
            var doc = Application.DocumentManager.MdiActiveDocument;
            _doc = doc;
            if (_hooked) return;
            try
            {
                // 使用系统钩子按键检测：AutoCAD 在翻译期间可能不处理命令事件
                HookKeyboard();
                _hooked = true;
            }
            catch { _hooked = false; }
            if (!_hooked)
            {
                try
                {
                    if (_doc != null) _doc.CommandCancelled += OnDocEvent;
                    _hooked = true;
                }
                catch { }
            }
        }

        public static void Stop()
        {
            try
            {
                UnhookKeyboard();
                if (_hooked && _doc != null) { try { _doc.CommandCancelled -= OnDocEvent; } catch { } }
            }
            catch { }
            _hooked = false;
            _doc = null;
        }

        private static void OnDocEvent(object sender, CommandEventArgs e) { _cancel = true; }

        // ---- 低级键盘钩子：Esc 取消（只在翻译期间启用） ----
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int VK_ESCAPE = 0x1B;
        private static IntPtr _hook = IntPtr.Zero;
        private static LowLevelKeyboardProc _proc;

        private static void HookKeyboard()
        {
            _proc = HookCallback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        }

        private static void UnhookKeyboard()
        {
            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
            _proc = null;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int vk = System.Runtime.InteropServices.Marshal.ReadInt32(lParam);
                if (vk == VK_ESCAPE && ((int)wParam == WM_KEYDOWN || (int)wParam == WM_KEYUP))
                {
                    _cancel = true;
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}

internal static class User32
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
}
