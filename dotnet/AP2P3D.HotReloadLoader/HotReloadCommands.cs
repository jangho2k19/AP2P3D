using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AP2P3D.HotReloadLoader.HotReloadCommands))]

namespace AP2P3D.HotReloadLoader
{
    /// <summary>
    /// Lightweight AutoCAD loader that loads AP2P3D.Plant3DPlugin.dll from memory (byte[])
    /// so the DLL is never locked on disk and rebuilt code can be executed immediately
    /// without restarting AutoCAD.
    /// </summary>
    public class HotReloadCommands
    {
        private static readonly string ConfigCacheFile = Path.Combine(Path.GetTempPath(), "AP2P3D_HotReload_DllPath.txt");
        private static string _configuredDllPath = string.Empty;
        private static string _lastLoadedPath = string.Empty;
        private static DateTime _lastLoadedWriteUtc = DateTime.MinValue;
        private static Assembly? _cachedAssembly;
        private static string _lastCommandName = "AP2P3D_CHECKFLANGES";

        [CommandMethod("AP2P3D_DEV")]
        public void RunDevCommand()
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;

            var pso = new PromptStringOptions($"\nEnter AP2P3D command to run (? to list) [{_lastCommandName}]: ")
            {
                AllowSpaces = false
            };
            PromptResult pr = ed.GetString(pso);
            if (pr.Status != PromptStatus.OK)
            {
                return;
            }

            string cmd = string.IsNullOrWhiteSpace(pr.StringResult) ? _lastCommandName : pr.StringResult.Trim();
            if (cmd == "?")
            {
                ListCommands();
                return;
            }

            _lastCommandName = cmd.ToUpperInvariant();
            InvokePluginCommand(ed, _lastCommandName);
        }

        [CommandMethod("DEV_CHECKFLANGES")]
        public void DevCheckFlanges() => InvokeShortcut("AP2P3D_CHECKFLANGES");

        [CommandMethod("DEV_FIXFLANGES")]
        public void DevFixFlanges() => InvokeShortcut("AP2P3D_FIXFLANGES");

        [CommandMethod("AP2P3D_FIXFLANGES_AUTO")]
        public void ForwardFixFlangesAuto() => InvokeShortcut("AP2P3D_FIXFLANGES_AUTO");

        [CommandMethod("DEV_CONNECTFLANGES")]
        public void DevConnectFlanges() => InvokeShortcut("AP2P3D_CONNECTFLANGES");

        [CommandMethod("DEV_MIGRATE")]
        public void DevMigrate() => InvokeShortcut("AP2P3D_MIGRATE");

        [CommandMethod("DEV_IMPORTPCF")]
        public void DevImportPcf() => InvokeShortcut("AP2P3D_IMPORTPCF");

        [CommandMethod("AP2P3D_IMPORTPENDINGSUPPORTS")]
        public void ForwardImportPendingSupports() => InvokeShortcut("AP2P3D_IMPORTPENDINGSUPPORTS");

        [CommandMethod("DEV_ABOUT")]
        public void DevAbout() => InvokeShortcut("AP2P3D_ABOUT");

        [CommandMethod("AP2P3D_DEV_SETDLL")]
        public void SetDllPathCommand()
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "Select AP2P3D.Plant3DPlugin.dll to Hot-Reload";
                ofd.Filter = "Plugin DLL (*.dll)|*.dll|All Files (*.*)|*.*";
                string current = ResolveTargetDllPath();
                if (!string.IsNullOrEmpty(current) && File.Exists(current))
                {
                    ofd.InitialDirectory = Path.GetDirectoryName(current);
                    ofd.FileName = Path.GetFileName(current);
                }

                if (ofd.ShowDialog() == DialogResult.OK && File.Exists(ofd.FileName))
                {
                    _configuredDllPath = ofd.FileName;
                    _cachedAssembly = null;
                    _lastLoadedWriteUtc = DateTime.MinValue;
                    try { File.WriteAllText(ConfigCacheFile, _configuredDllPath); } catch { }
                    ed.WriteMessage($"\n[HotReload] Target plugin DLL set to: {_configuredDllPath}\n");
                }
            }
        }

        [CommandMethod("AP2P3D_DEV_LIST")]
        public void ListCommands()
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            Assembly? asm = LoadLatestAssembly(ed, forceLog: true);
            if (asm == null) return;

            var commands = DiscoverCommands(asm);
            ed.WriteMessage($"\n[HotReload] Discovered {commands.Count} command(s):");
            foreach (var kvp in commands.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                ed.WriteMessage($"\n  • {kvp.Key,-30} -> {kvp.Value.DeclaringType?.Name}.{kvp.Value.Name}()");
            }
            ed.WriteMessage("\n");
        }

        private void InvokeShortcut(string commandName)
        {
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            _lastCommandName = commandName;
            InvokePluginCommand(ed, commandName);
        }

        private void InvokePluginCommand(Editor ed, string commandName)
        {
            Assembly? asm = LoadLatestAssembly(ed, forceLog: false);
            if (asm == null) return;

            var commands = DiscoverCommands(asm);
            if (!commands.TryGetValue(commandName, out MethodInfo? method) || method == null)
            {
                ed.WriteMessage($"\n[HotReload] Command '{commandName}' not found in plugin DLL. Run AP2P3D_DEV_LIST to see available commands.\n");
                return;
            }

            try
            {
                object? instance = null;
                if (!method.IsStatic && method.DeclaringType != null)
                {
                    instance = Activator.CreateInstance(method.DeclaringType);
                }
                method.Invoke(instance, null);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                ed.WriteMessage($"\n[HotReload] Exception in {commandName}: {tie.InnerException.Message}\n{tie.InnerException.StackTrace}\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n[HotReload] Error invoking {commandName}: {ex.Message}\n{ex.StackTrace}\n");
            }
        }

        private Assembly? LoadLatestAssembly(Editor ed, bool forceLog)
        {
            string dllPath = ResolveTargetDllPath();
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
            {
                ed.WriteMessage("\n[HotReload] Could not locate AP2P3D.Plant3DPlugin.dll. Run AP2P3D_DEV_SETDLL to select it.\n");
                return null;
            }

            DateTime writeUtc = File.GetLastWriteTimeUtc(dllPath);
            bool needsReload = _cachedAssembly == null ||
                               !string.Equals(_lastLoadedPath, dllPath, StringComparison.OrdinalIgnoreCase) ||
                               writeUtc != _lastLoadedWriteUtc;

            if (needsReload)
            {
                try
                {
                    byte[] dllBytes = File.ReadAllBytes(dllPath);
                    string pdbPath = Path.ChangeExtension(dllPath, ".pdb");
                    byte[]? pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

                    _cachedAssembly = pdbBytes != null
                        ? Assembly.Load(dllBytes, pdbBytes)
                        : Assembly.Load(dllBytes);

                    _lastLoadedPath = dllPath;
                    _lastLoadedWriteUtc = writeUtc;

                    ed.WriteMessage($"\n[HotReload] Loaded fresh build into memory (no file lock):");
                    ed.WriteMessage($"\n[HotReload]   DLL:   {dllPath}");
                    ed.WriteMessage($"\n[HotReload]   Built: {writeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n");
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage($"\n[HotReload] Failed to load '{dllPath}': {ex.Message}\n");
                    return null;
                }
            }
            else if (forceLog)
            {
                ed.WriteMessage($"\n[HotReload] Using latest build: {dllPath} ({writeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss})\n");
            }

            return _cachedAssembly;
        }

        private static Dictionary<string, MethodInfo> DiscoverCommands(Assembly asm)
        {
            var result = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException rtle)
            {
                types = rtle.Types.Where(t => t != null).ToArray()!;
            }

            foreach (Type type in types)
            {
                MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                foreach (MethodInfo m in methods)
                {
                    if (m.GetParameters().Length != 0) continue;

                    var attrs = m.GetCustomAttributes(typeof(CommandMethodAttribute), inherit: false);
                    foreach (object attr in attrs)
                    {
                        if (attr is CommandMethodAttribute cma && !string.IsNullOrWhiteSpace(cma.GlobalName))
                        {
                            result[cma.GlobalName.Trim()] = m;
                        }
                    }
                }
            }

            return result;
        }

        private static string ResolveTargetDllPath()
        {
            // 1. Explicit user-selected path (in memory or cached from earlier session)
            if (string.IsNullOrEmpty(_configuredDllPath) && File.Exists(ConfigCacheFile))
            {
                try
                {
                    string cached = File.ReadAllText(ConfigCacheFile).Trim();
                    if (!string.IsNullOrEmpty(cached) && File.Exists(cached))
                    {
                        _configuredDllPath = cached;
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(_configuredDllPath) && File.Exists(_configuredDllPath))
            {
                return _configuredDllPath;
            }

            // 2. Auto-detect newest build relative to this loader DLL's directory
            var candidates = new List<string>();
            string loaderDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;

            if (!string.IsNullOrEmpty(loaderDir))
            {
                // Walk up up to 8 parent directories looking for AP2P3D.Plant3DPlugin build outputs
                string? cur = loaderDir;
                for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cur); depth++)
                {
                    candidates.Add(Path.Combine(cur, @"dotnet\AP2P3D.Plant3DPlugin\bin\Debug\net48\AP2P3D.Plant3DPlugin.dll"));
                    candidates.Add(Path.Combine(cur, @"dotnet\AP2P3D.Plant3DPlugin\bin\Release\net48\AP2P3D.Plant3DPlugin.dll"));
                    candidates.Add(Path.Combine(cur, @"AP2P3D.Plant3DPlugin\bin\Debug\net48\AP2P3D.Plant3DPlugin.dll"));
                    candidates.Add(Path.Combine(cur, @"AP2P3D.Plant3DPlugin\bin\Release\net48\AP2P3D.Plant3DPlugin.dll"));
                    candidates.Add(Path.Combine(cur, "AP2P3D.Plant3DPlugin.dll"));
                    cur = Directory.GetParent(cur)?.FullName;
                }
            }

            string bestPath = string.Empty;
            DateTime bestTime = DateTime.MinValue;

            foreach (string path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(path))
                {
                    DateTime t = File.GetLastWriteTimeUtc(path);
                    if (t > bestTime)
                    {
                        bestTime = t;
                        bestPath = path;
                    }
                }
            }

            return bestPath;
        }
    }
}
