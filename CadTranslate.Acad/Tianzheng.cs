using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadTranslate.Acad
{
    /// <summary>Text plus the exact property from which it was read; no COM object survives the transaction.</summary>
    public sealed class TianzhengTextValue
    {
        public string Text { get; internal set; }
        public string RawText { get; internal set; }
        public string MemberName { get; internal set; }
        public bool Nested { get; internal set; }
        public bool Native { get; internal set; }
    }

    /// <summary>
    /// Read known Tianzheng text properties, or native text exports for exact text classes only.
    /// Unsupported objects are left intact; no explode, entmod, or guessed property writes.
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
            // Never translate numbers, a COM object's ToString(), or an array as annotation text.
            return ReadDispatchObject(wrapped, member) as string;
        }

        public static bool IsNativeTextClass(string dxfName)
        {
            return string.Equals(dxfName, "TCH_TEXT", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(dxfName, "TDBTEXT", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(dxfName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(dxfName, "TDBMTEXT", StringComparison.OrdinalIgnoreCase);
        }

        public static TianzhengTextValue ReadTextMembers(object wrapped, string dxfName)
        {
            if (wrapped == null || !IsTianzhengTextCarrier(dxfName)) return null;
            bool multiline = string.Equals(dxfName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(dxfName, "TDBMTEXT", StringComparison.OrdinalIgnoreCase);
            var members = multiline
                ? new[] { "Contents", "TextString", "Text" }
                : new[] { "Text", "TextString", "DimensionText", "Contents", "AnnotationText", "LabelText" };
            foreach (var member in members)
            {
                var text = ReadDispatchString(wrapped, member);
                if (!string.IsNullOrWhiteSpace(text)) return TextValue(text, member, false);
            }
            var nested = ReadDispatchObject(wrapped, "MText");
            if (nested == null || nested is string || nested is Array) return null;
            foreach (var member in new[] { "Contents", "TextString", "Text" })
            {
                var text = ReadDispatchString(nested, member);
                if (!string.IsNullOrWhiteSpace(text)) return TextValue(text, member, true);
            }
            return null;
        }

        private static TianzhengTextValue TextValue(string text, string member, bool nested)
        {
            string plain = text;
            if (member == "Contents")
            {
                using (var mt = new MText()) { mt.Contents = text; plain = mt.Text; }
            }
            return new TianzhengTextValue { Text = plain, RawText = text, MemberName = member, Nested = nested };
        }

        public static TianzhengTextValue ReadText(Entity entity, string dxfName)
        {
            if (entity == null || !IsTianzhengTextCarrier(dxfName)) return null;
            try
            {
                var value = ReadTextMembers(entity.AcadObject, dxfName);
                if (value != null) return value;
            }
            catch { }
            // A leader/dimension must never be passed to a TDbText native export.
            if (entity is ProxyEntity || !IsNativeTextClass(dxfName)) return null;
            bool multiline = string.Equals(dxfName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(dxfName, "TDBMTEXT", StringComparison.OrdinalIgnoreCase);
            var text = TryNativeText(entity.UnmanagedObject, multiline);
            return string.IsNullOrWhiteSpace(text) ? null : new TianzhengTextValue { Text = text, RawText = text, Native = true };
        }

        public static bool TryWriteTextMembers(object wrapped, string dxfName, TianzhengTextValue value, string translation)
        {
            if (!IsTianzhengTextCarrier(dxfName) || wrapped == null || value == null || value.Native || value.Nested ||
                string.IsNullOrEmpty(value.MemberName)) return false;
            // Only write back to the same direct text member. Read-only and nested containers are skipped.
            if (!string.Equals(ReadDispatchString(wrapped, value.MemberName), value.RawText, StringComparison.Ordinal)) return false;
            string target = value.MemberName == "Contents" ? TranslationExecutor.EscapePlainMText(translation) : translation;
            try
            {
                wrapped.GetType().InvokeMember(value.MemberName,
                    System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase,
                    null, wrapped, new object[] { target });
                return true;
            }
            catch { return false; }
        }

        public static bool TryWriteText(Entity entity, string dxfName, TianzhengTextValue value, string translation)
        {
            if (entity == null || value == null || !IsTianzhengTextCarrier(dxfName)) return false;
            if (!value.Native)
            {
                try { return TryWriteTextMembers(entity.AcadObject, dxfName, value, translation); }
                catch { return false; }
            }
            bool single = string.Equals(dxfName, "TCH_TEXT", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(dxfName, "TDBTEXT", StringComparison.OrdinalIgnoreCase);
            if (!single) return false;
            var current = ReadText(entity, dxfName);
            return current != null && current.Native && current.Text == value.Text &&
                   TryNativeSetText(entity.UnmanagedObject, translation);
        }

        public static bool TryPopulateOverlayGeometry(Entity entity, TextSegment segment)
        {
            if (entity == null || segment == null) return false;
            segment.Layer = entity.Layer;
            try
            {
                object wrapped = entity.AcadObject;
                foreach (string member in new[] { "InsertionPoint", "TextPosition", "Position", "Location" })
                {
                    var coordinates = ReadDispatchObject(wrapped, member);
                    Autodesk.AutoCAD.Geometry.Point3d point;
                    if (coordinates is Autodesk.AutoCAD.Geometry.Point3d) point = (Autodesk.AutoCAD.Geometry.Point3d)coordinates;
                    else
                    {
                        var array = coordinates as Array;
                        if (array == null || array.Rank != 1 || array.Length < 2) continue;
                        int start = array.GetLowerBound(0);
                        point = new Autodesk.AutoCAD.Geometry.Point3d(Convert.ToDouble(array.GetValue(start)),
                            Convert.ToDouble(array.GetValue(start + 1)), array.Length > 2 ? Convert.ToDouble(array.GetValue(start + 2)) : 0);
                    }
                    if (double.IsNaN(point.X) || double.IsInfinity(point.X) || double.IsNaN(point.Y) ||
                        double.IsInfinity(point.Y) || double.IsNaN(point.Z) || double.IsInfinity(point.Z)) continue;
                    segment.InsertX = point.X; segment.InsertY = point.Y; segment.InsertZ = point.Z;
                    foreach (var heightMember in new[] { "Height", "TextHeight" })
                    {
                        var rawHeight = ReadDispatchObject(wrapped, heightMember);
                        if (rawHeight == null) continue;
                        double height = Convert.ToDouble(rawHeight);
                        if (!double.IsNaN(height) && !double.IsInfinity(height) && height > 0) { segment.Height = height; break; }
                    }
                    object rotationValue = ReadDispatchObject(wrapped, "Rotation");
                    double rotation = rotationValue == null ? 0 : Convert.ToDouble(rotationValue);
                    if (!double.IsNaN(rotation) && !double.IsInfinity(rotation)) segment.Rotation = rotation;
                    object widthValue = ReadDispatchObject(wrapped, "WidthFactor");
                    double width = widthValue == null ? 1 : Convert.ToDouble(widthValue);
                    if (!double.IsNaN(width) && !double.IsInfinity(width) && width > 0) segment.WidthFactor = width;
                    return segment.Height > 0;
                }
            }
            catch { }
            return false;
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
