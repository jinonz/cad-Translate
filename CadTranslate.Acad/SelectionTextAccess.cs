using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using CadTranslate.Core;

namespace CadTranslate.Acad
{
    /// <summary>No DBObject or COM wrapper is retained after the read transaction.</summary>
    public sealed class SelectedTextTarget
    {
        public ObjectId EntityId;
        public ObjectId ResolvedAnnotationId;
        public string Text;
        public string RawContents;
        public string DxfName;
        public TianzhengTextValue TianzhengText;
        public TextSegment TianzhengGeometry;
    }

    /// <summary>Shared read and safe per-object writeback for the full selected set.</summary>
    public static class SelectionTextAccess
    {
        public static List<SelectedTextTarget> CollectTargets(Database database, IEnumerable<ObjectId> ids, IList<string> diagnostics)
        {
            var targets = new List<SelectedTextTarget>();
            var seen = new HashSet<ObjectId>();
            using (var tr = database.TransactionManager.StartTransaction())
            {
                foreach (var id in ids ?? new ObjectId[0])
                {
                    Entity entity = null;
                    try { entity = tr.GetObject(id, OpenMode.ForRead) as Entity; }
                    catch (Exception ex) { AddDiagnostic(diagnostics, "选择对象读取失败：" + ex.Message); }
                    if (entity == null) continue;

                    // A selected block reference means attached attributes, never the shared definition.
                    var block = entity as BlockReference;
                    if (block != null)
                    {
                        if (block.AttributeCollection.Count == 0)
                            AddDiagnostic(diagnostics, Describe(entity) + "：块内没有可写属性文字；共享块定义未修改");
                        foreach (ObjectId attributeId in block.AttributeCollection)
                        {
                            try { TryAdd(tr.GetObject(attributeId, OpenMode.ForRead) as Entity, tr, targets, seen, diagnostics); }
                            catch (Exception ex) { AddDiagnostic(diagnostics, "块属性读取失败：" + ex.Message); }
                        }
                        continue;
                    }
                    TryAdd(entity, tr, targets, seen, diagnostics);
                }
                tr.Commit();
            }
            return targets;
        }

        private static void TryAdd(Entity entity, Transaction tr, List<SelectedTextTarget> targets,
            HashSet<ObjectId> seen, IList<string> diagnostics)
        {
            SelectedTextTarget target;
            string reason;
            if (TryRead(entity, tr, out target, out reason))
            {
                if (seen.Add(target.EntityId)) targets.Add(target);
            }
            else AddDiagnostic(diagnostics, Describe(entity) + "：" + reason);
        }

        public static List<SelectedTextTarget> CollectTargets(Database database, IEnumerable<ObjectId> ids)
        {
            return CollectTargets(database, ids, null);
        }

        public static List<string> UniqueTexts(IEnumerable<SelectedTextTarget> targets)
        {
            var texts = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in targets ?? new SelectedTextTarget[0])
                if (target != null && !string.IsNullOrWhiteSpace(target.Text) && seen.Add(target.Text)) texts.Add(target.Text);
            return texts;
        }

        private static bool TryRead(Entity entity, Transaction tr, out SelectedTextTarget target, out string reason)
        {
            target = null;
            reason = "不是支持的文字对象；原对象未修改";
            if (entity == null) return false;
            var dxf = DrawingScanner.GetDxfName(entity);
            var candidate = new SelectedTextTarget { EntityId = entity.ObjectId, DxfName = dxf };

            // Check actual DXF/RX identity before DBText/Dimension base classes.
            if (TianzhengReader.IsTianzhengTextClass(dxf))
            {
                candidate.TianzhengText = TianzhengReader.ReadText(entity, dxf);
                if (candidate.TianzhengText == null)
                {
                    reason = "天正对象未暴露可读取文字成员；未调用翻译服务，原对象未修改";
                    return false;
                }
                candidate.Text = candidate.TianzhengText.Text;
                candidate.RawContents = candidate.TianzhengText.RawText;
                var geometry = new TextSegment { Source = candidate.Text, TianzhengDxfName = dxf, Layer = entity.Layer, WidthFactor = 1.0 };
                if (TianzhengReader.TryPopulateOverlayGeometry(entity, geometry)) candidate.TianzhengGeometry = geometry;
            }
            else if (entity is AttributeDefinition) return false;
            else if (entity is AttributeReference)
            {
                var attribute = (AttributeReference)entity;
                if (attribute.IsMTextAttribute)
                {
                    using (var mt = attribute.MTextAttribute)
                    {
                        candidate.Text = mt == null ? null : mt.Text;
                        candidate.RawContents = mt == null ? null : mt.Contents;
                    }
                }
                else candidate.Text = attribute.TextString;
            }
            else if (entity is DBText) candidate.Text = ((DBText)entity).TextString;
            else if (entity is MText)
            {
                var mt = (MText)entity;
                candidate.Text = mt.Text;
                candidate.RawContents = mt.Contents;
            }
            else if (entity is Dimension) candidate.Text = ((Dimension)entity).DimensionText;
            else if (entity is MLeader)
            {
                var leader = (MLeader)entity;
                if (leader.ContentType == ContentType.MTextContent)
                {
                    using (var mt = leader.MText)
                    {
                        candidate.Text = mt == null ? null : mt.Text;
                        candidate.RawContents = mt == null ? null : mt.Contents;
                    }
                }
            }
            else if (entity is Leader)
            {
                var annotationId = ((Leader)entity).Annotation;
                if (annotationId.IsNull || !annotationId.IsValid)
                {
                    reason = "传统引线没有关联注释对象；原对象未修改";
                    return false;
                }
                var annotation = tr.GetObject(annotationId, OpenMode.ForRead) as Entity;
                SelectedTextTarget resolved;
                if (!TryRead(annotation, tr, out resolved, out reason))
                {
                    reason = "传统引线注释不可读取：" + reason;
                    return false;
                }
                resolved.ResolvedAnnotationId = annotationId;
                target = resolved;
                return true;
            }
            else return false;

            if (string.IsNullOrWhiteSpace(candidate.Text))
            {
                reason = "文字内容为空或无法读取；原对象未修改";
                return false;
            }
            target = candidate;
            reason = null;
            return true;
        }

        /// <summary>Apply each translated unique source to every selected entity in its own transaction.</summary>
        public static int ApplyTranslations(Database database, IEnumerable<SelectedTextTarget> snapshots,
            IDictionary<string, string> translations, AppSettings settings, bool keepOriginal, IList<string> diagnostics)
        {
            int changed = 0;
            var visited = new HashSet<ObjectId>();
            foreach (var snapshot in snapshots ?? new SelectedTextTarget[0])
            {
                if (snapshot == null || !visited.Add(snapshot.EntityId)) continue;
                string translation;
                if (translations == null || !translations.TryGetValue(snapshot.Text, out translation) || string.IsNullOrWhiteSpace(translation))
                {
                    AddDiagnostic(diagnostics, "对象 " + Describe(snapshot) + "：没有有效译文；原对象未修改");
                    continue;
                }
                try
                {
                    using (var tr = database.TransactionManager.StartTransaction())
                    {
                        var entity = tr.GetObject(snapshot.EntityId, OpenMode.ForRead) as Entity;
                        SelectedTextTarget current;
                        string reason;
                        if (!TryRead(entity, tr, out current, out reason))
                        {
                            AddDiagnostic(diagnostics, Describe(entity) + "：" + reason);
                            continue;
                        }
                        if (!string.Equals(current.Text, snapshot.Text, StringComparison.Ordinal) ||
                            !string.Equals(current.RawContents, snapshot.RawContents, StringComparison.Ordinal) ||
                            !string.Equals(current.DxfName, snapshot.DxfName, StringComparison.Ordinal))
                        {
                            AddDiagnostic(diagnostics, Describe(entity) + "：翻译期间文字或格式已变化；原对象未修改");
                            continue;
                        }
                        current.ResolvedAnnotationId = snapshot.ResolvedAnnotationId;
                        if (!Apply(current, tr, settings, translation, keepOriginal, out reason))
                        {
                            AddDiagnostic(diagnostics, Describe(entity) + "：" + reason);
                            continue;
                        }
                        tr.Commit();
                        changed++;
                    }
                }
                catch (Exception ex)
                {
                    AddDiagnostic(diagnostics, "对象 " + Describe(snapshot) + " 写回失败：" + ex.Message + "；单对象事务已回滚");
                }
            }
            return changed;
        }

        public static int ApplyMatching(Database database, IEnumerable<SelectedTextTarget> targets, string source,
            string translation, AppSettings settings, bool keepOriginal, IList<string> diagnostics)
        {
            var sourceText = source?.Trim();
            var matchingTargets = (targets ?? new SelectedTextTarget[0])
                .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Text) &&
                    (sourceText == null || string.Equals(t.Text.Trim(), sourceText, StringComparison.Ordinal)))
                .ToList();
            var map = UniqueTexts(matchingTargets).ToDictionary(text => text, text => translation, StringComparer.Ordinal);
            return ApplyTranslations(database, matchingTargets, map, settings, keepOriginal, diagnostics);
        }

        private static bool Apply(SelectedTextTarget target, Transaction tr, AppSettings settings,
            string translation, bool keepOriginal, out string reason)
        {
            reason = null;
            var entity = tr.GetObject(target.EntityId, OpenMode.ForRead) as Entity;
            if (entity == null) { reason = "选择对象已失效；原对象未修改"; return false; }
            var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
            if (layer.IsLocked) { reason = "对象位于锁定图层；原对象未修改"; return false; }

            if (target.TianzhengText != null)
            {
                if (!keepOriginal)
                {
                    if (!entity.IsWriteEnabled) entity.UpgradeOpen();
                    if (TianzhengReader.TryWriteText(entity, target.DxfName, target.TianzhengText, translation)) return true;
                    reason = "天正文字成员不可安全写入；原对象保留";
                    return false;
                }
                if (target.TianzhengGeometry == null)
                {
                    reason = "无法读取天正文字插入点或字高；无法安全定位译文，原对象保留";
                    return false;
                }
                if (!entity.IsWriteEnabled) entity.UpgradeOpen();
                return TranslationExecutor.ApplySelectedTianzhengOverlay(entity, target.TianzhengGeometry, translation, tr, settings, out reason);
            }

            if (!entity.IsWriteEnabled) entity.UpgradeOpen();
            if (target.ResolvedAnnotationId.IsValid)
                entity = tr.GetObject(target.ResolvedAnnotationId, OpenMode.ForWrite) as Entity;
            var attribute = entity as AttributeReference;
            if (attribute != null)
            {
                if (keepOriginal) TranslationExecutor.ApplyKeptAttribute(attribute, target.Text, translation, settings);
                else if (attribute.IsMTextAttribute)
                {
                    using (var mt = attribute.MTextAttribute)
                    {
                        mt.Contents = TranslationExecutor.EscapePlainMText(translation);
                        attribute.MTextAttribute = mt;
                    }
                    attribute.UpdateMTextAttribute();
                }
                else attribute.TextString = translation;
                return true;
            }
            var text = entity as DBText;
            if (text != null)
            {
                if (keepOriginal) TranslationExecutor.ApplyKeptDbText(text, target.Text, translation, tr, settings);
                else text.TextString = translation;
                return true;
            }
            var mtext = entity as MText;
            if (mtext != null)
            {
                mtext.Contents = keepOriginal ? TranslationExecutor.AppendKeptMTextContents(mtext.Contents, translation, settings) : TranslationExecutor.EscapePlainMText(translation);
                return true;
            }
            var leader = entity as MLeader;
            if (leader != null)
            {
                if (leader.ContentType != ContentType.MTextContent) { reason = "MLeader 内容不是 MTEXT；原对象未修改"; return false; }
                using (var mt = leader.MText)
                {
                    mt.Contents = keepOriginal ? TranslationExecutor.AppendKeptMTextContents(mt.Contents, translation, settings) : TranslationExecutor.EscapePlainMText(translation);
                    leader.MText = mt;
                }
                return true;
            }
            var dimension = entity as Dimension;
            if (dimension != null)
            {
                dimension.DimensionText = keepOriginal ? TranslationExecutor.FormatKeptDimensionOverride(settings, target.Text, translation) : translation;
                return true;
            }
            reason = "该对象没有安全的文字写回方式；原对象未修改";
            return false;
        }

        public static string Describe(Entity entity)
        {
            return entity == null ? "无法打开选择对象" : "DXF=" + DrawingScanner.GetDxfName(entity) + "，托管类=" + entity.GetType().Name + "，句柄=" + entity.Handle;
        }
        private static string Describe(SelectedTextTarget target) { return "DXF=" + target.DxfName + "，句柄=" + target.EntityId.Handle; }
        private static void AddDiagnostic(IList<string> diagnostics, string message) { if (diagnostics != null) diagnostics.Add(message); }
    }
}
