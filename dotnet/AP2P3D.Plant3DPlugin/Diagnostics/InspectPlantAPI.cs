using System;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

namespace AP2P3D.Plant3DPlugin.Diagnostics
{
    public class PlantApiInspector
    {
        [CommandMethod("InspectPlantAPI")]
        public void InspectPlantAPI()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            string[] keywords =
            {
                "Support",
                "SpecManager",
                "SpecPart",
                "PipingObjectAdder"
            };

            ed.WriteMessage("\n\n========== PLANT 3D API INSPECTOR ==========\n");

            var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && IsPlantAssembly(a))
                .OrderBy(a => a.GetName().Name);

            foreach (Assembly asm in assemblies)
            {
                ed.WriteMessage($"\n\nASSEMBLY: {asm.GetName().Name}");
                ed.WriteMessage($"\nPATH: {asm.Location}");

                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null).ToArray()!;
                    ed.WriteMessage($"\nWARNING: Some types could not be loaded: {ex.LoaderExceptions?.Length ?? 0}");
                }

                foreach (Type type in types)
                {
                    if (!ContainsKeyword(type, keywords))
                        continue;

                    ed.WriteMessage($"\n\n  CLASS: {type.FullName}");

                    try
                    {
                        foreach (ConstructorInfo ctor in type.GetConstructors(
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                        {
                            ed.WriteMessage("\n    CTOR: " + FormatMethod(ctor));
                        }
                    }
                    catch { }

                    try
                    {
                        foreach (MethodInfo method in type.GetMethods(
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                            .OrderBy(m => m.Name))
                        {
                            if (ContainsKeyword(method.Name, keywords))
                            {
                                ed.WriteMessage("\n    METHOD: " + FormatMethod(method));
                            }
                        }
                    }
                    catch { }

                    try
                    {
                        foreach (PropertyInfo prop in type.GetProperties(
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                            .OrderBy(p => p.Name))
                        {
                            if (ContainsKeyword(prop.Name, keywords))
                            {
                                ed.WriteMessage($"\n    PROPERTY: {prop.PropertyType.FullName} {prop.Name}");
                            }
                        }
                    }
                    catch { }
                }
            }

            ed.WriteMessage("\n\n========== INSPECTION COMPLETE ==========\n");
        }

        private static bool IsPlantAssembly(Assembly asm)
        {
            string name = asm.GetName().Name ?? "";
            string path = asm.Location ?? "";
            string combined = (name + " " + path).ToLowerInvariant();

            return combined.Contains("plant") ||
                   combined.Contains("pnp") ||
                   combined.Contains("processpower") ||
                   combined.Contains("acdbm");
        }

        private static bool ContainsKeyword(Type type, string[] keywords)
        {
            return keywords.Any(k =>
                type.FullName != null &&
                type.FullName.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool ContainsKeyword(string text, string[] keywords)
        {
            return keywords.Any(k =>
                text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string FormatMethod(MethodBase method)
        {
            string parameters = string.Join(", ",
                method.GetParameters().Select(p => $"{p.ParameterType.FullName} {p.Name}"));

            if (method is MethodInfo mi)
            {
                return $"{mi.ReturnType.FullName} {mi.Name}({parameters})";
            }

            return $"{method.DeclaringType?.FullName}({parameters})";
        }

        [CommandMethod("InspectSupportAPI")]
        public void InspectSupportAPI()
        {
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;

            string[] names =
            {
                "Autodesk.ProcessPower.PnP3dPipeSupport.SupportInfo",
                "Autodesk.ProcessPower.PnP3dPipeSupport.SupportHelper",
                "Autodesk.ProcessPower.PnP3dPipeSupport.SupportType",
                "Autodesk.ProcessPower.PnP3dObjects.PartSizeProperties",
                "Autodesk.ProcessPower.PnP3dObjects.SpecPart",
                "Autodesk.ProcessPower.PnP3dObjects.SpecManager",
                "Autodesk.ProcessPower.PnP3dObjects.Port"
            };

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.IsDynamic)
                    continue;

                foreach (string name in names)
                {
                    Type? type = asm.GetType(name, false);
                    if (type == null)
                        continue;

                    ed.WriteMessage($"\n\n========== {type.FullName} ==========\n");
                    ed.WriteMessage($"\nASSEMBLY: {asm.FullName}");

                    ed.WriteMessage("\n\nCONSTRUCTORS:");
                    foreach (ConstructorInfo c in type.GetConstructors(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        ed.WriteMessage("\n  " + FormatMethod(c));
                    }

                    ed.WriteMessage("\n\nPROPERTIES:");
                    foreach (PropertyInfo p in type.GetProperties(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        ed.WriteMessage($"\n  {p.PropertyType.FullName} {p.Name}");
                    }

                    ed.WriteMessage("\n\nFIELDS:");
                    foreach (FieldInfo f in type.GetFields(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        ed.WriteMessage($"\n  {f.FieldType.FullName} {f.Name}");
                    }

                    ed.WriteMessage("\n\nMETHODS:");
                    foreach (MethodInfo m in type.GetMethods(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                        .OrderBy(x => x.Name))
                    {
                        ed.WriteMessage("\n  " + FormatMethod(m));
                    }
                }
            }

            ed.WriteMessage("\n\n========== DONE ==========\n");
        }
    }
}
