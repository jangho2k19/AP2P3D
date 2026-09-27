using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AP2P3D.Plant3DPlugin.Extraction;
using AP2P3D.Plant3DPlugin.Mapping;
using AP2P3D.Plant3DPlugin.Models;
using AP2P3D.Plant3DPlugin.Plant3D;

[assembly: CommandClass(typeof(AP2P3D.Plant3DPlugin.Commands.PluginCommands))]

namespace AP2P3D.Plant3DPlugin.Commands
{
    public class PluginCommands
    {
        private static ConfigManager _config = new ConfigManager();
        private static string _lastConfigPath = string.Empty;
        private static readonly string CacheFilePath = Path.Combine(Path.GetTempPath(), "AP2P3D_LastPcfPath.txt");
        private static string _lastPcfPath = string.Empty;

        public static string LastPcfPath
        {
            get
            {
                if (string.IsNullOrEmpty(_lastPcfPath))
                {
                    try
                    {
                        if (File.Exists(CacheFilePath))
                        {
                            string cached = File.ReadAllText(CacheFilePath).Trim();
                            if (!string.IsNullOrEmpty(cached) && File.Exists(cached))
                            {
                                _lastPcfPath = cached;
                            }
                        }
                    }
                    catch { }
                }
                return _lastPcfPath;
            }
            set
            {
                _lastPcfPath = value ?? string.Empty;
                try
                {
                    if (!string.IsNullOrEmpty(value))
                    {
                        File.WriteAllText(CacheFilePath, value);
                    }
                }
                catch { }
            }
        }

        [CommandMethod("AP2P3D_ABOUT")]
        public void AboutCommand()
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            ed.WriteMessage("\n=======================================================");
            ed.WriteMessage("\n AP2P3D — Bentley AutoPLANT to AutoCAD Plant 3D Plugin ");
            ed.WriteMessage("\n Direct DWG XDATA Extraction & Native Piping Engine    ");
            ed.WriteMessage("\n Version 1.2.0 | High-Fidelity Piping Reconstruction   ");
            ed.WriteMessage("\n Commands: AP2P3D_MIGRATE, AP2P3D_TOPIPE, AP2P3D_BATCH ");
            ed.WriteMessage("\n=======================================================\n");
        }

        [CommandMethod("AP2P3D_CONFIG")]
        public void ConfigCommand()
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "Select AP2P3D Mapping Configuration (JSON)";
                ofd.Filter = "JSON Files (*.json)|*.json|All Files (*.*)|*.*";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    _config.LoadConfig(ofd.FileName);
                    _lastConfigPath = ofd.FileName;
                    ed.WriteMessage($"\n[AP2P3D] Loaded configuration: {ofd.FileName}\n");
                }
            }
        }

        [CommandMethod("AP2P3D_MIGRATE")]
        public void MigrateCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string dwgPath = string.Empty;

            // 1. Check if the ACTIVE drawing already contains AutoPLANT piping components!
            bool activeHasAutoPlant = false;
            try
            {
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    var reader = new AutoPLANTDwgReader();
                    var testComps = reader.ReadFromDatabase(doc.Database, tr);
                    if (testComps.Count > 0)
                    {
                        activeHasAutoPlant = true;
                    }
                    tr.Commit();
                }
            }
            catch { }

            if (activeHasAutoPlant)
            {
                ed.WriteMessage("\n[AP2P3D] Active drawing contains AutoPLANT components.");
                ed.WriteMessage("\n[AP2P3D] Running Zero-Dialog Auto-Migration on active model...\n");
                dwgPath = doc.Database.Filename;
                if (string.IsNullOrEmpty(dwgPath))
                {
                    dwgPath = Path.Combine(Path.GetTempPath(), "ActiveAutoPLANTModel.dwg");
                }
                ExecuteMigration(doc, dwgPath, specOverride: "MMCS150", createDummySolids: false, extractFromActiveDb: true);
                return;
            }

            // 2. Otherwise, prompt on the command line (no dialog unless user hits Enter without typing)
            var pso = new PromptStringOptions("\nEnter path to AutoPLANT DWG file [or press Enter to browse]: ");
            pso.AllowSpaces = true;
            PromptResult pr = ed.GetString(pso);
            if (pr.Status != PromptStatus.OK)
            {
                ed.WriteMessage("\n[AP2P3D] Operation cancelled.\n");
                return;
            }

            if (!string.IsNullOrWhiteSpace(pr.StringResult))
            {
                dwgPath = pr.StringResult.Trim().Trim('\"', '\'');
            }
            else
            {
                // User pressed Enter without typing -> fallback to file dialog
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = "Select Bentley AutoPLANT DWG File to Migrate";
                    ofd.Filter = "AutoCAD DWG Files (*.dwg)|*.dwg|All Files (*.*)|*.*";
                    if (ofd.ShowDialog() != DialogResult.OK)
                    {
                        ed.WriteMessage("\n[AP2P3D] Operation cancelled by user.\n");
                        return;
                    }
                    dwgPath = ofd.FileName;
                }
            }

            ExecuteMigration(doc, dwgPath, specOverride: "MMCS150", createDummySolids: false, extractFromActiveDb: false);
        }

        [CommandMethod("-AP2P3D_MIGRATE")]
        public void MigrateCliCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            // 1. Prompt for DWG path on command line (suitable for scripts / console)
            var psoDwg = new PromptStringOptions("\nEnter full path to AutoPLANT DWG file: ");
            psoDwg.AllowSpaces = true;
            PromptResult prDwg = ed.GetString(psoDwg);
            if (prDwg.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(prDwg.StringResult))
            {
                ed.WriteMessage("\n[AP2P3D] Operation cancelled.\n");
                return;
            }
            string dwgPath = prDwg.StringResult.Trim().Trim('\"', '\'');

            if (!File.Exists(dwgPath))
            {
                ed.WriteMessage($"\n[AP2P3D] Error: File not found: {dwgPath}\n");
                return;
            }

            ExecuteMigration(doc, dwgPath, specOverride: "MMCS150", createDummySolids: false, extractFromActiveDb: false);
        }

        [CommandMethod("AP2P3D_TOPIPE")]
        [CommandMethod("AP2P3D_PCFTOPIPE")]
        public void ToPipeCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string pcfPath = LastPcfPath;

            // If no PCF remembered or file deleted, prompt user
            if (string.IsNullOrEmpty(pcfPath) || !File.Exists(pcfPath))
            {
                var pso = new PromptStringOptions("\nEnter path to PCF file [or press Enter to browse]: ");
                pso.AllowSpaces = true;
                PromptResult pr = ed.GetString(pso);
                if (pr.Status != PromptStatus.OK)
                {
                    ed.WriteMessage("\n[AP2P3D] Operation cancelled.\n");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(pr.StringResult))
                {
                    pcfPath = pr.StringResult.Trim().Trim('\"', '\'');
                }
                else
                {
                    using (var ofd = new OpenFileDialog())
                    {
                        ofd.Title = "Select ISOGEN PCF File for Plant 3D Reconstruction";
                        ofd.Filter = "PCF Files (*.pcf)|*.pcf|All Files (*.*)|*.*";
                        if (ofd.ShowDialog() != DialogResult.OK)
                        {
                            ed.WriteMessage("\n[AP2P3D] Operation cancelled by user.\n");
                            return;
                        }
                        pcfPath = ofd.FileName;
                    }
                }
            }

            if (!File.Exists(pcfPath))
            {
                ed.WriteMessage($"\n[AP2P3D] Error: File not found: {pcfPath}\n");
                return;
            }

            ed.WriteMessage($"\n[AP2P3D] Using remembered PCF: {pcfPath}");
            ExecutePcfToPipe(doc, pcfPath);
        }

        [CommandMethod("-AP2P3D_TOPIPE")]
        [CommandMethod("-AP2P3D_PCFTOPIPE")]
        public void ToPipeCliCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string pcfPath = LastPcfPath;

            if (string.IsNullOrEmpty(pcfPath) || !File.Exists(pcfPath))
            {
                var pso = new PromptStringOptions("\nEnter full path to PCF file: ");
                pso.AllowSpaces = true;
                PromptResult pr = ed.GetString(pso);
                if (pr.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(pr.StringResult))
                {
                    ed.WriteMessage("\n[AP2P3D] Operation cancelled.\n");
                    return;
                }
                pcfPath = pr.StringResult.Trim().Trim('\"', '\'');
            }

            if (!File.Exists(pcfPath))
            {
                ed.WriteMessage($"\n[AP2P3D] Error: File not found: {pcfPath}\n");
                return;
            }

            ed.WriteMessage($"\n[AP2P3D] Using remembered PCF: {pcfPath}");
            ExecutePcfToPipe(doc, pcfPath);
        }

        [CommandMethod("AP2P3D_MIGRATE_SOLIDS")]
        public void MigrateSolidsCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string dwgPath = string.Empty;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "Select Bentley AutoPLANT DWG File to Migrate (Basic 3D Solids)";
                ofd.Filter = "AutoCAD DWG Files (*.dwg)|*.dwg|All Files (*.*)|*.*";
                if (ofd.ShowDialog() != DialogResult.OK)
                {
                    ed.WriteMessage("\n[AP2P3D] Operation cancelled by user.\n");
                    return;
                }
                dwgPath = ofd.FileName;
            }

            var pso = new PromptStringOptions("\nEnter target Plant 3D Spec [press Enter for auto-map]: ");
            pso.AllowSpaces = false;
            PromptResult pr = ed.GetString(pso);
            string specOverride = pr.Status == PromptStatus.OK ? pr.StringResult.Trim() : string.Empty;

            ExecuteMigration(doc, dwgPath, specOverride, createDummySolids: true, extractFromActiveDb: false);
        }

        private void ExecuteMigration(Document doc, string dwgPath, string specOverride, bool createDummySolids, bool extractFromActiveDb = false)
        {
            Editor ed = doc.Editor;
            ed.WriteMessage($"\n[AP2P3D] Direct DWG Extraction initiated: {Path.GetFileName(dwgPath)}...");

            try
            {
                // 1. Direct DWG Extraction in memory (from active database or external file)
                var reader = new AutoPLANTDwgReader();
                List<AutoPLANTComponent> components;

                if (extractFromActiveDb)
                {
                    using (var tr = doc.TransactionManager.StartTransaction())
                    {
                        components = reader.ReadFromDatabase(doc.Database, tr);
                        tr.Commit();
                    }
                }
                else
                {
                    components = reader.ReadExternalDwg(dwgPath);
                }

                ed.WriteMessage($"\n[AP2P3D] Extracted {components.Count} AutoPLANT piping components and port XDATA.");

                if (components.Count == 0)
                {
                    ed.WriteMessage("\n[AP2P3D] Warning: No AutoPLANT components found in the selected file.\n");
                    return;
                }

                // 2. Native 3D Piping Reconstruction / PCF Compilation
                var reconstructor = new Plant3DReconstructor(_config);
                string outputDir = Path.GetDirectoryName(dwgPath) ?? Path.GetTempPath();

                ed.WriteMessage("\n[AP2P3D] Compiling verified ISOGEN PCF deliverable for native Plant 3D reconstruction...");
                var report = reconstructor.Reconstruct(doc.Database, components, specOverride, outputDir, createDummySolids);

                // 3. Output Summary Report
                ed.WriteMessage("\n=======================================================");
                ed.WriteMessage($"\n AP2P3D Native Plant 3D Migration");
                ed.WriteMessage($"\n • Pipeline Reference:          {report.PipelineReference}");
                ed.WriteMessage($"\n • Target Plant 3D Spec:        {report.PipingSpec}");
                ed.WriteMessage($"\n • Native Pipes to Generate:    {report.PipesCreated}");
                ed.WriteMessage($"\n • Native Elbows to Generate:   {report.ElbowsCreated}");
                ed.WriteMessage($"\n • Native Valves to Generate:   {report.ValvesCreated}");
                ed.WriteMessage($"\n • Native Welds to Generate:    {report.WeldsCreated}");
                ed.WriteMessage($"\n • Native Supports to Generate: {report.SupportsCreated}");
                if (report.FittingsCreated > 0)
                {
                    ed.WriteMessage($"\n • Other Fittings to Generate:  {report.FittingsCreated}");
                }
                ed.WriteMessage($"\n • ISOGEN PCF Deliverable:      {report.PcfFilePath}");

                if (report.Errors.Count > 0)
                {
                    ed.WriteMessage($"\n • Warnings/Non-critical Errors:  {report.Errors.Count}");
                    foreach (var err in report.Errors)
                    {
                        ed.WriteMessage($"\n   - {err}");
                    }
                }
                ed.WriteMessage("\n=======================================================");

                // 4. Automatically generate live Plant 3D parametric components with ONE command (Zero-Dialog)!
                if (!string.IsNullOrEmpty(report.PcfFilePath) && File.Exists(report.PcfFilePath))
                {
                    ExecutePcfToPipe(doc, report.PcfFilePath);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n[AP2P3D] Migration Error: {ex.Message}\n{ex.StackTrace}\n");
            }
        }

        public static void ExecutePcfToPipe(Document doc, string pcfFilePath)
        {
            Editor ed = doc.Editor;
            if (string.IsNullOrEmpty(pcfFilePath) || !File.Exists(pcfFilePath))
            {
                ed.WriteMessage($"\n[AP2P3D] Error: PCF file not found: {pcfFilePath}\n");
                return;
            }

            // Save as remembered PCF path for future runs across sessions
            LastPcfPath = pcfFilePath;
            string fullPath = Path.GetFullPath(pcfFilePath);

            // Copy to clipboard for instant user access
            try
            {
                Clipboard.SetText(fullPath);
            }
            catch { }

            ed.WriteMessage("\n[AP2P3D] Automatically invoking Plant 3D 'PLANTPCFTOPIPE' engine for live parametric piping...");
            ed.WriteMessage($"\n[AP2P3D] Deliverable ready: {fullPath}\n");

            // Start background auto-dismiss watcher in case any modal popup appears
            PcfDialogAutomator.StartAutoDismiss(fullPath, timeoutMs: 15000);

            // In AutoCAD, passing string arguments with spaces via SendStringToExecute requires AutoLISP evaluation:
            // (progn (command "_.-PLANTPCFTOPIPE" "F:\\PLANT 3D\\PO-1105-6-AA-IH.pcf") (command "_.ZOOM" "_E"))
            // This feeds the full path to 'Enter filename for PCF to Pipe:' atomically without prompt or space splitting.
            string escapedPath = fullPath.Replace("\\", "\\\\");
            doc.SendStringToExecute($"(progn (command \"_.-PLANTPCFTOPIPE\" \"{escapedPath}\") (command \"_.ZOOM\" \"_E\"))\n", true, false, false);
        }

        [CommandMethod("AP2P3D_BATCH")]
        public void BatchCommand()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string folderPath = string.Empty;
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Select folder containing AutoPLANT DWG models";
                if (fbd.ShowDialog() != DialogResult.OK)
                {
                    return;
                }
                folderPath = fbd.SelectedPath;
            }

            string[] dwgFiles = Directory.GetFiles(folderPath, "*.dwg");
            ed.WriteMessage($"\n[AP2P3D] Found {dwgFiles.Length} DWG files in directory. Starting batch migration...\n");

            var reader = new AutoPLANTDwgReader();
            var reconstructor = new Plant3DReconstructor(_config);

            int totalPipes = 0;
            int totalFittings = 0;

            foreach (var file in dwgFiles)
            {
                ed.WriteMessage($"\n[AP2P3D] Processing {Path.GetFileName(file)}...");
                try
                {
                    var comps = reader.ReadExternalDwg(file);
                    var rep = reconstructor.Reconstruct(doc.Database, comps, "", folderPath);
                    totalPipes += rep.PipesCreated;
                    totalFittings += rep.FittingsCreated;
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage($"\n[AP2P3D] Error in {Path.GetFileName(file)}: {ex.Message}");
                }
            }

            ed.WriteMessage($"\n[AP2P3D] Batch migration completed. Total Pipes: {totalPipes}, Fittings: {totalFittings}.\n");
            doc.SendStringToExecute("_.ZOOM _E ", true, false, false);
        }
    }
}
