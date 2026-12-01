using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AP2P3D.Plant3DPlugin.Supports
{
    public class SupportItem
    {
        public string Pipeline { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double Bore { get; set; }
        public string Direction { get; set; } = "";
        public string ItemCode { get; set; } = "";
        public string Description { get; set; } = "";
        public string Skey { get; set; } = "";
        public string Spec { get; set; } = "";
        public string LineTag { get; set; } = "";
        public string Tag { get; set; } = "";
        public string SupportTag { get; set; } = "";
        public string Name { get; set; } = "";
        public double PipeDirX { get; set; } = 1.0;
        public double PipeDirY { get; set; } = 0.0;
        public double PipeDirZ { get; set; } = 0.0;
        public bool HasPipeDir { get; set; } = false;

        /// <summary>
        /// Returns the primary Support Tag extracted from the PCF SUPPORT block.
        /// Priority: SUPPORT-TAG -> TAG -> NAME -> ITEM-CODE -> ITEM-DESCRIPTION.
        /// </summary>
        public string GetEffectiveSupportTag()
        {
            if (!string.IsNullOrWhiteSpace(SupportTag)) return SupportTag.Trim();
            if (!string.IsNullOrWhiteSpace(Tag)) return Tag.Trim();
            if (!string.IsNullOrWhiteSpace(Name)) return Name.Trim();
            if (!string.IsNullOrWhiteSpace(ItemCode)) return ItemCode.Trim();
            if (!string.IsNullOrWhiteSpace(Description)) return Description.Trim();
            return "";
        }

        /// <summary>
        /// Returns ordered, deduplicated Support Tag candidates for searching PipeSupportsSpec.
        /// </summary>
        public List<string> GetSearchTags()
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCandidate(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string trimmed = raw!.Trim();
                if (seen.Add(trimmed))
                {
                    result.Add(trimmed);
                }

                // Some PCF exporters append trailing '$' to support codes/names (e.g. "DA4$")
                string stripped = trimmed.TrimEnd('$').Trim();
                if (!string.IsNullOrEmpty(stripped) && seen.Add(stripped))
                {
                    result.Add(stripped);
                }
            }

            AddCandidate(SupportTag);
            AddCandidate(Tag);
            AddCandidate(Name);
            AddCandidate(ItemCode);
            AddCandidate(Description);

            return result;
        }
    }

    public static class PcfParser
    {
        private struct PipeSegment
        {
            public double X1, Y1, Z1;
            public double X2, Y2, Z2;
            public double Bore;
        }

        public static List<SupportItem> ParsePcf(string filePath)
        {
            var supports = new List<SupportItem>();
            if (!File.Exists(filePath)) return supports;

            string[] lines = File.ReadAllLines(filePath);
            string currentPipeline = "";
            var pipesInFile = new List<PipeSegment>();
            int i = 0;
            int n = lines.Length;

            while (i < n)
            {
                string line = lines[i].TrimEnd('\r', '\n');
                string stripped = line.Trim();

                if (stripped.StartsWith("PIPELINE-REFERENCE", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = stripped.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 1)
                    {
                        currentPipeline = parts[1].Trim();
                    }
                }

                if (stripped.Equals("PIPE", StringComparison.OrdinalIgnoreCase) && !line.StartsWith(" ") && !line.StartsWith("\t"))
                {
                    double? x1 = null, y1 = null, z1 = null;
                    double? x2 = null, y2 = null, z2 = null;
                    double pipeBore = 0.0;

                    i++;
                    while (i < n)
                    {
                        string sub = lines[i].TrimEnd('\r', '\n');
                        if (string.IsNullOrWhiteSpace(sub)) { i++; continue; }
                        if (!sub.StartsWith(" ") && !sub.StartsWith("\t")) break;

                        string subStripped = sub.Trim();
                        if (subStripped.StartsWith("END-POINT", StringComparison.OrdinalIgnoreCase))
                        {
                            var matches = Regex.Matches(subStripped, @"[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?");
                            if (matches.Count >= 3)
                            {
                                double px = double.Parse(matches[0].Value, CultureInfo.InvariantCulture);
                                double py = double.Parse(matches[1].Value, CultureInfo.InvariantCulture);
                                double pz = double.Parse(matches[2].Value, CultureInfo.InvariantCulture);

                                if (x1 == null)
                                {
                                    x1 = px; y1 = py; z1 = pz;
                                }
                                else if (x2 == null)
                                {
                                    x2 = px; y2 = py; z2 = pz;
                                }
                            }
                            if (matches.Count >= 4 && pipeBore <= 0)
                            {
                                pipeBore = double.Parse(matches[3].Value, CultureInfo.InvariantCulture);
                            }
                        }
                        i++;
                    }

                    if (x1 != null && x2 != null)
                    {
                        pipesInFile.Add(new PipeSegment
                        {
                            X1 = x1.Value, Y1 = y1!.Value, Z1 = z1!.Value,
                            X2 = x2.Value, Y2 = y2!.Value, Z2 = z2!.Value,
                            Bore = pipeBore
                        });
                    }
                    continue;
                }

                if (stripped.Equals("SUPPORT", StringComparison.OrdinalIgnoreCase) && !line.StartsWith(" ") && !line.StartsWith("\t"))
                {
                    var support = new SupportItem
                    {
                        Pipeline = currentPipeline
                    };

                    i++;
                    while (i < n)
                    {
                        string sub = lines[i].TrimEnd('\r', '\n');
                        if (string.IsNullOrWhiteSpace(sub))
                        {
                            i++;
                            continue;
                        }

                        if (!sub.StartsWith(" ") && !sub.StartsWith("\t"))
                            break;

                        string subStripped = sub.Trim();

                        if (subStripped.StartsWith("CO-ORDS", StringComparison.OrdinalIgnoreCase))
                        {
                            var matches = Regex.Matches(subStripped, @"[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?");
                            if (matches.Count >= 3)
                            {
                                support.X = double.Parse(matches[0].Value, CultureInfo.InvariantCulture);
                                support.Y = double.Parse(matches[1].Value, CultureInfo.InvariantCulture);
                                support.Z = double.Parse(matches[2].Value, CultureInfo.InvariantCulture);
                            }
                            if (matches.Count >= 4)
                            {
                                support.Bore = double.Parse(matches[3].Value, CultureInfo.InvariantCulture);
                            }
                        }
                        else if (subStripped.StartsWith("SUPPORT-TAG", StringComparison.OrdinalIgnoreCase))
                        {
                            support.SupportTag = GetValueAfterKeyword(subStripped, "SUPPORT-TAG");
                        }
                        else if (subStripped.StartsWith("SUPPORT-NAME", StringComparison.OrdinalIgnoreCase))
                        {
                            support.Name = GetValueAfterKeyword(subStripped, "SUPPORT-NAME");
                        }
                        else if (subStripped.StartsWith("NAME", StringComparison.OrdinalIgnoreCase) &&
                                 (subStripped.Length == 4 || char.IsWhiteSpace(subStripped[4])))
                        {
                            support.Name = GetValueAfterKeyword(subStripped, "NAME");
                        }
                        else if (subStripped.StartsWith("ITEM-CODE", StringComparison.OrdinalIgnoreCase))
                        {
                            support.ItemCode = GetValueAfterKeyword(subStripped, "ITEM-CODE");
                        }
                        else if (subStripped.StartsWith("ITEM-DESCRIPTION", StringComparison.OrdinalIgnoreCase))
                        {
                            support.Description = GetValueAfterKeyword(subStripped, "ITEM-DESCRIPTION");
                        }
                        else if (subStripped.StartsWith("SUPPORT-DIRECTION", StringComparison.OrdinalIgnoreCase))
                        {
                            support.Direction = GetValueAfterKeyword(subStripped, "SUPPORT-DIRECTION");
                        }
                        else if (subStripped.StartsWith("SKEY", StringComparison.OrdinalIgnoreCase))
                        {
                            support.Skey = GetValueAfterKeyword(subStripped, "SKEY");
                        }
                        else if (subStripped.StartsWith("PIPING-SPEC", StringComparison.OrdinalIgnoreCase))
                        {
                            support.Spec = GetValueAfterKeyword(subStripped, "PIPING-SPEC");
                        }
                        else if (subStripped.StartsWith("TAG", StringComparison.OrdinalIgnoreCase) &&
                                 (subStripped.Length == 3 || char.IsWhiteSpace(subStripped[3])))
                        {
                            support.Tag = GetValueAfterKeyword(subStripped, "TAG");
                        }
                        else if (subStripped.StartsWith("LINE-NUMBER-TAG", StringComparison.OrdinalIgnoreCase))
                        {
                            support.LineTag = GetValueAfterKeyword(subStripped, "LINE-NUMBER-TAG");
                        }
                        else if (subStripped.StartsWith("LINE-NUMBER", StringComparison.OrdinalIgnoreCase))
                        {
                            support.LineTag = GetValueAfterKeyword(subStripped, "LINE-NUMBER");
                        }

                        i++;
                    }

                    supports.Add(support);
                    continue;
                }

                i++;
            }

            // Second pass: match every support to its closest parent pipe segment in PCF
            // (handles PCF files where SUPPORT blocks appear before or after PIPE blocks)
            foreach (var support in supports)
            {
                PipeSegment? matchedPipe = null;
                double minD = double.MaxValue;
                foreach (var ps in pipesInFile)
                {
                    double d = DistancePointToSegment(support.X, support.Y, support.Z, ps.X1, ps.Y1, ps.Z1, ps.X2, ps.Y2, ps.Z2);
                    if (d < minD)
                    {
                        minD = d;
                        matchedPipe = ps;
                    }
                }

                if (matchedPipe != null && minD < 500.0)
                {
                    double dx = matchedPipe.Value.X2 - matchedPipe.Value.X1;
                    double dy = matchedPipe.Value.Y2 - matchedPipe.Value.Y1;
                    double dz = matchedPipe.Value.Z2 - matchedPipe.Value.Z1;
                    double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (len > 1e-4)
                    {
                        support.PipeDirX = dx / len;
                        support.PipeDirY = dy / len;
                        support.PipeDirZ = dz / len;
                        support.HasPipeDir = true;
                    }

                    if (support.Bore <= 0 && matchedPipe.Value.Bore > 0)
                    {
                        support.Bore = matchedPipe.Value.Bore;
                    }
                }
            }

            return supports;
        }

        private static double DistancePointToSegment(double px, double py, double pz, double x1, double y1, double z1, double x2, double y2, double z2)
        {
            double dx = x2 - x1;
            double dy = y2 - y1;
            double dz = z2 - z1;
            double lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq < 1e-9)
            {
                double dpx = px - x1; double dpy = py - y1; double dpz = pz - z1;
                return Math.Sqrt(dpx * dpx + dpy * dpy + dpz * dpz);
            }
            double t = ((px - x1) * dx + (py - y1) * dy + (pz - z1) * dz) / lenSq;
            t = Math.Max(0.0, Math.Min(1.0, t));
            double cx = x1 + dx * t;
            double cy = y1 + dy * t;
            double cz = z1 + dz * t;
            double rx = px - cx; double ry = py - cy; double rz = pz - cz;
            return Math.Sqrt(rx * rx + ry * ry + rz * rz);
        }

        public static List<SupportItem> ParseCsv(string filePath)
        {
            var rows = new List<SupportItem>();
            if (!File.Exists(filePath)) return rows;

            string[] lines = File.ReadAllLines(filePath);
            if (lines.Length < 2) return rows;

            // header: pipeline,x,y,z,bore,direction,item_code,description,skey
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Split(',');
                if (parts.Length < 4) continue;

                var item = new SupportItem
                {
                    Pipeline = parts.Length > 0 ? parts[0].Trim() : "",
                    X = parts.Length > 1 ? ParseDouble(parts[1]) : 0,
                    Y = parts.Length > 2 ? ParseDouble(parts[2]) : 0,
                    Z = parts.Length > 3 ? ParseDouble(parts[3]) : 0,
                    Bore = parts.Length > 4 ? ParseDouble(parts[4]) : 0,
                    Direction = parts.Length > 5 ? parts[5].Trim() : "",
                    ItemCode = parts.Length > 6 ? parts[6].Trim() : "",
                    Description = parts.Length > 7 ? parts[7].Trim() : "",
                    Skey = parts.Length > 8 ? parts[8].Trim() : ""
                };
                rows.Add(item);
            }
            return rows;
        }

        private static string GetValueAfterKeyword(string line, string keyword)
        {
            string[] parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? parts[1].Trim() : "";
        }

        private static double ParseDouble(string s)
        {
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double val);
            return val;
        }
    }
}
