using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    public class ApplyResult
    {
        public int Scanned;
        public int Collected;
        public int Translated;
        public int Applied;
        public int Skipped;
        public int Failed;
        public int TianzhengExploded;
        public bool Cancelled;
        public bool UndoUsed;
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();

        public string Summary()
        {
            return string.Format("扫描实体 {0}，采集文字 {1}，翻译成功 {2}，回填成功 {3}，跳过 {4}，失败 {5}{6}",
                Scanned, Collected, Translated, Applied, Skipped, Failed, UndoUsed ? "（已开启撤销标记，可用 U 撤销）" : "");
        }
    }

    public class EngineContext
    {
        public AppSettings Settings;
        public ServiceConfig Service;
        public CollectOptions Collect;
        public TranslationCache Cache = new TranslationCache();
    }

    public class TranslationExecutor
    {
        private readonly Document _doc;
        private readonly Database _db;
        private readonly EngineContext _ctx;

        public TranslationExecutor(Document doc, EngineContext ctx)
        {
            _doc = doc;
            _db = doc.Database;
            _ctx = ctx;
        }

        // ---------------- 选 择 ----------------
        public static SelectionSet PromptSelection(Editor ed)
        {
            // Accept preselected objects as well as a fresh window selection.
            var implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
            {
                ed.SetImpliedSelection(new ObjectId[0]);
                return implied.Value;
            }
            // 不给 GetSelection 限定标准 DXF 类型：天正自定义引线/标注通常使用
            // TCH_* 类名，不匹配 TEXT/LEADER/MLEADER 的过滤器，之前会直接报 0 个对象。
            var opts = new PromptSelectionOptions
            {
                MessageForAdding = "\n选择要翻译的文字或标注（含天正自定义引线/标注）；图元将按支持类型筛选: ",
                AllowDuplicates = false
            };
            var psr = ed.GetSelection(opts);
            if (psr.Status != PromptStatus.OK) return null;
            return psr.Value;
        }

        // ---------------- 主流程 ----------------
        public ApplyResult Run(SelectionSet selection, bool allowCancel, Func<bool> isCancelled)
        {
            var result = new ApplyResult();
            var ed = _doc.Editor;
            var settings = _ctx.Settings;
            var collect = _ctx.Collect;
            collect.Settings = settings;

            bool fromSelected = selection != null && selection.Count > 0;
            HashSet<ObjectId> selIds = null;
            if (fromSelected)
            {
                selIds = new HashSet<ObjectId>();
                foreach (SelectedObject so in selection) selIds.Add(so.ObjectId);
            }

            // --- 1. 采集 ---
            var scanner = new DrawingScanner(collect);
            CollectResult cr = scanner.Run(_doc, selIds, fromSelected);
            result.Scanned = cr.EntitiesScanned;
            result.TianzhengExploded = 0;
            result.Warnings.AddRange(cr.Warnings.Take(30));

            result.Collected = cr.Segments.Count;

            if (cr.Segments.Count == 0)
            {
                ed.WriteMessage("\n未找到需要翻译的文字。");
                return result;
            }

            // --- 2. 翻译 ---
            var plan = BuildPlan(cr, settings);
            int preFilled = 0;
            var items = new List<TranslateItem>();
            foreach (var p in plan)
            {
                var seg = p.Segment;
                string hit;
                if (TryGlossaryExact(seg.Source, settings, out hit))
                {
                    seg.Translation = hit;
                    seg.FromCache = false;
                    p.FromGlossary = true;
                    preFilled++;
                    continue;
                }
                items.Add(p.Item);
            }

            ed.WriteMessage(string.Format("\n检测到 {0} 个文字段（去重前），其中 {1} 条术语直接命中；开始调用翻译服务 [{2}] {3} …",
                cr.Segments.Count, preFilled, _ctx.Service.Name, ProviderTypes.DisplayName(_ctx.Service.Type)));

            var options = new TranslateOptions
            {
                SourceLanguage = settings.SourceLanguage,
                TargetLanguage = settings.TargetLanguage,
                BatchSize = settings.BatchSize,
                BatchMaxChars = settings.BatchMaxChars,
                Concurrency = settings.Concurrency,
                MaxRetries = settings.MaxRetries,
                UseCache = settings.UseCache,
                UseGlossary = true,
                AllowBatchLlm = true,
                AllowBatchMt = true,
                ShortTextLength = settings.ShortTextLength,
            };

            var cts = new CancellationTokenSource();
            Timer poll = null;
            if (allowCancel && isCancelled != null)
            {
                poll = new Timer(_ => { try { if (isCancelled()) { cts.Cancel(); poll2 = true; } } catch { } }, null, 250, 250);
            }
            try
            {
                if (items.Count > 0)
                {
                    var engine = new TranslationEngine(_ctx.Service, settings, options, _ctx.Cache, prog =>
                    {
                        if (prog.Total > 0 && (prog.Done == prog.Total || prog.Done % 20 == 0))
                        {
                            try { ed.WriteMessage(string.Format("\n  [{0}/{1}] {2}", prog.Done, prog.Total, prog.Message)); } catch { }
                        }
                    });
                    engine.Run(items, cts.Token);
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; }
            catch (Exception ex)
            {
                result.Errors.Add("翻译异常：" + ex.Message);
            }
            finally
            {
                if (poll != null) poll.Dispose();
                if (poll2) result.Cancelled = true;
            }

            // 把 Item 的结果写回 Segment
            foreach (var p in plan)
            {
                if (p.Item == null) continue;
                if (p.Item.Error != null)
                {
                    p.Segment.Error = p.Item.Error;
                    p.Segment.MarkSkip = true;
                    p.Segment.SkipReason = p.Item.Error;
                    result.Failed++;
                }
                else if (p.Item.Translation != null)
                {
                    p.Segment.Translation = p.Item.Translation;
                }
                if (p.Segment.IsTranslated && p.Segment.Error == null) result.Translated++;
            }
            if (result.Cancelled)
            {
                ed.WriteMessage("\n翻译已取消，已完成的译文继续回填。");
            }

            // --- 3. 回填 ---
            var ready = plan.Where(p => p.Segment.IsTranslated && p.Segment.Error == null && !p.Segment.MarkSkip).ToList();
            // 模型原样复制原文（未翻译）时计数并提示
            int untranslated = ready.Count(p => IsUnchangedResult(p.Segment.Source, p.Segment.Core ?? p.Segment.Translation));
            if (untranslated > 0) { result.Warnings.Add("有 " + untranslated + " 条译文与原文相同（模型未实际翻译），请检查模型与提示词或换用更强的模型。"); ed.WriteMessage("\n注意：有 " + untranslated + " 条译文与原文相同（模型未实际翻译），请检查模型与提示词，或换用更强的模型。"); }
            if (ready.Count == 0)
            {
                ed.WriteMessage("\n没有可回填的译文。");
                return result;
            }

            try
            {
                using (var docLock = _doc.LockDocument())
                using (var tr = _db.TransactionManager.StartTransaction())
                {
                    // 处理 MTEXT/MLEADER 组：每个句柄只回填一次
                    var handledHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in ready)
                    {
                        if (p.Segment.MarkSkip) continue;
                        if (p.Segment.TargetKind == "mtext" || p.Segment.TargetKind == "mleader")
                        {
                            if (!handledHandles.Add(p.Segment.Handle)) continue;
                            var group = ready.Where(x => x.Segment.Handle == p.Segment.Handle && (x.Segment.TargetKind == "mtext" || x.Segment.TargetKind == "mleader")).ToList();
                            try
                            {
                                if (ApplyMTextGroup(group, tr, settings, result)) result.Applied += group.Count;
                                else result.Skipped += group.Count;
                            }
                            catch (Exception ex) { result.Failed += group.Count; result.Errors.Add("MTEXT 回填失败（" + p.Segment.Handle + "）：" + ex.Message); }
                            continue;
                        }
                        try
                        {
                            if (ApplySingle(p, tr, settings, result)) result.Applied++;
                            else { result.Skipped++; if (result.Warnings.Count < 100) result.Warnings.Add("回填跳过（" + p.Segment.TargetKind + "，句柄 " + p.Segment.Handle + "）"); }
                        }
                        catch (Exception ex)
                        {
                            result.Failed++;
                            result.Errors.Add("回填失败（" + p.Segment.Handle + "）：" + ex.Message);
                        }
                    }
                    tr.Commit();
                    result.UndoUsed = true;
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add("回填事务失败：" + ex.Message);
                result.Failed++;
            }
            return result;
        }

        private volatile bool poll2;

        /// <summary>供界面窗口调用：按对象 ID 集合（null = 整个图纸）执行翻译。</summary>
        public ApplyResult RunFromIds(HashSet<ObjectId> selectionIds, AppSettings settings, ServiceConfig svc,
            Func<bool> isCancelled, Action<string> log, Action<int, string> progress)
        {
            Action<string> L = msg => { if (log != null) { try { log(msg); } catch { } } };
            Action<int, string> P = (pct, msg) => { if (progress != null) { try { progress(pct, msg); } catch { } } };
            var result = new ApplyResult();
            var collect = _ctx.Collect;
            collect.Settings = settings;
            _ctx.Service = svc;
            _ctx.Settings = settings;

            bool fromSelected = selectionIds != null && selectionIds.Count > 0;

            // 1) 采集
            P(2, "正在采集文字…");
            var scanner = new DrawingScanner(collect);
            CollectResult cr = scanner.Run(_doc, selectionIds, fromSelected);
            result.Scanned = cr.EntitiesScanned;
            result.Warnings.AddRange(cr.Warnings.Take(40));
            L(string.Format("扫描实体 {0} 个，找到可翻译文字段 {1} 条（含中文跳过 {2}，数字符号跳过 {3}）。", cr.EntitiesScanned, cr.Segments.Count, cr.SkippedChinese, cr.SkippedNumeric));
            if (cr.TianzhengFound > 0) L(string.Format("检测到天正对象 {0} 个（文字已读取；读取失败 {1} 个）。", cr.TianzhengFound, cr.TianzhengUnreadable));

            result.Collected = cr.Segments.Count;
            if (cr.Segments.Count == 0)
            {
                L("没有找到需要翻译的文字。");
                return result;
            }

            // 2) 翻译
            var plan = BuildPlan(cr, settings);
            var items = new List<TranslateItem>();
            foreach (var p in plan)
            {
                var seg = p.Segment;
                string hit;
                if (TryGlossaryExact(seg.Source, settings, out hit))
                {
                    seg.Translation = hit; p.FromGlossary = true;
                    continue;
                }
                items.Add(p.Item);
            }
            var distinctCount = items.Select(x => x.Source).Distinct().Count();
            L(string.Format("开始翻译：取消重后 {0} 条原文（术语直接命中 {1} 条），服务 [{2}] {3}。", distinctCount, plan.Count - items.Count, svc.Name, ServiceSummary(svc)));

            var options = new TranslateOptions
            {
                SourceLanguage = settings.SourceLanguage,
                TargetLanguage = settings.TargetLanguage,
                BatchSize = settings.BatchSize,
                BatchMaxChars = settings.BatchMaxChars,
                Concurrency = settings.Concurrency,
                MaxRetries = settings.MaxRetries,
                UseCache = settings.UseCache,
                UseGlossary = true,
                AllowBatchLlm = true,
                AllowBatchMt = true,
                ShortTextLength = settings.ShortTextLength,
            };

            var cts = new CancellationTokenSource();
            Timer timer = null;
            if (isCancelled != null)
            {
                timer = new Timer(_ => { try { if (isCancelled()) { poll2 = true; cts.Cancel(); } } catch { } }, null, 200, 200);
            }
            int lastPercent = 2;
            try
            {
                if (items.Count > 0)
                {
                    var engine = new TranslationEngine(svc, settings, options, _ctx.Cache, prog =>
                    {
                        int pct = 5 + (prog.Total > 0 ? (int)(85.0 * prog.Done / prog.Total) : 0);
                        if (pct > lastPercent)
                        {
                            lastPercent = pct;
                            P(pct, string.Format("翻译中 {0}/{1}", prog.Done, prog.Total));
                        }
                        if (prog.Message != null && (prog.Message.StartsWith("批量") || prog.Message.StartsWith("合并") || prog.Message.StartsWith("开始")))
                            L("  " + prog.Message);
                        if (prog.Message != null && prog.Message.StartsWith("翻译失败"))
                            L("  ! " + prog.Message);
                    });
                    engine.Run(items, cts.Token);
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; }
            catch (Exception ex) { result.Errors.Add("翻译异常：" + ex.Message); L("翻译异常：" + ex.Message); }
            finally
            {
                if (timer != null) timer.Dispose();
                if (poll2) result.Cancelled = true;
            }

            // 回写结果
            int failCount = 0;
            foreach (var p in plan)
            {
                if (p.Item == null) { if (p.Segment.IsTranslated) result.Translated++; continue; }
                if (p.Item.Error != null)
                {
                    p.Segment.Error = p.Item.Error;
                    p.Segment.MarkSkip = true;
                    p.Segment.SkipReason = p.Item.Error;
                    failCount++;
                }
                else if (p.Item.Translation != null)
                {
                    p.Segment.Translation = p.Item.Translation;
                    if (p.Item.Core != null) p.Segment.Core = p.Item.Core;
                    p.Segment.FromCache = p.Item.FromCache;
                    result.Translated++;
                }
            }
            result.Failed += failCount;
            if (result.Cancelled) L("任务已取消，已完成的译文继续回填。");

            // 3) 回填
            var ready = plan.Where(p => p.Segment.IsTranslated && p.Segment.Error == null && !p.Segment.MarkSkip).ToList();
            // 模型原样复制原文（未翻译）时计数并提示
            int untranslated = ready.Count(p => IsUnchangedResult(p.Segment.Source, p.Segment.Core ?? p.Segment.Translation));
            if (untranslated > 0) { result.Warnings.Add("有 " + untranslated + " 条译文与原文相同（模型未实际翻译），多为轻量模型/提示词问题；请检查模型与提示词或换用更强的模型。"); L("注意：有 " + untranslated + " 条译文与原文相同（模型未实际翻译），请检查模型与提示词，或换用更强的模型。"); }
            if (ready.Count == 0)
            {
                L("没有可回填的译文。");
                P(100, "完成");
                return result;
            }
            P(92, "正在原位回填…");
            try
            {
                using (var docLock = _doc.LockDocument())
                using (var tr = _db.TransactionManager.StartTransaction())
                {
                    var handledHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in ready)
                    {
                        if (p.Segment.MarkSkip) continue;
                        if (p.Segment.TargetKind == "mtext" || p.Segment.TargetKind == "mleader")
                        {
                            if (!handledHandles.Add(p.Segment.Handle)) continue;
                            var group = ready.Where(x => x.Segment.Handle == p.Segment.Handle && (x.Segment.TargetKind == "mtext" || x.Segment.TargetKind == "mleader")).ToList();
                            try
                            {
                                if (ApplyMTextGroup(group, tr, settings, result)) result.Applied += group.Count;
                                else result.Skipped += group.Count;
                            }
                            catch (Exception ex) { result.Failed += group.Count; result.Errors.Add("多行文字回填失败（" + p.Segment.Handle + "）：" + ex.Message); }
                            continue;
                        }
                        try
                        {
                            if (ApplySingle(p, tr, settings, result, p.Segment.Core)) result.Applied++;
                            else { result.Skipped++; if (result.Warnings.Count < 100) result.Warnings.Add("回填跳过（" + p.Segment.TargetKind + "，句柄 " + p.Segment.Handle + "）"); }
                        }
                        catch (Exception ex)
                        {
                            result.Failed++;
                            result.Errors.Add("回填失败（" + p.Segment.Handle + "）：" + ex.Message);
                        }
                    }
                    tr.Commit();
                    result.UndoUsed = true;
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add("回填失败：" + ex.Message);
                result.Failed++;
            }
            P(100, "完成");
            return result;
        }

        private static bool IsUnchangedResult(string source, string result)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(result)) return false;
            return string.Equals(source.Trim(), result.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static string ServiceSummary(ServiceConfig svc)
        {
            if (ProviderTypes.IsLlm(svc.Type)) return svc.Model;
            return ProviderTypes.DisplayName(svc.Type);
        }

        // ---------------- 计划构建 ----------------
        private class PlanItem
        {
            public TextSegment Segment;
            public TranslateItem Item;
            public bool FromGlossary;
            public SinglePlan Single;
            public MTextPlan MText;
        }

        private List<PlanItem> BuildPlan(CollectResult cr, AppSettings settings)
        {
            var list = new List<PlanItem>();
            foreach (var seg in cr.Segments)
            {
                var p = new PlanItem { Segment = seg };
                p.Item = new TranslateItem { Tag = seg.Id.ToString(), Source = seg.Source, Kind = seg.TargetKind };
                SinglePlan sp;
                if (cr.Singles.TryGetValue(seg.Id, out sp)) p.Single = sp;
                MTextPlan mp;
                if ((seg.TargetKind == "mtext" || seg.TargetKind == "mleader") && cr.MTextPlans.TryGetValue(seg.Handle, out mp)) p.MText = mp;
                list.Add(p);
            }
            return list;
        }

        private static bool TryGlossaryExact(string src, AppSettings settings, out string hit)
        {
            hit = null;
            if (settings.Glossary == null || settings.Glossary.Count == 0) return false;
            var s = (src ?? "").Trim();
            foreach (var e in settings.Glossary)
            {
                if (string.IsNullOrWhiteSpace(e.Source)) continue;
                if (string.Equals(e.Source.Trim(), s, StringComparison.OrdinalIgnoreCase))
                {
                    hit = e.Target ?? "";
                    return true;
                }
            }
            return false;
        }

        private ObjectId IdByHandle(string handle)
        {
            long h;
            if (!long.TryParse(handle, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out h))
                return ObjectId.Null;
            return _db.GetObjectId(false, new Handle(h), 0);
        }

        // ---------------- 单行类回填 ----------------
        public static string FormatKeptDimensionOverride(AppSettings settings, string original, string translation)
        {
            return settings.AppendKeptDimensionTranslation(original, translation);
        }

        public static void ApplyKeptDbText(DBText text, string original, string translation, Transaction tr, AppSettings settings)
        {
            if (settings.KeptTranslationSeparator != "\n")
            {
                text.TextString = settings.AppendKeptTranslation(original, translation);
                return;
            }

            // DBText 不支持多行内容；保留原对象，并复制同格式译文到其下方。
            using (var translated = text.Clone() as DBText)
            {
                if (translated == null) throw new InvalidOperationException("无法复制单行 CAD 文字。");
                translated.TextString = translation ?? "";
                var normal = translated.Normal.Length < 1e-9 ? Vector3d.ZAxis : translated.Normal.GetNormal();
                var baseline = Vector3d.XAxis.TransformBy(Matrix3d.PlaneToWorld(normal)).RotateBy(translated.Rotation, normal);
                var down = baseline.CrossProduct(normal).GetNormal();
                var offset = down * (translated.Height > 0 ? translated.Height * 1.35 : 3.375);
                translated.TransformBy(Matrix3d.Displacement(offset));

                var owner = tr.GetObject(text.OwnerId, OpenMode.ForWrite) as BlockTableRecord;
                if (owner == null) throw new InvalidOperationException("无法定位文字所属空间。");
                var dbText = (DBText)translated.Clone();
                owner.AppendEntity(dbText);
                tr.AddNewlyCreatedDBObject(dbText, true);
            }
        }

        public static void ApplyKeptAttribute(AttributeReference attribute, string original, string translation, AppSettings settings)
        {
            bool needsMText = settings.KeptTranslationSeparator == "\n";
            if (!needsMText && !attribute.IsMTextAttribute)
            {
                attribute.TextString = settings.AppendKeptTranslation(original, translation);
                return;
            }

            // 多行属性留在原块参照中；若原为单行属性，仅“换行”模式才转换。
            if (needsMText) attribute.IsMTextAttribute = true;
            using (var mtext = attribute.MTextAttribute)
            {
                string originalContents = string.IsNullOrEmpty(mtext.Contents) ? EscapeMTextContent(original) : mtext.Contents;
                mtext.Contents = "{" + originalContents + "}" + settings.KeptTranslationMTextSeparator + "{" + EscapeMTextContent(translation) + "}";
                attribute.MTextAttribute = mtext;
            }
            attribute.UpdateMTextAttribute();
        }

        private static string EscapeMTextContent(string text)
        {
            return (text ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\P");
        }

        private bool ApplySingle(PlanItem p, Transaction tr, AppSettings settings, ApplyResult result) { return ApplySingle(p, tr, settings, result, null); }

        private bool ApplySingle(PlanItem p, Transaction tr, AppSettings settings, ApplyResult result, string core)
        {
            var seg = p.Segment;
            if (seg.IsTianzheng || seg.TargetKind == "tianzheng" || seg.TargetKind == "tzoverlay" || seg.TargetKind == "tzmanaged")
            {
                // 对天正同样执行唯一的翻译选项，不让旧扫描结果/旧配置覆盖它。
                if (settings.EffectiveTianzhengMode == "overlay") return CreateOverlay(tr, seg, settings, result);
                if (ApplyTianzhengManaged(tr, seg)) return true;
                if (result.Warnings.Count < 100)
                    result.Warnings.Add((TianzhengReader.IsTianzhengTextCarrier(seg.TianzhengDxfName)
                        ? "无法原位写入天正文字承载对象（"
                        : "无法原位替换天正文字（") + seg.TianzhengDxfName + "，句柄 " + seg.Handle + "），已跳过并保留原对象。");
                return false;
            }

            var id = IdByHandle(seg.Handle);
            if (!id.IsValid) return false;
            var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
            if (ent == null) return false;

            var txt = DecodeSingle(p.Single, !string.IsNullOrEmpty(core) ? core : (!string.IsNullOrEmpty(seg.Core) ? seg.Core : seg.Translation));
            if (string.IsNullOrEmpty(txt)) return false;
            var originalTextForWriteback = p.Single != null ? (p.Single.Original ?? "") : "";
            if (string.IsNullOrWhiteSpace(originalTextForWriteback))
            {
                try
                {
                    var ro = tr.GetObject(id, OpenMode.ForRead);
                    var dt0 = ro as DBText;
                    if (dt0 != null) originalTextForWriteback = dt0.TextString;
                    var ar0 = ro as AttributeReference;
                    if (ar0 != null) originalTextForWriteback = ar0.TextString;
                    var dm0 = ro as Dimension;
                    if (dm0 != null) originalTextForWriteback = dm0.DimensionText;
                }
                catch { }
            }

            if (ent is AttributeReference)
            {
                var attribute = (AttributeReference)ent;
                if (settings.KeepOriginal) ApplyKeptAttribute(attribute, originalTextForWriteback, txt, settings);
                else attribute.TextString = txt;
                return true;
            }
            if (ent is DBText)
            {
                var t = (DBText)ent;
                var original = p.Single != null ? p.Single.Original : t.TextString;
                if (settings.KeepOriginal && settings.KeptTranslationSeparator == "\n")
                {
                    // 失败交由调用层报告，不能退回向单行 TEXT 塞入换行符。
                    ApplyKeptDbText(t, originalTextForWriteback, txt, tr, settings);
                    return true;
                }
                string displayed = settings.KeepOriginal ? settings.AppendKeptTranslation(originalTextForWriteback, txt) : txt;
                t.TextString = displayed;
                try
                {
                    if (settings.ApplyWidthAdjustEnabled && p.Single != null && t.Height > 0)
                    {
                        double oldW = EstimateWidth(original, t.Height, 1.0);
                        double newW = EstimateWidth(displayed, t.Height, 1.0);
                        if (newW > oldW * 1.05 && oldW > 0)
                        {
                            double factor = Math.Max(0.65, Math.Min(1.0, oldW / newW));
                            t.WidthFactor = factor;
                        }
                        else t.WidthFactor = 1.0;
                    }
                }
                catch { /* 宽度调整不可用时保留已写入的内容。 */ }
                return true;
            }
            if (ent is Dimension)
            {
                var d = (Dimension)ent;
                d.DimensionText = settings.KeepOriginal ? FormatKeptDimensionOverride(settings, originalTextForWriteback, txt) : txt;
                return true;
            }
            return false;
        }

        private bool ApplyTianzhengManaged(Transaction tr, TextSegment seg)
        {
            var id = IdByHandle(seg.Handle);
            if (!id.IsValid) return false;
            var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
            if (ent == null) return false;
            return TianzhengReader.TryWriteText(ent, seg.TianzhengDxfName, seg.TianzhengText, seg.Translation);
        }

        private bool CreateOverlay(Transaction tr, TextSegment seg, AppSettings settings, ApplyResult result)
        {
            try
            {
                var sourceId = IdByHandle(seg.Handle);
                if (!sourceId.IsValid) return false;
                var sourceEntity = tr.GetObject(sourceId, OpenMode.ForRead) as Entity;
                var ownerId = sourceEntity != null ? sourceEntity.OwnerId : ObjectId.Null;
                if (ownerId.IsNull || !ownerId.IsValid) ownerId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var ms = (BlockTableRecord)tr.GetObject(ownerId, OpenMode.ForWrite);
                var layer = string.IsNullOrWhiteSpace(settings.TianzhengOverlayLayer) ? (string.IsNullOrEmpty(seg.Layer) ? "0" : seg.Layer) : settings.TianzhengOverlayLayer;
                EnsureLayer(tr, layer);
                var dbText = new DBText
                {
                    TextString = KeptOverlayText(settings, seg.Translation),
                    Layer = layer,
                    Height = seg.Height > 0 ? seg.Height : 2.5,
                    WidthFactor = seg.WidthFactor > 0 ? seg.WidthFactor : 1.0,
                    Rotation = seg.Rotation,
                    Position = KeptOverlayPosition(settings, seg),
                    HorizontalMode = TextHorizontalMode.TextLeft,
                    VerticalMode = TextVerticalMode.TextBase,
                };
                dbText.Color = sourceEntity.Color;
                dbText.AlignmentPoint = dbText.Position;
                ms.AppendEntity(dbText);
                tr.AddNewlyCreatedDBObject(dbText, true);
                return true;
            }
            catch (Exception ex)
            {
                result.Errors.Add("创建叠加译文失败：" + ex.Message);
                return false;
            }
        }

        public static string EscapePlainMText(string text)
        {
            return (text ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\P");
        }

        public static bool ApplySelectedTianzhengOverlay(Entity source, TextSegment geometry, string translation,
            Transaction tr, AppSettings settings, out string reason)
        {
            reason = null;
            // Re-read geometry in this transaction; never create a translation at a guessed origin.
            if (source == null || !TianzhengReader.TryPopulateOverlayGeometry(source, geometry))
            {
                reason = "天正对象未提供可用的文字插入点或字高，无法安全定位译文；原对象未修改";
                return false;
            }
            var owner = tr.GetObject(source.OwnerId, OpenMode.ForWrite) as BlockTableRecord;
            if (owner == null) { reason = "无法取得原对象所属空间；原对象未修改"; return false; }
            var layerName = string.IsNullOrWhiteSpace(settings.TianzhengOverlayLayer) ? source.Layer : settings.TianzhengOverlayLayer;
            var layers = (LayerTable)tr.GetObject(source.Database.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(layerName))
            {
                layers.UpgradeOpen();
                var layer = new LayerTableRecord { Name = layerName };
                layers.Add(layer); tr.AddNewlyCreatedDBObject(layer, true);
            }
            using (var text = new MText())
            {
                text.SetDatabaseDefaults(source.Database);
                text.Layer = layerName; text.TextHeight = geometry.Height;
                text.Color = source.Color;
                text.Location = KeptOverlayPosition(settings, geometry);
                text.Rotation = geometry.Rotation;
                text.Attachment = AttachmentPoint.BottomLeft;
                // This helper is called only for keep-original mode, even before settings are saved.
                text.Contents = EscapePlainMText((settings.KeptTranslationSeparator == " / " ? " / " : "") + translation);
                owner.AppendEntity(text); tr.AddNewlyCreatedDBObject(text, true);
            }
            return true;
        }

        public static string KeptOverlayText(AppSettings settings, string translation)
        {
            if (!settings.KeepOriginal) return translation ?? "";
            if (settings.KeptTranslationSeparator == " / ") return " / " + (translation ?? "");
            return translation ?? "";
        }

        public static Point3d KeptOverlayPosition(AppSettings settings, TextSegment segment)
        {
            var origin = new Point3d(segment.InsertX, segment.InsertY, segment.InsertZ);
            var baseline = Vector3d.XAxis.RotateBy(segment.Rotation, Vector3d.ZAxis).GetNormal();
            var down = baseline.CrossProduct(Vector3d.ZAxis).GetNormal();
            double height = segment.Height > 0 ? segment.Height : 2.5;
            if (settings.KeptTranslationSeparator == "\n")
            {
                double factor = settings.TianzhengOverlayOffsetFactor <= 0 ? 1.35 : settings.TianzhengOverlayOffsetFactor;
                return origin + down * (height * factor);
            }
            string[] lines = (segment.Source ?? "").Replace("\r", "").Split('\n');
            double width = lines.Select(x => EstimateWidth(x, height, segment.WidthFactor > 0 ? segment.WidthFactor : 1.0)).DefaultIfEmpty(0).Max();
            double gap = settings.KeptTranslationSeparator == " / " ? height * 0.2 : height * 0.45;
            return origin + baseline * (width + gap);
        }

        private void EnsureLayer(Transaction tr, string layer)
        {
            var lt = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layer)) return;
            if (!lt.IsWriteEnabled) lt = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForWrite);
            var ltr = new LayerTableRecord { Name = layer };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        private static string DecodeSingle(SinglePlan sp, string translation)
        {
            if (string.IsNullOrEmpty(translation)) return "";
            var s = translation;
            if (sp != null)
            {
                // 把 ⟦n⟧ 还原为 $n$
                foreach (var kv in sp.Map) s = s.Replace(kv.Key, kv.Value);
                if (TextCodec.PlaceholderRegex.IsMatch(s))
                {
                    var sb = new StringBuilder();
                    int last = 0;
                    foreach (Match m in TextCodec.PlaceholderRegex.Matches(s))
                    {
                        int idx;
                        if (!int.TryParse(m.Groups[1].Value, out idx) || idx < 0 || idx >= sp.Encoded.Vars.Count) continue;
                        sb.Append(s, last, m.Index - last);
                        sb.Append(sp.Encoded.Vars[idx]);
                        last = m.Index + m.Length;
                    }
                    sb.Append(s, last, s.Length - last);
                    s = sb.ToString();
                }
            }
            return TextCodec.SingleLine(s);
        }

        private static string EscapeMText(string text)
        {
            return (text ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                .Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ");
        }

        public static string AppendKeptMTextContents(string sourceContents, string translation, AppSettings settings)
        {
            return "{" + (sourceContents ?? "") + "}" + settings.KeptTranslationMTextSeparator + "{" + EscapeMText(translation) + "}";
        }

        private static string BuildKeptMTextContents(MTextPlan plan, IDictionary<int, string> translated, AppSettings settings)
        {
            // 分隔完整的原文与译文，不能在格式片段或堆叠分数内部插入换行。
            string original = (plan.Parsed.Padding ?? "") + (plan.Parsed.Contents ?? "");
            return "{" + original + "}" + settings.KeptTranslationMTextSeparator + "{" + BuildTranslatedMTextContents(plan, translated) + "}";
        }

        private static string BuildTranslatedMTextContents(MTextPlan plan, IDictionary<int, string> translated)
        {
            var sb = new StringBuilder(plan.Parsed.Padding ?? "");
            for (int i = 0; i < plan.Parsed.Segments.Count; i++)
            {
                var part = plan.Parsed.Segments[i];
                int segmentId;
                string target;
                if (part.Translatable && plan.PartToSegId.TryGetValue(i, out segmentId) && translated.TryGetValue(segmentId, out target))
                    sb.Append(EscapeMText(target));
                else
                    sb.Append(part.Translatable ? EscapeMText(part.Text) : part.Text);
            }
            return sb.ToString();
        }

        private static double EstimateWidth(string s, double height, double widthFactor)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            double units = 0;
            foreach (char c in s)
            {
                if (c >= 0x2E80) units += 1.7; else if (char.IsUpper(c)) units += 0.68; else if (char.IsDigit(c)) units += 0.55; else units += 0.5;
            }
            return units * height * widthFactor;
        }

        // ---------------- MTEXT / MLEADER 组回填 ----------------
        private bool ApplyMTextGroup(List<PlanItem> group, Transaction tr, AppSettings settings, ApplyResult result)
        {
            var first = group[0];
            var mp = first.MText;
            if (mp == null) return false;
            var id = IdByHandle(first.Segment.Handle);
            if (!id.IsValid) return false;
            var ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
            if (ent == null) return false;

            // seg.Id -> 译文（已还原占位符）
            var translated = new Dictionary<int, string>();
            foreach (var g in group)
            {
                var rawTrans = !string.IsNullOrEmpty(g.Segment.Core) ? g.Segment.Core : g.Segment.Translation;
                if (string.IsNullOrEmpty(rawTrans)) continue;
                string trp;
                Dictionary<string, string> map;
                if (mp.Maps.TryGetValue(g.Segment.Id, out map))
                {
                    trp = rawTrans;
                    foreach (var kv in map) trp = trp.Replace(kv.Key, kv.Value);
                }
                else trp = rawTrans;
                TextCodec.Encoded enc;
                if (!mp.Encodings.TryGetValue(g.Segment.Id, out enc)) enc = null;
                trp = TextCodec.Decode(trp, enc != null ? enc.Vars : new List<string>());
                translated[g.Segment.Id] = trp;
            }
            if (translated.Count == 0) return false;

            string newContents = settings.KeepOriginal
                ? BuildKeptMTextContents(mp, translated, settings)
                : BuildTranslatedMTextContents(mp, translated);

            if (ent is MText)
            {
                ((MText)ent).Contents = newContents;
                return true;
            }
            if (ent is MLeader)
            {
                var ml = (MLeader)ent;
                try
                {
                    var mt = ml.MText;
                    if (mt != null)
                    {
                        mt.Contents = newContents;
                        ml.MText = mt;
                        return true;
                    }
                }
                catch (Exception ex) { result.Errors.Add("MLeader 回填失败：" + ex.Message); }
            }
            return false;
        }
    }
}
