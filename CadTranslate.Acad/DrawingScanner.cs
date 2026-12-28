using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    public class MTextPlan
    {
        public Dictionary<int, TextCodec.Encoded> Encodings = new Dictionary<int, TextCodec.Encoded>();
        public MTextSplitter.ParsedMText Parsed;
        /// <summary>Parts[partIndex] 对应的段 Id；可翻译位置才有值。</summary>
        public Dictionary<int, int> PartToSegId = new Dictionary<int, int>();
        public Dictionary<int, Dictionary<string, string>> Maps = new Dictionary<int, Dictionary<string, string>>();
    }

    /// <summary>单行文字/TEXT 编码计划。</summary>
    public class SinglePlan
    {
        public TextCodec.Encoded Encoded;
        public Dictionary<string, string> Map;
        public string Original;
    }

    public class CollectOptions
    {

        public bool ModelSpaceOnly = true;
        public bool IncludeBlockDefinitions = true;
        public bool IncludeAttributes = true;
        public bool IncludeMText = true;
        public bool IncludeDimensionText = true;
        public bool IncludeLeaderText = true;
        public bool IncludeTianzheng = true;
        public string OverlayLayer = "0";
        public bool OverlayOffsetEnabled = true;
        public double OverlayOffsetFactor = 1.35;
        public bool ApplyWidthAdjust = true;
        public double WrapRatio = 1.6;
        public double WrapLineSpacing = 0.85;
        public AppSettings Settings;
    }

    public class CollectResult
    {
        public List<TextSegment> Segments = new List<TextSegment>();
        public Dictionary<int, SinglePlan> Singles = new Dictionary<int, SinglePlan>();
        public Dictionary<string, MTextPlan> MTextPlans = new Dictionary<string, MTextPlan>();
        public int EntitiesScanned;
        public int SkippedChinese;
        public int SkippedNumeric;
        public int TianzhengFound;
        public int TianzhengUnreadable;
        public int Errors;
        public List<string> Warnings = new List<string>();
        public List<KeyValuePair<string, int>> ClassCounts = new List<KeyValuePair<string, int>>();
        public int TZExploded;
    }

    public enum TextKind
    {
        None, Text, MText, Attribute, Dimension, MLeader, Leader, BlockRef,
        TianzhengText, TianzhengMText, TianzhengOther
    }

    /// <summary>只读采集：扫描图纸文字并建立回填计划。不修改任何图元。</summary>
    public class DrawingScanner
    {
        private readonly CollectOptions _opt;
        private readonly CollectResult _r;
        private readonly HashSet<string> _mtextGroupSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _nextId = 1;
        private readonly AppSettings _settings;

        public DrawingScanner(CollectOptions opt)
        {
            _opt = opt;
            _r = new CollectResult();
            _settings = opt.Settings ?? AppSettings.CreateDefault();
            // 选项写回 settings，供 TextFilter 等使用（settings 为共享对象，保持其原值，这里仅确保非空）
        }

        private bool ShouldSkipChinese { get; set; }
        private bool ShouldSkipNumeric { get; set; }

        public CollectResult Run(Document doc, HashSet<ObjectId> selection, bool fromSelected)
        {
            var db = doc.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (fromSelected && selection != null)
                {
                    foreach (var id in selection) ScanEntityById(tr, id, false, null);
                }
                else
                {
                    ScanSpace(tr, SymbolUtilityServices.GetBlockModelSpaceId(db), false, null);
                    if (!_opt.ModelSpaceOnly)
                    {
                        try
                        {
                            var layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                            foreach (DBDictionaryEntry e in layoutDict)
                            {
                                var layout = tr.GetObject(e.Value, OpenMode.ForRead) as Layout;
                                if (layout != null && layout.BlockTableRecordId.IsValid && layout.BlockTableRecordId != SymbolUtilityServices.GetBlockModelSpaceId(db))
                                    ScanSpace(tr, layout.BlockTableRecordId, false, null);
                            }
                        }
                        catch { }
                    }
                }
                if (_opt.IncludeBlockDefinitions)
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId btrId in bt)
                    {
                        var btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null || btr.IsLayout) continue;
                        if (btr.IsFromExternalReference || btr.IsFromOverlayReference) continue;
                        if (btr.IsAnonymous) continue;
                        if (btr.Name.StartsWith("*", StringComparison.Ordinal)) continue;
                        // 只处理确实被块参照引用的块定义，避免修改废弃块、动态块匿名副本
                        bool referenced = false;
                        try { referenced = btr.GetBlockReferenceIds(true, false).Count > 0; } catch { referenced = true; }
                        if (!referenced) continue;
                        ScanSpace(tr, btrId, true, btr.Name);
                    }
                }
                tr.Commit();
            }
            _r.ClassCounts = _counts.ToList();
            return _r;
        }

        private static void AppendDbg(string s) { try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ct_blockdbg.txt"), s + "\n"); } catch { } }
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.Ordinal);
        private void Count(string name) { int c; _counts.TryGetValue(name, out c); _counts[name] = c + 1; }

        private void ScanSpace(Transaction tr, ObjectId spaceId, bool inBlock, string blockName)
        {
            BlockTableRecord space;
            try { space = tr.GetObject(spaceId, OpenMode.ForRead) as BlockTableRecord; } catch { return; }
            if (space == null) return;
            foreach (ObjectId id in space)
            {
                if (inBlock && _opt.IncludeAttributes)
                {
                    // 块定义内的 ATTDEF 由块参照属性处理，避免重复
                    try
                    {
                        var at = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                        if (at != null) continue;
                    }
                    catch { }
                }
                ScanEntityById(tr, id, inBlock, blockName);
            }
        }

        private void ScanEntityById(Transaction tr, ObjectId id, bool inBlock, string blockName)
        {
            Entity ent;
            try { ent = tr.GetObject(id, OpenMode.ForRead) as Entity; }
            catch { return; }
            if (ent == null) return;
            _r.EntitiesScanned++;
            try
            {
                var kind = Classify(ent);
                if (kind == TextKind.None) return;
                Count(ent.GetType().Name);

                if (kind == TextKind.Text) { ScanText((DBText)ent, tr, inBlock, blockName); return; }
                if (kind == TextKind.MText) { if (_opt.IncludeMText) ScanMText((MText)ent, tr, inBlock, blockName); return; }
                if (kind == TextKind.Attribute) { if (_opt.IncludeAttributes) ScanAttribute((AttributeReference)ent, tr, inBlock, blockName); return; }
                if (kind == TextKind.Dimension) { if (_opt.IncludeDimensionText) ScanDimension((Dimension)ent, tr, inBlock, blockName); return; }
                if (kind == TextKind.MLeader) { if (_opt.IncludeLeaderText) ScanMLeader((MLeader)ent, tr, inBlock, blockName); return; }
                if (kind == TextKind.Leader) { if (_opt.IncludeLeaderText) ScanLeader((Leader)ent, tr, inBlock, blockName); return; }

                var blockRef = ent as BlockReference;
                if (blockRef != null)
                {
                    if (_opt.IncludeAttributes && !inBlock)
                    {
                        try
                        {
                            if (blockRef.AttributeCollection != null)
                            {
                                foreach (ObjectId aid in blockRef.AttributeCollection)
                                {
                                    var a = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                                    if (a != null)
                                    {
                                        _r.EntitiesScanned++;
                                        ScanAttribute(a, tr, inBlock, blockName);
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    return;
                }
                if (kind == TextKind.TianzhengText || kind == TextKind.TianzhengMText)
                {
                    if (_opt.IncludeTianzheng) ScanTianzheng(ent, tr, inBlock, blockName, kind);
                    return;
                }
                if (kind == TextKind.TianzhengOther && _opt.IncludeTianzheng)
                {
                    _r.TianzhengFound++;
                    if (_r.Warnings.Count < 100)
                        _r.Warnings.Add("检测到天正自定义对象（" + GetDxfName(ent) + "，句柄 " + ent.Handle + "），尚无安全文字读取方式；未读取、未修改。");
                }
            }
            catch (Exception ex)
            {
                _r.Errors++;
                if (_r.Warnings.Count < 100) _r.Warnings.Add("扫描失败（句柄 " + ent.Handle + "）：" + ex.Message);
            }
        }

        private TextKind Classify(Entity ent)
        {
            if (ent is AttributeDefinition) return TextKind.None;
            if (ent is AttributeReference) return TextKind.Attribute;
            if (ent is DBText) return TextKind.Text;
            if (ent is MText) return TextKind.MText;
            if (ent is Dimension) return TextKind.Dimension;
            if (ent is MLeader) return TextKind.MLeader;
            if (ent is Leader) return TextKind.Leader;
            if (ent is BlockReference) return TextKind.BlockRef;
            var cn = ent.GetType().Name;
            if (TianzhengReader.IsTianzhengTextClass(cn) || ent is ProxyEntity)
            {
                var dxf = GetDxfName(ent);
                var tianzhengKind = ClassifyTianzhengDxfName(dxf);
                if (tianzhengKind != TextKind.None) return tianzhengKind;
            }
            return TextKind.None;
        }

        public static TextKind ClassifyTianzhengDxfName(string dxf)
        {
            if (string.Equals(dxf, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dxf, "TDBMTEXT", StringComparison.OrdinalIgnoreCase)) return TextKind.TianzhengMText;
            if (TianzhengReader.IsTianzhengTextCarrier(dxf)) return TextKind.TianzhengText;
            if (dxf != null && dxf.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)) return TextKind.TianzhengOther;
            return TextKind.None;
        }

        private static string GetDxfName(Entity ent)
        {
            var p = ent as ProxyEntity;
            if (p != null)
            {
                try
                {
                    if (!string.IsNullOrEmpty(p.OriginalDxfName)) return p.OriginalDxfName;
                    if (!string.IsNullOrEmpty(p.OriginalClassName)) return p.OriginalClassName;
                }
                catch { }
            }
            try
            {
                var dxf = ent.GetRXClass().DxfName;
                if (!string.IsNullOrEmpty(dxf)) return dxf;
            }
            catch { }
            try
            {
                var cn = ent.GetType().Name;
                if (cn == "TCH_TEXT") return "TCH_TEXT";
                if (cn == "TCH_MTEXT") return "TCH_MTEXT";
                if (cn == "TDBTEXT") return "TDBTEXT";
                if (cn == "TDBMTEXT") return "TDBMTEXT";
            }
            catch { }
            return ent.GetType().Name;
        }

        private bool SkipByFilter(string raw, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(raw)) { reason = "空文本"; return true; }
            if (_opt.Settings.SkipNumeric && TextFilter.IsNumericOrSymbolOnly(raw)) { reason = "仅数字/符号"; _r.SkippedNumeric++; return true; }
            if (_opt.Settings.SkipChinese && TextFilter.ContainsChinese(raw)) { reason = "含中文"; _r.SkippedChinese++; return true; }
            if (!TextFilter.HasTranslatableChars(raw)) { reason = "无可翻译字符"; _r.SkippedNumeric++; return true; }
            return false;
        }

        // ---------- TEXT ----------
        private void ScanText(DBText t, Transaction tr, bool inBlock, string blockName)
        {
            var raw = t.TextString ?? "";
            if (SkipByFilter(raw, out _)) return;
            var enc = TextCodec.Encode(raw);
            if (!TextFilter.HasTranslatableChars(StripPlaceholders(enc.Template))) { _r.SkippedNumeric++; return; }
            Dictionary<string, string> map;
            var protectedText = TextCodec.ToProtected(enc.Template.Trim(), out map);
            if (!TextFilter.HasTranslatableChars(StripPlaceholders(protectedText))) return;
            var seg = BaseSegment(TextKind.Text, t, inBlock, blockName);
            seg.Source = protectedText;
            seg.TargetKind = "text";
            _r.Singles[seg.Id] = new SinglePlan { Encoded = enc, Map = map, Original = raw };
            _r.Segments.Add(seg);
        }

        private void ScanAttribute(AttributeReference a, Transaction tr, bool inBlock, string blockName)
        {
            var raw = a.TextString ?? "";
            if (SkipByFilter(raw, out _)) return;
            var enc = TextCodec.Encode(raw);
            if (!TextFilter.HasTranslatableChars(StripPlaceholders(enc.Template))) { _r.SkippedNumeric++; return; }
            Dictionary<string, string> map;
            var protectedText = TextCodec.ToProtected(enc.Template.Trim(), out map);
            if (!TextFilter.HasTranslatableChars(StripPlaceholders(protectedText))) return;
            var seg = BaseSegment(TextKind.Attribute, a, inBlock, blockName);
            seg.Source = protectedText;
            seg.TargetKind = "attr";
            _r.Singles[seg.Id] = new SinglePlan { Encoded = enc, Map = map, Original = raw };
            _r.Segments.Add(seg);
        }

        // ---------- MTEXT ----------
        private void ScanMText(MText m, Transaction tr, bool inBlock, string blockName)
        {
            var raw = m.Contents ?? "";
            var parsed = MTextSplitter.Parse(raw);
            if (parsed.Segments.Count == 0) return;
            // 需要至少一个可翻译段
            var plan = new MTextPlan { Parsed = parsed };
            bool any = false;
            int partIndex = 0;
            foreach (var s in parsed.Segments)
            {
                if (!s.Translatable)
                {
                    // 物理换行/格式码保留
                    partIndex++;
                    continue;
                }
                var trimmed = s.Text.Trim();
                if (SkipByFilter(trimmed, out _)) { partIndex++; continue; }
                var enc = TextCodec.Encode(trimmed);
                if (!TextFilter.HasTranslatableChars(StripPlaceholders(enc.Template))) { _r.SkippedNumeric++; partIndex++; continue; }
                Dictionary<string, string> map;
                var protectedText = TextCodec.ToProtected(enc.Template, out map);
                if (!TextFilter.HasTranslatableChars(StripPlaceholders(protectedText))) { partIndex++; continue; }
                var seg = BaseSegment(TextKind.MText, m, inBlock, blockName);
                seg.Source = protectedText;
                seg.TargetKind = "mtext";
                seg.IsMText = true;
                seg.MTextRaw = raw;
                seg.MTextPadding = parsed.Padding;
                plan.Encodings[seg.Id] = enc;
                plan.PartToSegId[partIndex] = seg.Id;
                plan.Maps[seg.Id] = map;
                _r.Segments.Add(seg);
                any = true;
                partIndex++;
            }
            if (!any) return;
            _r.MTextPlans[m.Handle.ToString()] = plan;
        }

        // ---------- DIMENSION ----------
        private void ScanDimension(Dimension d, Transaction tr, bool inBlock, string blockName)
        {
            string text;
            try { text = d.DimensionText ?? ""; } catch { return; }
            if (string.IsNullOrWhiteSpace(text)) return; // 使用测量值
            if (text.Contains("<>")) return; // 含测量值的覆盖，留空不破坏
            var trimmed = text.TrimStart('\\');
            var pm = Regex.Match(trimmed, @"^A\d;");
            if (pm.Success) trimmed = trimmed.Substring(pm.Length);
            if (SkipByFilter(trimmed, out _)) return;
            var enc = TextCodec.Encode(trimmed);
            if (!TextFilter.HasTranslatableChars(StripPlaceholders(enc.Template))) return;
            Dictionary<string, string> map;
            var protectedText = TextCodec.ToProtected(enc.Template.Trim(), out map);
            var seg = BaseSegment(TextKind.Dimension, d, inBlock, blockName);
            seg.Source = protectedText;
            seg.TargetKind = "dim";
            _r.Singles[seg.Id] = new SinglePlan { Encoded = enc, Map = map, Original = trimmed };
            _r.Segments.Add(seg);
        }

        // ---------- MLEADER ----------
        private void ScanMLeader(MLeader ml, Transaction tr, bool inBlock, string blockName)
        {
            try
            {
                if (ml.ContentType == ContentType.MTextContent)
                {
                    var mt = ml.MText;
                    if (mt == null) return;
                    var raw = mt.Contents ?? "";
                    var parsed = MTextSplitter.Parse(raw);
                    if (parsed.Segments.Count == 0) return;
                    var plan = new MTextPlan { Parsed = parsed };
                    bool any = false;
                    int partIndex = 0;
                    foreach (var s in parsed.Segments)
                    {
                        if (!s.Translatable) { partIndex++; continue; }
                        var trimmed = s.Text.Trim();
                        if (SkipByFilter(trimmed, out _)) { partIndex++; continue; }
                        var enc = TextCodec.Encode(trimmed);
                        if (!TextFilter.HasTranslatableChars(StripPlaceholders(enc.Template))) { partIndex++; continue; }
                        Dictionary<string, string> map;
                        var protectedText = TextCodec.ToProtected(enc.Template, out map);
                        if (!TextFilter.HasTranslatableChars(StripPlaceholders(protectedText))) { partIndex++; continue; }
                        var seg = BaseSegment(TextKind.MLeader, ml, inBlock, blockName);
                        seg.Source = protectedText;
                        seg.TargetKind = "mleader";
                        seg.IsMText = true;
                        seg.MTextRaw = raw;
                        seg.MTextPadding = parsed.Padding;
                        plan.Encodings[seg.Id] = enc;
                        plan.PartToSegId[partIndex] = seg.Id;
                        plan.Maps[seg.Id] = map;
                        _r.Segments.Add(seg);
                        any = true;
                        partIndex++;
                    }
                    if (any) _r.MTextPlans[ml.Handle.ToString()] = plan;
                }
                else if (ml.ContentType == ContentType.BlockContent && _opt.IncludeAttributes)
                {
                    BlockReference br = null; try { if (ml.BlockContentId.IsValid) br = tr.GetObject(ml.BlockContentId, OpenMode.ForRead) as BlockReference; } catch { }
                    if (br != null && br.AttributeCollection != null)
                    {
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            var a = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                            if (a != null) ScanAttribute(a, tr, inBlock, blockName);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _r.Errors++;
                if (_r.Warnings.Count < 100) _r.Warnings.Add("MLeader 处理失败：" + ex.Message);
            }
        }

        // ---------- LEADER ----------
        private void ScanLeader(Leader ld, Transaction tr, bool inBlock, string blockName)
        {
            try
            {
                if (ld.Annotation == null || !ld.Annotation.IsValid) return;
                var an = tr.GetObject(ld.Annotation, OpenMode.ForRead) as Entity;
                if (an == null) return;
                var dt = an as DBText;
                if (dt != null) { ScanText(dt, tr, inBlock, blockName); return; }
                var mt = an as MText;
                if (mt != null) { ScanMText(mt, tr, inBlock, blockName); return; }
                var blk = an as BlockReference;
                if (blk != null && blk.AttributeCollection != null && _opt.IncludeAttributes)
                {
                    foreach (ObjectId aid in blk.AttributeCollection)
                    {
                        var a = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                        if (a != null) ScanAttribute(a, tr, inBlock, blockName);
                    }
                }
            }
            catch { }
        }

        // ---------- Tianzheng ----------
        private void ScanTianzheng(Entity ent, Transaction tr, bool inBlock, string blockName, TextKind kind)
        {
            _r.TianzhengFound++;
            var dxf = GetDxfName(ent);
            string text = null;
            try { text = TianzhengReader.TryManagedText(ent, dxf); } catch { }
            if (string.IsNullOrEmpty(text))
            {
                // C++ native text exports accept only the exact TDbText/TDbMText class;
                // never pass a custom leader/dimension pointer to them.
                if (string.Equals(dxf, "TCH_TEXT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dxf, "TDBTEXT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dxf, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dxf, "TDBMTEXT", StringComparison.OrdinalIgnoreCase))
                {
                    try { text = TianzhengReader.TryNativeText(ent.UnmanagedObject, dxf == "TCH_MTEXT" || dxf == "TDBMTEXT"); } catch { }
                }
            }
            if (string.IsNullOrEmpty(text))
            {
                _r.TianzhengUnreadable++;
                if (_r.Warnings.Count < 100) _r.Warnings.Add("无法读取天正文字（" + dxf + "，句柄 " + ent.Handle + "），已跳过并保留原对象。请在已加载对应天正组件的环境中重试。");
                return;
            }
            if (SkipByFilter(text, out _)) return;
            var seg = BaseSegment(kind == TextKind.TianzhengMText ? TextKind.TianzhengMText : TextKind.TianzhengText, ent, inBlock, blockName);
            seg.IsTianzheng = true;
            seg.TianzhengDxfName = dxf;
            // 仅标记对象类型；回填方式统一由 KeepOriginal 决定，不再维护独立天正模式。
            seg.TargetKind = "tianzheng";
            seg.Source = text.Replace("\r\n", "\n").Replace('\r', '\n');
            // 读取插入点等信息（托管包装）
            try
            {
                dynamic dw = ent.AcadObject;
                try { seg.Height = Convert.ToDouble(dw.Height); } catch { }
                try { seg.WidthFactor = Convert.ToDouble(dw.WidthFactor); } catch { }
                try { seg.Rotation = Convert.ToDouble(dw.Rotation); } catch { }
                try
                {
                    object ip = dw.InsertionPoint;
                    if (ip is double[])
                    {
                        var arr = (double[])ip;
                        if (arr.Length >= 2) { seg.InsertX = arr[0]; seg.InsertY = arr[1]; seg.InsertZ = arr.Length > 2 ? arr[2] : 0; }
                    }
                }
                catch { }
            }
            catch { }
            _r.Segments.Add(seg);
        }

        private TextSegment BaseSegment(TextKind kind, Entity ent, bool inBlock, string blockName)
        {
            var seg = new TextSegment
            {
                Id = _nextId++,
                Handle = ent.Handle.ToString(),
                EntityHandlePtr = ent.UnmanagedObject,
                InBlock = inBlock,
                OwnerBlockName = blockName,
            };
            try { seg.Layer = ent.Layer; } catch { }
            try { seg.Color = ent.ColorIndex; } catch { }
            try
            {
                var mt = ent as MText;
                if (mt != null) { seg.Height = mt.TextHeight; seg.InsertX = mt.Location.X; seg.InsertY = mt.Location.Y; seg.InsertZ = mt.Location.Z; seg.Rotation = mt.Rotation; }
                var dt = ent as DBText;
                if (dt != null) { seg.Height = dt.Height; seg.WidthFactor = dt.WidthFactor; seg.InsertX = dt.Position.X; seg.InsertY = dt.Position.Y; seg.InsertZ = dt.Position.Z; seg.Rotation = dt.Rotation; }
            }
            catch { }
            return seg;
        }

        private static string StripPlaceholders(string s)
        {
            if (s == null) return "";
            return TextCodec.PlaceholderRegex.Replace(s, "").Replace("\u27E6", "").Replace("\u27E7", "");
        }
    }
}
