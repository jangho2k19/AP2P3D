using System;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Autodesk.ProcessPower.DataLinks;
using Autodesk.ProcessPower.PlantInstance;
using Autodesk.ProcessPower.ProjectManager;

namespace AP2P3D.Plant3DPlugin.Diagnostics
{
    public class InspectCommands
    {
        [CommandMethod("INSPECTPROJECT")]
        public void InspectProject()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            PromptSelectionOptions pso = new PromptSelectionOptions
            {
                MessageForAdding = "\nSelect object(s) to inspect (or press Enter to scan all of Model Space): "
            };
            PromptSelectionResult psr = ed.GetSelection(pso);

            ObjectIdCollection idsToInspect = new ObjectIdCollection();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (psr.Status == PromptStatus.OK && psr.Value.Count > 0)
                {
                    foreach (SelectedObject so in psr.Value)
                        idsToInspect.Add(so.ObjectId);
                }
                else
                {
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                        idsToInspect.Add(id);
                }

                int matched = 0;
                int total = 0;

                foreach (ObjectId id in idsToInspect)
                {
                    total++;
                    DBObject obj;
                    try
                    {
                        obj = tr.GetObject(id, OpenMode.ForRead);
                    }
                    catch
                    {
                        continue;
                    }

                    Type t = obj.GetType();
                    string ns = t.Namespace ?? "";

                    if (!ns.StartsWith("Autodesk.ProcessPower"))
                        continue;

                    matched++;
                    ed.WriteMessage($"\n\n=== ObjectId: {id}  Type: {t.FullName} ===");
                    DumpProperties(ed, obj);
                }

                ed.WriteMessage($"\n\nScanned {total} object(s), found {matched} Plant 3D object(s). Done.");

                tr.Commit();
            }
        }

        [CommandMethod("INSPECTMETHODS")]
        public void InspectMethods()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            PromptEntityOptions peo = new PromptEntityOptions("\nSelect an object to list methods for: ");
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK)
                return;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                DBObject obj = tr.GetObject(per.ObjectId, OpenMode.ForRead);
                Type t = obj.GetType();
                ed.WriteMessage($"\n=== Methods on {t.FullName} (and base types) ===");

                MethodInfo[] methods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                         .Where(m => !m.IsSpecialName)
                                         .OrderBy(m => m.Name)
                                         .ToArray();

                foreach (MethodInfo m in methods)
                {
                    string paramList = string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));
                    ed.WriteMessage($"\n  {m.ReturnType.Name} {m.Name}({paramList})  [declared on {m.DeclaringType?.Name}]");
                }

                ed.WriteMessage($"\n\nTotal: {methods.Length} method(s).");
                tr.Commit();
            }
        }

        [CommandMethod("INSPECTDATALINKS")]
        public void InspectDataLinks()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            object? dataLinksManagers;
            try
            {
                dataLinksManagers = PlantApplication.CurrentProject.DataLinksManagers;
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nCould not access DataLinksManagers: {ex.Message}");
                return;
            }

            if (dataLinksManagers == null)
            {
                ed.WriteMessage("\nDataLinksManagers is null.");
                return;
            }

            Type dlmType = dataLinksManagers.GetType();
            ed.WriteMessage($"\n=== DataLinksManagers  Type: {dlmType.FullName} ===");
            DumpProperties(ed, dataLinksManagers);

            if (dataLinksManagers is System.Collections.IEnumerable enumerable)
            {
                int index = 0;
                foreach (object item in enumerable)
                {
                    if (item == null) continue;
                    Type itemType = item.GetType();
                    ed.WriteMessage($"\n\n--- DataLinksManagers[{index}]  Type: {itemType.FullName} ---");

                    if (index < 2)
                        DumpProperties(ed, item);

                    if (index == 0)
                    {
                        ed.WriteMessage("\n  -- Public methods --");
                        MethodInfo[] methods = itemType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                                        .Where(m => !m.IsSpecialName)
                                                        .OrderBy(m => m.Name)
                                                        .ToArray();
                        foreach (MethodInfo m in methods)
                        {
                            string paramList = string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));
                            ed.WriteMessage($"\n  {m.ReturnType.Name} {m.Name}({paramList})");
                        }
                    }

                    index++;
                    if (index >= 10) break;
                }

                ed.WriteMessage($"\n\nTotal items enumerated: {index} (capped at 10).");
            }
        }

        [CommandMethod("INSPECTLINKEDPROPS")]
        public void InspectLinkedProps()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            PromptEntityOptions peo = new PromptEntityOptions(
                "\nSelect an object to inspect linked properties/relations for: ");
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK)
                return;
            ObjectId targetId = per.ObjectId;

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

            if (pipingDlm == null)
            {
                ed.WriteMessage("\nCould not find the Piping DataLinksManager (Piping.dcf).");
                return;
            }

            ed.WriteMessage($"\nUsing DataLinksManager: {pipingDlm.Name}");

            try
            {
                var allProps = pipingDlm.GetAllProperties(targetId, true);
                ed.WriteMessage($"\n\n--- GetAllProperties ({(allProps == null ? 0 : CountEnumerable(allProps))} item(s)) ---");
                if (allProps != null)
                {
                    foreach (var item in (System.Collections.IEnumerable)allProps)
                    {
                        ed.WriteMessage($"\n  {DescribeGenericItem(item)}");
                    }
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nGetAllProperties failed: {ex.Message}");
            }

            try
            {
                ObjectIdCollection related = pipingDlm.GetRelatedAcDbObjectIds(targetId);
                ed.WriteMessage($"\n\n--- GetRelatedAcDbObjectIds ({(related == null ? 0 : related.Count)} item(s)) ---");
                if (related != null)
                {
                    foreach (ObjectId id in related)
                    {
                        ed.WriteMessage($"\n  Related ObjectId: {id}");
                    }
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nGetRelatedAcDbObjectIds failed: {ex.Message}");
            }

            try
            {
                bool hasLinks = pipingDlm.HasLinks(targetId);
                ed.WriteMessage($"\n\nHasLinks: {hasLinks}");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nHasLinks failed: {ex.Message}");
            }
        }

        private int CountEnumerable(object o)
        {
            int count = 0;
            if (o is System.Collections.IEnumerable en)
                foreach (var _ in en) count++;
            return count;
        }

        private string DescribeGenericItem(object? item)
        {
            if (item == null) return "(null)";
            Type t = item.GetType();
            var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            if (props.Length == 0)
                return item.ToString() ?? "";

            StringBuilder sb = new StringBuilder();
            sb.Append(t.Name).Append(": ");
            foreach (var p in props)
            {
                if (p.GetIndexParameters().Length > 0) continue;
                object? val;
                try { val = p.GetValue(item); } catch { val = "(err)"; }
                sb.Append($"{p.Name}={val}  ");
            }
            return sb.ToString();
        }

        private void DumpProperties(Editor ed, object obj)
        {
            Type t = obj.GetType();
            PropertyInfo[] props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                     .OrderBy(p => p.Name)
                                     .ToArray();

            foreach (PropertyInfo p in props)
            {
                if (p.GetIndexParameters().Length > 0)
                    continue;

                string valueStr;
                try
                {
                    object? value = p.GetValue(obj);
                    valueStr = value?.ToString() ?? "(null)";
                }
                catch (System.Exception ex)
                {
                    valueStr = $"(error reading: {ex.Message})";
                }

                ed.WriteMessage($"\n  {p.Name} : {valueStr}");
            }
        }

        [CommandMethod("CLEANUPINVISIBLESUPPORTS")]
        public void CleanupInvisibleSupports()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);

                int count = 0;
                foreach (ObjectId id in ms)
                {
                    if (id.ObjectClass.DxfName.Equals("ACPP3DSUPPORT", StringComparison.OrdinalIgnoreCase) ||
                        id.ObjectClass.Name.IndexOf("Support", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        try
                        {
                            DBObject obj = tr.GetObject(id, OpenMode.ForWrite);
                            if (obj is Autodesk.ProcessPower.PnP3dObjects.Support sup)
                            {
                                if (sup.SymbolId == ObjectId.Null || sup.SymbolId.IsNull)
                                {
                                    ed.WriteMessage($"\n  Erasing invisible support (Id: {id}, Pos: {sup.Position})");
                                    sup.Erase(true);
                                    count++;
                                }
                            }
                        }
                        catch { }
                    }
                }
                tr.Commit();
                ed.WriteMessage($"\n[CleanUp] Finished. Erased {count} invisible support(s) with null symbol.");
            }
        }
    }
}
