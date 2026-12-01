using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AP2P3D.Plant3DPlugin.Diagnostics;
using AP2P3D.Plant3DPlugin.Supports;

[assembly: ExtensionApplication(typeof(AP2P3D.Plant3DPlugin.PluginApplication))]
[assembly: CommandClass(typeof(SupportCommands))]
[assembly: CommandClass(typeof(InspectCommands))]
[assembly: CommandClass(typeof(PlantApiInspector))]

namespace AP2P3D.Plant3DPlugin
{
    public class PluginApplication : IExtensionApplication
    {
        static PluginApplication()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolvePlantAssemblies;
        }

        public void Initialize()
        {
            try
            {
                var ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument?.Editor;
                if (ed != null)
                {
                    ed.WriteMessage("\n=================================================================");
                    ed.WriteMessage("\n[AP2P3D] Plant 3D Migration & PCF Support Plugin loaded!");
                    ed.WriteMessage("\nMigration Commands:");
                    ed.WriteMessage("\n  - AP2P3D_MIGRATE        : Direct AutoPLANT DWG extraction & migration");
                    ed.WriteMessage("\n  - AP2P3D_IMPORTPCF      : Import Piping + Supports from PCF(s) in 1 step");
                    ed.WriteMessage("\n  - AP2P3D_PCFTOPIPE      : Browse/select one or more PCF files -> Pipe");
                    ed.WriteMessage("\n  - AP2P3D_BATCH          : Batch migrate folder of AutoPLANT DWGs");
                    ed.WriteMessage("\n  - AP2P3D_CONFIG         : Load custom spec mapping JSON");
                    ed.WriteMessage("\nPipe Support Commands:");
                    ed.WriteMessage("\n  - IMPORTSUPPORTSFROMPCF : Import native Plant 3D supports from PCF(s)");
                    ed.WriteMessage("\n    (aliases: IMPORTPCF, AP2P3D_IMPORTSUPPORTS)");
                    ed.WriteMessage("\n  - PLACESUPPORTSFROMCSV  : Place supports from CSV (alias: AP2P3D_SUPPORTSFROMCSV)");
                    ed.WriteMessage("\n  - INSPECTPROJECT        : Inspect Plant 3D objects in drawing");
                    ed.WriteMessage("\n  - CLEANUPINVISIBLESUPPORTS : Remove supports with null 3D symbol");
                    ed.WriteMessage("\n=================================================================\n");
                }
            }
            catch
            {
            }
        }

        public void Terminate()
        {
            AppDomain.CurrentDomain.AssemblyResolve -= ResolvePlantAssemblies;
        }

        [ThreadStatic]
        private static bool _isResolving;

        private static Assembly? ResolvePlantAssemblies(object? sender, ResolveEventArgs args)
        {
            if (_isResolving) return null;
            _isResolving = true;
            try
            {
                string? assemblyName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(assemblyName)) return null;

                var candidateDirs = new List<string>();

                // 1. Running AutoCAD process installation directory (works across 2019-2025+)
                try
                {
                    string? procDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName);
                    if (!string.IsNullOrEmpty(procDir))
                    {
                        candidateDirs.Add(Path.Combine(procDir, "PLNT3D"));
                        candidateDirs.Add(procDir);
                    }
                }
                catch { }

                // 2. Fallback AutoCAD 2024 default path
                const string defaultAcadDir = @"C:\Program Files\Autodesk\AutoCAD 2024";
                candidateDirs.Add(Path.Combine(defaultAcadDir, "PLNT3D"));
                candidateDirs.Add(defaultAcadDir);

                // 3. Plugin directory
                string? pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(pluginDir))
                {
                    candidateDirs.Add(pluginDir);
                }

                foreach (string dir in candidateDirs)
                {
                    string path = Path.Combine(dir, assemblyName + ".dll");
                    if (File.Exists(path))
                    {
                        return Assembly.LoadFrom(path);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                _isResolving = false;
            }
            return null;
        }
    }
}
