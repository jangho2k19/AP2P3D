using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.Geometry;
using AP2P3D.Plant3DPlugin.Models;

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    /// <summary>
    /// Normalized port metadata used for flanged connection rule validation
    /// across both AutoPLANT extracted components and native Plant 3D entities.
    /// </summary>
    public class FlangedPortSpec
    {
        public string ComponentId { get; set; } = string.Empty;
        public string ComponentLabel { get; set; } = string.Empty;
        public string PortName { get; set; } = string.Empty;
        public Point3d Location { get; set; } = Point3d.Origin;
        public Vector3d Direction { get; set; } = Vector3d.ZAxis;
        public string EndType { get; set; } = string.Empty;
        public string Size { get; set; } = string.Empty;
        public string Facing { get; set; } = string.Empty;
        public string PressureClass { get; set; } = string.Empty;
    }

    public class FlangedConnectionIssue
    {
        public FlangedPortSpec PortA { get; set; } = new FlangedPortSpec();
        public FlangedPortSpec PortB { get; set; } = new FlangedPortSpec();
        public List<string> Violations { get; set; } = new List<string>();
        public Point3d Location { get; set; } = Point3d.Origin;
        public bool IsExistingConnection { get; set; }

        public string FormatMessage()
        {
            string status = IsExistingConnection ? "INVALID FLANGED CONNECTION" : "BLOCKED FLANGED CONNECTION";
            string loc = $"({Location.X:F1}, {Location.Y:F1}, {Location.Z:F1})";
            string reasons = string.Join("; ", Violations);
            return $"[{status}] {PortA.ComponentLabel}:{PortA.PortName} <-> {PortB.ComponentLabel}:{PortB.PortName} at {loc} -> {reasons}";
        }
    }

    public class FlangedPortValidationResult
    {
        public bool IsValid => Violations.Count == 0;
        public List<string> Violations { get; set; } = new List<string>();
        public string Summary => IsValid ? "Valid flanged connection." : string.Join("; ", Violations);
    }

    public class FlangedValidationSummary
    {
        public int JointsChecked { get; set; }
        public int ValidJoints { get; set; }
        public List<FlangedConnectionIssue> Issues { get; set; } = new List<FlangedConnectionIssue>();
    }

    /// <summary>
    /// Enforces flanged connection rules:
    /// Two flanged ports can only connect when they have the SAME Size (Nominal Diameter),
    /// SAME Facing (e.g. RF, FF, RTJ), and SAME Pressure Class (e.g. 150, 300, PN16).
    /// </summary>
    public static class FlangedConnectionValidator
    {
        private static readonly HashSet<string> FlangedEndTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FL", "FLG", "FLANGED", "FLANGE",
            "LFL", "LAP", "LAPJOINT",
            "RF", "FF", "RTJ",
            "WAF", "WAFER", "LUG",
            "FLL", "FLWN", "FLSO", "FLSW", "FLTH", "FLBL"
        };

        // Standard ASME NPS (inches) -> DN (mm) equivalence for cross-unit checks
        private static readonly Dictionary<double, double> InchToMetricDn = new Dictionary<double, double>
        {
            { 0.5, 15 }, { 0.75, 20 }, { 1.0, 25 }, { 1.25, 32 }, { 1.5, 40 },
            { 2.0, 50 }, { 2.5, 65 }, { 3.0, 80 }, { 3.5, 90 }, { 4.0, 100 },
            { 5.0, 125 }, { 6.0, 150 }, { 8.0, 200 }, { 10.0, 250 }, { 12.0, 300 },
            { 14.0, 350 }, { 16.0, 400 }, { 18.0, 450 }, { 20.0, 500 }, { 22.0, 550 },
            { 24.0, 600 }, { 26.0, 650 }, { 28.0, 700 }, { 30.0, 750 }, { 32.0, 800 },
            { 34.0, 850 }, { 36.0, 900 }, { 40.0, 1000 }, { 42.0, 1050 }, { 48.0, 1200 }
        };

        public static bool IsFlangedEndType(string? endType)
        {
            if (string.IsNullOrWhiteSpace(endType)) return false;

            string upper = endType!.Trim().ToUpperInvariant();
            if (upper.Contains("FLANG")) return true;

            string[] tokens = upper.Split(new[] { ';', ',', ' ', '/', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens)
            {
                if (FlangedEndTokens.Contains(token))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsFlangedPort(AutoPLANTComponent comp, PortData? port)
        {
            if (port == null) return false;
            return IsFlangedEndType(port.EndType);
        }

        public static FlangedPortSpec BuildPortSpec(AutoPLANTComponent comp, PortData port)
        {
            string label = !string.IsNullOrEmpty(comp.ComponentTag)
                ? $"{comp.Type}({comp.ComponentTag} #{comp.Handle})"
                : $"{comp.Type}(#{comp.Handle})";

            string size = !string.IsNullOrWhiteSpace(port.NominalSize) ? port.NominalSize : comp.NominalSize;
            string facing = !string.IsNullOrWhiteSpace(port.Facing) ? port.Facing : comp.Facing;
            string pressureClass = !string.IsNullOrWhiteSpace(port.PressureClass)
                ? port.PressureClass
                : (!string.IsNullOrWhiteSpace(comp.PressureClass) ? comp.PressureClass : comp.Rating);

            return new FlangedPortSpec
            {
                ComponentId = comp.Handle,
                ComponentLabel = label,
                PortName = string.IsNullOrWhiteSpace(port.Name) ? "PORT" : port.Name,
                Location = port.Location,
                Direction = port.Direction,
                EndType = port.EndType,
                Size = size,
                Facing = facing,
                PressureClass = pressureClass
            };
        }

        /// <summary>
        /// Validates the three mandatory flanged connection rules between two flanged ports:
        /// 1. Same Size (Nominal Diameter)
        /// 2. Same Facing
        /// 3. Same Pressure Class
        /// </summary>
        public static FlangedPortValidationResult ValidateFlangedPortPair(FlangedPortSpec portA, FlangedPortSpec portB)
        {
            var result = new FlangedPortValidationResult();

            // Rule 1: Same Size
            string dispSizeA = FormatDisplay(portA.Size);
            string dispSizeB = FormatDisplay(portB.Size);
            if (string.IsNullOrWhiteSpace(portA.Size) || string.IsNullOrWhiteSpace(portB.Size))
            {
                result.Violations.Add($"Missing Size (A={dispSizeA}, B={dispSizeB})");
            }
            else if (!AreSizesEqual(portA.Size, portB.Size))
            {
                result.Violations.Add($"Size mismatch (A={dispSizeA}, B={dispSizeB})");
            }

            // Rule 2: Same Facing
            string normFaceA = NormalizeFacing(portA.Facing);
            string normFaceB = NormalizeFacing(portB.Facing);
            if (string.IsNullOrEmpty(normFaceA) || string.IsNullOrEmpty(normFaceB))
            {
                result.Violations.Add($"Missing Facing (A={FormatDisplay(normFaceA)}, B={FormatDisplay(normFaceB)})");
            }
            else if (!normFaceA.Equals(normFaceB, StringComparison.OrdinalIgnoreCase))
            {
                result.Violations.Add($"Facing mismatch (A={normFaceA}, B={normFaceB})");
            }

            // Rule 3: Same Pressure Class
            string normClassA = NormalizePressureClass(portA.PressureClass);
            string normClassB = NormalizePressureClass(portB.PressureClass);
            if (string.IsNullOrEmpty(normClassA) || string.IsNullOrEmpty(normClassB))
            {
                result.Violations.Add($"Missing Pressure Class (A={FormatDisplay(normClassA)}, B={FormatDisplay(normClassB)})");
            }
            else if (!normClassA.Equals(normClassB, StringComparison.OrdinalIgnoreCase))
            {
                result.Violations.Add($"Pressure Class mismatch (A={normClassA}, B={normClassB})");
            }

            return result;
        }

        /// <summary>
        /// Checks whether two AutoPLANT ports are allowed to connect.
        /// For non-flanged ports returns true; when both ports are flanged, enforces
        /// same Size, same Facing, and same Pressure Class.
        /// </summary>
        public static bool CanConnect(
            AutoPLANTComponent compA,
            PortData? portA,
            AutoPLANTComponent compB,
            PortData? portB,
            out FlangedPortValidationResult validation)
        {
            validation = new FlangedPortValidationResult();

            if (portA == null || portB == null)
            {
                return true;
            }

            bool isFlangedA = IsFlangedPort(compA, portA);
            bool isFlangedB = IsFlangedPort(compB, portB);

            if (!isFlangedA && !isFlangedB)
            {
                return true;
            }

            // Gasket / BoltSet intermediates are handled via gasket-bridged mating validation
            if (compA.Type == ComponentType.Gasket || compB.Type == ComponentType.Gasket ||
                compA.Type == ComponentType.BoltSet || compB.Type == ComponentType.BoltSet)
            {
                return true;
            }

            if (isFlangedA != isFlangedB)
            {
                // Flanged end attempting to connect directly to a non-flanged end
                validation.Violations.Add(
                    $"EndType mismatch (A={FormatDisplay(portA.EndType)}, B={FormatDisplay(portB.EndType)})");
                return false;
            }

            var specA = BuildPortSpec(compA, portA);
            var specB = BuildPortSpec(compB, portB);
            validation = ValidateFlangedPortPair(specA, specB);
            return validation.IsValid;
        }

        /// <summary>
        /// Validates all direct and gasket-bridged flanged connections across extracted AutoPLANT components.
        /// </summary>
        public static FlangedValidationSummary ValidateAutoPlantComponents(
            List<AutoPLANTComponent> components,
            double toleranceMm = 5.0)
        {
            var summary = new FlangedValidationSummary();
            if (components == null || components.Count == 0) return summary;

            var flangedPorts = new List<Tuple<AutoPLANTComponent, PortData, FlangedPortSpec>>();
            var gaskets = new List<AutoPLANTComponent>();

            foreach (var comp in components)
            {
                if (comp.Type == ComponentType.Gasket)
                {
                    gaskets.Add(comp);
                    continue;
                }
                if (comp.Type == ComponentType.BoltSet || comp.Type == ComponentType.Weld || comp.Type == ComponentType.Support)
                {
                    continue;
                }

                foreach (var port in comp.Ports)
                {
                    if (IsFlangedPort(comp, port))
                    {
                        flangedPorts.Add(Tuple.Create(comp, port, BuildPortSpec(comp, port)));
                    }
                }
            }

            var checkedPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void CheckPair(FlangedPortSpec specA, FlangedPortSpec specB, Point3d loc)
            {
                string key = MakeCanonicalPairKey(specA.ComponentId, specA.PortName, specB.ComponentId, specB.PortName);
                if (!checkedPairs.Add(key)) return;

                summary.JointsChecked++;
                var res = ValidateFlangedPortPair(specA, specB);
                if (res.IsValid)
                {
                    summary.ValidJoints++;
                }
                else
                {
                    summary.Issues.Add(new FlangedConnectionIssue
                    {
                        PortA = specA,
                        PortB = specB,
                        Violations = res.Violations,
                        Location = loc,
                        IsExistingConnection = false
                    });
                }
            }

            // 1. Direct flanged port-to-port matches (within spatial tolerance or shared JointId)
            for (int i = 0; i < flangedPorts.Count; i++)
            {
                var a = flangedPorts[i];
                for (int j = i + 1; j < flangedPorts.Count; j++)
                {
                    var b = flangedPorts[j];
                    if (ReferenceEquals(a.Item1, b.Item1)) continue;

                    bool sharedJoint = !string.IsNullOrEmpty(a.Item2.JointId) &&
                                       a.Item2.JointId.Equals(b.Item2.JointId, StringComparison.OrdinalIgnoreCase);
                    double dist = a.Item2.Location.DistanceTo(b.Item2.Location);

                    if (sharedJoint || dist <= toleranceMm)
                    {
                        Point3d mid = new Point3d(
                            (a.Item2.Location.X + b.Item2.Location.X) * 0.5,
                            (a.Item2.Location.Y + b.Item2.Location.Y) * 0.5,
                            (a.Item2.Location.Z + b.Item2.Location.Z) * 0.5);
                        CheckPair(a.Item3, b.Item3, mid);
                    }
                }
            }

            // 2. Gasket-bridged flanged port pairs (FlangeA <-> Gasket <-> FlangeB/ValveB)
            foreach (var gasket in gaskets)
            {
                if (gasket.Ports.Count < 2) continue;
                Point3d gp1 = gasket.Ports[0].Location;
                Point3d gp2 = gasket.Ports[1].Location;

                var side1 = FindClosestFlangedPort(flangedPorts, gp1, toleranceMm, excludeComp: null);
                if (side1 == null) continue;

                var side2 = FindClosestFlangedPort(flangedPorts, gp2, toleranceMm, excludeComp: side1.Item1);
                if (side2 == null) continue;

                Point3d mid = new Point3d(
                    (gp1.X + gp2.X) * 0.5,
                    (gp1.Y + gp2.Y) * 0.5,
                    (gp1.Z + gp2.Z) * 0.5);
                CheckPair(side1.Item3, side2.Item3, mid);
            }

            return summary;
        }

        private static Tuple<AutoPLANTComponent, PortData, FlangedPortSpec>? FindClosestFlangedPort(
            List<Tuple<AutoPLANTComponent, PortData, FlangedPortSpec>> flangedPorts,
            Point3d pt,
            double toleranceMm,
            AutoPLANTComponent? excludeComp)
        {
            Tuple<AutoPLANTComponent, PortData, FlangedPortSpec>? best = null;
            double bestDist = double.MaxValue;

            foreach (var fp in flangedPorts)
            {
                if (excludeComp != null && ReferenceEquals(fp.Item1, excludeComp)) continue;
                double d = fp.Item2.Location.DistanceTo(pt);
                if (d <= toleranceMm && d < bestDist)
                {
                    bestDist = d;
                    best = fp;
                }
            }

            return best;
        }

        public static string NormalizeFacing(string? rawFacing)
        {
            if (string.IsNullOrWhiteSpace(rawFacing)) return string.Empty;

            string upper = rawFacing!.Trim().ToUpperInvariant();
            string compact = Regex.Replace(upper, @"[\s\.\-_]+", " ").Trim();

            if (compact == "RF" || compact.Contains("RAISED FACE")) return "RF";
            if (compact == "FF" || compact.Contains("FLAT FACE")) return "FF";
            if (compact == "RTJ" || compact == "RJ" || compact.Contains("RING TYPE JOINT") || compact.Contains("RING JOINT")) return "RTJ";
            if (compact == "LM" || compact == "LARGE MALE") return "LM";
            if (compact == "LF" || compact == "LARGE FEMALE") return "LF";
            if (compact == "SM" || compact == "SMALL MALE") return "SM";
            if (compact == "SF" || compact == "SMALL FEMALE") return "SF";
            if (compact == "LT" || compact == "LARGE TONGUE") return "LT";
            if (compact == "LG" || compact == "LARGE GROOVE") return "LG";
            if (compact == "ST" || compact == "SMALL TONGUE") return "ST";
            if (compact == "SG" || compact == "SMALL GROOVE") return "SG";

            return compact;
        }

        public static string NormalizePressureClass(string? rawClass)
        {
            if (string.IsNullOrWhiteSpace(rawClass)) return string.Empty;

            string upper = rawClass!.Trim().ToUpperInvariant();

            // DIN/EN PN ratings (e.g. "PN 16", "PN16")
            var pnMatch = Regex.Match(upper, @"^PN[\s\-]*(\d+(?:\.\d+)?)$");
            if (pnMatch.Success)
            {
                return "PN" + TrimTrailingZero(pnMatch.Groups[1].Value);
            }

            // ASME/ANSI class ratings (e.g. "150", "150LB", "150#", "CL150", "CLASS 300", "#600")
            var asmeMatch = Regex.Match(upper, @"^(?:CL(?:ASS)?[\s\-]*|#)?(\d+(?:\.\d+)?)\s*(?:LB|LBS|#)?$");
            if (asmeMatch.Success)
            {
                return TrimTrailingZero(asmeMatch.Groups[1].Value);
            }

            return Regex.Replace(upper, @"\s+", " ").Trim();
        }

        public static bool AreSizesEqual(string? rawSizeA, string? rawSizeB)
        {
            if (string.IsNullOrWhiteSpace(rawSizeA) || string.IsNullOrWhiteSpace(rawSizeB))
            {
                return false;
            }

            bool okA = TryParseNominalSize(rawSizeA!, out double valA, out string unitA);
            bool okB = TryParseNominalSize(rawSizeB!, out double valB, out string unitB);

            if (!okA || !okB)
            {
                return rawSizeA!.Trim().Equals(rawSizeB!.Trim(), StringComparison.OrdinalIgnoreCase);
            }

            // Same unit or both unitless
            if (string.Equals(unitA, unitB, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(unitA) || string.IsNullOrEmpty(unitB))
            {
                if (Math.Abs(valA - valB) < 0.001)
                {
                    return true;
                }
            }

            // Cross-unit NPS (inch) <-> DN (mm) equivalence
            if ((unitA == "IN" && unitB == "MM") || (unitA == "MM" && unitB == "IN"))
            {
                double inchVal = unitA == "IN" ? valA : valB;
                double mmVal = unitA == "MM" ? valA : valB;
                foreach (var kvp in InchToMetricDn)
                {
                    if (Math.Abs(kvp.Key - inchVal) < 0.001 && Math.Abs(kvp.Value - mmVal) < 0.5)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool TryParseNominalSize(string rawSize, out double value, out string unit)
        {
            value = 0.0;
            unit = string.Empty;
            if (string.IsNullOrWhiteSpace(rawSize)) return false;

            string s = rawSize.Trim().ToUpperInvariant();
            if (s.StartsWith("DN"))
            {
                unit = "MM";
                s = s.Substring(2).Trim();
            }
            if (s.EndsWith("MM"))
            {
                unit = "MM";
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("INCHES"))
            {
                unit = "IN";
                s = s.Substring(0, s.Length - 6).Trim();
            }
            else if (s.EndsWith("INCH"))
            {
                unit = "IN";
                s = s.Substring(0, s.Length - 4).Trim();
            }
            else if (s.EndsWith("IN"))
            {
                unit = "IN";
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("\""))
            {
                unit = "IN";
                s = s.Substring(0, s.Length - 1).Trim();
            }

            // Mixed fraction e.g. "1 1/2" or "1-1/2"
            var mixedMatch = Regex.Match(s, @"^(\d+)[\s\-]+(\d+)/(\d+)$");
            if (mixedMatch.Success &&
                double.TryParse(mixedMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double whole) &&
                double.TryParse(mixedMatch.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double num) &&
                double.TryParse(mixedMatch.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double den) &&
                den > 0)
            {
                value = whole + (num / den);
                return true;
            }

            // Simple fraction e.g. "3/4"
            var fracMatch = Regex.Match(s, @"^(\d+)/(\d+)$");
            if (fracMatch.Success &&
                double.TryParse(fracMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double fNum) &&
                double.TryParse(fracMatch.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double fDen) &&
                fDen > 0)
            {
                value = fNum / fDen;
                return true;
            }

            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }

        public static string MakeCanonicalPairKey(string compIdA, string portNameA, string compIdB, string portNameB)
        {
            string a = $"{compIdA}:{portNameA}";
            string b = $"{compIdB}:{portNameB}";
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0
                ? $"{a}|{b}"
                : $"{b}|{a}";
        }

        private static string TrimTrailingZero(string numericText)
        {
            if (double.TryParse(numericText, NumberStyles.Any, CultureInfo.InvariantCulture, out double d))
            {
                return d.ToString("G", CultureInfo.InvariantCulture);
            }
            return numericText;
        }

        private static string FormatDisplay(string? val)
        {
            return string.IsNullOrWhiteSpace(val) ? "<empty>" : val!.Trim();
        }
    }
}
