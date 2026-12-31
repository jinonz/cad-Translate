using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadTranslate.Acad;
using CadTranslate.Core;
using Exception = System.Exception;

[assembly: CommandClass(typeof(CadLayoutTests))]

// Runs inside accoreconsole. All entities belong to disposable, in-memory databases.
public class CadLayoutTests
{
    private static readonly List<string> Results = new List<string>();
    private static int failures;
    private static ObjectId selectedTextId;
    private static ObjectId secondSelectedTextId;
    private static ObjectId unselectedTextId;
    private static ObjectId firstApiSelectedTextId;
    private static ObjectId secondApiSelectedTextId;
    private static ObjectId firstFullDrawingTextId;
    private static ObjectId secondFullDrawingTextId;

    [CommandMethod("CADTRANSLATE_PREPARE_TRANS")]
    public static void PrepareTrans()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var settings = new AppSettings { KeepOriginal = false, SkipChinese = false, SkipNumeric = false };
        settings.Services.Add(new ServiceConfig { Type = ProviderTypes.GoogleFree, Enabled = true });
        settings.Glossary.Add(new DictionaryEntry { Source = "TEST SELECTED", Target = "SELECTED TRANSLATED" });
        settings.Glossary.Add(new DictionaryEntry { Source = "TEST UNSELECTED", Target = "UNSELECTED TRANSLATED" });
        PluginState.Settings = settings;
        PluginState.Loaded = true;

        using (var tr = doc.Database.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForWrite);
            var selected = new DBText { TextString = "TEST SELECTED", Height = 2.5 };
            selectedTextId = model.AppendEntity(selected);
            tr.AddNewlyCreatedDBObject(selected, true);
            var secondSelected = new DBText { TextString = "TEST SECOND SELECTED", Height = 2.5 };
            secondSelectedTextId = model.AppendEntity(secondSelected);
            tr.AddNewlyCreatedDBObject(secondSelected, true);
            var unselected = new DBText { TextString = "TEST UNSELECTED", Height = 2.5 };
            unselectedTextId = model.AppendEntity(unselected);
            tr.AddNewlyCreatedDBObject(unselected, true);
            tr.Commit();
        }
        settings.Glossary.Add(new DictionaryEntry { Source = "TEST SECOND SELECTED", Target = "SECOND TRANSLATED" });
        doc.Editor.SetImpliedSelection(new[] { selectedTextId, secondSelectedTextId });
    }

    [CommandMethod("CADTRANSLATE_PREPARE_MULTI_API")]
    public static void PrepareMultiApi()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var service = new ServiceConfig
        {
            Id = "cad-layout-mock",
            Name = "Local regression API",
            Type = ProviderTypes.OpenAiCompatible,
            BaseUrl = "http://127.0.0.1:18080",
            Model = "mock-chat",
            Enabled = true,
        };
        var settings = new AppSettings
        {
            SourceLanguage = "en",
            TargetLanguage = "zh-CN",
            KeepOriginal = false,
            SkipChinese = false,
            SkipNumeric = false,
            ActiveServiceId = service.Id,
            UseCache = false,
            BatchSize = 25,
        };
        settings.Services.Add(service);
        PluginState.Settings = settings;
        PluginState.Cache = new TranslationCache();
        PluginState.Loaded = true;

        using (var tr = doc.Database.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForWrite);
            var first = new DBText { TextString = "TEST MULTI ALPHA", Height = 2.5 };
            firstApiSelectedTextId = model.AppendEntity(first);
            tr.AddNewlyCreatedDBObject(first, true);
            var second = new DBText { TextString = "TEST MULTI BETA", Height = 2.5 };
            secondApiSelectedTextId = model.AppendEntity(second);
            tr.AddNewlyCreatedDBObject(second, true);
            tr.Commit();
        }

        doc.Editor.SetImpliedSelection(new[] { firstApiSelectedTextId, secondApiSelectedTextId });
    }

    [CommandMethod("CADTRANSLATE_PREPARE_FULL_DRAWING")]
    public static void PrepareFullDrawing()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var service = new ServiceConfig
        {
            Id = "cad-layout-mock",
            Name = "Local regression API",
            Type = ProviderTypes.OpenAiCompatible,
            BaseUrl = "http://127.0.0.1:18080",
            Model = "mock-chat",
            Enabled = true,
        };
        var settings = new AppSettings
        {
            SourceLanguage = "en",
            TargetLanguage = "zh-CN",
            KeepOriginal = false,
            SkipChinese = false,
            SkipNumeric = false,
            ActiveServiceId = service.Id,
            UseCache = false,
            BatchSize = 25,
        };
        settings.Services.Add(service);
        PluginState.Settings = settings;
        PluginState.Cache = new TranslationCache();
        PluginState.Loaded = true;

        using (var tr = doc.Database.TransactionManager.StartTransaction())
        {
            var paper = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(doc.Database), OpenMode.ForWrite);
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForWrite);
            var green = new DBText { TextString = "TEST FULL DRAWING ALPHA", Height = 2.5, Position = new Point3d(20, 50, 0), ColorIndex = 3 };
            firstFullDrawingTextId = model.AppendEntity(green);
            tr.AddNewlyCreatedDBObject(green, true);
            var blue = new DBText { TextString = "TEST FULL DRAWING BETA", Height = 2.5, Position = new Point3d(20, 40, 0), ColorIndex = 5 };
            secondFullDrawingTextId = model.AppendEntity(blue);
            tr.AddNewlyCreatedDBObject(blue, true);
            var paperText = new DBText { TextString = "TEST FULL DRAWING PAPER", Height = 2.5, Position = new Point3d(20, 30, 0), ColorIndex = 2 };
            paper.AppendEntity(paperText);
            tr.AddNewlyCreatedDBObject(paperText, true);
            tr.Commit();
        }
    }

    private static void Check(string name, bool condition)
    {
        Results.Add((condition ? "PASS " : "FAIL ") + name);
        if (!condition) failures++;
    }

    [CommandMethod("CADTRANSLATE_LAYOUT_TESTS")]
    public static void Run()
    {
        Results.Clear();
        failures = 0;
        foreach (string layout in new[] { "inline", "newline", "slash" })
        {
            try { TestTextAndAttribute(layout); }
            catch (Exception ex) { failures++; Results.Add("FAIL entities-" + layout + ": " + ex); }
            try { TestMText(layout); }
            catch (Exception ex) { failures++; Results.Add("FAIL mtext-" + layout + ": " + ex); }
            try { TestTianzhengOverlay(layout); }
            catch (Exception ex) { failures++; Results.Add("FAIL tianzheng-overlay-" + layout + ": " + ex); }
            if (layout == "inline")
            {
                try { TestTianzhengDxfClassification(); }
                catch (Exception ex) { failures++; Results.Add("FAIL tianzheng-dxf-classification: " + ex); }
            }
        }
        try { TestSelectionApplyAllTargets(); }
        catch (Exception ex) { failures++; Results.Add("FAIL selection-apply-all-targets: " + ex); }
        if (!selectedTextId.IsNull)
        {
            var db = Application.DocumentManager.MdiActiveDocument.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                Check("trans-command-translates-preselected-text", ((DBText)tr.GetObject(selectedTextId, OpenMode.ForRead)).TextString == "SELECTED TRANSLATED");
                Check("trans-command-translates-multiple-preselected-texts", ((DBText)tr.GetObject(secondSelectedTextId, OpenMode.ForRead)).TextString == "SECOND TRANSLATED");
                Check("trans-command-keeps-unselected-text", ((DBText)tr.GetObject(unselectedTextId, OpenMode.ForRead)).TextString == "TEST UNSELECTED");
            }
        }
        if (!firstApiSelectedTextId.IsNull && !secondApiSelectedTextId.IsNull)
        {
            var db = Application.DocumentManager.MdiActiveDocument.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                Check("single-service-translates-first-preselected-text-via-mock-api",
                    ((DBText)tr.GetObject(firstApiSelectedTextId, OpenMode.ForRead)).TextString == "译[TEST] 译[MULTI] 译[ALPHA]");
                Check("single-service-translates-second-preselected-text-via-mock-api",
                    ((DBText)tr.GetObject(secondApiSelectedTextId, OpenMode.ForRead)).TextString == "译[TEST] 译[MULTI] 译[BETA]");
                tr.Commit();
            }
        }
        if (!firstFullDrawingTextId.IsNull && !secondFullDrawingTextId.IsNull)
        {
            var db = Application.DocumentManager.MdiActiveDocument.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var first = (DBText)tr.GetObject(firstFullDrawingTextId, OpenMode.ForRead);
                var second = (DBText)tr.GetObject(secondFullDrawingTextId, OpenMode.ForRead);
                Check("full-drawing-keeps-first-original", first.TextString == "TEST FULL DRAWING ALPHA");
                Check("full-drawing-keeps-second-original", second.TextString == "TEST FULL DRAWING BETA");
                var firstTranslation = FindTranslation(tr, first, "译[TEST] 译[FULL] 译[DRAWING] 译[ALPHA]");
                var secondTranslation = FindTranslation(tr, second, "译[TEST] 译[FULL] 译[DRAWING] 译[BETA]");
                var paper = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(db), OpenMode.ForRead);
                var paperTranslation = paper.Cast<ObjectId>()
                    .Select(id => tr.GetObject(id, OpenMode.ForRead) as DBText)
                    .FirstOrDefault(text => text != null && text.TextString == "译[TEST] 译[FULL] 译[DRAWING] 译[PAPER]");
                Check("full-drawing-adds-first-translation-in-original-color", firstTranslation != null && firstTranslation.ColorIndex == first.ColorIndex && firstTranslation.Color.ColorMethod == first.Color.ColorMethod);
                Check("full-drawing-adds-second-translation-in-original-color", secondTranslation != null && secondTranslation.ColorIndex == second.ColorIndex && secondTranslation.Color.ColorMethod == second.Color.ColorMethod);
                Check("full-drawing-includes-paper-space-with-original-color", paperTranslation != null && paperTranslation.ColorIndex == 2);
                tr.Commit();
            }
        }
        Results.Add("CAD layout failures=" + failures);
        string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        File.WriteAllLines(Path.Combine(directory, "cad-layout-results.txt"), Results);
    }

    private static DBText FindTranslation(Transaction transaction, DBText source, string contents)
    {
        var model = (BlockTableRecord)transaction.GetObject(source.OwnerId, OpenMode.ForRead);
        return model.Cast<ObjectId>()
            .Where(id => id != source.ObjectId)
            .Select(id => transaction.GetObject(id, OpenMode.ForRead) as DBText)
            .FirstOrDefault(text => text != null && text.TextString == contents);
    }

    private static void TestTextAndAttribute(string layout)
    {
        var settings = new AppSettings { KeepOriginal = true, KeepOriginalLayout = layout };
        using (var db = new Database(true, true))
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
            foreach (double rotation in new[] { 0.0, Math.PI / 2 })
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.TextString = "SOURCE";
                text.Height = 2.5;
                text.WidthFactor = 0.8;
                text.Rotation = rotation;
                text.Position = new Point3d(20, 30, 0);
                model.AppendEntity(text);
                tr.AddNewlyCreatedDBObject(text, true);
                var before = new HashSet<ObjectId>(model.Cast<ObjectId>());
                TranslationExecutor.ApplyKeptDbText(text, "SOURCE", "TARGET", tr, settings);
                var added = model.Cast<ObjectId>().Where(id => !before.Contains(id)).ToList();
                if (layout == "newline")
                {
                    Check("text-source-retained-" + rotation, text.TextString == "SOURCE" && added.Count == 1);
                    if (added.Count == 1)
                    {
                        var translated = (DBText)tr.GetObject(added[0], OpenMode.ForRead);
                        var expected = new Vector3d(Math.Sin(rotation), -Math.Cos(rotation), 0) * (2.5 * 1.35);
                        Check("text-offset-" + rotation, (translated.Position - text.Position - expected).Length < 1e-8);
                        Check("text-properties-" + rotation, translated.TextString == "TARGET" && translated.OwnerId == text.OwnerId && translated.Height == text.Height && translated.WidthFactor == text.WidthFactor && translated.Rotation == text.Rotation);
                    }
                }
                else
                    Check("text-" + layout + "-" + rotation, added.Count == 0 && text.TextString == settings.AppendKeptTranslation("SOURCE", "TARGET"));
            }

            var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            var definition = new BlockTableRecord { Name = "LAYOUT_TEST" };
            blocks.Add(definition);
            tr.AddNewlyCreatedDBObject(definition, true);
            var block = new BlockReference(Point3d.Origin, definition.ObjectId);
            model.AppendEntity(block);
            tr.AddNewlyCreatedDBObject(block, true);
            var attribute = new AttributeReference();
            attribute.SetDatabaseDefaults(db);
            attribute.Tag = "LABEL";
            attribute.TextString = "SOURCE";
            attribute.Height = 2.5;
            attribute.Position = new Point3d(10, 10, 0);
            block.AttributeCollection.AppendAttribute(attribute);
            tr.AddNewlyCreatedDBObject(attribute, true);
            TranslationExecutor.ApplyKeptAttribute(attribute, "SOURCE", "TARGET", settings);
            Check("attribute-owner-" + layout, attribute.OwnerId == block.ObjectId && block.AttributeCollection.Count == 1 && attribute.Tag == "LABEL");
            if (layout == "newline")
            {
                Check("attribute-multiline", attribute.IsMTextAttribute);
                using (var mt = attribute.MTextAttribute)
                    Check("attribute-newline-content", mt.Contents.Contains("SOURCE}") && mt.Contents.Contains("\\P{") && mt.Contents.Contains("TARGET"));
            }
            else Check("attribute-" + layout, attribute.TextString == settings.AppendKeptTranslation("SOURCE", "TARGET"));

            var existingMTextAttribute = new AttributeReference();
            existingMTextAttribute.SetDatabaseDefaults(db);
            existingMTextAttribute.Tag = "MULTILINE";
            existingMTextAttribute.IsMTextAttribute = true;
            using (var seed = existingMTextAttribute.MTextAttribute)
            {
                seed.TextHeight = 2.5;
                seed.Contents = "\\C1;SOURCE";
                existingMTextAttribute.MTextAttribute = seed;
            }
            existingMTextAttribute.UpdateMTextAttribute();
            block.AttributeCollection.AppendAttribute(existingMTextAttribute);
            tr.AddNewlyCreatedDBObject(existingMTextAttribute, true);
            var originalAttributeContents = existingMTextAttribute.MTextAttribute.Contents;
            TranslationExecutor.ApplyKeptAttribute(existingMTextAttribute, "SOURCE", "TARGET", settings);
            using (var updated = existingMTextAttribute.MTextAttribute)
            {
                Check("existing-mtext-attribute-preserved-" + layout, updated.Contents.Contains("\\C1;SOURCE") && updated.Contents.Contains("TARGET"));
                Check("existing-mtext-attribute-separated-" + layout, updated.Contents.Contains(settings.KeptTranslationMTextSeparator) && updated.Contents.Contains("TARGET"));
                if (layout != "newline") Check("existing-mtext-attribute-style-" + layout, existingMTextAttribute.IsMTextAttribute && originalAttributeContents.Contains("\\C1;"));
            }

            var dimension = new RotatedDimension(0, Point3d.Origin, new Point3d(20, 0, 0), new Point3d(10, -5, 0), "SOURCE", db.Dimstyle);
            model.AppendEntity(dimension);
            tr.AddNewlyCreatedDBObject(dimension, true);
            dimension.DimensionText = TranslationExecutor.FormatKeptDimensionOverride(settings, "SOURCE", "TARGET");
            dimension.RecomputeDimensionBlock(true);
            Check("dimension-" + layout, dimension.DimensionText == "SOURCE" + settings.KeptTranslationDimensionSeparator + "TARGET");
            tr.Commit();
        }
    }

    private static void TestSelectionApplyAllTargets()
    {
        var settings = new AppSettings { KeepOriginal = false, SkipChinese = false, SkipNumeric = false };
        using (var db = new Database(true, true))
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
            foreach (string content in new[] { " FIRST ", "SECOND", "THIRD" })
            {
                using (var text = new DBText())
                {
                    text.SetDatabaseDefaults(db);
                    text.TextString = content;
                    text.Height = 2.5;
                    text.Position = new Point3d(model.Cast<ObjectId>().Count() * 10, 0, 0);
                    model.AppendEntity(text);
                    tr.AddNewlyCreatedDBObject(text, true);
                }
            }
            tr.Commit();

            var diagnostics = new List<string>();
            var ids = model.Cast<ObjectId>().ToList();
            var targets = SelectionTextAccess.CollectTargets(db, ids, diagnostics);
            Check("selection-collect-all", targets.Count == 3 && SelectionTextAccess.UniqueTexts(targets).Count == 3);
            int changed = SelectionTextAccess.ApplyMatching(db, targets, "FIRST",
                "FIRST TRANSLATED", settings, false, diagnostics);
            Check("selection-apply-matching-source", changed == 1);
            var updatedTargets = SelectionTextAccess.CollectTargets(db, ids, diagnostics);
            Check("selection-writeback-matching-source", updatedTargets.Select(t => t.Text)
                .SequenceEqual(new[] { "FIRST TRANSLATED", "SECOND", "THIRD" }));
            Check("selection-skip-stale-source", SelectionTextAccess.ApplyMatching(db, targets, "FIRST",
                "STALE TRANSLATION", settings, false, diagnostics) == 0);

            var translations = new Dictionary<string, string>
            {
                { "FIRST TRANSLATED", "FINAL FIRST" },
                { "SECOND", "FINAL SECOND" },
                { "THIRD", "FINAL THIRD" },
            };
            changed = SelectionTextAccess.ApplyTranslations(db, updatedTargets, translations,
                settings, false, diagnostics);
            Check("selection-apply-distinct-translations", changed == 3);
            using (var verify = db.TransactionManager.StartTransaction())
            {
                var actualTexts = model.Cast<ObjectId>()
                    .Select(id => ((DBText)verify.GetObject(id, OpenMode.ForRead)).TextString).ToList();
                Check("selection-writeback-matches-each-source", actualTexts.SequenceEqual(
                    new[] { "FINAL FIRST", "FINAL SECOND", "FINAL THIRD" }));
                verify.Commit();
            }
        }
    }

    private static void TestTianzhengDxfClassification()
    {
        Check("dxf-TCH_TEXT", DrawingScanner.ClassifyTianzhengDxfName("TCH_TEXT") == TextKind.TianzhengText);
        Check("dxf-TCH_MTEXT", DrawingScanner.ClassifyTianzhengDxfName("TCH_MTEXT") == TextKind.TianzhengMText);
        Check("dxf-TDBTEXT", DrawingScanner.ClassifyTianzhengDxfName("TDBTEXT") == TextKind.TianzhengText);
        Check("dxf-TCH_DIMENSION", DrawingScanner.ClassifyTianzhengDxfName("TCH_DIMENSION") == TextKind.TianzhengText);
        Check("dxf-TCH_LEADER", DrawingScanner.ClassifyTianzhengDxfName("TCH_LEADER") == TextKind.TianzhengText);
        Check("dxf-unknown-TCH-object", DrawingScanner.ClassifyTianzhengDxfName("TCH_UNKNOWN_SYMBOL") == TextKind.TianzhengOther);
        Check("dxf-standard-leader-unchanged", DrawingScanner.ClassifyTianzhengDxfName("LEADER") == TextKind.None);
    }

    private static void TestTianzhengOverlay(string layout)
    {
        var settings = new AppSettings { KeepOriginal = true, KeepOriginalLayout = layout, TianzhengOverlayOffsetFactor = 1.35 };
        var segment = new TextSegment { Source = "SOURCE", Translation = "TARGET", Height = 2.5, WidthFactor = 0.8, Rotation = Math.PI / 2, InsertX = 20, InsertY = 30 };
        var text = TranslationExecutor.KeptOverlayText(settings, segment.Translation);
        var position = TranslationExecutor.KeptOverlayPosition(settings, segment);
        var baseline = Vector3d.XAxis.RotateBy(segment.Rotation, Vector3d.ZAxis).GetNormal();
        var down = baseline.CrossProduct(Vector3d.ZAxis).GetNormal();
        if (layout == "newline")
            Check("tianzheng-overlay-newline", text == "TARGET" && (position - (new Point3d(20, 30, 0) + down * 3.375)).Length < 1e-8);
        else if (layout == "slash")
        {
            double width = (double)typeof(TranslationExecutor).GetMethod("EstimateWidth", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { "SOURCE", 2.5, 0.8 });
            Check("tianzheng-overlay-slash", text == " / TARGET" && (position - (new Point3d(20, 30, 0) + baseline * (width + 0.5))).Length < 1e-8);
        }
        else
        {
            double width = (double)typeof(TranslationExecutor).GetMethod("EstimateWidth", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { "SOURCE", 2.5, 0.8 });
            Check("tianzheng-overlay-inline", text == "TARGET" && (position - (new Point3d(20, 30, 0) + baseline * (width + 1.125))).Length < 1e-8);
        }
    }

    private static void TestMText(string layout)
    {
        var settings = new AppSettings { KeepOriginal = true, KeepOriginalLayout = layout };
        var parsed = MTextSplitter.Parse("\\A1;{\\C1;SOURCE}\\PSECOND");
        var plan = new MTextPlan { Parsed = parsed };
        var translations = new Dictionary<int, string>();
        int nextId = 1;
        for (int i = 0; i < parsed.Segments.Count; i++)
        {
            if (!parsed.Segments[i].Translatable) continue;
            plan.PartToSegId[i] = nextId;
            translations[nextId++] = parsed.Segments[i].Text == "SOURCE" ? "TARGET" : "OTHER";
        }
        string contents = (string)typeof(TranslationExecutor).GetMethod("BuildKeptMTextContents", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { plan, translations, settings });
        var fullTranslation = TranslationExecutor.AppendKeptMTextContents("\\C1;SOURCE", "TARGET", settings);
        Check("multimodel-mtext-source-style-" + layout, fullTranslation.Contains("\\C1;SOURCE") && fullTranslation.Contains(settings.KeptTranslationMTextSeparator));
        using (var mtext = new MText())
        {
            mtext.Contents = contents;
            Check("mtext-format-" + layout, contents.Contains("\\C1;") && contents.StartsWith("{\\A1;") && contents.Contains("\\C1;SOURCE}"));
            Check("mtext-source-target-" + layout, mtext.Text.Contains("SOURCE") && mtext.Text.Contains("TARGET") && mtext.Text.Contains("SECOND") && mtext.Text.Contains("OTHER"));
            if (layout == "newline") Check("mtext-real-newline", contents.Contains("\\P") && !contents.Contains("\\\\P"));
            else Check("mtext-separator-" + layout, contents.Contains(settings.KeptTranslationMTextSeparator) && contents.Contains("SOURCE") && contents.Contains("TARGET"));
        }
    }
}
