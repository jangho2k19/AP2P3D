using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.Geometry;
using AP2P3D.Plant3DPlugin.Models;

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    public class PcfBuilder
    {
        public string WritePcf(List<AutoPLANTComponent> components, string outputDir, string projectName, string overrideSpec = "")
        {
            Directory.CreateDirectory(outputDir);
            string pcfPath = Path.Combine(outputDir, $"{projectName}.pcf");

            // Filter out separate Topworks (handwheels) which are represented inside valves
            var validComponents = new List<AutoPLANTComponent>();
            foreach (var c in components)
            {
                if (c.Type == ComponentType.Specialty && c.AutoPlantClass.IndexOf("TOPWORKS", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                validComponents.Add(c);
            }

            // Group components by pipeline / line number
            var lines = new Dictionary<string, List<AutoPLANTComponent>>(StringComparer.OrdinalIgnoreCase);
            foreach (var comp in validComponents)
            {
                string lineNo = !string.IsNullOrWhiteSpace(comp.LineNumber) ? comp.LineNumber : "UNASSIGNED";
                if (!lines.ContainsKey(lineNo))
                {
                    lines[lineNo] = new List<AutoPLANTComponent>();
                }
                lines[lineNo].Add(comp);
            }

            // Determine if bore units are INCH or MM
            bool isInch = true;
            foreach (var c in validComponents)
            {
                if (double.TryParse(c.NominalSize, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                {
                    if (val > 36.0) { isInch = false; break; }
                }
            }

            using (var sw = new StreamWriter(pcfPath, false, System.Text.Encoding.UTF8))
            {
                // ISOGEN Header matching AutoPLANT standard
                sw.WriteLine("ISOGEN-FILES isogen.fls");
                sw.WriteLine(isInch ? "UNITS-BORE INCH" : "UNITS-BORE MM");
                sw.WriteLine("UNITS-CO-ORDS MM");
                sw.WriteLine("UNITS-BOLT-DIA INCH");
                sw.WriteLine("UNITS-BOLT-LENGTH MM");
                sw.WriteLine("UNITS-WEIGHT KGS");

                foreach (var kvp in lines)
                {
                    string lineNo = kvp.Key;
                    var comps = kvp.Value;

                    string spec = !string.IsNullOrEmpty(overrideSpec) ? overrideSpec : "";
                    if (string.IsNullOrEmpty(spec))
                    {
                        foreach (var c in comps)
                        {
                            if (!string.IsNullOrEmpty(c.Spec))
                            {
                                spec = c.Spec;
                                break;
                            }
                        }
                    }
                    if (string.IsNullOrEmpty(spec)) spec = "MMCS150";

                    // Disambiguate duplicate ItemCodes when descriptions differ (e.g. VALVGAT14 vs VALVGAT14_1)
                    // Standard gate valves keep base item code, whereas conduit/flanged gate valves receive _1 suffix
                    foreach (var comp in comps)
                    {
                        if (comp.Type == ComponentType.Valve && !string.IsNullOrEmpty(comp.Description))
                        {
                            if (comp.Description.IndexOf("CONDUIT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                comp.ShopField == "2.0")
                            {
                                string baseCode = GetItemCode(comp);
                                if (!baseCode.EndsWith("_1", StringComparison.OrdinalIgnoreCase))
                                {
                                    comp.ItemCode = baseCode + "_1";
                                }
                            }
                        }
                    }

                    // Validate flanged connections (same Size, same Facing, same Pressure Class)
                    var flangeValidation = FlangedConnectionValidator.ValidateAutoPlantComponents(comps, 5.0);
                    var blockedFlangePortKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var blockedGasketHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var blockedBoltHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var issue in flangeValidation.Issues)
                    {
                        blockedFlangePortKeys.Add($"{issue.PortA.ComponentId}:{issue.PortA.PortName}");
                        blockedFlangePortKeys.Add($"{issue.PortB.ComponentId}:{issue.PortB.PortName}");

                        // Prevent invalid gasket/bolt bridge emission across incompatible flanged ports
                        foreach (var c in comps)
                        {
                            if (c.Type == ComponentType.Gasket && c.Ports.Count >= 2)
                            {
                                bool hitsA = c.Ports[0].Location.DistanceTo(issue.PortA.Location) <= 5.0 ||
                                             c.Ports[1].Location.DistanceTo(issue.PortA.Location) <= 5.0;
                                bool hitsB = c.Ports[0].Location.DistanceTo(issue.PortB.Location) <= 5.0 ||
                                             c.Ports[1].Location.DistanceTo(issue.PortB.Location) <= 5.0;
                                if (hitsA && hitsB)
                                {
                                    blockedGasketHandles.Add(c.Handle);
                                }
                            }
                            else if (c.Type == ComponentType.BoltSet)
                            {
                                Point3d bpt = c.Ports.Count > 0 ? c.Ports[0].Location : c.InsertPoint;
                                if (bpt.DistanceTo(issue.Location) <= 10.0)
                                {
                                    blockedBoltHandles.Add(c.Handle);
                                }
                            }
                        }
                    }

                    // Build spatial endpoint index to identify true terminal open ends in O(1) time
                    var allEndpoints = new SpatialEndpointIndex();
                    foreach (var c in comps)
                    {
                        if (c.Type == ComponentType.Pipe || c.Type == ComponentType.Valve || c.Type == ComponentType.Tee || c.Type == ComponentType.Elbow || c.Type == ComponentType.Flange || c.Type == ComponentType.Reducer)
                        {
                            if (c.Ports.Count >= 1) allEndpoints.Add(c.Ports[0].Location, c, c.Ports[0]);
                            if (c.Ports.Count >= 2) allEndpoints.Add(c.Ports[1].Location, c, c.Ports[1]);
                            if (c.Ports.Count >= 3) allEndpoints.Add(c.Ports[2].Location, c, c.Ports[2]);
                        }
                    }

                    sw.WriteLine($"PIPELINE-REFERENCE {lineNo}");
                    sw.WriteLine($"PIPING-SPEC {spec}");
                    sw.WriteLine($"    AREA 100");
                    sw.WriteLine($"    ATTRIBUTE01 {lineNo}");
                    sw.WriteLine($"    DATE-DMY {DateTime.Now:dd/MM/yyyy}");
                    sw.WriteLine();

                    foreach (var comp in comps)
                    {
                        if (comp.Type == ComponentType.Gasket && blockedGasketHandles.Contains(comp.Handle))
                        {
                            continue;
                        }
                        if (comp.Type == ComponentType.BoltSet && blockedBoltHandles.Contains(comp.Handle))
                        {
                            continue;
                        }
                        WriteComponent(sw, comp, spec, allEndpoints, blockedFlangePortKeys);
                    }

                    // Write MATERIALS section for 100% Plant 3D and AutoPLANT PCF spec conformance
                    sw.WriteLine("MATERIALS");
                    var writtenMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var comp in comps)
                    {
                        string mCode = GetItemCode(comp);
                        if (!string.IsNullOrEmpty(mCode) && writtenMaterials.Add(mCode))
                        {
                            sw.WriteLine($"ITEM-CODE {mCode}");
                            string cat = GetCatalogStandard(comp);
                            if (!string.IsNullOrEmpty(cat))
                            {
                                sw.WriteLine($"    CATALOG {cat}");
                            }
                            string desc = !string.IsNullOrEmpty(comp.Description) ? comp.Description : GetDefaultDescription(comp);
                            if (!string.IsNullOrEmpty(desc))
                            {
                                sw.WriteLine($"    DESCRIPTION {desc}");
                            }
                            string rating = !string.IsNullOrEmpty(comp.Rating) ? comp.Rating : GetDefaultRating(comp);
                            if (!string.IsNullOrEmpty(rating))
                            {
                                sw.WriteLine($"    RATING {rating}");
                            }
                        }
                    }
                    sw.WriteLine();
                }
            }

            return pcfPath;
        }

        private void WriteComponent(
            StreamWriter sw,
            AutoPLANTComponent comp,
            string activeSpec,
            SpatialEndpointIndex allEndpoints,
            HashSet<string> blockedFlangePortKeys)
        {
            var p1 = comp.InsertPoint;
            var p2 = comp.InsertPoint;
            string end1 = "BW";
            string end2 = "BW";
            PortData? port1 = comp.Ports.Count >= 1 ? comp.Ports[0] : null;
            PortData? port2 = comp.Ports.Count >= 2 ? comp.Ports[1] : null;

            if (port1 != null)
            {
                p1 = port1.Location;
                if (!string.IsNullOrEmpty(port1.EndType)) end1 = port1.EndType;
            }
            if (port2 != null)
            {
                p2 = port2.Location;
                if (!string.IsNullOrEmpty(port2.EndType)) end2 = port2.EndType;
            }
            else if (comp.PipePoint.HasValue)
            {
                p2 = comp.PipePoint.Value;
            }

            string size = !string.IsNullOrEmpty(comp.NominalSize) ? comp.NominalSize : "6";
            string spec = !string.IsNullOrEmpty(comp.Spec) ? comp.Spec : activeSpec;
            string uid = !string.IsNullOrEmpty(comp.UniqueComponentId) ? comp.UniqueComponentId : $"AT_{comp.Handle}";
            string itemCode = GetItemCode(comp);

            switch (comp.Type)
            {
                case ComponentType.Pipe:
                    sw.WriteLine("PIPE");
                    sw.WriteLine($"    END-POINT  {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {end1}");
                    sw.WriteLine($"    END-POINT  {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {end2}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT          {GetWeight(comp)}");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    break;

                case ComponentType.Weld:
                    var wpt = comp.InsertPoint;
                    if (comp.Ports.Count > 0) wpt = comp.Ports[0].Location;
                    string wRemark = comp.AutoPlantClass.IndexOf("OLET", StringComparison.OrdinalIgnoreCase) >= 0 ? "OLET-WELD" : "BUTT-WELD";
                    string wRating = comp.AutoPlantClass.IndexOf("OLET", StringComparison.OrdinalIgnoreCase) >= 0 ? "STD" :
                                     (!string.IsNullOrEmpty(comp.Rating) ? comp.Rating : (size == "14" ? "150LB" : "40"));
                    sw.WriteLine("WELD");
                    sw.WriteLine($"    END-POINT  {Fmt(wpt.X)}          {Fmt(wpt.Y)}          {Fmt(wpt.Z)}  {size}");
                    sw.WriteLine($"    END-POINT  {Fmt(wpt.X)}          {Fmt(wpt.Y)}          {Fmt(wpt.Z)}  {size}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "WW")}");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    THICKNESS/RATING {wRating}");
                    sw.WriteLine($"    WELD-REMARK-NUMBER {wRemark}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    break;

                case ComponentType.Elbow:
                    var cp = comp.CenterPoint ?? comp.InsertPoint;
                    sw.WriteLine("ELBOW");
                    sw.WriteLine($"    END-POINT  {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {end1}");
                    sw.WriteLine($"    END-POINT  {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {end2}");
                    sw.WriteLine($"    CENTRE-POINT   {Fmt(cp.X)}          {Fmt(cp.Y)}          {Fmt(cp.Z)}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "ELBW")}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine("    ANGLE 9000");
                    sw.WriteLine();
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    break;

                case ComponentType.Valve:
                    var vcp = comp.CenterPoint ?? comp.InsertPoint;
                    bool isFlanged = end1.Equals("FL", StringComparison.OrdinalIgnoreCase) || end1.Equals("FLG", StringComparison.OrdinalIgnoreCase) ||
                                     end2.Equals("FL", StringComparison.OrdinalIgnoreCase) || end2.Equals("FLG", StringComparison.OrdinalIgnoreCase);
                    string vSkey = !string.IsNullOrEmpty(comp.Skey) ? comp.Skey : (isFlanged ? "VTFL" : "VTBW");
                    string itemType = (isFlanged || comp.ShopField == "2.0") ? "ERECTION-ITEM" : "FABRICATION-ITEM";

                    sw.WriteLine("VALVE");
                    sw.WriteLine($"    END-POINT  {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {end1}");
                    sw.WriteLine($"    END-POINT  {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {end2}");
                    sw.WriteLine($"    CENTRE-POINT   {Fmt(vcp.X)}          {Fmt(vcp.Y)}          {Fmt(vcp.Z)}");
                    sw.WriteLine($"    SKEY {vSkey}");
                    sw.WriteLine($"    {itemType}");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    if (!string.IsNullOrEmpty(comp.SpindleDirection))
                    {
                        sw.WriteLine($"    SPINDLE-DIRECTION  {comp.SpindleDirection}");
                    }
                    else
                    {
                        sw.WriteLine("    SPINDLE-DIRECTION  UP");
                    }
                    if (!string.IsNullOrEmpty(comp.SpindleSkewDirection))
                    {
                        sw.WriteLine($"    DIRECTION {comp.SpindleSkewDirection}");
                    }
                    sw.WriteLine();
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    break;

                case ComponentType.Support:
                    sw.WriteLine("SUPPORT");
                    sw.WriteLine($"    CO-ORDS    {Fmt(comp.InsertPoint.X)}    {Fmt(comp.InsertPoint.Y)}      {Fmt(comp.InsertPoint.Z)}  {size}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "DUCK")}");
                    sw.WriteLine("    ERECTION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine("    WEIGHT              0.000");
                    sw.WriteLine("    SUPPORT-DIRECTION DOWN");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine();
                    break;

                case ComponentType.Tee:
                    var tcp = comp.CenterPoint ?? comp.InsertPoint;
                    var p3 = comp.Ports.Count >= 3 ? comp.Ports[2].Location : comp.InsertPoint;
                    string end3 = comp.Ports.Count >= 3 && !string.IsNullOrEmpty(comp.Ports[2].EndType) ? comp.Ports[2].EndType : "BW";
                    string branchSize = comp.Ports.Count >= 3 && !string.IsNullOrEmpty(comp.Ports[2].NominalSize) ? comp.Ports[2].NominalSize : size;
                    sw.WriteLine("TEE");
                    sw.WriteLine($"    END-POINT    {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {end1}");
                    sw.WriteLine($"    END-POINT    {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {end2}");
                    sw.WriteLine($"    CENTRE-POINT     {Fmt(tcp.X)}          {Fmt(tcp.Y)}          {Fmt(tcp.Z)}");
                    sw.WriteLine($"    BRANCH1-POINT    {Fmt(p3.X)}          {Fmt(p3.Y)}          {Fmt(p3.Z)}  {branchSize}  {end3}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "TEBW")}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine("    ANGLE 9000");
                    sw.WriteLine();
                    PortData? port3 = comp.Ports.Count >= 3 ? comp.Ports[2] : null;
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port3, p3, allEndpoints, blockedFlangePortKeys);
                    break;

                case ComponentType.Flange:
                    string flgEnd1 = end1;
                    string flgEnd2 = end2;
                    if (!FlangedConnectionValidator.IsFlangedEndType(flgEnd1) &&
                        !FlangedConnectionValidator.IsFlangedEndType(flgEnd2))
                    {
                        flgEnd2 = "FL";
                    }
                    sw.WriteLine("FLANGE");
                    sw.WriteLine($"    END-POINT  {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {flgEnd1}");
                    sw.WriteLine($"    END-POINT  {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {flgEnd2}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "FLWN")}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    break;

                case ComponentType.Gasket:
                    sw.WriteLine("GASKET");
                    sw.WriteLine($"    END-POINT  {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}");
                    sw.WriteLine($"    END-POINT  {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}");
                    sw.WriteLine("    ERECTION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    string gRating = !string.IsNullOrEmpty(comp.Rating) ? comp.Rating : "150LB";
                    sw.WriteLine($"    GASKET-RATING {gRating}");
                    sw.WriteLine();
                    break;

                case ComponentType.BoltSet:
                    var bpt = comp.InsertPoint;
                    if (comp.Ports.Count > 0) bpt = comp.Ports[0].Location;
                    sw.WriteLine("BOLT");
                    sw.WriteLine($"    CO-ORDS  {Fmt(bpt.X)}          {Fmt(bpt.Y)}          {Fmt(bpt.Z)}");
                    sw.WriteLine("    BOLT-DIA           1.000");
                    sw.WriteLine("    BOLT-QUANTITY              12");
                    sw.WriteLine("    BOLT-LENGTH         135.000");
                    sw.WriteLine("    WEIGHT           0.000");
                    sw.WriteLine("    ERECTION-ITEM");
                    sw.WriteLine($"    BOLT-ITEM-CODE {itemCode}");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine();
                    break;

                case ComponentType.Olet:
                    var ocp = comp.CenterPoint ?? comp.InsertPoint;
                    var obp = comp.Ports.Count > 1 ? comp.Ports[1].Location : (comp.Ports.Count > 0 ? comp.Ports[0].Location : comp.InsertPoint);
                    string oBranchSize = !string.IsNullOrEmpty(comp.NominalSize2) ? comp.NominalSize2 : (comp.Ports.Count > 1 ? comp.Ports[1].NominalSize : "4");
                    string oBranchEnd = comp.Ports.Count > 1 && !string.IsNullOrEmpty(comp.Ports[1].EndType) ? comp.Ports[1].EndType : "BW";
                    sw.WriteLine("OLET");
                    sw.WriteLine($"    CENTRE-POINT        {Fmt(ocp.X)}   {Fmt(ocp.Y)}   {Fmt(ocp.Z)}");
                    sw.WriteLine($"    BRANCH1-POINT    {Fmt(obp.X)}          {Fmt(obp.Y)}          {Fmt(obp.Z)}  {oBranchSize}  {oBranchEnd}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "WTBW")}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           2.864");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    break;

                case ComponentType.Reducer:
                    string rsize1 = comp.NominalSize;
                    string rsize2 = !string.IsNullOrEmpty(comp.NominalSize2) ? comp.NominalSize2 : (comp.Ports.Count > 1 ? comp.Ports[1].NominalSize : rsize1);
                    sw.WriteLine("REDUCER-CONCENTRIC");
                    sw.WriteLine($"    END-POINT    {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {rsize1}  {end1}");
                    sw.WriteLine($"    END-POINT    {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {rsize2}  {end2}");
                    sw.WriteLine($"    SKEY {(!string.IsNullOrEmpty(comp.Skey) ? comp.Skey : "RCBW")}");
                    sw.WriteLine("    FABRICATION-ITEM");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    WEIGHT           0.000");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    CheckAndWriteOpenEnd(sw, comp, port1, p1, allEndpoints, blockedFlangePortKeys);
                    CheckAndWriteOpenEnd(sw, comp, port2, p2, allEndpoints, blockedFlangePortKeys);
                    break;

                default:
                    sw.WriteLine("MISC-COMPONENT");
                    sw.WriteLine($"    END-POINT    {Fmt(p1.X)}          {Fmt(p1.Y)}          {Fmt(p1.Z)}  {size}  {end1}");
                    sw.WriteLine($"    END-POINT    {Fmt(p2.X)}          {Fmt(p2.Y)}          {Fmt(p2.Z)}  {size}  {end2}");
                    sw.WriteLine($"    ITEM-CODE {itemCode}");
                    sw.WriteLine($"    UNIQUE-COMPONENT-IDENTIFIER {uid}");
                    sw.WriteLine($"    PIPING-SPEC {spec}");
                    sw.WriteLine();
                    break;
            }
        }

        private static void CheckAndWriteOpenEnd(
            StreamWriter sw,
            AutoPLANTComponent self,
            PortData? selfPort,
            Point3d pt,
            SpatialEndpointIndex allEndpoints,
            HashSet<string> blockedFlangePortKeys)
        {
            string portKey = $"{self.Handle}:{(string.IsNullOrWhiteSpace(selfPort?.Name) ? "PORT" : selfPort!.Name)}";
            bool isBlockedFlangePort = selfPort != null && blockedFlangePortKeys.Contains(portKey);

            // If blocked by flanged connection rules or not validly connected within 5mm, emit END-POSITION-OPEN
            if (isBlockedFlangePort || !allEndpoints.HasConnection(pt, self, selfPort, 5.0))
            {
                sw.WriteLine("END-POSITION-OPEN");
                sw.WriteLine($"    CO-ORDS  {Fmt(pt.X)}          {Fmt(pt.Y)}          {Fmt(pt.Z)}");
                sw.WriteLine();
            }
        }

        private class SpatialEndpointIndex
        {
            private readonly double _cellSize;
            private readonly Dictionary<string, List<Tuple<Point3d, AutoPLANTComponent, PortData?>>> _cells;

            public SpatialEndpointIndex(double cellSize = 10.0)
            {
                _cellSize = cellSize;
                _cells = new Dictionary<string, List<Tuple<Point3d, AutoPLANTComponent, PortData?>>>(StringComparer.Ordinal);
            }

            private string GetCellKey(double x, double y, double z)
            {
                long cx = (long)Math.Floor(x / _cellSize);
                long cy = (long)Math.Floor(y / _cellSize);
                long cz = (long)Math.Floor(z / _cellSize);
                return $"{cx}:{cy}:{cz}";
            }

            public void Add(Point3d pt, AutoPLANTComponent comp, PortData? port = null)
            {
                string key = GetCellKey(pt.X, pt.Y, pt.Z);
                if (!_cells.TryGetValue(key, out var list))
                {
                    list = new List<Tuple<Point3d, AutoPLANTComponent, PortData?>>();
                    _cells[key] = list;
                }
                list.Add(Tuple.Create(pt, comp, port));
            }

            public bool HasConnection(Point3d pt, AutoPLANTComponent self, PortData? selfPort, double tolerance = 5.0)
            {
                long cx = (long)Math.Floor(pt.X / _cellSize);
                long cy = (long)Math.Floor(pt.Y / _cellSize);
                long cz = (long)Math.Floor(pt.Z / _cellSize);

                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        for (long dz = -1; dz <= 1; dz++)
                        {
                            string key = $"{cx + dx}:{cy + dy}:{cz + dz}";
                            if (_cells.TryGetValue(key, out var list))
                            {
                                foreach (var item in list)
                                {
                                    if (item.Item2 != self && item.Item1.DistanceTo(pt) < tolerance)
                                    {
                                        if (FlangedConnectionValidator.CanConnect(self, selfPort, item.Item2, item.Item3, out _))
                                        {
                                            return true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                return false;
            }
        }

        private static string GetItemCode(AutoPLANTComponent comp)
        {
            if (!string.IsNullOrEmpty(comp.ItemCode)) return comp.ItemCode;
            string size = !string.IsNullOrEmpty(comp.NominalSize) ? comp.NominalSize : "6";
            switch (comp.Type)
            {
                case ComponentType.Pipe: return "PIP" + size;
                case ComponentType.Elbow: return "90LLR" + size;
                case ComponentType.Valve: return "VALVGAT" + size;
                case ComponentType.Support: return "SUPTS-" + size;
                case ComponentType.Tee: return "TEESTR" + size + "X" + size;
                case ComponentType.Flange: return "FLGWNK" + size;
                case ComponentType.Reducer: return "REDCON" + size + "X" + (!string.IsNullOrEmpty(comp.NominalSize2) ? comp.NominalSize2 : size);
                case ComponentType.Gasket: return "GAS" + size;
                case ComponentType.BoltSet: return "BOLT" + size;
                case ComponentType.Olet: return "WOL" + size + "X" + (!string.IsNullOrEmpty(comp.NominalSize2) ? comp.NominalSize2 : "4");
                case ComponentType.Weld: return "BUTT-WELD";
                default:
                    if (!string.IsNullOrEmpty(comp.CommodityCode) && comp.CommodityCode != "PIPE" && comp.CommodityCode != "SUPPORT")
                        return comp.CommodityCode;
                    return comp.BlockName;
            }
        }

        private static string GetCatalogStandard(AutoPLANTComponent comp)
        {
            switch (comp.Type)
            {
                case ComponentType.Pipe: return "ASME/ANSI B36.10";
                case ComponentType.Elbow:
                case ComponentType.Tee:
                case ComponentType.Reducer: return "ASME/ANSI B16.9";
                case ComponentType.Valve: return "ASME/ANSI B16.10";
                case ComponentType.Flange: return "ASME/ANSI B16.5";
                case ComponentType.Gasket: return "ASME/ANSI B16.20";
                case ComponentType.BoltSet: return "ASTM A307";
                case ComponentType.Olet: return "BONNEY FORGED";
                default: return "";
            }
        }

        private static string GetDefaultDescription(AutoPLANTComponent comp)
        {
            switch (comp.Type)
            {
                case ComponentType.Pipe: return "PIPE, SCH 40";
                case ComponentType.Elbow: return "90 DEG. LR ELBOW, SCH 40, BW";
                case ComponentType.Valve: return "GATE VALVE, 150LB";
                case ComponentType.Support: return "TEE SHOE SUPPORT";
                case ComponentType.Reducer: return "CONCENTRIC REDUCER, SCH 40, BW";
                case ComponentType.Tee: return "STRAIGHT TEE, SCH 40, BW";
                case ComponentType.Flange: return "WELD NECK FLANGE, 150LB, RF";
                case ComponentType.Gasket: return "GASKET, 150LB";
                case ComponentType.BoltSet: return "ASTM A307, 1 X 135 STUD BOLT";
                case ComponentType.Olet: return "WELDOLET, SCH STD, BW, CS";
                case ComponentType.Weld: return "BUTT-WELD";
                default: return comp.AutoPlantClass;
            }
        }

        private static string GetDefaultRating(AutoPLANTComponent comp)
        {
            switch (comp.Type)
            {
                case ComponentType.Pipe:
                case ComponentType.Elbow:
                case ComponentType.Tee:
                case ComponentType.Reducer: return "40";
                case ComponentType.Valve:
                case ComponentType.Flange:
                case ComponentType.Gasket:
                case ComponentType.BoltSet: return "150LB";
                case ComponentType.Olet: return "STD";
                default: return "";
            }
        }

        private static string GetWeight(AutoPLANTComponent comp)
        {
            if (!string.IsNullOrEmpty(comp.Weight) && double.TryParse(comp.Weight, NumberStyles.Any, CultureInfo.InvariantCulture, out double w) && w > 0)
            {
                return w.ToString("F3", CultureInfo.InvariantCulture).PadLeft(10);
            }
            if (comp.Type == ComponentType.Pipe)
            {
                return comp.NominalSize == "14" ? "    94.295" : (comp.NominalSize == "4" ? "    16.055" : "    28.227");
            }
            return "     0.000";
        }

        private static string Fmt(double val) => val.ToString("F3", CultureInfo.InvariantCulture).PadLeft(10);
    }
}
