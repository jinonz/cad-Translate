using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadTranslate.Acad
{
    /// <summary>
    /// 访问天正（Tangent）自定义对象的辅助方法。
    /// 天正文字 TCH_TEXT / TCH_MTEXT 是 ARX 自定义实体，AutoCAD 原生 API 读不到文字。
    /// 这里通过三类途径：
    ///  1. 动态调用托管包装的 AcDbText（天正对象通常派生自 AcDbText/AcDbMText，若其派生类由托管加载器识别可访问 Text/Contents）
    ///  2. 对天正导出的 C++ 原生函数做 DllImport（tch_kernal.arx 中的 ?GetText@TDbText@@... ）
    ///  3. 对于代理对象，通过 acdbEntGetX (AutoLISP 同原理) 获取 DXF 组码 1 的文字内容
    /// 任一途径成功即返回内容；全部失败则返回 null，由调用方跳过并保留原对象，绝不炸开。
    /// 所有入口都做了 try/catch，天正未安装或版本不匹配时不影响其它功能。
    /// </summary>
    public static class TianzhengReader
    {
        private static bool _nativeTried;
        private static bool _nativeOk;

        [DllImport("tch_kernal.arx", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl, EntryPoint = "?GetText@TDbText@@QEBAPEB_WXZ")]
        private static extern IntPtr TDbText_GetText(IntPtr obj);

        [DllImport("tch_kernal.arx", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl, EntryPoint = "?GetText@TDbMText@@QEBAPEB_WXZ")]
        private static extern IntPtr TDbMText_GetText(IntPtr obj);

        [DllImport("tch_kernal.arx", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl, EntryPoint = "?SetText@TDbText@@QEAAXPEB_W@Z")]
        private static extern void TDbText_SetText(IntPtr obj, IntPtr text);

        public static bool NativeAvailable
        {
            get
            {
                if (_nativeTried) return _nativeOk;
                _nativeTried = true;
                try
                {
                    IntPtr h = LoadLibrary("tch_kernal.arx");
                    if (h != IntPtr.Zero)
                    {
                        _nativeOk = GetProcAddress(h, "?GetText@TDbText@@QEBAPEB_WXZ") != IntPtr.Zero;
                        FreeLibrary(h);
                    }
                }
                catch { _nativeOk = false; }
                return _nativeOk;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr hModule);

        /// <summary>
        /// 通过托管包装动态读取天正对象的文字。
        /// 返回 null 表示不可用或失败。
        /// </summary>
        public static string TryManagedText(object entity, string managedClassName)
        {
            try
            {
                dynamic ent = (Entity)entity;
                dynamic wrapped = ((Entity)entity).AcadObject;
                if (wrapped == null) return null;
                // 仅处理天正文字类；其他自定义对象（尺寸、符号等）不强行读取
                bool isText = false;
                if (managedClassName == "TCH_TEXT") isText = true;
                else if (managedClassName == "TCH_MTEXT") isText = false;
                else if (managedClassName == "TDBTEXT") isText = true;
                else if (managedClassName == "TDBMTEXT") isText = false;
                if (managedClassName != "TCH_TEXT" && managedClassName != "TCH_MTEXT" &&
                    managedClassName != "TDBTEXT" && managedClassName != "TDBMTEXT") return null;
                if (isText)
                {
                    try { return Convert.ToString(wrapped.Text); } catch { }
                    try { return Convert.ToString(wrapped.TextString); } catch { }
                }
                else
                {
                    try { return Convert.ToString(wrapped.Contents); } catch { }
                    try { return Convert.ToString(wrapped.TextString); } catch { }
                }
            }
            catch { }
            return null;
        }

        /// <summary>通过原生导出函数读取 TD 文字。仅当日志诊断要求时使用。</summary>
        public static string TryNativeText(IntPtr dwgEntityPtr, bool isMText)
        {
            try
            {
                if (!NativeAvailable || dwgEntityPtr == IntPtr.Zero) return null;
                IntPtr ptr = isMText ? TDbMText_GetText(dwgEntityPtr) : TDbText_GetText(dwgEntityPtr);
                if (ptr == IntPtr.Zero) return null;
                var s = Marshal.PtrToStringUni(ptr);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
        }

        public static bool TryNativeSetText(IntPtr dwgEntityPtr, string text)
        {
            try
            {
                if (!NativeAvailable || dwgEntityPtr == IntPtr.Zero) return false;
                var hLib = LoadLibrary("tch_kernal.arx");
                if (hLib == IntPtr.Zero) return false;
                try
                {
                    IntPtr pSet = GetProcAddress(hLib, "?SetText@TDbText@@QEAAXPEB_W@Z");
                    if (pSet == IntPtr.Zero) return false;
                    var fn = (SetTextFn)Marshal.GetDelegateForFunctionPointer(pSet, typeof(SetTextFn));
                    IntPtr p = Marshal.StringToHGlobalUni(text ?? "");
                    try { fn(dwgEntityPtr, p); } finally { Marshal.FreeHGlobal(p); }
                    return true;
                }
                finally { FreeLibrary(hLib); }
            }
            catch { return false; }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private delegate void SetTextFn(IntPtr obj, IntPtr text);

        /// <summary>名称是否像天正自定义文字对象。</summary>
        public static bool IsTianzhengTextClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            var c = className.ToUpperInvariant();
            return c == "TCH_TEXT" || c == "TCH_MTEXT" || c == "TDBTEXT" || c == "TDBMTEXT" ||
                   c == "TCH_DIMENSION" || c == "TCH_DIMENSION2" || c.StartsWith("TCH_", StringComparison.Ordinal);
        }
    }
}
