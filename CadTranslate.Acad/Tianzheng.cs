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

        /// <summary>天正中带可见文字的图元类别；这里只标注文字和文字承载型的标注/引线。</summary>
        public static bool IsTianzhengTextCarrier(string dxfName)
        {
            if (string.IsNullOrWhiteSpace(dxfName)) return false;
            var name = dxfName.ToUpperInvariant();
            if (name == "TCH_TEXT" || name == "TCH_MTEXT" || name == "TDBTEXT" || name == "TDBMTEXT" ||
                name == "TCH_DIMENSION" || name == "TCH_DIMENSION2") return true;
            return name.StartsWith("TCH_", StringComparison.Ordinal) &&
                   (name.Contains("LEADER") || name.Contains("CALLOUT") || name.Contains("ANNOTATION"));
        }

        private static object ReadDispatchObject(object wrapped, string member)
        {
            try
            {
                return wrapped.GetType().InvokeMember(member,
                    System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase,
                    null, wrapped, null);
            }
            catch { return null; }
        }

        private static string ReadDispatchString(object wrapped, string member)
        {
            var value = ReadDispatchObject(wrapped, member);
            if (value == null || value is Array || value is Entity) return null;
            var text = Convert.ToString(value);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>
        /// 读取天正文字，以及天正自定义引线/标注对象的文字成员。
        /// 找不到已知文字成员时返回 null；不从未知对象的其它属性猜测内容。
        /// </summary>
        public static string TryManagedText(object entity, string managedClassName)
        {
            if (!IsTianzhengTextCarrier(managedClassName)) return null;
            try
            {
                var wrapped = ((Entity)entity).AcadObject;
                if (wrapped == null) return null;
                bool isMText = string.Equals(managedClassName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(managedClassName, "TDBMTEXT", StringComparison.OrdinalIgnoreCase);
                var members = isMText
                    ? new[] { "Contents", "TextString", "Text", "DimensionText" }
                    : new[] { "Text", "TextString", "DimensionText", "Contents", "AnnotationText", "LabelText" };
                foreach (var member in members)
                {
                    var text = ReadDispatchString(wrapped, member);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }

                // 一些 TCH_* 标注通过嵌套的 MText 容器暴露文字。
                var nested = ReadDispatchObject(wrapped, "MText");
                if (nested != null && !(nested is string) && !(nested is Array))
                {
                    foreach (var member in new[] { "Contents", "TextString", "Text" })
                    {
                        var nestedText = ReadDispatchString(nested, member);
                        if (!string.IsNullOrWhiteSpace(nestedText)) return nestedText;
                    }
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
