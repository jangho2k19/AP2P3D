using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AP2P3D.Plant3DPlugin.Models;

namespace AP2P3D.Plant3DPlugin.Extraction
{
    public class AutoPLANTDwgReader
    {
        public List<AutoPLANTComponent> ReadExternalDwg(string dwgFilePath)
        {
            var components = new List<AutoPLANTComponent>();

            using (Database db = new Database(false, true))
            {
                db.ReadDwgFile(dwgFilePath, FileOpenMode.OpenForReadAndAllShare, true, null);
                db.CloseInput(true);

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    components = ReadFromDatabase(db, tr);
                    tr.Commit();
                }
            }

            return components;
        }

        public List<AutoPLANTComponent> ReadFromDatabase(Database db, Transaction tr)
        {
            var components = new List<AutoPLANTComponent>();
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

            int processed = 0;
            foreach (ObjectId objId in btr)
            {
                processed++;
                if ((processed & 511) == 0)
                {
                    System.Windows.Forms.Application.DoEvents();
                }

                if (objId.ObjectClass.DxfName.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    var br = tr.GetObject(objId, OpenMode.ForRead) as BlockReference;
                    if (br != null)
                    {
                        var comp = ParseBlockReference(br, tr);
                        if (comp != null)
                        {
                            components.Add(comp);
                        }
                    }
                }
            }

            // Post-process: associate topworks operators to valves to calculate true spindle directions
            var topworksList = new List<AutoPLANTComponent>();
            var valveList = new List<AutoPLANTComponent>();

            foreach (var c in components)
            {
                if (c.Type == ComponentType.Specialty && c.AutoPlantClass.IndexOf("TOPWORKS", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    topworksList.Add(c);
                }
                else if (c.Type == ComponentType.Valve)
                {
                    valveList.Add(c);
                }
            }

            // Spatial grid index for topworks matching (O(1) instead of O(V * T))
            var twGrid = new Dictionary<string, List<AutoPLANTComponent>>(StringComparer.Ordinal);
            double twCell = 20.0;
            string GetTwKey(Point3d pt) => $"{(long)Math.Floor(pt.X / twCell)}:{(long)Math.Floor(pt.Y / twCell)}:{(long)Math.Floor(pt.Z / twCell)}";

            foreach (var tw in topworksList)
            {
                Point3d twPt = tw.Point1 ?? tw.InsertPoint;
                string k = GetTwKey(twPt);
                if (!twGrid.TryGetValue(k, out var list))
                {
                    list = new List<AutoPLANTComponent>();
                    twGrid[k] = list;
                }
                list.Add(tw);
            }

            foreach (var valve in valveList)
            {
                Point3d valvePt = valve.CenterPoint ?? valve.InsertPoint;
                AutoPLANTComponent? matchedTw = null;
                double bestDist = double.MaxValue;

                long cx = (long)Math.Floor(valvePt.X / twCell);
                long cy = (long)Math.Floor(valvePt.Y / twCell);
                long cz = (long)Math.Floor(valvePt.Z / twCell);

                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        for (long dz = -1; dz <= 1; dz++)
                        {
                            string key = $"{cx + dx}:{cy + dy}:{cz + dz}";
                            if (twGrid.TryGetValue(key, out var list))
                            {
                                foreach (var tw in list)
                                {
                                    Point3d twPt = tw.Point1 ?? tw.InsertPoint;
                                    double dist = twPt.DistanceTo(valvePt);
                                    if (dist < 10.0 && dist < bestDist)
                                    {
                                        bestDist = dist;
                                        matchedTw = tw;
                                    }
                                }
                            }
                        }
                    }
                }

                if (matchedTw != null && matchedTw.Point1.HasValue && matchedTw.Point2.HasValue)
                {
                    Vector3d sv = matchedTw.Point2.Value - matchedTw.Point1.Value;
                    if (sv.Length > 1e-4)
                    {
                        sv = sv.GetNormal();
                        double absX = Math.Abs(sv.X);
                        double absY = Math.Abs(sv.Y);
                        double absZ = Math.Abs(sv.Z);

                        string primary;
                        if (absX >= absY && absX >= absZ)
                        {
                            primary = sv.X > 0 ? "EAST" : "WEST";
                        }
                        else if (absY >= absX && absY >= absZ)
                        {
                            primary = sv.Y > 0 ? "NORTH" : "SOUTH";
                        }
                        else
                        {
                            primary = sv.Z > 0 ? "UP" : "DOWN";
                        }

                        valve.SpindleDirection = primary;

                        // Check for skew angle
                        Vector3d primaryVec = primary switch
                        {
                            "EAST" => Vector3d.XAxis,
                            "WEST" => -Vector3d.XAxis,
                            "NORTH" => Vector3d.YAxis,
                            "SOUTH" => -Vector3d.YAxis,
                            "UP" => Vector3d.ZAxis,
                            "DOWN" => -Vector3d.ZAxis,
                            _ => Vector3d.ZAxis
                        };

                        double angleRad = primaryVec.GetAngleTo(sv);
                        double angleDeg = Math.Round(angleRad * 180.0 / Math.PI);
                        if (angleDeg >= 1.0)
                        {
                            string secondary = "";
                            if (primary == "NORTH" || primary == "SOUTH")
                            {
                                if (absZ >= absX) secondary = sv.Z > 0 ? "UP" : "DOWN";
                                else secondary = sv.X > 0 ? "EAST" : "WEST";
                            }
                            else if (primary == "EAST" || primary == "WEST")
                            {
                                if (absZ >= absY) secondary = sv.Z > 0 ? "UP" : "DOWN";
                                else secondary = sv.Y > 0 ? "NORTH" : "SOUTH";
                            }
                            else
                            {
                                if (absY >= absX) secondary = sv.Y > 0 ? "NORTH" : "SOUTH";
                                else secondary = sv.X > 0 ? "EAST" : "WEST";
                            }

                            valve.SpindleSkewDirection = $"{primary} {(int)angleDeg} {secondary}";
                        }
                    }
                }
            }

            return components;
        }

        private AutoPLANTComponent? ParseBlockReference(BlockReference br, Transaction tr)
        {
            ResultBuffer? allXData = br.XData;
            if (allXData == null) return null;

            // 1. Group XDATA by application ID
            var appData = new Dictionary<string, List<TypedValue>>(StringComparer.OrdinalIgnoreCase);
            string currentApp = "";

            foreach (TypedValue tv in allXData)
            {
                if (tv.TypeCode == (short)DxfCode.ExtendedDataRegAppName)
                {
                    currentApp = tv.Value?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(currentApp) && !appData.ContainsKey(currentApp))
                    {
                        appData[currentApp] = new List<TypedValue>();
                    }
                }
                else if (!string.IsNullOrEmpty(currentApp))
                {
                    appData[currentApp].Add(tv);
                }
            }

            // Check if this entity has any AutoPLANT XDATA
            bool isAutoPlant = false;
            foreach (var app in appData.Keys)
            {
                if (app.StartsWith("AT_", StringComparison.OrdinalIgnoreCase) ||
                    app.StartsWith("AP_", StringComparison.OrdinalIgnoreCase) ||
                    app.Equals("AUTOPLANT", StringComparison.OrdinalIgnoreCase))
                {
                    isAutoPlant = true;
                    break;
                }
            }

            if (!isAutoPlant && !br.Name.StartsWith("AT_", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var comp = new AutoPLANTComponent
            {
                Handle = br.Handle.ToString(),
                BlockName = br.Name,
                Layer = br.Layer,
                InsertPoint = br.Position,
                Rotation = br.Rotation,
                Scale = br.ScaleFactors
            };

            // 2. Parse bracketed { KEY VAL } pairs across all AutoPLANT apps
            var xdataProps = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in appData)
            {
                var tags = kvp.Value;
                string? curKey = null;

                for (int i = 0; i < tags.Count; i++)
                {
                    var t = tags[i];
                    if (t.TypeCode == (short)DxfCode.ExtendedDataControlString)
                    {
                        curKey = null; // '{' or '}' resets key
                    }
                    else if (curKey == null && (t.TypeCode == (short)DxfCode.ExtendedDataAsciiString || t.TypeCode == (short)DxfCode.ExtendedDataRegAppName))
                    {
                        string strVal = t.Value?.ToString()?.Trim() ?? "";
                        if (strVal.Contains("="))
                        {
                            int eq = strVal.IndexOf('=');
                            xdataProps[strVal.Substring(0, eq).Trim().ToUpperInvariant()] = strVal.Substring(eq + 1).Trim();
                        }
                        else
                        {
                            curKey = strVal.ToUpperInvariant();
                        }
                    }
                    else if (curKey != null)
                    {
                        xdataProps[curKey] = t.Value!;
                        curKey = null;
                    }
                }
            }

            // 3. Parse Ports from AT_PORT_PORT*
            foreach (var kvp in appData)
            {
                string app = kvp.Key;
                if (app.StartsWith("AT_PORT_PORT", StringComparison.OrdinalIgnoreCase))
                {
                    string portName = app.Replace("AT_PORT_", "");
                    Point3d? loc = null;
                    Vector3d dir = Vector3d.ZAxis;
                    string nd = "";
                    string ec = "";
                    string facing = "";
                    string pressureClass = "";
                    double od = 0.0;

                    var tags = kvp.Value;
                    for (int i = 0; i < tags.Count; i++)
                    {
                        var t = tags[i];
                        if (t.TypeCode == (short)DxfCode.ExtendedDataAsciiString && t.Value is string s)
                        {
                            string key = s.Trim().ToUpperInvariant();
                            if (key == "LOC")
                            {
                                for (int j = i + 1; j < tags.Count && j <= i + 2; j++)
                                {
                                    if (TryExtractPoint3d(tags[j], out Point3d pt))
                                    {
                                        loc = pt;
                                        break;
                                    }
                                }
                            }
                            else if (key == "DIR")
                            {
                                for (int j = i + 1; j < tags.Count && j <= i + 2; j++)
                                {
                                    if (TryExtractVector3d(tags[j], out Vector3d v))
                                    {
                                        dir = v;
                                        break;
                                    }
                                }
                            }
                            else if (key == "ND" && i + 1 < tags.Count)
                            {
                                nd = tags[i + 1].Value?.ToString()?.Trim() ?? "";
                            }
                            else if (key == "EC" && i + 1 < tags.Count)
                            {
                                string rawEc = tags[i + 1].Value?.ToString()?.Trim() ?? "";
                                string[] ecParts = rawEc.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                                if (ecParts.Length > 0)
                                {
                                    ec = ecParts[0].Trim();
                                }
                                // Preserve additional facing or rating tokens encoded in EC (e.g. "FL;RF" or "FLG;150;RF")
                                for (int k = 0; k < ecParts.Length; k++)
                                {
                                    string tok = ecParts[k].Trim();
                                    if (string.IsNullOrEmpty(facing))
                                    {
                                        string parsedFace = ExtractFacingFromText(tok);
                                        if (!string.IsNullOrEmpty(parsedFace)) facing = parsedFace;
                                    }
                                    if (k > 0 && string.IsNullOrEmpty(pressureClass))
                                    {
                                        string parsedClass = ExtractPressureClassFromText(tok);
                                        if (!string.IsNullOrEmpty(parsedClass)) pressureClass = parsedClass;
                                    }
                                }
                            }
                            else if ((key == "FACING" || key == "FACE" || key == "FLG_FACE" || key == "END_FACING") && i + 1 < tags.Count)
                            {
                                facing = tags[i + 1].Value?.ToString()?.Trim() ?? "";
                            }
                            else if ((key == "RATING" || key == "PRESSURE_CLASS" || key == "PRESS_CLASS" ||
                                      key == "PRESS_RATING" || key == "PRESSURE_RATING" || key == "CLASS_RATING" || key == "CL") && i + 1 < tags.Count)
                            {
                                pressureClass = tags[i + 1].Value?.ToString()?.Trim() ?? "";
                            }
                            else if (key == "OD" && i + 1 < tags.Count)
                            {
                                double.TryParse(tags[i + 1].Value?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out od);
                            }
                        }
                    }

                    // Extract matching port JointId from AT_JNT_PORT* if present
                    string portJointId = "";
                    string jntApp = $"AT_JNT_{portName}";
                    if (appData.TryGetValue(jntApp, out var jntTags))
                    {
                        for (int i = 0; i < jntTags.Count; i++)
                        {
                            if (jntTags[i].TypeCode == (short)DxfCode.ExtendedDataAsciiString &&
                                jntTags[i].Value?.ToString()?.Trim().ToUpperInvariant() == "CCID" &&
                                i + 1 < jntTags.Count)
                            {
                                string jid = jntTags[i + 1].Value?.ToString()?.Trim() ?? "";
                                if (!string.IsNullOrEmpty(jid) && !jid.EndsWith("_0", StringComparison.Ordinal))
                                {
                                    portJointId = jid;
                                    if (!comp.JointIds.Contains(jid))
                                    {
                                        comp.JointIds.Add(jid);
                                    }
                                }
                            }
                        }
                    }

                    if (loc.HasValue)
                    {
                        comp.Ports.Add(new PortData
                        {
                            Name = portName,
                            Location = loc.Value,
                            Direction = dir,
                            NominalSize = nd,
                            EndType = !string.IsNullOrEmpty(ec) ? ec : "BW",
                            Facing = facing,
                            PressureClass = pressureClass,
                            OutsideDiameter = od,
                            JointId = portJointId
                        });
                    }
                }
            }

            // 4. Parse Points from AT_PTS
            if (appData.TryGetValue("AT_PTS", out var ptsTags))
            {
                for (int i = 0; i < ptsTags.Count; i++)
                {
                    var t = ptsTags[i];
                    if (t.TypeCode == (short)DxfCode.ExtendedDataAsciiString && t.Value is string ptName)
                    {
                        string nameUpper = ptName.Trim().ToUpperInvariant();
                        for (int j = i + 1; j < ptsTags.Count && j <= i + 2; j++)
                        {
                            if (TryExtractPoint3d(ptsTags[j], out Point3d pt))
                            {
                                if (nameUpper == "CP") comp.CenterPoint = pt;
                                else if (nameUpper == "PIPEPT") comp.PipePoint = pt;
                                else if (nameUpper == "INSPT") comp.InsertPoint = pt;
                                else if (nameUpper == "P1") comp.Point1 = pt;
                                else if (nameUpper == "P2") comp.Point2 = pt;
                                break;
                            }
                        }
                    }
                }
            }

            // 5. Parse Unique Component ID from AT_GRP (GN)
            if (appData.TryGetValue("AT_GRP", out var grpTags))
            {
                for (int i = 0; i < grpTags.Count; i++)
                {
                    if (grpTags[i].TypeCode == (short)DxfCode.ExtendedDataAsciiString &&
                        grpTags[i].Value?.ToString()?.Trim().ToUpperInvariant() == "GN" &&
                        i + 1 < grpTags.Count)
                    {
                        comp.UniqueComponentId = grpTags[i + 1].Value?.ToString()?.Trim() ?? "";
                    }
                }
            }

            // 6. Map Line Number, Spec, Size, Class, SKEY, ItemCode
            if (xdataProps.TryGetValue("LINENUMBER", out var ln) && ln != null) comp.LineNumber = ln.ToString()!.Trim();
            else if (xdataProps.TryGetValue("LINE_NUMBER", out var ln2) && ln2 != null) comp.LineNumber = ln2.ToString()!.Trim();
            else if (xdataProps.TryGetValue("PIPELINE", out var ln3) && ln3 != null) comp.LineNumber = ln3.ToString()!.Trim();

            // Fallback: check layer name for pipeline
            if (string.IsNullOrEmpty(comp.LineNumber) && !string.IsNullOrEmpty(comp.Layer))
            {
                string cleanLayer = comp.Layer.Replace("_Welds", "");
                if (Regex.IsMatch(cleanLayer, @"\w+[-_]\d+[-_]"))
                {
                    comp.LineNumber = cleanLayer;
                }
            }

            if (xdataProps.TryGetValue("SPEC", out var sp) && sp != null) comp.Spec = sp.ToString()!.Trim();
            else if (xdataProps.TryGetValue("PIPING_SPEC", out var sp2) && sp2 != null) comp.Spec = sp2.ToString()!.Trim();

            if (xdataProps.TryGetValue("MAIN_SIZE", out var ms) && ms != null && ms.ToString() != "0")
            {
                comp.NominalSize = ms.ToString()!.Trim();
            }
            else if (comp.Ports.Count > 0 && !string.IsNullOrEmpty(comp.Ports[0].NominalSize))
            {
                comp.NominalSize = comp.Ports[0].NominalSize;
            }

            if (xdataProps.TryGetValue("BRAN_SIZE", out var bs) && bs != null && !string.IsNullOrWhiteSpace(bs.ToString()) && bs.ToString() != "0")
            {
                comp.NominalSize2 = bs.ToString()!.Trim();
            }
            else if (comp.Ports.Count > 1 && !string.IsNullOrEmpty(comp.Ports[1].NominalSize) && comp.Ports[1].NominalSize != comp.NominalSize)
            {
                comp.NominalSize2 = comp.Ports[1].NominalSize;
            }

            if (xdataProps.TryGetValue("CLASS", out var cls) && cls != null) comp.AutoPlantClass = cls.ToString()!.Trim();
            else if (xdataProps.TryGetValue("CLS", out var cls2) && cls2 != null) comp.AutoPlantClass = cls2.ToString()!.Trim();

            if (xdataProps.TryGetValue("PIECE_MARK", out var pm) && pm != null && !string.IsNullOrWhiteSpace(pm.ToString()))
            {
                comp.ItemCode = pm.ToString()!.Trim();
            }

            if (xdataProps.TryGetValue("SHOP_FLD", out var sf) && sf != null)
            {
                comp.ShopField = sf.ToString()!.Trim();
            }

            if (xdataProps.TryGetValue("SHORT_DESC", out var sd) && sd != null) comp.CommodityCode = sd.ToString()!.Trim();
            else if (xdataProps.TryGetValue("ITEM_CODE", out var ic) && ic != null) comp.CommodityCode = ic.ToString()!.Trim();

            if (xdataProps.TryGetValue("SKEY", out var sk) && sk != null) comp.Skey = sk.ToString()!.Trim();
            if (xdataProps.TryGetValue("LONG_DESCR", out var ld) && ld != null) comp.Description = ld.ToString()!.Trim();
            else if (xdataProps.TryGetValue("DESCRIPTION", out var desc) && desc != null) comp.Description = desc.ToString()!.Trim();
            if (xdataProps.TryGetValue("SCHEDULE", out var sch) && sch != null) comp.Schedule = sch.ToString()!.Trim();
            if (xdataProps.TryGetValue("MATERIAL", out var mat) && mat != null) comp.Material = mat.ToString()!.Trim();

            // Rating / Pressure Class & Facing extraction
            if (xdataProps.TryGetValue("RATING", out var rat) && rat != null) comp.Rating = rat.ToString()!.Trim();
            else if (xdataProps.TryGetValue("PRESS_RATING", out var prat) && prat != null) comp.Rating = prat.ToString()!.Trim();
            else if (xdataProps.TryGetValue("PRESSURE_RATING", out var prrat) && prrat != null) comp.Rating = prrat.ToString()!.Trim();
            else if (xdataProps.TryGetValue("CLASS_RATING", out var crat) && crat != null) comp.Rating = crat.ToString()!.Trim();

            if (xdataProps.TryGetValue("PRESSURE_CLASS", out var pc) && pc != null) comp.PressureClass = pc.ToString()!.Trim();
            else if (xdataProps.TryGetValue("PRESS_CLASS", out var pc2) && pc2 != null) comp.PressureClass = pc2.ToString()!.Trim();
            else if (!string.IsNullOrEmpty(comp.Rating)) comp.PressureClass = comp.Rating;

            if (string.IsNullOrEmpty(comp.PressureClass) && !string.IsNullOrEmpty(comp.Description))
            {
                comp.PressureClass = ExtractPressureClassFromText(comp.Description);
            }
            if (string.IsNullOrEmpty(comp.Rating) && !string.IsNullOrEmpty(comp.PressureClass))
            {
                comp.Rating = comp.PressureClass;
            }

            if (xdataProps.TryGetValue("FACING", out var fac) && fac != null) comp.Facing = fac.ToString()!.Trim();
            else if (xdataProps.TryGetValue("FACE", out var fac2) && fac2 != null) comp.Facing = fac2.ToString()!.Trim();
            else if (xdataProps.TryGetValue("FLANGE_FACING", out var fac3) && fac3 != null) comp.Facing = fac3.ToString()!.Trim();
            else if (xdataProps.TryGetValue("END_FACING", out var fac4) && fac4 != null) comp.Facing = fac4.ToString()!.Trim();
            else if (xdataProps.TryGetValue("FLG_FACE", out var fac5) && fac5 != null) comp.Facing = fac5.ToString()!.Trim();

            if (string.IsNullOrEmpty(comp.Facing) && !string.IsNullOrEmpty(comp.Description))
            {
                comp.Facing = ExtractFacingFromText(comp.Description);
            }

            if (xdataProps.TryGetValue("END_COND", out var ecComp) && ecComp != null) comp.EndType = ecComp.ToString()!.Trim();
            else if (xdataProps.TryGetValue("END_TYPE", out var etComp) && etComp != null) comp.EndType = etComp.ToString()!.Trim();

            // 7. Classify Component Type
            comp.Type = ClassifyComponent(comp);

            // Backfill missing port NominalSize / Facing / PressureClass from component metadata
            foreach (var port in comp.Ports)
            {
                if (string.IsNullOrEmpty(port.NominalSize) && !string.IsNullOrEmpty(comp.NominalSize))
                {
                    port.NominalSize = comp.NominalSize;
                }
                if (string.IsNullOrEmpty(port.Facing))
                {
                    string faceFromEnd = ExtractFacingFromText(port.EndType);
                    if (!string.IsNullOrEmpty(faceFromEnd))
                    {
                        port.Facing = faceFromEnd;
                    }
                    else if (!string.IsNullOrEmpty(comp.Facing))
                    {
                        port.Facing = comp.Facing;
                    }
                }
                if (string.IsNullOrEmpty(port.PressureClass))
                {
                    if (!string.IsNullOrEmpty(comp.PressureClass))
                    {
                        port.PressureClass = comp.PressureClass;
                    }
                    else if (!string.IsNullOrEmpty(comp.Rating))
                    {
                        port.PressureClass = comp.Rating;
                    }
                }
            }

            // For support, pipeline position is PIPEPT
            if (comp.Type == ComponentType.Support && comp.PipePoint.HasValue)
            {
                comp.InsertPoint = comp.PipePoint.Value;
            }

            return comp;
        }

        private static string ExtractFacingFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string upper = text.ToUpperInvariant();

            if (Regex.IsMatch(upper, @"\b(RTJ|RING[\s\-]*TYPE[\s\-]*JOINT|RING[\s\-]*JOINT)\b")) return "RTJ";
            if (Regex.IsMatch(upper, @"\b(RF|R\.F\.|RAISED[\s\-]*FACE)\b")) return "RF";
            if (Regex.IsMatch(upper, @"\b(FF|F\.F\.|FLAT[\s\-]*FACE)\b")) return "FF";
            if (Regex.IsMatch(upper, @"\b(LMF|SMF|LTG|STG|T&G|M&F)\b"))
            {
                return Regex.Match(upper, @"\b(LMF|SMF|LTG|STG|T&G|M&F)\b").Value;
            }
            return string.Empty;
        }

        private static string ExtractPressureClassFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string upper = text.ToUpperInvariant();

            // Match ASME/ANSI ratings: 150LB, 300#, CL600, CLASS 900, 1500 LBS, etc.
            var asmeMatch = Regex.Match(upper, @"(?:\b(?:CL|CLASS)[\s\-]*(\d{2,4})\b|\b(\d{2,4})\s*(?:LB|LBS|#)\b)");
            if (asmeMatch.Success)
            {
                string num = !string.IsNullOrEmpty(asmeMatch.Groups[1].Value)
                    ? asmeMatch.Groups[1].Value
                    : asmeMatch.Groups[2].Value;
                return num;
            }

            // Match DIN/EN PN ratings: PN10, PN16, PN25, PN40, PN63, PN100
            var pnMatch = Regex.Match(upper, @"\bPN[\s\-]*(\d{1,3})\b");
            if (pnMatch.Success)
            {
                return "PN" + pnMatch.Groups[1].Value;
            }

            return string.Empty;
        }

        private static bool TryExtractPoint3d(TypedValue tv, out Point3d pt)
        {
            if (tv.Value is Point3d p) { pt = p; return true; }
            if (tv.Value is double[] arr && arr.Length >= 3) { pt = new Point3d(arr[0], arr[1], arr[2]); return true; }
            if (tv.Value is float[] farr && farr.Length >= 3) { pt = new Point3d(farr[0], farr[1], farr[2]); return true; }
            pt = Point3d.Origin;
            return false;
        }

        private static bool TryExtractVector3d(TypedValue tv, out Vector3d vec)
        {
            if (tv.Value is Vector3d v) { vec = v; return true; }
            if (tv.Value is Point3d p) { vec = new Vector3d(p.X, p.Y, p.Z); return true; }
            if (tv.Value is double[] arr && arr.Length >= 3) { vec = new Vector3d(arr[0], arr[1], arr[2]); return true; }
            vec = Vector3d.ZAxis;
            return false;
        }

        private ComponentType ClassifyComponent(AutoPLANTComponent comp)
        {
            string apClass = comp.AutoPlantClass.ToUpperInvariant();

            if (apClass.Contains("PIPE")) return ComponentType.Pipe;
            if (apClass.Contains("ELBOW") || apClass.Contains("BEND")) return ComponentType.Elbow;
            if (apClass.Contains("VALVE")) return ComponentType.Valve;
            if (apClass.Contains("OLETWELD")) return ComponentType.Weld;
            if (apClass.Contains("OLET") || apClass.Contains("WELDOLET")) return ComponentType.Olet;
            if (apClass.Contains("BUTTWELD") || apClass.Contains("WELD")) return ComponentType.Weld;
            if (apClass.Contains("SUPPORT")) return ComponentType.Support;
            if (apClass.Contains("TOPWORKS") || apClass.Contains("HANDWHEEL")) return ComponentType.Specialty;
            if (apClass.Contains("TEE")) return ComponentType.Tee;
            if (apClass.Contains("REDUCER")) return ComponentType.Reducer;
            if (apClass.Contains("FLANGE")) return ComponentType.Flange;
            if (apClass.Contains("GASKET")) return ComponentType.Gasket;
            if (apClass.Contains("BOLT")) return ComponentType.BoltSet;
            if (apClass.Contains("CAP")) return ComponentType.Cap;
            if (apClass.Contains("INSTRUMENT")) return ComponentType.Instrument;

            // Fallback to SKEY / CommodityCode
            string skey = comp.Skey.ToUpperInvariant();
            if (skey.StartsWith("EL")) return ComponentType.Elbow;
            if (skey.StartsWith("V")) return ComponentType.Valve;
            if (skey.StartsWith("W")) return ComponentType.Weld;

            // Fallback to block name
            string bname = comp.BlockName.ToUpperInvariant();
            if (bname.Contains("PIPE") && !bname.Contains("MASTER")) return ComponentType.Pipe;
            if (bname.Contains("ELBOW")) return ComponentType.Elbow;
            if (bname.Contains("VALVE")) return ComponentType.Valve;

            return ComponentType.Unknown;
        }
    }
}
