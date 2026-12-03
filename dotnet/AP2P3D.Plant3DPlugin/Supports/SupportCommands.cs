using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.ProcessPower.DataLinks;
using Autodesk.ProcessPower.PlantInstance;
using Autodesk.ProcessPower.ProjectManager;
using Autodesk.ProcessPower.PnP3dObjects;
using AP2P3D.Plant3DPlugin.Commands;
using AP2P3D.Plant3DPlugin.Plant3D;

namespace AP2P3D.Plant3DPlugin.Supports
{
    public class SupportCommands
    {
        private static readonly object _pendingLock = new object();
        private static List<string> _pendingPcfPaths = new List<string>();
        private static string _pendingMode = "Spec";

        public static void QueuePendingSupports(IEnumerable<string> pcfPaths, string mode = "Spec")
        {
            lock (_pendingLock)
            {
                _pendingPcfPaths = pcfPaths?.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList()
                    ?? new List<string>();
                _pendingMode = string.IsNullOrWhiteSpace(mode) ? "Spec" : mode;
            }
        }

        [CommandMethod("AP2P3D_IMPORTPENDINGSUPPORTS")]
        public void ImportPendingSupports()
        {
            // Stop any PCF-to-Pipe dialog watcher before running post-import flange fix & support placement
            PcfDialogAutomator.StopAutoDismiss();

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            List<string> pcfPaths;
            string mode;
            lock (_pendingLock)
            {
                pcfPaths = new List<string>(_pendingPcfPaths);
                mode = _pendingMode;
                _pendingPcfPaths.Clear();
            }

            // Verify and auto-fix any flanged Connector BoltSet/Gasket sub-parts mismatched by PLANTPCFTOPIPE
            // using mating flange rules (Size, Facing, PressureClass) + PCF BOLT hints (Size, Description, Dia, Length, Qty)
            try
            {
                FlangedConnectionChecker.FixMismatchedFlangedConnectors(doc, targetIds: null, pcfPaths: pcfPaths, silentIfClean: false);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n[AP2P3D] Post-PCF flange fastener check warning: {ex.Message}");
            }

            if (pcfPaths.Count == 0)
            {
                ed.WriteMessage("\n[AP2P3D] No pending PCF files queued for support import.\n");
                return;
            }

            var allSupports = new List<SupportItem>();
            foreach (string pcfPath in pcfPaths)
            {
                try
                {
                    allSupports.AddRange(PcfParser.ParsePcf(pcfPath));
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage($"\n[AP2P3D] Failed to parse supports from '{Path.GetFileName(pcfPath)}': {ex.Message}");
                }
            }

            string sourceLabel = pcfPaths.Count == 1
                ? Path.GetFileName(pcfPaths[0])
                : $"{pcfPaths.Count} PCF files";

            if (allSupports.Count == 0)
            {
                ed.WriteMessage($"\n[AP2P3D] Piping import complete. No SUPPORT blocks found in {sourceLabel}.\n");
                doc.SendStringToExecute("_.ZOOM _E ", true, false, false);
                return;
            }

            ed.WriteMessage($"\n[AP2P3D] Piping import complete. Starting automatic support placement for {allSupports.Count} support(s)...");
            ExecuteSupportImport(doc, allSupports, sourceLabel, pcfPaths[0], fixedMode: mode);
        }
        [CommandMethod("IMPORTSUPPORTSFROMPCF")]
        [CommandMethod("IMPORTPCF")]
        [CommandMethod("AP2P3D_IMPORTSUPPORTS")]
        public void ImportSupportsFromPcf()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string[] selectedFiles;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "Select One or More PCF Files to Import Supports From";
                ofd.Filter = "PCF files (*.pcf)|*.pcf|All files (*.*)|*.*";
                ofd.Multiselect = true;

                string lastPath = PluginCommands.LastPcfPath;
                if (!string.IsNullOrEmpty(lastPath))
                {
                    string? initialDir = Path.GetDirectoryName(lastPath);
                    if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
                    {
                        ofd.InitialDirectory = initialDir;
                    }
                }

                if (ofd.ShowDialog() != DialogResult.OK || ofd.FileNames == null || ofd.FileNames.Length == 0)
                {
                    ed.WriteMessage("\nImport cancelled.");
                    return;
                }

                selectedFiles = ofd.FileNames;
            }

            var allSupports = new List<SupportItem>();
            foreach (string pcfPath in selectedFiles)
            {
                try
                {
                    var parsed = PcfParser.ParsePcf(pcfPath);
                    allSupports.AddRange(parsed);
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage($"\nFailed to parse PCF '{Path.GetFileName(pcfPath)}': {ex.Message}");
                }
            }

            PluginCommands.LastPcfPath = selectedFiles[selectedFiles.Length - 1];
            string sourceLabel = selectedFiles.Length == 1
                ? Path.GetFileName(selectedFiles[0])
                : $"{selectedFiles.Length} PCF files";

            ExecuteSupportImport(doc, allSupports, sourceLabel, selectedFiles[0]);
        }

        [CommandMethod("PLACESUPPORTSFROMCSV")]
        [CommandMethod("AP2P3D_SUPPORTSFROMCSV")]
        public void PlaceSupportsFromCsv()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            PromptOpenFileOptions pfo = new PromptOpenFileOptions("Select support CSV file")
            {
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*"
            };
            PromptFileNameResult pfr = ed.GetFileNameForOpen(pfo);
            if (pfr.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(pfr.StringResult))
            {
                ed.WriteMessage("\nImport cancelled.");
                return;
            }

            string csvPath = pfr.StringResult;
            List<SupportItem> supports;
            try
            {
                supports = PcfParser.ParseCsv(csvPath);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nFailed to parse CSV: {ex.Message}");
                return;
            }

            ExecuteSupportImport(doc, supports, Path.GetFileName(csvPath), csvPath);
        }

        private void ExecuteSupportImport(Document doc, List<SupportItem> supports, string sourceName, string? sourcePath = null, string? fixedMode = null)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;

            if (supports.Count == 0)
            {
                ed.WriteMessage($"\nNo SUPPORT items found in '{sourceName}'.");
                return;
            }

            ed.WriteMessage($"\n\n========================================================");
            ed.WriteMessage($"\nFound {supports.Count} support(s) in {sourceName}:");
            for (int i = 0; i < supports.Count; i++)
            {
                var s = supports[i];
                string tag = s.GetEffectiveSupportTag();
                string tagDisplay = string.IsNullOrEmpty(tag) ? "(no tag)" : tag;
                string desc = string.IsNullOrEmpty(s.Description) ? "Support" : s.Description;
                ed.WriteMessage($"\n  [{i + 1}] Tag: {tagDisplay} | {desc} at ({s.X:F1}, {s.Y:F1}, {s.Z:F1}) [Dir: {s.Direction}, Bore: {s.Bore}\", Line: {s.Pipeline}]");
            }
            ed.WriteMessage($"\n========================================================");

            string mode;
            if (!string.IsNullOrWhiteSpace(fixedMode))
            {
                mode = fixedMode!;
            }
            else
            {
                // Ask user for mode: Spec (default - search Support Tag & pipe size in PipeSupportsSpec), Clone, or Markers
                PromptKeywordOptions pko = new PromptKeywordOptions("\nPlacement mode: ");
                pko.Keywords.Add("Spec");
                pko.Keywords.Add("Clone");
                pko.Keywords.Add("Markers");
                pko.Keywords.Default = "Spec";
                pko.AllowNone = true;

                PromptResult pr = ed.GetKeywords(pko);
                if (pr.Status != PromptStatus.OK && pr.Status != PromptStatus.None)
                {
                    ed.WriteMessage("\nOperation cancelled.");
                    return;
                }

                mode = (pr.Status == PromptStatus.None) ? "Spec" : pr.StringResult;
            }
            ObjectId templateSupportId = ObjectId.Null;

            if (mode.Equals("Clone", StringComparison.OrdinalIgnoreCase))
            {
                PromptEntityOptions peo = new PromptEntityOptions(
                    "\nSelect an existing Plant 3D Support in the drawing to use as template (or press ENTER for 3D Markers): ");
                peo.SetRejectMessage("\nSelected entity must be a Plant 3D Support object.");
                peo.AddAllowedClass(typeof(Support), false);
                peo.AllowNone = true;

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status == PromptStatus.OK)
                {
                    templateSupportId = per.ObjectId;
                }
                else
                {
                    ed.WriteMessage("\nNo template support selected. Falling back to 3D visual markers.");
                    mode = "Markers";
                }
            }

            int placed = 0;
            int failed = 0;
            int specMatched = 0;

            using (DocumentLock docLock = doc.LockDocument())
            {
                // Set point display mode so visual markers render nicely
                try
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("PDMODE", 34); // circle + cross
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("PDSIZE", 150.0); // 150 unit size
                }
                catch { }

                // Cache resolved spec file paths by spec name
                var specFileCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                var placedSupportLayers = new List<(ObjectId Id, string LayerName)>();

                for (int i = 0; i < supports.Count; i++)
                {
                    var s = supports[i];
                    Point3d pt = new Point3d(s.X, s.Y, s.Z);

                    try
                    {
                        bool isInserted = false;

                        // Resolve nearest pipe/fitting in drawing, snapped point on centerline, size, direction, and layer
                        ObjectId pipeId = ObjectId.Null;
                        Vector3d pipeDir = default;
                        double pipeDist = double.MaxValue;
                        double drawingPipeSize = 0.0;
                        Point3d snappedPt = pt;
                        string parentPipeLayer = string.Empty;
                        try
                        {
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                pipeId = FindNearestPipeRun(tr, db, pt, s.Pipeline, out pipeDist, out pipeDir, out drawingPipeSize, out snappedPt, out parentPipeLayer);
                                tr.Commit();
                            }
                        }
                        catch { }

                        if (pipeId != ObjectId.Null && !pipeId.IsNull)
                        {
                            pt = snappedPt;
                        }

                        string supportLayerName = PipeSupportSpecService.BuildSupportLayerName(parentPipeLayer, s.Pipeline);
                        PipeSupportSpecService.EnsureLayerExists(db, supportLayerName);

                        double effectiveBore = s.Bore > 0 ? s.Bore : drawingPipeSize;

                        // Fallback to PCF pipe direction if no pipe in drawing or pipe is too far
                        if (pipeId == ObjectId.Null || pipeDir.Length < 0.001)
                        {
                            if (s.HasPipeDir)
                            {
                                pipeDir = new Vector3d(s.PipeDirX, s.PipeDirY, s.PipeDirZ);
                                if (pipeDir.Length > 0.001) pipeDir = pipeDir.GetNormal();
                            }
                            else
                            {
                                pipeDir = Vector3d.XAxis;
                            }
                        }

                        if (mode.Equals("Spec", StringComparison.OrdinalIgnoreCase))
                        {
                            string specLookupName = !string.IsNullOrWhiteSpace(s.Spec) ? s.Spec : "PipeSupportsSpec";
                            if (!specFileCache.TryGetValue(specLookupName, out string? specFilePath))
                            {
                                specFilePath = PipeSupportSpecService.FindSpecFile(doc, specLookupName, sourcePath ?? sourceName);
                                specFileCache[specLookupName] = specFilePath;
                            }

                            if (!string.IsNullOrEmpty(specFilePath))
                            {
                                string primaryTag = s.GetEffectiveSupportTag();
                                MatchedSupportPart? matched = PipeSupportSpecService.SearchSupportPart(specFilePath!, s, effectiveBore, out string matchedTag);
                                if (matched != null)
                                {
                                    specMatched++;
                                    ed.WriteMessage($"\n  [Match #{i + 1}] Support Tag '{matchedTag}', Pipe Size {effectiveBore}\" -> Found: {matched.ShortDescription} (Size: {matched.NominalDiameter}{matched.NominalUnit}, PnPID: {matched.PnPID}) in '{matched.SpecName}'");

                                    ObjectId newId = PipeSupportSpecService.InsertSupportFromSpec(doc, matched, pt, s, i + 1, pipeId, pipeDir, supportLayerName);
                                    if (newId != ObjectId.Null)
                                    {
                                        placedSupportLayers.Add((newId, supportLayerName));
                                        placed++;
                                        isInserted = true;
                                    }
                                    else
                                    {
                                        ed.WriteMessage($"\n  [Fallback] Native insert failed for support #{i + 1}. Visual marker will represent it.");
                                    }
                                }
                                else
                                {
                                    ed.WriteMessage($"\n  [No Match] Support #{i + 1}: Support Tag '{primaryTag}', Pipe Size {effectiveBore}\" not found in '{Path.GetFileName(specFilePath)}'.");
                                }
                            }
                            else
                            {
                                ed.WriteMessage($"\n  [Spec Notice] Support spec '{specLookupName}' could not be located.");
                            }
                        }
                        else if (mode.Equals("Clone", StringComparison.OrdinalIgnoreCase) && templateSupportId != ObjectId.Null)
                        {
                            ObjectId clonedId = ObjectId.Null;
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                clonedId = PlaceSupportByCloning(tr, db, doc, templateSupportId, pt, s, i + 1, pipeId, pipeDir, supportLayerName);
                                tr.Commit();
                            }

                            if (clonedId != ObjectId.Null)
                            {
                                if (pipeId != ObjectId.Null && !pipeId.IsNull)
                                {
                                    PipeSupportSpecService.ConnectSupportToPipe(ed, db, clonedId, pipeId, pt, i + 1, pipeDir);
                                }
                                PipeSupportSpecService.SetEntityLayer(db, clonedId, supportLayerName);
                                placedSupportLayers.Add((clonedId, supportLayerName));
                                placed++;
                                isInserted = true;
                            }
                        }

                        // Place 3D visual marker & tag label ONLY if the support was NOT found in spec (or insert failed / Markers mode)
                        if (!isInserted)
                        {
                            string reason = mode.Equals("Spec", StringComparison.OrdinalIgnoreCase)
                                ? "Not Found in Spec"
                                : "Visual Marker";

                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                                PlaceVisualMarker(tr, btr, pt, s, i + 1, pipeDir, reason, supportLayerName);
                                tr.Commit();
                                placed++;
                            }

                            ed.WriteMessage($"\n  [Marker Placed] Visual marker placed for Support #{i + 1} at ({s.X:F1}, {s.Y:F1}, {s.Z:F1}) [{reason}] on layer '{supportLayerName}'.");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        failed++;
                        ed.WriteMessage($"\n  Error placing support #{i + 1} at ({s.X:F1}, {s.Y:F1}, {s.Z:F1}): {ex.Message}");
                    }
                }

                // Final pass: enforce <ParentPipeLayer>_Supports on all placed native supports
                // in case Plant 3D's auto-layering reactor reassigned any layer during the batch
                foreach (var entry in placedSupportLayers)
                {
                    PipeSupportSpecService.SetEntityLayer(db, entry.Id, entry.LayerName);
                }
            }

            ed.WriteMessage($"\n\n========================================================");
            ed.WriteMessage($"\nDone. Successfully placed: {placed} support(s). (Spec matched: {specMatched}, Failed: {failed})");
            ed.WriteMessage($"\n========================================================\n");

            // Auto-zoom to bounding box of placed supports so user sees them immediately
            try
            {
                if (supports.Count > 0)
                {
                    double minX = supports.Min(p => p.X);
                    double maxX = supports.Max(p => p.X);
                    double minY = supports.Min(p => p.Y);
                    double maxY = supports.Max(p => p.Y);
                    double span = Math.Max(maxX - minX, maxY - minY);
                    double margin = Math.Max(span * 0.6, 2500.0);
                    doc.SendStringToExecute($"_ZOOM _W {minX - margin:F1},{minY - margin:F1} {maxX + margin:F1},{maxY + margin:F1} ", true, false, false);
                }
                else
                {
                    doc.SendStringToExecute("._ZOOM _E ", true, false, false);
                }
            }
            catch { }
        }

        private void PlaceVisualMarker(
            Transaction tr, BlockTableRecord btr, Point3d pt, SupportItem s, int index, Vector3d pipeDir, string reason = "", string? supportLayerName = null)
        {
            string layerName = string.IsNullOrWhiteSpace(supportLayerName) ? "PCF_SUPPORTS" : supportLayerName!;
            double radius = Math.Max((s.Bore > 0 ? s.Bore * 25.4 / 2.0 : 100.0), 100.0);

            Vector3d u = (pipeDir.Length > 0.001) ? pipeDir.GetNormal() : Vector3d.XAxis;
            Vector3d toX = (Math.Abs(u.Z) < 0.99) ? u.CrossProduct(Vector3d.ZAxis).GetNormal() : u.CrossProduct(Vector3d.YAxis).GetNormal();
            Vector3d w = toX.CrossProduct(u).GetNormal();

            // Distinct color: Orange (ACI 30) for unmatched, Yellow (ACI 2) for standard
            short markerColor = string.IsNullOrEmpty(reason) || reason.IndexOf("Not", StringComparison.OrdinalIgnoreCase) < 0
                ? (short)2   // Yellow
                : (short)30;  // Orange

            // 1. Center DBPoint
            DBPoint pointEntity = new DBPoint(pt)
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, markerColor)
            };
            btr.AppendEntity(pointEntity);
            tr.AddNewlyCreatedDBObject(pointEntity, true);

            // 2. 3D Ring Circle - collar around parent pipe
            Circle pipeCollar = new Circle(pt, u, radius)
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, markerColor)
            };
            btr.AppendEntity(pipeCollar);
            tr.AddNewlyCreatedDBObject(pipeCollar, true);

            // Horizontal reference ring
            Circle ringH = new Circle(pt, Vector3d.ZAxis, radius)
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, 8) // Dark grey
            };
            btr.AppendEntity(ringH);
            tr.AddNewlyCreatedDBObject(ringH, true);

            // 3. Line along parent pipe (elongated to clearly show orientation)
            Line lineAlong = new Line(pt - u * (radius * 1.6), pt + u * (radius * 1.6))
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, 3) // Green for pipe alignment
            };
            btr.AppendEntity(lineAlong);
            tr.AddNewlyCreatedDBObject(lineAlong, true);

            // Line across parent pipe (lateral)
            Line lineAcross = new Line(pt - toX * radius, pt + toX * radius)
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, markerColor)
            };
            btr.AppendEntity(lineAcross);
            tr.AddNewlyCreatedDBObject(lineAcross, true);

            // 4. Direction indicator line if DOWN or UP
            if (!string.IsNullOrEmpty(s.Direction))
            {
                Vector3d dirVec = w.Negate() * (radius * 2); // default DOWN
                if (s.Direction.IndexOf("UP", StringComparison.OrdinalIgnoreCase) >= 0)
                    dirVec = w * (radius * 2);
                else if (s.Direction.IndexOf("NORTH", StringComparison.OrdinalIgnoreCase) >= 0)
                    dirVec = Vector3d.YAxis * (radius * 2);
                else if (s.Direction.IndexOf("SOUTH", StringComparison.OrdinalIgnoreCase) >= 0)
                    dirVec = Vector3d.YAxis.Negate() * (radius * 2);
                else if (s.Direction.IndexOf("EAST", StringComparison.OrdinalIgnoreCase) >= 0)
                    dirVec = Vector3d.XAxis * (radius * 2);
                else if (s.Direction.IndexOf("WEST", StringComparison.OrdinalIgnoreCase) >= 0)
                    dirVec = Vector3d.XAxis.Negate() * (radius * 2);

                Line dirLine = new Line(pt, pt + dirVec)
                {
                    Layer = layerName,
                    Color = Color.FromColorIndex(ColorMethod.ByAci, 1) // Red for direction
                };
                btr.AppendEntity(dirLine);
                tr.AddNewlyCreatedDBObject(dirLine, true);
            }

            // 5. Leader line & MText label
            Vector3d textOffset = new Vector3d(radius * 1.5, radius * 1.5, radius);
            Point3d textLoc = pt + textOffset;

            Line leader = new Line(pt, textLoc)
            {
                Layer = layerName,
                Color = Color.FromColorIndex(ColorMethod.ByAci, 7) // White/Grey
            };
            btr.AppendEntity(leader);
            tr.AddNewlyCreatedDBObject(leader, true);

            string desc = string.IsNullOrEmpty(s.Description) ? "SUPPORT" : s.Description;
            string effectiveTag = s.GetEffectiveSupportTag();
            string tagStr = string.IsNullOrEmpty(effectiveTag) ? "" : $"\\PTag: {effectiveTag}";
            string dirStr = string.IsNullOrEmpty(s.Direction) ? "" : $" [{s.Direction}]";
            string pipeStr = string.IsNullOrEmpty(s.Pipeline) ? "" : $"\\PLine: {s.Pipeline}";
            string boreStr = s.Bore > 0 ? $" | Size: {s.Bore}\"" : "";
            string reasonStr = string.IsNullOrEmpty(reason) ? "" : $"\\P{{\\C1;[{reason}]}}";

            MText label = new MText
            {
                Location = textLoc,
                Contents = $"{{\\C{markerColor};Support #{index}: {desc}{dirStr}}}{reasonStr}{tagStr}{boreStr}{pipeStr}",
                TextHeight = Math.Max(radius * 0.4, 50.0),
                Layer = layerName
            };
            btr.AppendEntity(label);
            tr.AddNewlyCreatedDBObject(label, true);
        }

        private ObjectId PlaceSupportByCloning(
            Transaction tr,
            Database db,
            Document doc,
            ObjectId templateSupportId,
            Point3d point,
            SupportItem s,
            int index,
            ObjectId pipeId,
            Vector3d pipeDir,
            string supportLayerName)
        {
            Editor ed = doc.Editor;

            if (pipeId == ObjectId.Null)
            {
                ed.WriteMessage($"\n  Notice: no pipe found near {point}. Placing support anyway.");
            }

            // Step 1: Clone template support
            ObjectIdCollection idsToClone = new ObjectIdCollection { templateSupportId };
            IdMapping idMap = new IdMapping();
            db.DeepCloneObjects(idsToClone, db.CurrentSpaceId, idMap, false);

            ObjectId newId = ObjectId.Null;
            foreach (IdPair pair in idMap)
            {
                if (pair.Key == templateSupportId && pair.IsCloned)
                {
                    newId = pair.Value;
                    break;
                }
            }

            if (newId == ObjectId.Null)
            {
                ed.WriteMessage($"\n  DeepClone failed for support #{index}. Falling back to 3D marker.");
                return ObjectId.Null;
            }

            // Step 2: Move clone to target position & align along parent pipe
            Support clonedSupport = (Support)tr.GetObject(newId, OpenMode.ForWrite);
            try { clonedSupport.Layer = supportLayerName; } catch { }
            Point3d oldPos = clonedSupport.Position;
            Vector3d moveVec = point - oldPos;
            clonedSupport.TransformBy(Matrix3d.Displacement(moveVec));

            if (pipeDir.Length > 0.001)
            {
                bool clonedAligned = false;
                if (pipeId != ObjectId.Null && !pipeId.IsNull)
                {
                    try
                    {
                        if (Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.FindSupportAlignment(
                            clonedSupport.PartSizeProperties, pipeId, point, out Port pipePort))
                        {
                            clonedAligned = Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.AlignSupport(
                                clonedSupport, clonedSupport.PartSizeProperties, false, pipeId, pipePort);
                        }
                    }
                    catch { }
                }

                if (!clonedAligned)
                {
                    PipeSupportSpecService.AlignSupportGeometrically(clonedSupport, point, pipeDir, s.Direction);
                }
            }

            ed.WriteMessage($"\n  Cloned support #{index} to ({point.X:F1}, {point.Y:F1}, {point.Z:F1}) [{s.Pipeline}] oriented along pipe.");

            // Step 3: Write linked properties to Piping.dcf
            try
            {
                DataLinksManagerCollection managers = PlantApplication.CurrentProject.DataLinksManagers;
                DataLinksManager? pipingDlm = null;
                foreach (DataLinksManager dlm in managers)
                {
                    if (dlm?.Name != null && dlm.Name.IndexOf("Piping.dcf", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        pipingDlm = dlm;
                        break;
                    }
                }

                if (pipingDlm != null)
                {
                    string effectiveTag = s.GetEffectiveSupportTag();
                    StringCollection pnames = new StringCollection { "Tag" };
                    StringCollection pvals = new StringCollection
                    {
                        string.IsNullOrEmpty(effectiveTag) ? $"SUP-{index}" : effectiveTag
                    };
                    if (!string.IsNullOrWhiteSpace(s.Pipeline))
                    {
                        pnames.Add("LineNumberTag");
                        pvals.Add(s.Pipeline);
                    }
                    pipingDlm.SetProperties(newId, pnames, pvals);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n  Property update note: {ex.Message}");
            }

            return newId;
        }

        private ObjectId FindNearestPipeRun(
            Transaction tr,
            Database db,
            Point3d point,
            string pipelineTag,
            out double bestDistance,
            out Vector3d pipeDir,
            out double pipeNominalSize,
            out Point3d closestPointOnPipe,
            out string parentPipeLayer)
        {
            ObjectId bestId = ObjectId.Null;
            bestDistance = double.MaxValue;
            pipeDir = Vector3d.XAxis;
            pipeNominalSize = 0.0;
            closestPointOnPipe = point;
            parentPipeLayer = string.Empty;

            ObjectId bestPartId = ObjectId.Null;
            double bestPartDistance = double.MaxValue;
            Vector3d bestPartDir = Vector3d.XAxis;
            double bestPartSize = 0.0;
            Point3d bestPartPt = point;
            string bestPartLayer = string.Empty;

            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(
                db.CurrentSpaceId, OpenMode.ForRead);

            foreach (ObjectId id in btr)
            {
                DBObject obj;
                try { obj = tr.GetObject(id, OpenMode.ForRead); }
                catch { continue; }

                if (obj is Pipe pipe)
                {
                    Point3d closest = ClosestPointOnSegment(point, pipe.StartPoint, pipe.EndPoint);
                    double dist = point.DistanceTo(closest);
                    if (dist < bestDistance)
                    {
                        bestDistance = dist;
                        bestId = id;
                        closestPointOnPipe = closest;
                        parentPipeLayer = pipe.Layer ?? string.Empty;
                        Vector3d dir = pipe.EndPoint - pipe.StartPoint;
                        if (dir.Length > 0.001)
                        {
                            pipeDir = dir.GetNormal();
                        }
                        try
                        {
                            if (pipe.PartSizeProperties != null)
                            {
                                pipeNominalSize = pipe.PartSizeProperties.NominalDiameter.Value;
                            }
                        }
                        catch { }
                    }
                }
                else if (obj is Part part && !(obj is Support))
                {
                    try
                    {
                        Point3d partPos = part.Position;
                        double dist = point.DistanceTo(partPos);
                        if (dist < bestPartDistance)
                        {
                            bestPartDistance = dist;
                            bestPartId = id;
                            bestPartPt = partPos;
                            bestPartLayer = part.Layer ?? string.Empty;
                            var ports = part.GetPorts(PortType.Static);
                            if (ports != null && ports.Count > 0 && ports[0].Direction.Length > 0.001)
                            {
                                bestPartDir = ports[0].Direction.GetNormal();
                            }
                            if (part.PartSizeProperties != null)
                            {
                                bestPartSize = part.PartSizeProperties.NominalDiameter.Value;
                            }
                        }
                    }
                    catch { }
                }
            }

            if (bestDistance > 500.0)
            {
                if (bestPartId != ObjectId.Null && bestPartDistance <= 500.0)
                {
                    bestId = bestPartId;
                    bestDistance = bestPartDistance;
                    pipeDir = bestPartDir;
                    pipeNominalSize = bestPartSize;
                    closestPointOnPipe = bestPartPt;
                    parentPipeLayer = bestPartLayer;
                }
                else
                {
                    bestId = ObjectId.Null;
                    pipeNominalSize = 0.0;
                    closestPointOnPipe = point;
                    parentPipeLayer = string.Empty;
                }
            }

            return bestId;
        }

        private Point3d ClosestPointOnSegment(Point3d p, Point3d a, Point3d b)
        {
            Vector3d ab = b - a;
            double abLenSq = ab.DotProduct(ab);
            if (abLenSq < 1e-9)
                return a;

            double t = (p - a).DotProduct(ab) / abLenSq;
            t = Math.Max(0.0, Math.Min(1.0, t));
            return a + ab * t;
        }
    }
}
