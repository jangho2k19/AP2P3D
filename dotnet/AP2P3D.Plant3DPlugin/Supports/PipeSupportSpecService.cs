using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.ProcessPower.DataLinks;
using Autodesk.ProcessPower.P3dProjectParts;
using Autodesk.ProcessPower.PlantInstance;
using Autodesk.ProcessPower.PnP3dDataLinks;
using Autodesk.ProcessPower.PnP3dObjects;
using Autodesk.ProcessPower.ProjectManager;

namespace AP2P3D.Plant3DPlugin.Supports
{
    public class MatchedSupportPart
    {
        public int PnPID { get; set; }
        public string ItemCode { get; set; } = "";
        public double NominalDiameter { get; set; }
        public string NominalUnit { get; set; } = "";
        public string ShortDescription { get; set; } = "";
        public string PartSizeLongDesc { get; set; } = "";
        public string PartCategory { get; set; } = "";
        public string ContentGeometryTemplate { get; set; } = "";
        public string ContentGeometryParamDefinition { get; set; } = "";
        public string SpecName { get; set; } = "";
        public string SpecFilePath { get; set; } = "";
    }

    public static class PipeSupportSpecService
    {
        /// <summary>
        /// Locates the PipeSupportsSpec file (.pspc / .pspx) across project, drawing, PCF, content and custom directories.
        /// If not found automatically, prompts the user to select the spec file.
        /// </summary>
        public static string? FindSpecFile(Document doc, string preferredSpecName, string? pcfPath)
        {
            Editor ed = doc.Editor;

            if (string.IsNullOrWhiteSpace(preferredSpecName))
            {
                preferredSpecName = "PipeSupportsSpec";
            }

            string cleanName = Path.GetFileNameWithoutExtension(preferredSpecName);

            var candidatePaths = new List<string>();

            // 1. Search in active Plant 3D Project Spec Sheets
            try
            {
                if (PlantApplication.CurrentProject != null)
                {
                    string projFolder = PlantApplication.CurrentProject.ProjectFolderPath ?? "";
                    if (!string.IsNullOrEmpty(projFolder))
                    {
                        string specSheetsDir = Path.Combine(projFolder, "Spec Sheets");
                        if (Directory.Exists(specSheetsDir))
                        {
                            candidatePaths.Add(Path.Combine(specSheetsDir, cleanName + ".pspc"));
                            candidatePaths.Add(Path.Combine(specSheetsDir, cleanName + ".pspx"));
                            candidatePaths.Add(Path.Combine(specSheetsDir, "PipeSupportsSpec.pspc"));
                            candidatePaths.Add(Path.Combine(specSheetsDir, "PipeSupportsSpec.pspx"));
                            candidatePaths.Add(Path.Combine(specSheetsDir, "PipeSupportSpec.pspc"));
                            candidatePaths.Add(Path.Combine(specSheetsDir, "PipeSupportSpec.pspx"));
                        }
                    }

                    if (PlantApplication.CurrentProject.ProjectParts["Piping"] is PipingProject pp)
                    {
                        try
                        {
                            var specFiles = pp.SpecFileNames;
                            if (specFiles != null)
                            {
                                foreach (string fn in specFiles)
                                {
                                    if (!string.IsNullOrEmpty(fn) &&
                                        (fn.IndexOf(cleanName, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         fn.IndexOf("PipeSupport", StringComparison.OrdinalIgnoreCase) >= 0))
                                    {
                                        candidatePaths.Add(fn);
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // 2. Search in current drawing directory
            try
            {
                string dwgDir = Path.GetDirectoryName(doc.Database.Filename) ?? "";
                if (!string.IsNullOrEmpty(dwgDir) && Directory.Exists(dwgDir))
                {
                    candidatePaths.Add(Path.Combine(dwgDir, cleanName + ".pspc"));
                    candidatePaths.Add(Path.Combine(dwgDir, cleanName + ".pspx"));
                    candidatePaths.Add(Path.Combine(dwgDir, "PipeSupportsSpec.pspc"));
                    candidatePaths.Add(Path.Combine(dwgDir, "PipeSupportsSpec.pspx"));
                }
            }
            catch { }

            // 3. Search in PCF directory
            if (!string.IsNullOrEmpty(pcfPath))
            {
                string pcfDir = Path.GetDirectoryName(pcfPath) ?? "";
                if (!string.IsNullOrEmpty(pcfDir) && Directory.Exists(pcfDir))
                {
                    candidatePaths.Add(Path.Combine(pcfDir, cleanName + ".pspc"));
                    candidatePaths.Add(Path.Combine(pcfDir, cleanName + ".pspx"));
                    candidatePaths.Add(Path.Combine(pcfDir, "PipeSupportsSpec.pspc"));
                    candidatePaths.Add(Path.Combine(pcfDir, "PipeSupportsSpec.pspx"));
                }
            }

            // 4. Search in AutoCAD Plant 3D Content directory (CPak Common)
            string[] contentYears = { "2024", "2025", "2023", "2022", "2021" };
            foreach (string yr in contentYears)
            {
                string cpak = $@"C:\AutoCAD Plant 3D {yr} Content\CPak Common";
                if (Directory.Exists(cpak))
                {
                    candidatePaths.Add(Path.Combine(cpak, cleanName + ".pspc"));
                    candidatePaths.Add(Path.Combine(cpak, cleanName + ".pspx"));
                    candidatePaths.Add(Path.Combine(cpak, "PipeSupportsSpec.pspc"));
                    candidatePaths.Add(Path.Combine(cpak, "PipeSupportsSpec.pspx"));
                }
            }

            // 5. Search in User Received Files / Document folders
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] userDirs =
            {
                Path.Combine(userProfile, @"Documents\Received Files\SPEC - built using 2000_AP catalogue"),
                Path.Combine(userProfile, @"Documents\Received Files")
            };
            foreach (string udir in userDirs)
            {
                if (Directory.Exists(udir))
                {
                    candidatePaths.Add(Path.Combine(udir, cleanName + ".pspc"));
                    candidatePaths.Add(Path.Combine(udir, cleanName + ".pspx"));
                    candidatePaths.Add(Path.Combine(udir, "PipeSupportsSpec.pspc"));
                    candidatePaths.Add(Path.Combine(udir, "PipeSupportsSpec.pspx"));
                }
            }

            // Check candidate paths
            foreach (string cand in candidatePaths)
            {
                if (File.Exists(cand))
                {
                    ed.WriteMessage($"\n[SpecFinder] Found spec file at: {cand}");
                    return cand;
                }
            }

            // Fallback: Prompt user to select spec file
            ed.WriteMessage($"\n[SpecFinder] Could not automatically locate '{cleanName}'. Please select the spec file:");
            PromptOpenFileOptions pfo = new PromptOpenFileOptions("Select Pipe Support Spec (.pspc or .pspx)")
            {
                Filter = "Plant 3D Spec (*.pspc;*.pspx)|*.pspc;*.pspx|All files (*.*)|*.*"
            };
            PromptFileNameResult pfr = ed.GetFileNameForOpen(pfo);
            if (pfr.Status == PromptStatus.OK && File.Exists(pfr.StringResult))
            {
                return pfr.StringResult;
            }

            return null;
        }

        /// <summary>
        /// Searches the spec SQLite database for a support matching the PCF Support Tag and pipe size (Bore).
        /// </summary>
        public static MatchedSupportPart? SearchSupportPart(string specFilePath, SupportItem support, double pipeBore, out string matchedTag)
        {
            matchedTag = "";
            if (support == null) return null;

            var candidates = support.GetSearchTags();
            foreach (string tag in candidates)
            {
                var found = SearchSupportPart(specFilePath, tag, pipeBore);
                if (found != null)
                {
                    matchedTag = tag;
                    return found;
                }
            }

            return null;
        }

        /// <summary>
        /// Searches the spec SQLite database for a support matching Support Tag and pipe size (Bore).
        /// </summary>
        public static MatchedSupportPart? SearchSupportPart(string specFilePath, string supportTag, double pipeBore)
        {
            if (string.IsNullOrWhiteSpace(specFilePath)) return null;

            // Ensure we query the .pspc SQLite database
            string pspcPath = specFilePath;
            if (specFilePath.EndsWith(".pspx", StringComparison.OrdinalIgnoreCase))
            {
                pspcPath = Path.ChangeExtension(specFilePath, ".pspc");
            }

            if (!File.Exists(pspcPath))
            {
                return null;
            }

            string specName = Path.GetFileNameWithoutExtension(specFilePath);
            string targetTag = (supportTag ?? "").Trim().TrimEnd('$').Trim();
            if (string.IsNullOrEmpty(targetTag)) return null;

            // Skip generic placeholder labels that would falsely match unrelated supports
            if (targetTag.Equals("SUPPORT", StringComparison.OrdinalIgnoreCase) ||
                targetTag.Equals("GENERAL SUPPORT", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string connectionString = $"Data Source={pspcPath};Version=3;Read Only=True;";

            using (var conn = new SQLiteConnection(connectionString))
            {
                conn.Open();

                // 1. Query for exact Support Tag match across ItemCode, ShortDescription, PartSizeLongDesc, PartFamilyLongDesc
                string query = @"
                    SELECT PnPID, ItemCode, NominalDiameter, NominalUnit, ShortDescription, 
                           PartSizeLongDesc, PartCategory, ContentGeometryTemplate, ContentGeometryParamDefinition
                    FROM EngineeringItems
                    WHERE TRIM(UPPER(IFNULL(ItemCode, ''))) = TRIM(UPPER(@tag))
                       OR TRIM(UPPER(IFNULL(ShortDescription, ''))) = TRIM(UPPER(@tag))
                       OR TRIM(UPPER(IFNULL(PartSizeLongDesc, ''))) = TRIM(UPPER(@tag))
                       OR TRIM(UPPER(IFNULL(PartFamilyLongDesc, ''))) = TRIM(UPPER(@tag))";

                var candidates = ReadCandidates(conn, query, "@tag", targetTag, specName, specFilePath);

                // 2. Fallback: check if ItemCode contains the tag (e.g. base code match)
                if (candidates.Count == 0 && targetTag.Length >= 2)
                {
                    string fallbackQuery = @"
                        SELECT PnPID, ItemCode, NominalDiameter, NominalUnit, ShortDescription, 
                               PartSizeLongDesc, PartCategory, ContentGeometryTemplate, ContentGeometryParamDefinition
                        FROM EngineeringItems
                        WHERE IFNULL(ItemCode, '') != ''
                          AND UPPER(ItemCode) LIKE UPPER(@likeTag)";

                    candidates = ReadCandidates(conn, fallbackQuery, "@likeTag", "%" + targetTag + "%", specName, specFilePath);
                }

                // 3. Fallback: prefix match where PCF Support Tag starts with spec PartSizeLongDesc or ItemCode
                //    followed by a delimiter ('-', '_', ' ') (e.g. PCF "DS1-2\"-A-1000" -> spec "DS1-2\"" or "DS1")
                if (candidates.Count == 0 && targetTag.Length >= 2)
                {
                    string prefixQuery = @"
                        SELECT PnPID, ItemCode, NominalDiameter, NominalUnit, ShortDescription, 
                               PartSizeLongDesc, PartCategory, ContentGeometryTemplate, ContentGeometryParamDefinition
                        FROM EngineeringItems
                        WHERE (IFNULL(PartSizeLongDesc, '') != '' AND (
                                UPPER(@tag) LIKE UPPER(TRIM(PartSizeLongDesc)) || '-%'
                             OR UPPER(@tag) LIKE UPPER(TRIM(PartSizeLongDesc)) || '_%'
                             OR UPPER(@tag) LIKE UPPER(TRIM(PartSizeLongDesc)) || ' %'))
                           OR (IFNULL(ItemCode, '') != '' AND (
                                UPPER(@tag) LIKE UPPER(TRIM(ItemCode)) || '-%'
                             OR UPPER(@tag) LIKE UPPER(TRIM(ItemCode)) || '_%'
                             OR UPPER(@tag) LIKE UPPER(TRIM(ItemCode)) || ' %'))";

                    candidates = ReadCandidates(conn, prefixQuery, "@tag", targetTag, specName, specFilePath);
                }

                if (candidates.Count == 0) return null;

                // Match NominalDiameter against pipeBore
                MatchedSupportPart? bestMatch = null;
                double bestDiff = double.MaxValue;

                foreach (var cand in candidates)
                {
                    double diff = GetSizeDifference(cand.NominalDiameter, pipeBore);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        bestMatch = cand;
                    }
                }

                // Only accept match if pipe size matches within acceptable tolerance (0.5 in / ~12.7 mm),
                // or if bore was not specified
                if (pipeBore <= 0)
                {
                    return candidates[0];
                }

                if (bestMatch != null && bestDiff < 0.5)
                {
                    return bestMatch;
                }

                return null;
            }
        }

        private static List<MatchedSupportPart> ReadCandidates(
            SQLiteConnection conn,
            string query,
            string paramName,
            string paramValue,
            string specName,
            string specFilePath)
        {
            var candidates = new List<MatchedSupportPart>();
            using (var cmd = new SQLiteCommand(query, conn))
            {
                cmd.Parameters.AddWithValue(paramName, paramValue);

                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var part = new MatchedSupportPart
                        {
                            PnPID = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader[0]),
                            ItemCode = reader.IsDBNull(1) ? "" : reader[1].ToString() ?? "",
                            NominalDiameter = reader.IsDBNull(2) ? 0.0 : Convert.ToDouble(reader[2], CultureInfo.InvariantCulture),
                            NominalUnit = reader.IsDBNull(3) ? "" : reader[3].ToString() ?? "",
                            ShortDescription = reader.IsDBNull(4) ? "" : reader[4].ToString() ?? "",
                            PartSizeLongDesc = reader.IsDBNull(5) ? "" : reader[5].ToString() ?? "",
                            PartCategory = reader.IsDBNull(6) ? "" : reader[6].ToString() ?? "",
                            ContentGeometryTemplate = reader.IsDBNull(7) ? "" : reader[7].ToString() ?? "",
                            ContentGeometryParamDefinition = reader.IsDBNull(8) ? "" : reader[8].ToString() ?? "",
                            SpecName = specName,
                            SpecFilePath = specFilePath
                        };
                        candidates.Add(part);
                    }
                }
            }
            return candidates;
        }

        private static double GetSizeDifference(double specSize, double pcfBore)
        {
            if (pcfBore <= 0) return 0.0;

            // Direct comparison
            double dDirect = Math.Abs(specSize - pcfBore);

            // Spec in inches, PCF bore in mm (e.g. specSize=6.0, pcfBore=150 or 152.4)
            double specMm = specSize * 25.4;
            double dMm = Math.Abs(specMm - pcfBore) / 25.4;

            // Spec in mm, PCF bore in inches (e.g. specSize=150, pcfBore=6.0)
            double specInch = specSize / 25.4;
            double dInch = Math.Abs(specInch - pcfBore);

            // Standard metric ND to imperial NPS mapping
            double mappedInch = MapMetricNdToInch(pcfBore);
            double dMapped = Math.Abs(specSize - mappedInch);

            return Math.Min(Math.Min(dDirect, dMm), Math.Min(dInch, dMapped));
        }

        private static double MapMetricNdToInch(double nd)
        {
            if (Math.Abs(nd - 15) < 2) return 0.5;
            if (Math.Abs(nd - 20) < 2) return 0.75;
            if (Math.Abs(nd - 25) < 2) return 1.0;
            if (Math.Abs(nd - 32) < 2) return 1.25;
            if (Math.Abs(nd - 40) < 2) return 1.5;
            if (Math.Abs(nd - 50) < 3) return 2.0;
            if (Math.Abs(nd - 65) < 3) return 2.5;
            if (Math.Abs(nd - 80) < 3) return 3.0;
            if (Math.Abs(nd - 100) < 5) return 4.0;
            if (Math.Abs(nd - 125) < 5) return 5.0;
            if (Math.Abs(nd - 150) < 6) return 6.0;
            if (Math.Abs(nd - 200) < 8) return 8.0;
            if (Math.Abs(nd - 250) < 10) return 10.0;
            if (Math.Abs(nd - 300) < 10) return 12.0;
            if (Math.Abs(nd - 350) < 10) return 14.0;
            if (Math.Abs(nd - 400) < 10) return 16.0;
            if (Math.Abs(nd - 450) < 10) return 18.0;
            if (Math.Abs(nd - 500) < 10) return 20.0;
            if (Math.Abs(nd - 600) < 10) return 24.0;
            return nd / 25.4;
        }

        /// <summary>
        /// Inserts a matched Plant 3D Support object into the drawing using SpecManager and PipingObjectAdder.
        /// Returns the created ObjectId, or ObjectId.Null if native addition fails.
        /// </summary>
        public static ObjectId InsertSupportFromSpec(
            Document doc,
            MatchedSupportPart matched,
            Point3d point,
            SupportItem s,
            int index,
            ObjectId pipeId = default,
            Vector3d pipeDir = default,
            string? supportLayerName = null)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;

            try
            {
                // 1. Get SpecManager and load the spec
                SpecManager specMgr = SpecManager.GetSpecManager();
                if (specMgr == null)
                {
                    ed.WriteMessage("\n  [Notice] SpecManager is not available in current context.");
                    return ObjectId.Null;
                }

                string specName = matched.SpecName;
                specMgr.LoadSpec(specName);

                // 2. Select matching SpecPart from spec
                // NOTE: SpecPartReader and SpecPart are DisposableWrappers (AutoDelete=true).
                // Dispose non-matching SpecParts immediately so they do not flood the finalizer queue,
                // and keep targetSpecPart rooted via GC.KeepAlive past PipingObjectAdder.Add() because
                // PnP3dObjectsMgd.PipingObjectAdder.Add(PartSizeProperties, Support) omits GC.KeepAlive(part).
                SpecPart? targetSpecPart = null;
                Support? support = null;
                DataLinksManager3d? dlm3d = null;

                try
                {
                    using (SpecPartReader? reader = specMgr.SelectParts(specName, "Support"))
                    {
                        if (reader != null)
                        {
                            while (reader.Next())
                            {
                                SpecPart? sp = reader.Current;
                                if (sp == null) continue;

                                if (sp.PartId == matched.PnPID)
                                {
                                    targetSpecPart?.Dispose();
                                    targetSpecPart = sp;
                                    break;
                                }

                                string code = sp.PropValue("ItemCode")?.ToString() ?? "";
                                string shortDesc = sp.PropValue("ShortDescription")?.ToString() ?? "";
                                string longDesc = sp.PropValue("PartSizeLongDesc")?.ToString() ?? "";
                                bool tagMatches =
                                    (!string.IsNullOrEmpty(matched.ItemCode) && code.Equals(matched.ItemCode, StringComparison.OrdinalIgnoreCase)) ||
                                    (!string.IsNullOrEmpty(matched.ShortDescription) && shortDesc.Equals(matched.ShortDescription, StringComparison.OrdinalIgnoreCase)) ||
                                    (!string.IsNullOrEmpty(matched.PartSizeLongDesc) && longDesc.Equals(matched.PartSizeLongDesc, StringComparison.OrdinalIgnoreCase));

                                if (tagMatches)
                                {
                                    double ndVal = sp.NominalDiameter.Value;
                                    if (Math.Abs(ndVal - matched.NominalDiameter) < 0.05 || targetSpecPart == null)
                                    {
                                        targetSpecPart?.Dispose();
                                        targetSpecPart = sp;
                                        if (Math.Abs(ndVal - matched.NominalDiameter) < 0.05) break;
                                        continue;
                                    }
                                }

                                sp.Dispose();
                            }
                        }
                    }

                    if (targetSpecPart == null)
                    {
                        ed.WriteMessage($"\n  [Notice] SpecPart for PnPID {matched.PnPID} not found in loaded spec '{specName}'.");
                        return ObjectId.Null;
                    }

                    // 3. Acquire DataLinksManager3d
                    try
                    {
                        if (PlantApplication.CurrentProject?.ProjectParts["Piping"] is PipingProject pp)
                        {
                            dlm3d = pp.DataLinksManager3d;
                        }
                    }
                    catch { }

                    if (dlm3d == null)
                    {
                        DataLinksManagerCollection? managers = PlantApplication.CurrentProject?.DataLinksManagers;
                        if (managers != null)
                        {
                            foreach (DataLinksManager dlm in managers)
                            {
                                if (dlm?.Name != null && dlm.Name.IndexOf("Piping.dcf", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    dlm3d = DataLinksManager3d.Get3dManager(dlm);
                                    break;
                                }
                            }
                        }
                    }

                    if (dlm3d == null)
                    {
                        ed.WriteMessage("\n  [Notice] DataLinksManager3d (Piping.dcf) could not be resolved.");
                        return ObjectId.Null;
                    }

                    // 4. Create Support object with proper 3D geometry block (SymbolId)
                    try
                    {
                        // Call Plant 3D's native SupportHelper to generate parametric 3D graphics block
                        support = Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.CreateSupportEntity(targetSpecPart, db);
                    }
                    catch (System.Exception ex)
                    {
                        ed.WriteMessage($"\n  [SupportHelper Note] CreateSupportEntity: {ex.Message}");
                    }

                    if (support == null)
                    {
                        support = new Support();
                    }

                    // If SymbolId is still Null, check if drawing contains any existing support symbol
                    if (support.SymbolId == ObjectId.Null || support.SymbolId.IsNull)
                    {
                        ObjectId existingSymId = FindExistingSupportSymbolId(db);
                        if (existingSymId != ObjectId.Null && !existingSymId.IsNull)
                        {
                            support.SymbolId = existingSymId;
                            ed.WriteMessage($"\n  [SymbolId] Reused existing support 3D symbol: {existingSymId}");
                        }
                    }

                    // Position and dedicated visible layer (<ParentPipeLayer>_Supports)
                    string targetLayer = string.IsNullOrWhiteSpace(supportLayerName) ? "PCF_SUPPORTS" : supportLayerName!;
                    EnsureLayerExists(db, targetLayer);
                    support.Position = point;
                    try { support.Layer = targetLayer; } catch { }

                    // 5. Align Support along parent pipe
                    bool nativeAligned = false;
                    if (pipeId != ObjectId.Null && !pipeId.IsNull)
                    {
                        try
                        {
                            if (Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.FindSupportAlignment(
                                targetSpecPart, pipeId, point, out Port pipePort))
                            {
                                try
                                {
                                    nativeAligned = Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.AlignSupport(
                                        support, targetSpecPart, false, pipeId, pipePort);
                                    if (nativeAligned)
                                    {
                                        ed.WriteMessage($"\n  [AlignSupport] Aligned along pipe {pipeId} (Native)");
                                    }
                                }
                                finally
                                {
                                    GC.KeepAlive(pipePort);
                                }
                            }
                        }
                        catch (System.Exception ex)
                        {
                            ed.WriteMessage($"\n  [AlignSupport Notice] {ex.Message}");
                        }
                    }

                    if (!nativeAligned)
                    {
                        // Fallback to geometric coordinate alignment along pipe vector
                        Vector3d effectivePipeDir = pipeDir;
                        if (effectivePipeDir.Length < 0.001 && s.HasPipeDir)
                        {
                            effectivePipeDir = new Vector3d(s.PipeDirX, s.PipeDirY, s.PipeDirZ);
                        }
                        if (effectivePipeDir.Length > 0.001)
                        {
                            AlignSupportGeometrically(support, point, effectivePipeDir, s.Direction);
                            ed.WriteMessage($"\n  [AlignSupport] Aligned along pipe vector ({effectivePipeDir.X:F2}, {effectivePipeDir.Y:F2}, {effectivePipeDir.Z:F2})");
                        }
                    }
                    else
                    {
                        // Apply radial rotation (UP/DOWN/side) for natively aligned support
                        ApplySupportDirection(support, s.Direction);
                    }

                    // Capture symbol status BEFORE PipingObjectAdder adds & closes the native Support wrapper
                    bool hasSymbol = (support.SymbolId != ObjectId.Null && !support.SymbolId.IsNull);

                    // 6. Add support to database and link via PipingObjectAdder
                    int newPnpId;
                    ObjectId newId;
                    using (PipingObjectAdder adder = new PipingObjectAdder(dlm3d, db))
                    {
                        newPnpId = adder.Add(targetSpecPart, support);
                        GC.KeepAlive(targetSpecPart);
                        GC.KeepAlive(support);
                        GC.KeepAlive(dlm3d);
                        if (newPnpId <= 0)
                        {
                            ed.WriteMessage($"\n  [Notice] PipingObjectAdder.Add returned {newPnpId} for support #{index}.");
                            return ObjectId.Null;
                        }

                        newId = support.ObjectId;
                    }

                    // 7. Connect support to parent pipe AFTER PipingObjectAdder is disposed
                    // (SupportHelper.ConnectSupport opens the support via acdbOpenObject kForRead and queries Piping.dcf)
                    bool isConnected = false;
                    if (pipeId != ObjectId.Null && !pipeId.IsNull)
                    {
                        isConnected = ConnectSupportToPipe(ed, db, newId, pipeId, point, index, pipeDir);
                    }
                    else
                    {
                        ed.WriteMessage($"\n  [ConnectSupport] No parent pipe within tolerance for Support #{index}.");
                    }

                    // 8. Update linked properties in Piping.dcf
                    try
                    {
                        DataLinksManagerCollection? managers = PlantApplication.CurrentProject?.DataLinksManagers;
                        DataLinksManager? pipingDlm = null;
                        if (managers != null)
                        {
                            foreach (DataLinksManager dlm in managers)
                            {
                                if (dlm?.Name != null && dlm.Name.IndexOf("Piping.dcf", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    pipingDlm = dlm;
                                    break;
                                }
                            }
                        }

                        if (pipingDlm != null && newId != ObjectId.Null)
                        {
                            string effectiveTag = s.GetEffectiveSupportTag();
                            string supportTag = !string.IsNullOrEmpty(effectiveTag)
                                ? effectiveTag
                                : $"SUP-{index}";

                            StringCollection pnames = new StringCollection { "Tag", "Description" };
                            StringCollection pvals = new StringCollection
                            {
                                supportTag,
                                string.IsNullOrEmpty(s.Description) ? matched.ShortDescription : s.Description
                            };

                            if (!string.IsNullOrWhiteSpace(s.Pipeline))
                            {
                                pnames.Add("LineNumberTag");
                                pvals.Add(s.Pipeline);
                            }

                            pipingDlm.SetProperties(newId, pnames, pvals);
                        }
                    }
                    catch { }

                    // 9. Re-apply target support layer AFTER PipingObjectAdder, ConnectSupport, AND SetProperties
                    // (Plant 3D auto-layering reactor overwrites entity.Layer when LineNumberTag is updated via SetProperties)
                    SetEntityLayer(db, newId, targetLayer);

                    string symInfo = hasSymbol
                        ? " [3D Solid Visible, Aligned Along Pipe]"
                        : " [Zero-geometry symbol]";
                    string connInfo = isConnected ? " [Connected to Pipe]" : " [Not Connected]";
                    ed.WriteMessage($"\n  [Spec Insert] Successfully placed Support #{index} [{matched.ItemCode}, {matched.NominalDiameter}\"] (PnPID: {newPnpId}){symInfo}{connInfo} [Layer: {targetLayer}] at ({point.X:F1}, {point.Y:F1}, {point.Z:F1})");
                    return newId;
                }
                finally
                {
                    GC.KeepAlive(targetSpecPart);
                    GC.KeepAlive(support);
                    GC.KeepAlive(dlm3d);
                    GC.KeepAlive(specMgr);
                    targetSpecPart?.Dispose();
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n  [Native Insert Exception] Support #{index}: {ex.Message}");
                return ObjectId.Null;
            }
        }

        /// <summary>
        /// Builds the target support layer name from the parent pipe's layer (with "_Supports" suffix),
        /// falling back to the PCF pipeline name or "PCF_SUPPORTS".
        /// </summary>
        public static string BuildSupportLayerName(string? parentPipeLayer, string? pipelineFallback)
        {
            string baseName = !string.IsNullOrWhiteSpace(parentPipeLayer)
                ? parentPipeLayer!.Trim()
                : (!string.IsNullOrWhiteSpace(pipelineFallback) ? pipelineFallback!.Trim() : string.Empty);

            if (string.IsNullOrEmpty(baseName))
            {
                return "PCF_SUPPORTS";
            }

            // Sanitize characters disallowed in AutoCAD symbol/layer names: < > / \ " : ; ? * | = `
            char[] invalidChars = { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', '=', '`' };
            foreach (char c in invalidChars)
            {
                baseName = baseName.Replace(c, '_');
            }

            if (baseName.EndsWith("_Supports", StringComparison.OrdinalIgnoreCase))
            {
                return baseName.Substring(0, baseName.Length - "_Supports".Length) + "_Supports";
            }

            return baseName + "_Supports";
        }

        /// <summary>
        /// Ensures the given layer exists in the drawing's LayerTable.
        /// </summary>
        public static void EnsureLayerExists(Database db, string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    if (!lt.Has(layerName))
                    {
                        lt.UpgradeOpen();
                        LayerTableRecord ltr = new LayerTableRecord
                        {
                            Name = layerName,
                            Color = Color.FromColorIndex(ColorMethod.ByAci, 2) // Yellow
                        };
                        lt.Add(ltr);
                        tr.AddNewlyCreatedDBObject(ltr, true);
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        /// <summary>
        /// Assigns the specified layer to an existing database entity.
        /// </summary>
        public static void SetEntityLayer(Database db, ObjectId entityId, string layerName)
        {
            if (entityId == ObjectId.Null || entityId.IsNull || string.IsNullOrWhiteSpace(layerName)) return;
            try
            {
                EnsureLayerExists(db, layerName);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (tr.GetObject(entityId, OpenMode.ForWrite) is Entity ent)
                    {
                        ent.Layer = layerName;
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        /// <summary>
        /// Connects a placed Support entity to its parent Pipe/Part in Plant 3D.
        /// Must be called AFTER PipingObjectAdder is disposed and outside any open write transaction.
        /// </summary>
        public static bool ConnectSupportToPipe(
            Editor ed,
            Database db,
            ObjectId supportId,
            ObjectId pipeId,
            Point3d point,
            int index,
            Vector3d pipeDir = default)
        {
            if (supportId == ObjectId.Null || supportId.IsNull || pipeId == ObjectId.Null || pipeId.IsNull)
                return false;

            // 1. Try native Plant 3D SupportHelper.ConnectSupport first.
            // Note: SupportHelper.ConnectSupport returns true even when AcPp3dSupportAddCmd::connectWithEnt
            // silently skips (e.g., if support has 0 static ports or open-for-write fails), so always
            // verify actual connection state via ConnectionManager.IsConnected(supportId).
            try
            {
                Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper.ConnectSupport(supportId, pipeId);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n  [ConnectSupport Notice] Native ConnectSupport threw for Support #{index}: {ex.Message}");
            }

            if (IsSupportConnected(supportId))
            {
                ed.WriteMessage($"\n  [ConnectSupport] Support #{index} connected to parent pipe {pipeId}.");
                return true;
            }

            // 2. Managed fallback: explicitly ensure Support has a port, add a matching dynamic port
            // on the parent Pipe/Part, commit the transaction so both DBObjects are closed, then call
            // ConnectionManager.Connect(pipePair, supportPair).
            Port? pipeDynPort = null;
            Port? supportPort = null;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!(tr.GetObject(supportId, OpenMode.ForRead) is Support sup))
                    {
                        ed.WriteMessage($"\n  [ConnectSupport] Support #{index} ({supportId}) could not be opened.");
                        return false;
                    }

                    if (!(tr.GetObject(pipeId, OpenMode.ForWrite) is Part pipePart))
                    {
                        ed.WriteMessage($"\n  [ConnectSupport] Parent pipe {pipeId} could not be opened for write for Support #{index}.");
                        return false;
                    }

                    // Locate an existing static (or any) port on the Support
                    supportPort = GetFirstValidPort(sup.GetPorts(PortType.Static))
                               ?? GetFirstValidPort(sup.GetPorts(PortType.All));

                    if (supportPort == null)
                    {
                        // Support block/template had no static port XData: synthesize a dynamic port on the support
                        sup.UpgradeOpen();
                        string supPortName = sup.GenerateDynamicPortName(false);
                        if (string.IsNullOrWhiteSpace(supPortName))
                        {
                            supPortName = "S1";
                        }

                        Vector3d dir = pipeDir.Length > 0.001 ? pipeDir.GetNormal() : Vector3d.XAxis;
                        supportPort = new Port
                        {
                            Name = supPortName,
                            IsDynamic = true,
                            Position = point,
                            Direction = dir
                        };
                        if (pipePart.PartSizeProperties != null && pipePart.PartSizeProperties.NominalDiameter.Value > 0)
                        {
                            supportPort.NominalDiameter = pipePart.PartSizeProperties.NominalDiameter;
                        }

                        if (!sup.AddPort(supportPort))
                        {
                            ed.WriteMessage($"\n  [ConnectSupport] Failed to add port '{supPortName}' to Support #{index}.");
                            return false;
                        }
                    }

                    // Create a matching dynamic port on the parent Pipe/Part at the support port's position
                    string dynPortName = pipePart.GenerateDynamicPortName(false);
                    if (string.IsNullOrWhiteSpace(dynPortName))
                    {
                        dynPortName = $"D{index}";
                    }

                    Vector3d supDir = supportPort.Direction.Length > 0.001
                        ? supportPort.Direction.GetNormal()
                        : (pipeDir.Length > 0.001 ? pipeDir.GetNormal() : Vector3d.XAxis);

                    pipeDynPort = new Port
                    {
                        Name = dynPortName,
                        IsDynamic = true,
                        Position = supportPort.Position,
                        Direction = supDir.Negate()
                    };
                    if (supportPort.NominalDiameter.Value > 0)
                    {
                        pipeDynPort.NominalDiameter = supportPort.NominalDiameter;
                    }
                    else if (pipePart.PartSizeProperties != null && pipePart.PartSizeProperties.NominalDiameter.Value > 0)
                    {
                        pipeDynPort.NominalDiameter = pipePart.PartSizeProperties.NominalDiameter;
                    }

                    if (!pipePart.AddPort(pipeDynPort))
                    {
                        ed.WriteMessage($"\n  [ConnectSupport] Failed to add dynamic port '{dynPortName}' to parent pipe {pipeId} for Support #{index}.");
                        return false;
                    }

                    tr.Commit();
                }

                // Connect outside the transaction so acppCreateAcDbConnection can open both entities cleanly
                if (pipeDynPort != null && supportPort != null)
                {
                    using (var cm = new ConnectionManager())
                    using (var pipePair = new Pair { ObjectId = pipeId, Port = pipeDynPort })
                    using (var supPair = new Pair { ObjectId = supportId, Port = supportPort })
                    {
                        cm.Connect(pipePair, supPair);
                        GC.KeepAlive(pipeDynPort);
                        GC.KeepAlive(supportPort);
                    }
                }

                if (IsSupportConnected(supportId))
                {
                    ed.WriteMessage($"\n  [ConnectSupport] Support #{index} connected to parent pipe {pipeId} (managed fallback).");
                    return true;
                }

                ed.WriteMessage($"\n  [ConnectSupport] Support #{index} remains disconnected after ConnectionManager.Connect (pipeId={pipeId}).");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n  [ConnectSupport Notice] Managed connect threw for Support #{index}: {ex.Message}");
            }
            finally
            {
                pipeDynPort?.Dispose();
                supportPort?.Dispose();
            }

            return false;
        }

        private static bool IsSupportConnected(ObjectId supportId)
        {
            try
            {
                using (var cm = new ConnectionManager())
                {
                    return cm.IsConnected(supportId);
                }
            }
            catch
            {
                return false;
            }
        }

        private static Port? GetFirstValidPort(PortCollection? ports)
        {
            if (ports == null || ports.Count == 0) return null;
            foreach (Port p in ports)
            {
                if (p != null && !p.IsNull)
                {
                    return p;
                }
            }
            return null;
        }

        /// <summary>
        /// Aligns a Support entity along the parent pipe centerline vector using 3D coordinate transformation.
        /// Rotates the support in-place around 'point' so its longitudinal axis matches pipeDir and applies support direction.
        /// </summary>
        public static void AlignSupportGeometrically(Support support, Point3d point, Vector3d pipeDir, string? direction = null)
        {
            if (pipeDir.Length < 0.001) return;

            Vector3d u = pipeDir.GetNormal(); // Target longitudinal axis along pipe

            // Determine target orthonormal triad (toX=lateral across pipe, toY=along pipe, toZ=upright perpendicular to pipe)
            Vector3d toX;
            Vector3d w;

            if (Math.Abs(u.Z) < 0.99)
            {
                // Horizontal or sloped pipe: upright reference is World Z
                Vector3d zRef = Vector3d.ZAxis;
                toX = u.CrossProduct(zRef).GetNormal(); // across pipe to the right
                w = toX.CrossProduct(u).GetNormal();    // upright perpendicular to pipe
            }
            else
            {
                // Vertical pipe: upright reference is World Y
                Vector3d yRef = Vector3d.YAxis;
                toX = u.CrossProduct(yRef).GetNormal();
                w = toX.CrossProduct(u).GetNormal();
            }

            // Determine the support's native coordinate system:
            // In AutoCAD Plant 3D python scripts (such as S1, S12, DS1, etc.),
            // the pipe passes through the support along local Y-axis (0, 1, 0),
            // and the upright axis is local Z-axis (0, 0, 1).
            Vector3d fromPipeAxis = Vector3d.YAxis;
            try
            {
                var ports = support.GetPorts(PortType.All);
                if (ports != null && ports.Count > 0)
                {
                    foreach (Port p in ports)
                    {
                        if (p != null && p.Direction.Length > 0.5)
                        {
                            fromPipeAxis = p.Direction.GetNormal();
                            break;
                        }
                    }
                }
            }
            catch { }

            Vector3d fromX, fromY, fromZ;
            if (Math.Abs(fromPipeAxis.Y) > 0.8)
            {
                // Native pipe axis is Y: fromX = X, fromY = Y, fromZ = Z
                fromX = Vector3d.XAxis;
                fromY = Vector3d.YAxis;
                fromZ = Vector3d.ZAxis;
            }
            else
            {
                // Native pipe axis is X: fromX = -Y, fromY = X, fromZ = Z
                fromX = Vector3d.YAxis.Negate();
                fromY = Vector3d.XAxis;
                fromZ = Vector3d.ZAxis;
            }

            // Align from native coordinate system to target coordinate system around 'point'
            Matrix3d alignMat = Matrix3d.AlignCoordinateSystem(
                point, fromX, fromY, fromZ,
                point, toX, u, w);

            support.TransformBy(alignMat);

            // Apply radial rotation based on SUPPORT-DIRECTION (DOWN/UP/NORTH/SOUTH/EAST/WEST).
            if (!string.IsNullOrWhiteSpace(direction))
            {
                string dir = direction!.Trim().ToUpperInvariant();
                Vector3d? targetDir = null;

                if (dir.Contains("DOWN"))
                {
                    targetDir = Vector3d.ZAxis.Negate();
                }
                else if (dir.Contains("UP"))
                {
                    targetDir = Vector3d.ZAxis;
                }
                else if (dir.Contains("NORTH"))
                {
                    targetDir = Vector3d.YAxis;
                }
                else if (dir.Contains("SOUTH"))
                {
                    targetDir = Vector3d.YAxis.Negate();
                }
                else if (dir.Contains("EAST"))
                {
                    targetDir = Vector3d.XAxis;
                }
                else if (dir.Contains("WEST"))
                {
                    targetDir = Vector3d.XAxis.Negate();
                }

                if (targetDir.HasValue)
                {
                    // Project target world direction onto the plane perpendicular to pipe axis u
                    Vector3d proj = targetDir.Value - u * targetDir.Value.DotProduct(u);
                    if (proj.Length > 0.001)
                    {
                        Vector3d currentDown = w.Negate();
                        double angle = currentDown.GetAngleTo(proj.GetNormal(), u);
                        if (Math.Abs(angle) > 1e-4 && Math.Abs(angle - 2.0 * Math.PI) > 1e-4)
                        {
                            support.TransformBy(Matrix3d.Rotation(angle, u, point));
                        }
                    }
                    else if (dir.Contains("UP"))
                    {
                        support.TransformBy(Matrix3d.Rotation(Math.PI, u, point));
                    }
                }
            }

            // Ensure position is exact
            support.Position = point;
        }

        /// <summary>
        /// Finds any existing Support in Model Space that has a valid SymbolId block.
        /// </summary>
        public static ObjectId FindExistingSupportSymbolId(Database db)
        {
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in btr)
                    {
                        if (id.ObjectClass.DxfName.Equals("ACPP3DSUPPORT", StringComparison.OrdinalIgnoreCase) ||
                            id.ObjectClass.Name.IndexOf("Support", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            try
                            {
                                DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                                if (obj is Support sup && sup.SymbolId != ObjectId.Null && !sup.SymbolId.IsNull)
                                {
                                    return sup.SymbolId;
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
            return ObjectId.Null;
        }

        private static void ApplySupportDirection(Support support, string direction)
        {
            if (string.IsNullOrWhiteSpace(direction)) return;

            string dir = direction.Trim().ToUpperInvariant();

            try
            {
                // In AutoCAD Plant 3D, Rotation = 0.0 is the standard downward orientation (pointing DOWN below pipe).
                // PCF SUPPORT-DIRECTION DOWN -> 0.0 (pointing down).
                // PCF SUPPORT-DIRECTION UP   -> PI (rotated 180 deg, pointing up above pipe).
                if (dir.Contains("DOWN"))
                {
                    support.Rotation = 0.0;
                }
                else if (dir.Contains("UP"))
                {
                    support.Rotation = Math.PI;
                }
                else if (dir.Contains("NORTH") || dir.Contains("EAST"))
                {
                    support.Rotation = Math.PI / 2.0;
                }
                else if (dir.Contains("SOUTH") || dir.Contains("WEST"))
                {
                    support.Rotation = -Math.PI / 2.0;
                }
            }
            catch { }
        }
    }
}
