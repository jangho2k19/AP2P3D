using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AP2P3D.Plant3DPlugin.Models;
using AP2P3D.Plant3DPlugin.Mapping;

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    public class ReconstructionReport
    {
        public int PipesCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int ValvesCreated { get; set; }
        public int WeldsCreated { get; set; }
        public int SupportsCreated { get; set; }
        public int FittingsCreated { get; set; }
        public int CenterlinesCreated { get; set; }
        public string PcfFilePath { get; set; } = string.Empty;
        public string PipelineReference { get; set; } = string.Empty;
        public string PipingSpec { get; set; } = string.Empty;
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Messages { get; set; } = new List<string>();
    }

    public class Plant3DReconstructor
    {
        private readonly ConfigManager _config;

        public Plant3DReconstructor(ConfigManager config)
        {
            _config = config;
        }

        /// <summary>
        /// Reconstructs 3D piping geometry, centerlines, attributes, and generates the PCF file.
        /// </summary>
        public ReconstructionReport Reconstruct(
            Database targetDb,
            List<AutoPLANTComponent> components,
            string overrideSpec = "",
            string drawingFolder = "",
            bool createDummySolids = false)
        {
            var report = new ReconstructionReport();

            if (string.IsNullOrEmpty(drawingFolder))
            {
                drawingFolder = Path.GetTempPath();
            }

            // 1. Tally extracted piping components and identify line/spec
            foreach (var comp in components)
            {
                if (comp.Type == ComponentType.Specialty && comp.AutoPlantClass.IndexOf("TOPWORKS", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue; // Skip topworks; represented on valve
                }

                if (string.IsNullOrEmpty(report.PipelineReference) && !string.IsNullOrEmpty(comp.LineNumber))
                {
                    report.PipelineReference = comp.LineNumber;
                }
                if (string.IsNullOrEmpty(report.PipingSpec) && !string.IsNullOrEmpty(comp.Spec))
                {
                    report.PipingSpec = comp.Spec;
                }

                switch (comp.Type)
                {
                    case ComponentType.Pipe:
                        report.PipesCreated++;
                        break;
                    case ComponentType.Elbow:
                        report.ElbowsCreated++;
                        break;
                    case ComponentType.Valve:
                        report.ValvesCreated++;
                        break;
                    case ComponentType.Weld:
                        report.WeldsCreated++;
                        break;
                    case ComponentType.Support:
                        report.SupportsCreated++;
                        break;
                    default:
                        report.FittingsCreated++;
                        break;
                }
            }

            if (!string.IsNullOrEmpty(overrideSpec))
            {
                report.PipingSpec = overrideSpec;
            }
            if (string.IsNullOrEmpty(report.PipingSpec))
            {
                report.PipingSpec = "MMCS150";
            }
            if (string.IsNullOrEmpty(report.PipelineReference))
            {
                report.PipelineReference = "UNASSIGNED";
            }

            // 2. Generate standard ISOGEN PCF deliverable
            try
            {
                var pcfBuilder = new PcfBuilder();
                string pcfName = "AP2P3D_Migrated";
                if (!string.IsNullOrEmpty(report.PipelineReference) && report.PipelineReference != "UNASSIGNED")
                {
                    string clean = report.PipelineReference.Replace("\"", "").Replace("/", "-").Replace("\\", "-");
                    pcfName = clean;
                }

                report.PcfFilePath = pcfBuilder.WritePcf(components, drawingFolder, pcfName, report.PipingSpec);
                report.Messages.Add($"[PCF] Generated ISOGEN PCF: {report.PcfFilePath}");
            }
            catch (Exception ex)
            {
                report.Errors.Add($"Error generating PCF: {ex.Message}");
            }

            // 3. Only create dumb AutoCAD 3D solids if explicitly requested (disabled by default so native Plant 3D objects are used)
            if (createDummySolids)
            {
                using (Transaction tr = targetDb.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(targetDb.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    EnsureLayer(targetDb, tr, "P3D-Pipe", 1);
                    EnsureLayer(targetDb, tr, "P3D-Pipe-Ctr", 5);
                    EnsureLayer(targetDb, tr, "P3D-Fitting", 3);
                    EnsureLayer(targetDb, tr, "P3D-Valve", 4);
                    EnsureLayer(targetDb, tr, "P3D-Support", 8);
                    EnsureLayer(targetDb, tr, "P3D-Flange", 2);

                    EnsureRegApp(targetDb, tr, "AP2P3D_PIPING");

                    foreach (var comp in components)
                    {
                        if (comp.Type == ComponentType.Specialty && comp.AutoPlantClass.IndexOf("TOPWORKS", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            continue;
                        }

                        try
                        {
                            string spec = report.PipingSpec;
                            double nd = ParseNominalDiameter(comp.NominalSize);
                            string lineNo = report.PipelineReference;

                            switch (comp.Type)
                            {
                                case ComponentType.Pipe:
                                    CreatePipeGeometry(targetDb, btr, tr, comp, spec, nd, lineNo);
                                    report.CenterlinesCreated++;
                                    break;

                                case ComponentType.Elbow:
                                    CreateElbowGeometry(targetDb, btr, tr, comp, spec, nd, lineNo);
                                    report.CenterlinesCreated++;
                                    break;

                                case ComponentType.Valve:
                                    CreateValveGeometry(targetDb, btr, tr, comp, spec, nd, lineNo);
                                    break;

                                case ComponentType.Weld:
                                    CreateWeldGeometry(targetDb, btr, tr, comp, spec, nd, lineNo);
                                    break;

                                case ComponentType.Support:
                                    CreateSupportGeometry(targetDb, btr, tr, comp, spec, nd, lineNo);
                                    break;

                                default:
                                    CreateFittingGeometry(targetDb, btr, tr, comp, spec, nd, lineNo, "P3D-Fitting");
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            report.Errors.Add($"Error creating component {comp.Handle} ({comp.AutoPlantClass}): {ex.Message}");
                        }
                    }

                    tr.Commit();
                }
            }

            return report;
        }

        private void CreatePipeGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            Point3d p1 = comp.InsertPoint;
            Point3d p2 = comp.InsertPoint;

            if (comp.Ports.Count >= 2)
            {
                p1 = comp.Ports[0].Location;
                p2 = comp.Ports[1].Location;
            }
            else if (comp.PipePoint.HasValue)
            {
                p2 = comp.PipePoint.Value;
            }
            else
            {
                p2 = p1 + (Vector3d.XAxis * 1000.0);
            }

            double length = p1.DistanceTo(p2);
            if (length < 0.001) return;

            // 1. Centerline
            var line = new Line(p1, p2);
            line.SetDatabaseDefaults(db);
            line.Layer = "P3D-Pipe-Ctr";
            btr.AppendEntity(line);
            tr.AddNewlyCreatedDBObject(line, true);
            AttachPipingXData(line, comp, spec, nd, lineNo);

            // 2. 3D Solid Cylinder
            try
            {
                var solid = new Solid3d();
                solid.SetDatabaseDefaults(db);
                solid.Layer = "P3D-Pipe";

                double radius = Math.Max(nd / 2.0, 5.0);
                solid.CreateFrustum(length, radius, radius, radius);

                Vector3d dir = (p2 - p1).GetNormal();
                Point3d center = p1 + (dir * (length * 0.5));

                Vector3d zAxis = dir;
                Vector3d xAxis = Math.Abs(zAxis.Z) > 0.999 ? Vector3d.YAxis.CrossProduct(zAxis).GetNormal() : Vector3d.ZAxis.CrossProduct(zAxis).GetNormal();
                Vector3d yAxis = zAxis.CrossProduct(xAxis).GetNormal();

                solid.TransformBy(Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis, center, xAxis, yAxis, zAxis));

                btr.AppendEntity(solid);
                tr.AddNewlyCreatedDBObject(solid, true);
                AttachPipingXData(solid, comp, spec, nd, lineNo);
            }
            catch { }
        }

        private void CreateElbowGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            Point3d cp = comp.CenterPoint ?? comp.InsertPoint;
            Point3d p1 = comp.Ports.Count >= 1 ? comp.Ports[0].Location : cp;
            Point3d p2 = comp.Ports.Count >= 2 ? comp.Ports[1].Location : cp;

            // Centerlines from center to ports
            var l1 = new Line(p1, cp);
            l1.SetDatabaseDefaults(db);
            l1.Layer = "P3D-Pipe-Ctr";
            btr.AppendEntity(l1);
            tr.AddNewlyCreatedDBObject(l1, true);

            var l2 = new Line(cp, p2);
            l2.SetDatabaseDefaults(db);
            l2.Layer = "P3D-Pipe-Ctr";
            btr.AppendEntity(l2);
            tr.AddNewlyCreatedDBObject(l2, true);

            // 3D Sphere at apex/elbow
            try
            {
                double radius = Math.Max(nd / 2.0, 10.0);
                var solid = new Solid3d();
                solid.SetDatabaseDefaults(db);
                solid.Layer = "P3D-Fitting";
                solid.CreateSphere(radius * 1.1);
                solid.TransformBy(Matrix3d.Displacement(cp - Point3d.Origin));
                btr.AppendEntity(solid);
                tr.AddNewlyCreatedDBObject(solid, true);
                AttachPipingXData(solid, comp, spec, nd, lineNo);
            }
            catch { }
        }

        private void CreateValveGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            Point3d cp = comp.CenterPoint ?? comp.InsertPoint;
            Point3d p1 = comp.Ports.Count >= 1 ? comp.Ports[0].Location : cp;
            Point3d p2 = comp.Ports.Count >= 2 ? comp.Ports[1].Location : cp;

            // Valve centerline
            var vl = new Line(p1, p2);
            vl.SetDatabaseDefaults(db);
            vl.Layer = "P3D-Pipe-Ctr";
            btr.AppendEntity(vl);
            tr.AddNewlyCreatedDBObject(vl, true);

            // Valve 3D body
            try
            {
                double radius = Math.Max(nd / 2.0, 10.0);
                var solid = new Solid3d();
                solid.SetDatabaseDefaults(db);
                solid.Layer = "P3D-Valve";
                solid.CreateSphere(radius * 1.35);
                solid.TransformBy(Matrix3d.Displacement(cp - Point3d.Origin));
                btr.AppendEntity(solid);
                tr.AddNewlyCreatedDBObject(solid, true);
                AttachPipingXData(solid, comp, spec, nd, lineNo);
            }
            catch { }
        }

        private void CreateWeldGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            Point3d wpt = comp.InsertPoint;
            if (comp.Ports.Count > 0) wpt = comp.Ports[0].Location;

            // Weld visual ring (Circle)
            try
            {
                double radius = Math.Max(nd / 2.0, 5.0) * 1.05;
                var circle = new Circle(wpt, Vector3d.XAxis, radius);
                circle.SetDatabaseDefaults(db);
                circle.Layer = "P3D-Fitting";
                btr.AppendEntity(circle);
                tr.AddNewlyCreatedDBObject(circle, true);
                AttachPipingXData(circle, comp, spec, nd, lineNo);
            }
            catch { }
        }

        private void CreateSupportGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            Point3d spt = comp.InsertPoint;
            Point3d downPt = spt - (Vector3d.YAxis * 400.0); // Direction DOWN

            var sLine = new Line(spt, downPt);
            sLine.SetDatabaseDefaults(db);
            sLine.Layer = "P3D-Support";
            btr.AppendEntity(sLine);
            tr.AddNewlyCreatedDBObject(sLine, true);
            AttachPipingXData(sLine, comp, spec, nd, lineNo);
        }

        private void CreateFittingGeometry(
            Database db,
            BlockTableRecord btr,
            Transaction tr,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo,
            string layerName)
        {
            Point3d center = comp.CenterPoint ?? comp.InsertPoint;
            double radius = Math.Max(nd / 2.0, 10.0);

            if (comp.Ports.Count >= 2)
            {
                for (int i = 0; i < comp.Ports.Count; i++)
                {
                    var portLine = new Line(center, comp.Ports[i].Location);
                    portLine.SetDatabaseDefaults(db);
                    portLine.Layer = "P3D-Pipe-Ctr";
                    btr.AppendEntity(portLine);
                    tr.AddNewlyCreatedDBObject(portLine, true);
                }
            }

            try
            {
                var solid = new Solid3d();
                solid.SetDatabaseDefaults(db);
                solid.Layer = layerName;
                solid.CreateSphere(radius * 1.25);
                solid.TransformBy(Matrix3d.Displacement(center - Point3d.Origin));
                btr.AppendEntity(solid);
                tr.AddNewlyCreatedDBObject(solid, true);
                AttachPipingXData(solid, comp, spec, nd, lineNo);
            }
            catch { }
        }

        private void AttachPipingXData(
            Entity ent,
            AutoPLANTComponent comp,
            string spec,
            double nd,
            string lineNo)
        {
            try
            {
                var rb = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, "AP2P3D_PIPING"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"LINE_NUMBER={lineNo}"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"SPEC={spec}"),
                    new TypedValue((int)DxfCode.ExtendedDataReal, nd),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"CLASS={comp.AutoPlantClass}"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"TYPE={comp.Type}"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"UID={comp.UniqueComponentId}"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, $"HANDLE={comp.Handle}")
                );
                ent.XData = rb;
            }
            catch { }
        }

        private static void EnsureLayer(Database db, Transaction tr, string layerName, short colorIndex)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                var ltr = new LayerTableRecord
                {
                    Name = layerName,
                    Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex)
                };
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }

        private static void EnsureRegApp(Database db, Transaction tr, string appName)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(appName))
            {
                rat.UpgradeOpen();
                var ratr = new RegAppTableRecord { Name = appName };
                rat.Add(ratr);
                tr.AddNewlyCreatedDBObject(ratr, true);
            }
        }

        private double ParseNominalDiameter(string sizeStr)
        {
            if (string.IsNullOrWhiteSpace(sizeStr)) return 150.0;
            string clean = sizeStr.Replace("\"", "").Replace("mm", "").Trim();
            if (double.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
            {
                if (val <= 36.0) return val * 25.4; // 6" -> 152.4mm
                return val;
            }
            return 150.0;
        }
    }
}
