using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.ProcessPower.DataLinks;
using Autodesk.ProcessPower.P3dProjectParts;
using Autodesk.ProcessPower.PlantInstance;
using Autodesk.ProcessPower.PnP3dDataLinks;
using Autodesk.ProcessPower.PnP3dObjects;
using Autodesk.ProcessPower.ProjectManager;
using AP2P3D.Plant3DPlugin.Commands;
using P3dPart = Autodesk.ProcessPower.PnP3dObjects.Part;
using P3dPort = Autodesk.ProcessPower.PnP3dObjects.Port;
using RepoNominalDiameter = Autodesk.ProcessPower.PartsRepository.NominalDiameter;

[assembly: CommandClass(typeof(AP2P3D.Plant3DPlugin.Plant3D.FlangedConnectionChecker))]

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    /// <summary>
    /// Live AutoCAD Plant 3D flanged connection checker, fastener fixer, and connection guard.
    /// Enforces that connected flanged ports (and their Gasket / BoltSet connector sub-parts)
    /// have the SAME Size (Nominal Diameter), SAME Facing, and SAME Pressure Class.
    /// </summary>
    public class FlangedConnectionChecker
    {
        private const double AdjacentFlangeMaxGapMm = 15.0;

        private class ConnectorSubPartInfo
        {
            public int SubIndex { get; set; }
            public int RowId { get; set; }
            public string ClassName { get; set; } = string.Empty; // "Gasket" or "BoltSet"
            public string Spec { get; set; } = string.Empty;
            public string Size { get; set; } = string.Empty;
            public string Facing { get; set; } = string.Empty;
            public string PressureClass { get; set; } = string.Empty;
            public string BoltSize { get; set; } = string.Empty;
            public string BoltLength { get; set; } = string.Empty;
            public string NumberInSet { get; set; } = string.Empty;
            public bool IsLugSet { get; set; }
            public string ItemCode { get; set; } = string.Empty;
            public string LongDesc { get; set; } = string.Empty;
        }

        public class PcfBoltHint
        {
            public Point3d Coords { get; set; } = Point3d.Origin;
            public double BoltDiaMm { get; set; } = 0.0;
            public double BoltLengthMm { get; set; } = 0.0;
            public int BoltQuantity { get; set; } = 0;
            public string ItemCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
        }

        private class ConnectorPeerSnapshot
        {
            public ObjectId PartId { get; set; }
            public string PartPortName { get; set; } = string.Empty;
            public Point3d PartPortPos { get; set; }
            public string ConnPortName { get; set; } = string.Empty;
            public Point3d ConnPortPos { get; set; }
            public FlangedPortSpec PortSpec { get; set; } = new FlangedPortSpec();
            public string SpecName { get; set; } = string.Empty;
            public string LineNumberTag { get; set; } = string.Empty;
        }

        private class ConnectorFixCandidate
        {
            public ObjectId OldConnectorId { get; set; }
            public string OldHandle { get; set; } = string.Empty;
            public Point3d Position { get; set; }
            public Vector3d XAxis { get; set; }
            public Vector3d ZAxis { get; set; }
            public string Layer { get; set; } = string.Empty;
            public double SlopeTolerance { get; set; } = 0.1;
            public double OffsetTolerance { get; set; } = 0.0;
            public string SpecName { get; set; } = string.Empty;
            public string LineNumberTag { get; set; } = string.Empty;
            public string TargetSize { get; set; } = string.Empty;
            public string TargetFacing { get; set; } = string.Empty;
            public string TargetPressureClass { get; set; } = string.Empty;
            public bool HasGasket { get; set; }
            public bool HasBoltSet { get; set; }
            public bool OriginalIsLugSet { get; set; }
            public ObjectId ExistingGasketSymbolId { get; set; } = ObjectId.Null;
            public string ExistingGasketItemCode { get; set; } = string.Empty;
            public string ExistingGasketLongDesc { get; set; } = string.Empty;
            public string ExistingBoltLongDesc { get; set; } = string.Empty;
            public ConnectorPeerSnapshot Peer1 { get; set; } = new ConnectorPeerSnapshot();
            public ConnectorPeerSnapshot Peer2 { get; set; } = new ConnectorPeerSnapshot();
            public PcfBoltHint? PcfBolt { get; set; }
            public List<string> MismatchDetails { get; set; } = new List<string>();
        }

        [CommandMethod("AP2P3D_CHECKFLANGES")]
        public void CheckFlangesCommand()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\nSelect Plant 3D piping components to check flanged rules (or press Enter to scan all of Model Space): "
            };
            PromptSelectionResult psr = ed.GetSelection(pso);

            DataLinksManager? pipingDlm = GetPipingDataLinksManager();
            var idsToScan = new ObjectIdCollection();

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                if (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                {
                    foreach (SelectedObject so in psr.Value)
                    {
                        if (so != null && !so.ObjectId.IsNull)
                        {
                            idsToScan.Add(so.ObjectId);
                        }
                    }
                }
                else
                {
                    var ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        idsToScan.Add(id);
                    }
                }

                var partsById = new Dictionary<ObjectId, P3dPart>();
                var connectorsById = new Dictionary<ObjectId, Connector>();
                var flangedOpenPorts = new List<Tuple<P3dPart, P3dPort, FlangedPortSpec>>();

                foreach (ObjectId id in idsToScan)
                {
                    try
                    {
                        DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                        if (obj is Connector conn)
                        {
                            connectorsById[id] = conn;
                        }
                        else if (obj is P3dPart part && !(part is Support))
                        {
                            partsById[id] = part;
                        }
                    }
                    catch { }
                }

                var cm = new ConnectionManager();
                var checkedPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var checkedConnectorIds = new HashSet<ObjectId>();
                var issues = new List<FlangedConnectionIssue>();
                var fastenerIssues = new List<string>();
                int connectedChecked = 0;
                int connectedValid = 0;
                int connectorsChecked = 0;
                int connectorsValid = 0;
                int adjacentChecked = 0;
                int adjacentValid = 0;

                // 1. Validate existing flanged connections (direct and connector-bridged through Gasket/BoltSet)
                foreach (var kvp in partsById)
                {
                    ObjectId partId = kvp.Key;
                    P3dPart partA = kvp.Value;

                    PortCollection? portsA = null;
                    try { portsA = partA.GetPorts(PortType.Static); } catch { }
                    if (portsA == null) continue;

                    foreach (P3dPort portA in portsA)
                    {
                        var specA = ExtractPlant3DPortSpec(partA, portA, pipingDlm);
                        bool isFlangedA = FlangedConnectionValidator.IsFlangedEndType(specA.EndType);
                        if (!isFlangedA) continue;

                        var pairA = new Pair { ObjectId = partId, Port = portA };
                        bool isConnected = false;
                        try { isConnected = cm.IsConnected(pairA); } catch { }

                        if (!isConnected)
                        {
                            flangedOpenPorts.Add(Tuple.Create(partA, portA, specA));
                            continue;
                        }

                        // Resolve mating part (either direct PartB or through a Plant 3D flanged Connector)
                        if (TryResolveMatingPart(tr, cm, pairA, out P3dPart? partB, out P3dPort? portB, out Connector? bridgeConn) &&
                            partB != null && portB != null)
                        {
                            var specB = ExtractPlant3DPortSpec(partB, portB, pipingDlm);
                            string pairKey = FlangedConnectionValidator.MakeCanonicalPairKey(
                                specA.ComponentId, specA.PortName, specB.ComponentId, specB.PortName);
                            if (checkedPairs.Add(pairKey))
                            {
                                connectedChecked++;
                                var result = FlangedConnectionValidator.ValidateFlangedPortPair(specA, specB);
                                if (!string.IsNullOrWhiteSpace(specB.EndType) &&
                                    !FlangedConnectionValidator.IsFlangedEndType(specB.EndType))
                                {
                                    result.Violations.Insert(0, $"EndType mismatch (A={specA.EndType}, B={specB.EndType})");
                                }
                                if (result.IsValid)
                                {
                                    connectedValid++;
                                }
                                else
                                {
                                    issues.Add(new FlangedConnectionIssue
                                    {
                                        PortA = specA,
                                        PortB = specB,
                                        Violations = result.Violations,
                                        Location = Midpoint(portA.Position, portB.Position),
                                        IsExistingConnection = true
                                    });
                                }
                            }

                            // Also audit the bridging flanged Connector's Gasket and BoltSet sub-parts
                            if (bridgeConn != null && checkedConnectorIds.Add(bridgeConn.ObjectId))
                            {
                                connectorsChecked++;
                                var subViolations = AuditFlangedConnectorSubParts(bridgeConn, specA, specB, pipingDlm);
                                if (subViolations.Count == 0)
                                {
                                    connectorsValid++;
                                }
                                else
                                {
                                    fastenerIssues.AddRange(subViolations);
                                }
                            }
                        }
                    }
                }

                // 1b. Also check any directly selected Connector entities not yet visited via parts
                foreach (var kvp in connectorsById)
                {
                    if (!checkedConnectorIds.Add(kvp.Key)) continue;
                    Connector conn = kvp.Value;
                    if (!TryGetConnectorPeers(tr, cm, conn, pipingDlm, out var peer1, out var peer2) ||
                        peer1 == null || peer2 == null)
                    {
                        continue;
                    }
                    if (!FlangedConnectionValidator.IsFlangedEndType(peer1.PortSpec.EndType) &&
                        !FlangedConnectionValidator.IsFlangedEndType(peer2.PortSpec.EndType))
                    {
                        continue;
                    }

                    connectorsChecked++;
                    var subViolations = AuditFlangedConnectorSubParts(conn, peer1.PortSpec, peer2.PortSpec, pipingDlm);
                    if (subViolations.Count == 0)
                    {
                        connectorsValid++;
                    }
                    else
                    {
                        fastenerIssues.AddRange(subViolations);
                    }
                }

                // 2. Check adjacent unconnected flanged ports (diagnose why they cannot/should not connect)
                for (int i = 0; i < flangedOpenPorts.Count; i++)
                {
                    var a = flangedOpenPorts[i];
                    for (int j = i + 1; j < flangedOpenPorts.Count; j++)
                    {
                        var b = flangedOpenPorts[j];
                        if (a.Item1.ObjectId == b.Item1.ObjectId) continue;

                        double dist = a.Item2.Position.DistanceTo(b.Item2.Position);
                        if (dist > AdjacentFlangeMaxGapMm) continue;

                        bool opposing = true;
                        if (a.Item2.Direction.Length > 1e-4 && b.Item2.Direction.Length > 1e-4)
                        {
                            double dot = a.Item2.Direction.GetNormal().DotProduct(b.Item2.Direction.GetNormal());
                            opposing = dot < -0.5;
                        }
                        if (!opposing) continue;

                        string pairKey = FlangedConnectionValidator.MakeCanonicalPairKey(
                            a.Item3.ComponentId, a.Item3.PortName, b.Item3.ComponentId, b.Item3.PortName);
                        if (!checkedPairs.Add(pairKey)) continue;

                        adjacentChecked++;
                        var result = FlangedConnectionValidator.ValidateFlangedPortPair(a.Item3, b.Item3);
                        if (result.IsValid)
                        {
                            adjacentValid++;
                        }
                        else
                        {
                            issues.Add(new FlangedConnectionIssue
                            {
                                PortA = a.Item3,
                                PortB = b.Item3,
                                Violations = result.Violations,
                                Location = Midpoint(a.Item2.Position, b.Item2.Position),
                                IsExistingConnection = false
                            });
                        }
                    }
                }

                tr.Commit();

                int totalViolations = issues.Count + fastenerIssues.Count;
                ed.WriteMessage("\n=======================================================");
                ed.WriteMessage("\n AP2P3D Flanged Connection Rule Audit");
                ed.WriteMessage("\n Rule: Flanged ports & fasteners must match Size, Facing, Pressure Class");
                ed.WriteMessage($"\n • Plant 3D Parts Scanned:         {partsById.Count}");
                ed.WriteMessage($"\n • Connected Flanged Joints:       {connectedChecked} (Valid: {connectedValid}, Invalid: {connectedChecked - connectedValid})");
                ed.WriteMessage($"\n • Flanged Fastener Connectors:    {connectorsChecked} (Valid: {connectorsValid}, Mismatched: {connectorsChecked - connectorsValid})");
                ed.WriteMessage($"\n • Adjacent Open Flanged Pairs:    {adjacentChecked} (Compatible: {adjacentValid}, Blocked: {adjacentChecked - adjacentValid})");

                if (totalViolations == 0)
                {
                    ed.WriteMessage("\n • Result:                         ALL FLANGED CONNECTIONS & FASTENERS PASS");
                }
                else
                {
                    ed.WriteMessage($"\n • Rule Violations Found:          {totalViolations}");
                    foreach (var issue in issues)
                    {
                        ed.WriteMessage($"\n   - {issue.FormatMessage()}");
                    }
                    foreach (var fIssue in fastenerIssues)
                    {
                        ed.WriteMessage($"\n   - {fIssue}");
                    }
                    if (fastenerIssues.Count > 0)
                    {
                        ed.WriteMessage("\n • Tip: Run AP2P3D_FIXFLANGES to replace mismatched BoltSet/Gasket sub-parts from spec.");
                    }
                }
                ed.WriteMessage("\n=======================================================\n");
            }
        }

        [CommandMethod("AP2P3D_FIXFLANGES")]
        public void FixFlangesCommand()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\nSelect flanged Connectors/parts to fix mismatched BoltSet/Gasket (or press Enter for all Model Space): "
            };
            PromptSelectionResult psr = ed.GetSelection(pso);

            ObjectIdCollection? targetIds = null;
            if (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
            {
                targetIds = new ObjectIdCollection();
                foreach (SelectedObject so in psr.Value)
                {
                    if (so != null && !so.ObjectId.IsNull)
                    {
                        targetIds.Add(so.ObjectId);
                    }
                }
            }

            FixMismatchedFlangedConnectors(doc, targetIds, pcfPaths: null, silentIfClean: false);
        }

        [CommandMethod("AP2P3D_FIXFLANGES_AUTO")]
        public void FixFlangesAutoCommand()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            FixMismatchedFlangedConnectors(doc, targetIds: null, pcfPaths: null, silentIfClean: false);
        }

        /// <summary>
        /// Scans flanged Connector entities in the drawing, finds any whose BoltSet or Gasket sub-part
        /// does not match the mating flanges' Size, Facing, and Pressure Class — or does not match
        /// the imported PCF BOLT (size, description, bolt diameter, bolt length, quantity) —
        /// and replaces them with the matching spec parts.
        /// </summary>
        public static int FixMismatchedFlangedConnectors(
            Document doc,
            ObjectIdCollection? targetIds = null,
            IEnumerable<string>? pcfPaths = null,
            bool silentIfClean = false)
        {
            if (doc == null) return 0;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // Parse PCF BOLT hints (size/description/bolt diameter/bolt length/quantity) from provided PCF(s) or LastPcfPath
            var pcfBoltHints = LoadPcfBoltHints(pcfPaths);

            DataLinksManager? dlm = GetPipingDataLinksManager();
            DataLinksManager3d? dlm3d = GetPipingDataLinksManager3d(dlm);
            if (dlm == null || dlm3d == null)
            {
                if (!silentIfClean)
                {
                    ed.WriteMessage("\n[AP2P3D] Piping DataLinksManager3d is not available in the active Plant 3D project.\n");
                }
                return 0;
            }

            // 1. Collect all mismatched flanged connectors (read-only transaction)
            var candidates = new List<ConnectorFixCandidate>();
            int connectorsScanned = 0;

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var connectorIds = new HashSet<ObjectId>();
                var cm = new ConnectionManager();

                if (targetIds != null && targetIds.Count > 0)
                {
                    foreach (ObjectId id in targetIds)
                    {
                        try
                        {
                            DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                            if (obj is Connector)
                            {
                                connectorIds.Add(id);
                            }
                            else if (obj is P3dPart part && !(part is Support))
                            {
                                // Include any connectors attached to the selected flange/valve
                                ConnectionCollection? conns = cm.GetConnections(id);
                                if (conns != null)
                                {
                                    foreach (Connection c in conns)
                                    {
                                        ObjectId otherId = c.ObjectId1 == id ? c.ObjectId2 : c.ObjectId1;
                                        if (!otherId.IsNull && tr.GetObject(otherId, OpenMode.ForRead) is Connector)
                                        {
                                            connectorIds.Add(otherId);
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    var ms = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        try
                        {
                            if (tr.GetObject(id, OpenMode.ForRead) is Connector)
                            {
                                connectorIds.Add(id);
                            }
                        }
                        catch { }
                    }
                }

                foreach (ObjectId connId in connectorIds)
                {
                    if (!(tr.GetObject(connId, OpenMode.ForRead) is Connector conn)) continue;

                    if (!TryGetConnectorPeers(tr, cm, conn, dlm, out var peer1, out var peer2) ||
                        peer1 == null || peer2 == null)
                    {
                        continue;
                    }

                    bool isFlanged = FlangedConnectionValidator.IsFlangedEndType(peer1.PortSpec.EndType) ||
                                     FlangedConnectionValidator.IsFlangedEndType(peer2.PortSpec.EndType);
                    if (!isFlanged) continue;

                    connectorsScanned++;

                    // Only auto-fix fasteners when the two mating flanges themselves agree on Size, Facing, and Pressure Class
                    var matingValidation = FlangedConnectionValidator.ValidateFlangedPortPair(peer1.PortSpec, peer2.PortSpec);
                    if (!matingValidation.IsValid)
                    {
                        ed.WriteMessage($"\n[AP2P3D] Skipping Connector #{conn.Handle}: mating flanges violate flanged rules ({matingValidation.Summary}).");
                        continue;
                    }

                    var subParts = ExtractConnectorSubParts(conn, dlm);
                    if (subParts.Count == 0) continue;

                    PcfBoltHint? matchedPcfBolt = FindClosestPcfBoltHint(pcfBoltHints, conn.Position, maxDistMm: 50.0);

                    var mismatches = new List<string>();
                    bool hasGasket = false;
                    bool hasBoltSet = false;
                    bool isLugSet = false;
                    string existingGasketCode = "";
                    string existingGasketDesc = "";
                    string existingBoltDesc = "";

                    foreach (var sp in subParts)
                    {
                        if (sp.ClassName.Equals("Gasket", StringComparison.OrdinalIgnoreCase))
                        {
                            hasGasket = true;
                            existingGasketCode = sp.ItemCode;
                            existingGasketDesc = sp.LongDesc;
                        }
                        else if (sp.ClassName.Equals("BoltSet", StringComparison.OrdinalIgnoreCase))
                        {
                            hasBoltSet = true;
                            if (sp.IsLugSet) isLugSet = true;
                            existingBoltDesc = sp.LongDesc;
                        }
                        else
                        {
                            continue;
                        }

                        var reasons = ValidateSubPartAgainstFlanges(sp, peer1.PortSpec);
                        if (sp.ClassName.Equals("BoltSet", StringComparison.OrdinalIgnoreCase) && matchedPcfBolt != null)
                        {
                            CheckBoltAgainstPcfHint(sp, matchedPcfBolt, reasons);
                        }
                        if (reasons.Count > 0)
                        {
                            mismatches.Add($"{sp.ClassName} ({string.Join(", ", reasons)})");
                        }
                    }

                    if (hasBoltSet && !hasGasket)
                    {
                        mismatches.Add("Gasket (Missing Gasket sub-part)");
                    }

                    ObjectId existingGasketSymId = TryGetGasketSymbolId(conn, out bool hasVisibleGasketBlock);
                    if (hasGasket && !hasVisibleGasketBlock)
                    {
                        mismatches.Add("Gasket (Missing 3D Gasket symbol)");
                    }

                    if (mismatches.Count == 0) continue;

                    string specName = !string.IsNullOrWhiteSpace(peer1.SpecName) ? peer1.SpecName : peer2.SpecName;
                    string lineTag = !string.IsNullOrWhiteSpace(peer1.LineNumberTag) ? peer1.LineNumberTag : peer2.LineNumberTag;

                    candidates.Add(new ConnectorFixCandidate
                    {
                        OldConnectorId = connId,
                        OldHandle = conn.Handle.ToString(),
                        Position = conn.Position,
                        XAxis = conn.XAxis,
                        ZAxis = conn.ZAxis,
                        Layer = conn.Layer ?? "0",
                        SlopeTolerance = conn.SlopeTolerance,
                        OffsetTolerance = conn.OffsetTolerance,
                        SpecName = specName,
                        LineNumberTag = lineTag,
                        TargetSize = peer1.PortSpec.Size,
                        TargetFacing = FlangedConnectionValidator.NormalizeFacing(peer1.PortSpec.Facing),
                        TargetPressureClass = FlangedConnectionValidator.NormalizePressureClass(peer1.PortSpec.PressureClass),
                        HasGasket = true, // Flanged joint always includes a Gasket
                        HasBoltSet = hasBoltSet || true,
                        OriginalIsLugSet = isLugSet,
                        ExistingGasketSymbolId = existingGasketSymId,
                        ExistingGasketItemCode = existingGasketCode,
                        ExistingGasketLongDesc = existingGasketDesc,
                        ExistingBoltLongDesc = existingBoltDesc,
                        Peer1 = peer1,
                        Peer2 = peer2,
                        PcfBolt = matchedPcfBolt,
                        MismatchDetails = mismatches
                    });
                }

                tr.Commit();
            }

            if (candidates.Count == 0)
            {
                if (!silentIfClean)
                {
                    ed.WriteMessage($"\n[AP2P3D] Checked {connectorsScanned} flanged connector(s). All Gasket and BoltSet sub-parts match their mating flanges.\n");
                }
                return 0;
            }

            SpecManager? specMgr = null;
            ContentManager? contentMgr = null;
            try
            {
                specMgr = SpecManager.GetSpecManager();
                contentMgr = ContentManager.GetContentManager();
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n[AP2P3D] Cannot initialize SpecManager/ContentManager: {ex.Message}\n");
                return 0;
            }

            if (specMgr == null || contentMgr == null)
            {
                ed.WriteMessage("\n[AP2P3D] SpecManager or ContentManager is unavailable.\n");
                return 0;
            }

            ed.WriteMessage($"\n[AP2P3D] Found {candidates.Count} flanged connector(s) with mismatched fasteners. Updating from spec...");

            int fixedCount = 0;
            using (DocumentLock docLock = doc.LockDocument())
            {
                foreach (var cand in candidates)
                {
                    if (ReplaceFlangedConnectorFromSpec(ed, db, dlm, dlm3d, specMgr, contentMgr, cand))
                    {
                        fixedCount++;
                    }
                }
            }

            GC.KeepAlive(specMgr);
            GC.KeepAlive(contentMgr);
            GC.KeepAlive(dlm3d);

            ed.WriteMessage($"\n[AP2P3D] Flanged fastener fix complete: replaced {fixedCount}/{candidates.Count} connector(s).\n");
            return fixedCount;
        }

        private static bool ReplaceFlangedConnectorFromSpec(
            Editor ed,
            Database db,
            DataLinksManager dlm,
            DataLinksManager3d dlm3d,
            SpecManager specMgr,
            ContentManager contentMgr,
            ConnectorFixCandidate cand)
        {
            if (string.IsNullOrWhiteSpace(cand.SpecName))
            {
                ed.WriteMessage($"\n  - Connector #{cand.OldHandle}: skipped (unknown PipingSpec).");
                return false;
            }

            SpecPart? specGasket = null;
            SpecPart? specBoltSet = null;
            PartSizePropertiesCollection? pspColl = null;
            Connector? newConn = null;
            BlockSubPart? gasketSub = null;
            BoltSetSubPart? boltSub = null;
            bool addedToPspCollGasket = false;
            bool addedToPspCollBolt = false;

            try
            {
                specMgr.LoadSpec(cand.SpecName);

                SqliteFastenerMatch? gasketSqlMatch = null;
                SqliteFastenerMatch? boltSqlMatch = null;

                if (cand.HasGasket)
                {
                    specGasket = FindMatchingFastenerSpecPart(
                        specMgr, cand.SpecName, "Gasket",
                        cand.TargetSize, cand.TargetFacing, cand.TargetPressureClass,
                        requireIsLugSet: null, pcfBolt: null,
                        preferredItemCode: cand.ExistingGasketItemCode,
                        preferredDesc: cand.ExistingGasketLongDesc,
                        out gasketSqlMatch);
                    if (specGasket == null)
                    {
                        ed.WriteMessage($"\n  - Connector #{cand.OldHandle}: no matching Gasket in spec '{cand.SpecName}' for Size={cand.TargetSize}, Facing={cand.TargetFacing}, Class={cand.TargetPressureClass}.");
                        return false;
                    }
                }

                if (cand.HasBoltSet)
                {
                    specBoltSet = FindMatchingFastenerSpecPart(
                        specMgr, cand.SpecName, "BoltSet",
                        cand.TargetSize, cand.TargetFacing, cand.TargetPressureClass,
                        requireIsLugSet: cand.OriginalIsLugSet, pcfBolt: cand.PcfBolt,
                        preferredItemCode: cand.PcfBolt?.ItemCode ?? "",
                        preferredDesc: !string.IsNullOrWhiteSpace(cand.PcfBolt?.Description) ? cand.PcfBolt!.Description : cand.ExistingBoltLongDesc,
                        out boltSqlMatch);
                    if (specBoltSet == null)
                    {
                        ed.WriteMessage($"\n  - Connector #{cand.OldHandle}: no matching BoltSet in spec '{cand.SpecName}' for Size={cand.TargetSize}, Facing={cand.TargetFacing}, Class={cand.TargetPressureClass}.");
                        return false;
                    }
                }

                if (specGasket == null && specBoltSet == null)
                {
                    return false;
                }

                // 1. Build replacement Connector entity and its PartSizePropertiesCollection
                newConn = new Connector
                {
                    SlopeTolerance = cand.SlopeTolerance,
                    OffsetTolerance = cand.OffsetTolerance
                };
                pspColl = new PartSizePropertiesCollection();

                string newGasketSummary = "";
                if (specGasket != null)
                {
                    gasketSub = new BlockSubPart();
                    ObjectId symId = ObjectId.Null;
                    try
                    {
                        symId = contentMgr.GetSymbol(specGasket, db);
                    }
                    catch (System.Exception symEx)
                    {
                        ed.WriteMessage($"\n  [Note] ContentManager.GetSymbol for Gasket PnPID={gasketSqlMatch?.PnPID}: {symEx.Message}");
                    }

                    if ((symId == ObjectId.Null || symId.IsNull) &&
                        cand.ExistingGasketSymbolId != ObjectId.Null && !cand.ExistingGasketSymbolId.IsNull)
                    {
                        symId = cand.ExistingGasketSymbolId;
                    }

                    if (symId != ObjectId.Null && !symId.IsNull)
                    {
                        gasketSub.SymbolId = symId;
                    }

                    gasketSub.PartSizeProperties.NominalDiameter = specGasket.NominalDiameter;
                    newConn.AddSubPart(gasketSub);
                    pspColl.Add(specGasket);
                    addedToPspCollGasket = true;

                    newGasketSummary = $"Gasket(PnPID={gasketSqlMatch?.PnPID}, Sym={(symId.IsNull ? "NULL" : symId.Handle.ToString())})";
                }

                string newBoltSummary = "";
                if (specBoltSet != null)
                {
                    boltSub = new BoltSetSubPart();
                    boltSub.PartSizeProperties.NominalDiameter = specBoltSet.NominalDiameter;

                    double boltLen = boltSqlMatch?.LengthMm ?? 0.0;
                    if (boltLen <= 0.0)
                    {
                        string lenStr = ReadPartProp(specBoltSet, "Length");
                        if (!string.IsNullOrEmpty(lenStr))
                        {
                            double.TryParse(lenStr, NumberStyles.Any, CultureInfo.InvariantCulture, out boltLen);
                        }
                    }
                    if (boltLen <= 0.0)
                    {
                        boltLen = specBoltSet.NominalDiameter.Value * 25.4;
                    }
                    boltSub.Length = boltLen;
                    newConn.AddSubPart(boltSub);
                    pspColl.Add(specBoltSet);
                    addedToPspCollBolt = true;

                    string bs = !string.IsNullOrEmpty(boltSqlMatch?.BoltSize) ? boltSqlMatch!.BoltSize : ReadPartProp(specBoltSet, "BoltSize");
                    string qty = !string.IsNullOrEmpty(boltSqlMatch?.NumberInSet) ? boltSqlMatch!.NumberInSet : ReadPartProp(specBoltSet, "NumberInSet");
                    newBoltSummary = $"Class {cand.TargetPressureClass}" +
                                     (!string.IsNullOrEmpty(bs) || !string.IsNullOrEmpty(qty)
                                         ? $" (BoltSize={bs}, Qty={qty}, L={boltLen:F1})"
                                         : "");
                }

                newConn.Position = cand.Position;
                if (cand.XAxis.Length > 1e-4 && cand.ZAxis.Length > 1e-4)
                {
                    newConn.SetOrientation(cand.XAxis, cand.ZAxis);
                }
                try { newConn.Layer = cand.Layer; } catch { }

                // 2a. Disconnect old Connector outside any write transaction
                {
                    var cm = new ConnectionManager();
                    try { cm.Disconnect(cand.Peer1.PartId, cand.OldConnectorId); } catch { }
                    try { cm.Disconnect(cand.Peer2.PartId, cand.OldConnectorId); } catch { }
                }

                // 2b. Erase old Connector if not already auto-erased by Plant 3D disconnect reactor
                if (!cand.OldConnectorId.IsErased)
                {
                    using (Transaction trErase = db.TransactionManager.StartOpenCloseTransaction())
                    {
                        if (trErase.GetObject(cand.OldConnectorId, OpenMode.ForWrite, false) is Connector oldConn && !oldConn.IsErased)
                        {
                            oldConn.Erase(true);
                        }
                        trErase.Commit();
                    }
                }

                // 3. Add replacement Connector via PipingObjectAdder OUTSIDE any AutoCAD StartTransaction()
                //    (PipingObjectAdder manages its own internal transaction; wrapping it in StartTransaction()
                //    corrupts AcDbTransactionManager and crashes Transaction.CheckTopTransaction()).
                ObjectId newConnId = ObjectId.Null;
                using (var adder = new PipingObjectAdder(dlm3d, db))
                {
                    int newPnpId = adder.Add("Flanged", pspColl, newConn);
                    GC.KeepAlive(specGasket);
                    GC.KeepAlive(specBoltSet);
                    GC.KeepAlive(gasketSub);
                    GC.KeepAlive(boltSub);
                    GC.KeepAlive(pspColl);
                    GC.KeepAlive(newConn);
                    GC.KeepAlive(dlm3d);
                    if (newPnpId > 0)
                    {
                        newConnId = newConn.ObjectId;
                    }
                }

                if (newConnId.IsNull)
                {
                    ed.WriteMessage($"\n  - Connector #{cand.OldHandle}: failed to append replacement Connector.");
                    return false;
                }

                // 4. Reconnect replacement Connector ports AFTER PipingObjectAdder is disposed
                //    (open parts ForRead during ConnectionManager.Connect to avoid write-lock conflicts)
                using (Transaction trConn = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var cm = new ConnectionManager();
                    var p1 = trConn.GetObject(cand.Peer1.PartId, OpenMode.ForRead) as P3dPart;
                    var p2 = trConn.GetObject(cand.Peer2.PartId, OpenMode.ForRead) as P3dPart;
                    var nc = trConn.GetObject(newConnId, OpenMode.ForRead) as Connector;

                    if (p1 != null && p2 != null && nc != null)
                    {
                        PortCollection p1Ports = p1.GetPorts(PortType.Static);
                        PortCollection p2Ports = p2.GetPorts(PortType.Static);
                        PortCollection ncPorts = nc.GetPorts(PortType.Static);

                        P3dPort? port1 = FindPortByName(p1Ports, cand.Peer1.PartPortName);
                        P3dPort? port2 = FindPortByName(p2Ports, cand.Peer2.PartPortName);

                        if (port1 != null && port2 != null && ncPorts != null && ncPorts.Count >= 2)
                        {
                            P3dPort ncPortA = ncPorts[0];
                            P3dPort ncPortB = ncPorts[1];
                            double directDist = ncPortA.Position.DistanceTo(port1.Position) + ncPortB.Position.DistanceTo(port2.Position);
                            double swappedDist = ncPortB.Position.DistanceTo(port1.Position) + ncPortA.Position.DistanceTo(port2.Position);

                            P3dPort ncForPeer1 = directDist <= swappedDist ? ncPortA : ncPortB;
                            P3dPort ncForPeer2 = directDist <= swappedDist ? ncPortB : ncPortA;

                            cm.Connect(
                                new Pair { ObjectId = p1.ObjectId, Port = port1 },
                                new Pair { ObjectId = nc.ObjectId, Port = ncForPeer1 });
                            cm.Connect(
                                new Pair { ObjectId = p2.ObjectId, Port = port2 },
                                new Pair { ObjectId = nc.ObjectId, Port = ncForPeer2 });

                            GC.KeepAlive(port1);
                            GC.KeepAlive(port2);
                            GC.KeepAlive(ncForPeer1);
                            GC.KeepAlive(ncForPeer2);
                        }
                    }

                    trConn.Commit();
                }

                // 5. Restore LineNumberTag and Layer on the new Connector
                if (!string.IsNullOrWhiteSpace(cand.LineNumberTag))
                {
                    try
                    {
                        dlm.SetProperties(
                            newConnId,
                            new StringCollection { "LineNumberTag" },
                            new StringCollection { cand.LineNumberTag });
                    }
                    catch { }
                }

                try
                {
                    using (Transaction trLayer = db.TransactionManager.StartOpenCloseTransaction())
                    {
                        if (trLayer.GetObject(newConnId, OpenMode.ForWrite) is Entity ent)
                        {
                            ent.Layer = cand.Layer;
                        }
                        trLayer.Commit();
                    }
                }
                catch { }

                ed.WriteMessage(
                    $"\n  [FIXED] Connector #{cand.OldHandle} -> #{newConnId.Handle} at ({cand.Position.X:F1}, {cand.Position.Y:F1}, {cand.Position.Z:F1}): " +
                    $"{string.Join("; ", cand.MismatchDetails)}  =>  Replaced with spec '{cand.SpecName}' {cand.TargetSize} {cand.TargetFacing} {newGasketSummary} + BoltSet {newBoltSummary}");
                return true;
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n  - Error fixing Connector #{cand.OldHandle}: {ex.Message}");
                return false;
            }
            finally
            {
                GC.KeepAlive(specGasket);
                GC.KeepAlive(specBoltSet);
                GC.KeepAlive(gasketSub);
                GC.KeepAlive(boltSub);
                GC.KeepAlive(pspColl);
                GC.KeepAlive(newConn);
                if (!addedToPspCollGasket) specGasket?.Dispose();
                if (!addedToPspCollBolt) specBoltSet?.Dispose();
            }
        }

        private class SqliteFastenerMatch
        {
            public int PnPID { get; set; }
            public string BoltSize { get; set; } = string.Empty;
            public string NumberInSet { get; set; } = string.Empty;
            public double LengthMm { get; set; }
            public string ItemCode { get; set; } = string.Empty;
            public string LongDesc { get; set; } = string.Empty;
        }

        private static SpecPart? FindMatchingFastenerSpecPart(
            SpecManager specMgr,
            string specName,
            string partType,
            string targetSize,
            string targetFacing,
            string targetPressureClass,
            bool? requireIsLugSet,
            PcfBoltHint? pcfBolt,
            string preferredItemCode,
            string preferredDesc,
            out SqliteFastenerMatch? sqlMatch)
        {
            sqlMatch = null;

            // 1. Primary path: query the spec's .pspc SQLite database directly so we have access to ALL columns
            //    (EngineeringItems.Facing, PressureClass, NominalDiameter, NominalUnit, ItemCode, PartSizeLongDesc
            //    + BoltSet.BoltSize, Length, NumberInSet, IsLugSet) and match exact SpecPart by sp.PartId == PnPID.
            string? pspcPath = FindSpecPspcPath(specName);
            if (!string.IsNullOrEmpty(pspcPath) && File.Exists(pspcPath))
            {
                sqlMatch = FindBestFastenerInSqlite(
                    pspcPath!, partType, targetSize, targetFacing, targetPressureClass,
                    requireIsLugSet, pcfBolt, preferredItemCode, preferredDesc);

                if (sqlMatch != null && sqlMatch.PnPID > 0)
                {
                    using (SpecPartReader? reader = specMgr.SelectParts(specName, partType))
                    {
                        if (reader != null)
                        {
                            while (reader.Next())
                            {
                                SpecPart? sp = reader.Current;
                                if (sp == null) continue;
                                if (sp.PartId == sqlMatch.PnPID)
                                {
                                    return sp;
                                }
                                sp.Dispose();
                            }
                        }
                    }
                }
            }

            // 2. Fallback path: use SpecManager.SelectParts with explicit SQL filter criteria (Facing & PressureClass)
            var propNames = new StringCollection();
            var propValues = new StringCollection();
            if (!string.IsNullOrWhiteSpace(targetFacing))
            {
                propNames.Add("Facing");
                propValues.Add(targetFacing);
            }
            if (!string.IsNullOrWhiteSpace(targetPressureClass))
            {
                propNames.Add("PressureClass");
                propValues.Add(targetPressureClass);
            }

            SpecPart? bestMatch = null;
            using (SpecPartReader? reader = propNames.Count > 0
                ? specMgr.SelectParts(specName, partType, propNames, propValues)
                : specMgr.SelectParts(specName, partType))
            {
                if (reader == null) return null;

                while (reader.Next())
                {
                    SpecPart? sp = reader.Current;
                    if (sp == null) continue;

                    bool keep = false;
                    try
                    {
                        string spSize = FormatNominalDiameter(sp.NominalDiameter);
                        if (FlangedConnectionValidator.AreSizesEqual(spSize, targetSize))
                        {
                            bestMatch?.Dispose();
                            bestMatch = sp;
                            keep = true;
                            break;
                        }
                    }
                    catch { }

                    if (!keep)
                    {
                        sp.Dispose();
                    }
                }
            }

            return bestMatch;
        }

        private static string? FindSpecPspcPath(string specName)
        {
            if (string.IsNullOrWhiteSpace(specName)) return null;
            string cleanName = Path.GetFileNameWithoutExtension(specName.Trim());
            var candidates = new List<string>();

            try
            {
                if (PlantApplication.CurrentProject != null)
                {
                    string projFolder = PlantApplication.CurrentProject.ProjectFolderPath ?? "";
                    if (!string.IsNullOrEmpty(projFolder))
                    {
                        candidates.Add(Path.Combine(projFolder, "Spec Sheets", cleanName + ".pspc"));
                    }

                    if (PlantApplication.CurrentProject.ProjectParts["Piping"] is PipingProject pp)
                    {
                        try
                        {
                            var specFiles = pp.SpecFileNames;
                            if (specFiles != null)
                            {
                                foreach (string fn in specFiles)
                                {
                                    if (string.IsNullOrWhiteSpace(fn)) continue;
                                    string fnBase = Path.GetFileNameWithoutExtension(fn);
                                    if (string.Equals(fnBase, cleanName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        string asPspc = Path.ChangeExtension(fn, ".pspc");
                                        if (!string.IsNullOrEmpty(asPspc)) candidates.Add(asPspc);
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            foreach (string path in candidates)
            {
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private static SqliteFastenerMatch? FindBestFastenerInSqlite(
            string pspcPath,
            string partType,
            string targetSize,
            string targetFacing,
            string targetPressureClass,
            bool? requireIsLugSet,
            PcfBoltHint? pcfBolt,
            string preferredItemCode,
            string preferredDesc)
        {
            SqliteFastenerMatch? best = null;
            double bestScore = double.NegativeInfinity;

            try
            {
                string connStr = $"Data Source={pspcPath};Version=3;Read Only=True;";
                using (var conn = new SQLiteConnection(connStr))
                {
                    conn.Open();

                    bool isBolt = partType.Equals("BoltSet", StringComparison.OrdinalIgnoreCase);
                    string sql = isBolt
                        ? @"SELECT e.PnPID, e.NominalDiameter, e.NominalUnit, e.Facing, e.PressureClass,
                                   e.ItemCode, e.PartSizeLongDesc, e.PartFamilyLongDesc,
                                   b.BoltSize, b.NumberInSet, b.Length, b.IsLugSet
                            FROM EngineeringItems e
                            JOIN PnPBase p ON p.PnPID = e.PnPID
                            LEFT JOIN BoltSet b ON b.PnPID = e.PnPID
                            WHERE p.PnPClassName = 'BoltSet'"
                        : @"SELECT e.PnPID, e.NominalDiameter, e.NominalUnit, e.Facing, e.PressureClass,
                                   e.ItemCode, e.PartSizeLongDesc, e.PartFamilyLongDesc,
                                   '' AS BoltSize, '' AS NumberInSet, 0.0 AS Length, 0 AS IsLugSet
                            FROM EngineeringItems e
                            JOIN PnPBase p ON p.PnPID = e.PnPID
                            WHERE p.PnPClassName = 'Gasket'";

                    using (var cmd = new SQLiteCommand(sql, conn))
                    using (var rdr = cmd.ExecuteReader())
                    {
                        while (rdr.Read())
                        {
                            int pnpId = rdr.IsDBNull(0) ? 0 : Convert.ToInt32(rdr.GetValue(0));
                            if (pnpId <= 0) continue;

                            string ndVal = rdr.IsDBNull(1) ? "" : Convert.ToString(rdr.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                            string ndUnit = rdr.IsDBNull(2) ? "" : Convert.ToString(rdr.GetValue(2), CultureInfo.InvariantCulture) ?? "";
                            string rowSize = string.IsNullOrWhiteSpace(ndUnit) ? ndVal : $"{ndVal} {ndUnit}";

                            if (!FlangedConnectionValidator.AreSizesEqual(rowSize, targetSize))
                            {
                                continue;
                            }

                            string rowFacing = FlangedConnectionValidator.NormalizeFacing(
                                rdr.IsDBNull(3) ? "" : Convert.ToString(rdr.GetValue(3), CultureInfo.InvariantCulture));
                            if (!string.IsNullOrEmpty(targetFacing) &&
                                !string.IsNullOrEmpty(rowFacing) &&
                                !string.Equals(rowFacing, targetFacing, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string rowClass = FlangedConnectionValidator.NormalizePressureClass(
                                rdr.IsDBNull(4) ? "" : Convert.ToString(rdr.GetValue(4), CultureInfo.InvariantCulture));
                            if (!string.IsNullOrEmpty(targetPressureClass) &&
                                !string.Equals(rowClass, targetPressureClass, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string itemCode = rdr.IsDBNull(5) ? "" : (Convert.ToString(rdr.GetValue(5), CultureInfo.InvariantCulture) ?? "").Trim();
                            string longDesc = rdr.IsDBNull(6) ? "" : (Convert.ToString(rdr.GetValue(6), CultureInfo.InvariantCulture) ?? "").Trim();
                            string famDesc = rdr.IsDBNull(7) ? "" : (Convert.ToString(rdr.GetValue(7), CultureInfo.InvariantCulture) ?? "").Trim();
                            string boltSize = rdr.IsDBNull(8) ? "" : (Convert.ToString(rdr.GetValue(8), CultureInfo.InvariantCulture) ?? "").Trim();
                            string numInSet = rdr.IsDBNull(9) ? "" : (Convert.ToString(rdr.GetValue(9), CultureInfo.InvariantCulture) ?? "").Trim();
                            double boltLenMm = 0.0;
                            if (!rdr.IsDBNull(10))
                            {
                                double.TryParse(Convert.ToString(rdr.GetValue(10), CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out boltLenMm);
                            }
                            bool isLug = false;
                            if (!rdr.IsDBNull(11))
                            {
                                string ls = (Convert.ToString(rdr.GetValue(11), CultureInfo.InvariantCulture) ?? "").Trim();
                                isLug = ls == "1" || ls.Equals("True", StringComparison.OrdinalIgnoreCase);
                            }

                            if (requireIsLugSet.HasValue && isLug != requireIsLugSet.Value)
                            {
                                continue;
                            }

                            double score = 1000.0;
                            if (!string.IsNullOrEmpty(targetFacing) && string.Equals(rowFacing, targetFacing, StringComparison.OrdinalIgnoreCase))
                            {
                                score += 200.0;
                            }
                            if (longDesc.IndexOf("OFF SPEC", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                score -= 500.0;
                            }

                            if (!string.IsNullOrWhiteSpace(preferredItemCode) &&
                                string.Equals(itemCode, preferredItemCode, StringComparison.OrdinalIgnoreCase))
                            {
                                score += 120.0;
                            }

                            if (!string.IsNullOrWhiteSpace(preferredDesc))
                            {
                                if (string.Equals(longDesc, preferredDesc, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(famDesc, preferredDesc, StringComparison.OrdinalIgnoreCase))
                                {
                                    score += 180.0;
                                }
                                else if (!string.IsNullOrEmpty(longDesc) &&
                                         (longDesc.IndexOf(preferredDesc, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          preferredDesc.IndexOf(longDesc, StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    score += 80.0;
                                }
                            }

                            if (isBolt && pcfBolt != null)
                            {
                                // 1. Bolt Diameter match (mm)
                                if (pcfBolt.BoltDiaMm > 0 && TryParseBoltDimensionMm(boltSize, out double spDiaMm))
                                {
                                    double diaDiff = Math.Abs(spDiaMm - pcfBolt.BoltDiaMm);
                                    if (diaDiff <= 0.6) score += 500.0;
                                    else score -= diaDiff * 20.0;
                                }

                                // 2. Bolt Length closeness (mm)
                                if (pcfBolt.BoltLengthMm > 0 && boltLenMm > 0)
                                {
                                    double lenDiff = Math.Abs(boltLenMm - pcfBolt.BoltLengthMm);
                                    if (lenDiff <= 1.0) score += 300.0;
                                    else if (lenDiff <= 10.0) score += 200.0 - (lenDiff * 10.0);
                                    else score -= lenDiff * 2.0;
                                }

                                // 3. Bolt Quantity match
                                if (pcfBolt.BoltQuantity > 0 &&
                                    int.TryParse(numInSet, NumberStyles.Any, CultureInfo.InvariantCulture, out int spQty))
                                {
                                    if (spQty == pcfBolt.BoltQuantity) score += 250.0;
                                    else score -= Math.Abs(spQty - pcfBolt.BoltQuantity) * 30.0;
                                }
                            }

                            if (score > bestScore)
                            {
                                bestScore = score;
                                best = new SqliteFastenerMatch
                                {
                                    PnPID = pnpId,
                                    BoltSize = boltSize,
                                    NumberInSet = numInSet,
                                    LengthMm = boltLenMm,
                                    ItemCode = itemCode,
                                    LongDesc = longDesc
                                };
                            }
                        }
                    }
                }
            }
            catch { }

            return best;
        }

        private static void CheckBoltAgainstPcfHint(
            ConnectorSubPartInfo boltSub,
            PcfBoltHint pcfBolt,
            List<string> reasons)
        {
            if (pcfBolt.BoltDiaMm > 0 && TryParseBoltDimensionMm(boltSub.BoltSize, out double curDiaMm))
            {
                if (Math.Abs(curDiaMm - pcfBolt.BoltDiaMm) > 0.6)
                {
                    reasons.Add($"BoltDia mismatch (PCF={pcfBolt.BoltDiaMm:F3}mm, Model={curDiaMm:F3}mm)");
                }
            }

            if (pcfBolt.BoltQuantity > 0 &&
                int.TryParse(boltSub.NumberInSet, NumberStyles.Any, CultureInfo.InvariantCulture, out int curQty) &&
                curQty != pcfBolt.BoltQuantity)
            {
                reasons.Add($"BoltQty mismatch (PCF={pcfBolt.BoltQuantity}, Model={curQty})");
            }

            if (pcfBolt.BoltLengthMm > 0 && TryParseBoltDimensionMm(boltSub.BoltLength, out double curLenMm))
            {
                if (Math.Abs(curLenMm - pcfBolt.BoltLengthMm) > 15.0)
                {
                    reasons.Add($"BoltLength mismatch (PCF={pcfBolt.BoltLengthMm:F1}mm, Model={curLenMm:F1}mm)");
                }
            }
        }

        private static bool TryParseBoltDimensionMm(string? raw, out double mm)
        {
            mm = 0.0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw!.Trim();
            if (FlangedConnectionValidator.TryParseNominalSize(s, out double val, out string unit))
            {
                if (unit == "IN")
                {
                    mm = val * 25.4;
                    return true;
                }
                mm = val;
                return true;
            }
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out mm);
        }

        private static List<PcfBoltHint> LoadPcfBoltHints(IEnumerable<string>? pcfPaths)
        {
            var hints = new List<PcfBoltHint>();
            var files = new List<string>();

            if (pcfPaths != null)
            {
                foreach (string p in pcfPaths)
                {
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) files.Add(p);
                }
            }
            else
            {
                string last = PluginCommands.LastPcfPath;
                if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
                {
                    files.Add(last);
                }
            }

            foreach (string file in files)
            {
                try
                {
                    hints.AddRange(ParsePcfBolts(file));
                }
                catch { }
            }

            return hints;
        }

        public static List<PcfBoltHint> ParsePcfBolts(string pcfPath)
        {
            var bolts = new List<PcfBoltHint>();
            if (!File.Exists(pcfPath)) return bolts;

            bool boltDiaInch = false;
            bool boltLenInch = false;
            var materialDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string[] lines = File.ReadAllLines(pcfPath);
            bool inBolt = false;
            bool inMaterials = false;
            string currentMatCode = "";
            PcfBoltHint? currentBolt = null;

            void FlushBolt()
            {
                if (currentBolt != null)
                {
                    bolts.Add(currentBolt);
                    currentBolt = null;
                }
            }

            foreach (string rawLine in lines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                bool isIndented = char.IsWhiteSpace(rawLine[0]);
                string trimmed = rawLine.Trim();

                if (!isIndented)
                {
                    FlushBolt();
                    inBolt = false;

                    if (trimmed.StartsWith("UNITS-BOLT-DIA", StringComparison.OrdinalIgnoreCase))
                    {
                        boltDiaInch = trimmed.IndexOf("INCH", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    else if (trimmed.StartsWith("UNITS-BOLT-LENGTH", StringComparison.OrdinalIgnoreCase))
                    {
                        boltLenInch = trimmed.IndexOf("INCH", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    else if (trimmed.Equals("MATERIALS", StringComparison.OrdinalIgnoreCase))
                    {
                        inMaterials = true;
                        currentMatCode = "";
                    }
                    else if (inMaterials && trimmed.StartsWith("ITEM-CODE", StringComparison.OrdinalIgnoreCase))
                    {
                        currentMatCode = trimmed.Substring("ITEM-CODE".Length).Trim();
                    }
                    else if (trimmed.Equals("BOLT", StringComparison.OrdinalIgnoreCase))
                    {
                        inMaterials = false;
                        inBolt = true;
                        currentBolt = new PcfBoltHint();
                    }
                    else if (!inMaterials)
                    {
                        inBolt = false;
                    }
                }
                else if (inMaterials && !string.IsNullOrEmpty(currentMatCode))
                {
                    if (trimmed.StartsWith("DESCRIPTION", StringComparison.OrdinalIgnoreCase))
                    {
                        materialDescriptions[currentMatCode] = trimmed.Substring("DESCRIPTION".Length).Trim();
                    }
                }
                else if (inBolt && currentBolt != null)
                {
                    if (trimmed.StartsWith("CO-ORDS", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] toks = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (toks.Length >= 4 &&
                            double.TryParse(toks[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double x) &&
                            double.TryParse(toks[2], NumberStyles.Any, CultureInfo.InvariantCulture, out double y) &&
                            double.TryParse(toks[3], NumberStyles.Any, CultureInfo.InvariantCulture, out double z))
                        {
                            currentBolt.Coords = new Point3d(x, y, z);
                        }
                    }
                    else if (trimmed.StartsWith("BOLT-DIA", StringComparison.OrdinalIgnoreCase))
                    {
                        string valStr = trimmed.Substring("BOLT-DIA".Length).Trim();
                        if (double.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double d))
                        {
                            currentBolt.BoltDiaMm = boltDiaInch ? d * 25.4 : d;
                        }
                    }
                    else if (trimmed.StartsWith("BOLT-LENGTH", StringComparison.OrdinalIgnoreCase))
                    {
                        string valStr = trimmed.Substring("BOLT-LENGTH".Length).Trim();
                        if (double.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double l))
                        {
                            currentBolt.BoltLengthMm = boltLenInch ? l * 25.4 : l;
                        }
                    }
                    else if (trimmed.StartsWith("BOLT-QUANTITY", StringComparison.OrdinalIgnoreCase))
                    {
                        string valStr = trimmed.Substring("BOLT-QUANTITY".Length).Trim();
                        if (int.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out int q))
                        {
                            currentBolt.BoltQuantity = q;
                        }
                    }
                    else if (trimmed.StartsWith("BOLT-ITEM-CODE", StringComparison.OrdinalIgnoreCase))
                    {
                        currentBolt.ItemCode = trimmed.Substring("BOLT-ITEM-CODE".Length).Trim();
                    }
                }
            }
            FlushBolt();

            foreach (var b in bolts)
            {
                if (!string.IsNullOrEmpty(b.ItemCode) &&
                    materialDescriptions.TryGetValue(b.ItemCode, out string? desc) &&
                    !string.IsNullOrEmpty(desc))
                {
                    b.Description = desc;
                }
            }

            return bolts;
        }

        private static PcfBoltHint? FindClosestPcfBoltHint(List<PcfBoltHint> hints, Point3d pos, double maxDistMm)
        {
            PcfBoltHint? best = null;
            double bestDist = double.MaxValue;
            foreach (var h in hints)
            {
                double d = h.Coords.DistanceTo(pos);
                if (d <= maxDistMm && d < bestDist)
                {
                    bestDist = d;
                    best = h;
                }
            }
            return best;
        }

        private static List<string> AuditFlangedConnectorSubParts(
            Connector conn,
            FlangedPortSpec flangeA,
            FlangedPortSpec flangeB,
            DataLinksManager? dlm)
        {
            var messages = new List<string>();
            var matingRes = FlangedConnectionValidator.ValidateFlangedPortPair(flangeA, flangeB);
            if (!matingRes.IsValid)
            {
                // Mating flanges themselves are already flagged as invalid
                return messages;
            }

            var subParts = ExtractConnectorSubParts(conn, dlm);
            bool hasGasket = false;
            bool hasBoltSet = false;
            foreach (var sp in subParts)
            {
                if (sp.ClassName.Equals("Gasket", StringComparison.OrdinalIgnoreCase)) hasGasket = true;
                else if (sp.ClassName.Equals("BoltSet", StringComparison.OrdinalIgnoreCase)) hasBoltSet = true;
                else continue;

                var reasons = ValidateSubPartAgainstFlanges(sp, flangeA);
                if (reasons.Count > 0)
                {
                    string extra = sp.ClassName.Equals("BoltSet", StringComparison.OrdinalIgnoreCase) &&
                                   (!string.IsNullOrEmpty(sp.BoltSize) || !string.IsNullOrEmpty(sp.NumberInSet))
                        ? $" [BoltSize={sp.BoltSize}, Qty={sp.NumberInSet}]"
                        : "";
                    string loc = $"({conn.Position.X:F1}, {conn.Position.Y:F1}, {conn.Position.Z:F1})";
                    messages.Add(
                        $"[CONNECTOR FASTENER MISMATCH] Connector #{conn.Handle} {sp.ClassName}{extra} between " +
                        $"{flangeA.ComponentLabel} and {flangeB.ComponentLabel} at {loc} -> {string.Join("; ", reasons)}");
                }
            }

            TryGetGasketSymbolId(conn, out bool hasVisibleGasketBlock);
            if ((hasBoltSet && !hasGasket) || (hasGasket && !hasVisibleGasketBlock))
            {
                string loc = $"({conn.Position.X:F1}, {conn.Position.Y:F1}, {conn.Position.Z:F1})";
                string why = !hasGasket ? "Missing Gasket sub-part" : "Missing 3D Gasket symbol (SymbolId is null)";
                messages.Add(
                    $"[CONNECTOR FASTENER MISMATCH] Connector #{conn.Handle} Gasket between " +
                    $"{flangeA.ComponentLabel} and {flangeB.ComponentLabel} at {loc} -> {why}");
            }

            return messages;
        }

        private static ObjectId TryGetGasketSymbolId(Connector conn, out bool hasValidSymbol)
        {
            hasValidSymbol = false;
            try
            {
                SubPartCollection? subs = conn.AllSubParts;
                if (subs == null) return ObjectId.Null;

                foreach (SubPart sub in subs)
                {
                    if (sub is BlockSubPart bsp)
                    {
                        ObjectId sid = bsp.SymbolId;
                        if (sid != ObjectId.Null && !sid.IsNull)
                        {
                            hasValidSymbol = true;
                            return sid;
                        }
                    }
                }
            }
            catch { }
            return ObjectId.Null;
        }

        private static List<string> ValidateSubPartAgainstFlanges(ConnectorSubPartInfo subPart, FlangedPortSpec targetFlange)
        {
            var reasons = new List<string>();

            if (!string.IsNullOrWhiteSpace(targetFlange.Size))
            {
                if (string.IsNullOrWhiteSpace(subPart.Size))
                {
                    reasons.Add($"Missing Size (Flange={targetFlange.Size}, {subPart.ClassName}=<empty>)");
                }
                else if (!FlangedConnectionValidator.AreSizesEqual(subPart.Size, targetFlange.Size))
                {
                    reasons.Add($"Size mismatch (Flange={targetFlange.Size}, {subPart.ClassName}={subPart.Size})");
                }
            }

            string targetFace = FlangedConnectionValidator.NormalizeFacing(targetFlange.Facing);
            string subFace = FlangedConnectionValidator.NormalizeFacing(subPart.Facing);
            if (!string.IsNullOrEmpty(targetFace))
            {
                if (string.IsNullOrEmpty(subFace))
                {
                    reasons.Add($"Missing Facing (Flange={targetFace}, {subPart.ClassName}=<empty>)");
                }
                else if (!string.Equals(subFace, targetFace, StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add($"Facing mismatch (Flange={targetFace}, {subPart.ClassName}={subFace})");
                }
            }

            string targetClass = FlangedConnectionValidator.NormalizePressureClass(targetFlange.PressureClass);
            string subClass = FlangedConnectionValidator.NormalizePressureClass(subPart.PressureClass);
            if (!string.IsNullOrEmpty(targetClass))
            {
                if (string.IsNullOrEmpty(subClass))
                {
                    reasons.Add($"Missing Pressure Class (Flange={targetClass}, {subPart.ClassName}=<empty>)");
                }
                else if (!string.Equals(subClass, targetClass, StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add($"Pressure Class mismatch (Flange={targetClass}, {subPart.ClassName}={subClass})");
                }
            }

            return reasons;
        }

        private static List<ConnectorSubPartInfo> ExtractConnectorSubParts(Connector conn, DataLinksManager? dlm)
        {
            var list = new List<ConnectorSubPartInfo>();
            if (dlm == null) return list;

            // Read sub-parts safely from Piping.dcf sub-index rows (1 = Gasket, 2 = BoltSet, etc.)
            // using GetAllProperties(rowId, true) + GetObjectClassname(rowId) so missing columns never throw.
            for (int subIdx = 1; subIdx <= 6; subIdx++)
            {
                int rowId = -1;
                try
                {
                    PpObjectId ppSubId = dlm.MakeAcPpObjectId(conn.ObjectId, subIdx);
                    rowId = dlm.FindAcPpRowId(ppSubId);
                }
                catch { rowId = -1; }

                if (rowId <= 0)
                {
                    if (subIdx > 2) break;
                    continue;
                }

                var props = GetAllPropertiesDict(dlm, rowId);
                string clsName = "";
                try { clsName = dlm.GetObjectClassname(rowId) ?? ""; } catch { }
                if (string.IsNullOrWhiteSpace(clsName))
                {
                    clsName = GetProp(props, "PnPClassName", "Class");
                }
                if (string.IsNullOrWhiteSpace(clsName))
                {
                    string sd = GetProp(props, "ShortDescription").ToUpperInvariant();
                    if (sd.Contains("BOLT")) clsName = "BoltSet";
                    else if (sd.Contains("GASKET")) clsName = "Gasket";
                }

                if (string.IsNullOrWhiteSpace(clsName)) continue;

                string lug = GetProp(props, "IsLugSet");
                var info = new ConnectorSubPartInfo
                {
                    SubIndex = subIdx,
                    RowId = rowId,
                    ClassName = clsName.Trim(),
                    Spec = GetProp(props, "Spec"),
                    Size = GetProp(props, "NominalDiameter"),
                    Facing = GetProp(props, "Facing"),
                    PressureClass = GetProp(props, "PressureClass", "PressureRating"),
                    BoltSize = GetProp(props, "BoltSize"),
                    BoltLength = GetProp(props, "Length", "BoltLength"),
                    NumberInSet = GetProp(props, "NumberInSet"),
                    IsLugSet = lug == "1" || lug.Equals("True", StringComparison.OrdinalIgnoreCase),
                    ItemCode = GetProp(props, "ItemCode"),
                    LongDesc = GetProp(props, "PartSizeLongDesc", "ShortDescription")
                };

                list.Add(info);
            }

            return list;
        }

        private static Dictionary<string, string> GetAllPropertiesDict(DataLinksManager dlm, int rowId)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var all = dlm.GetAllProperties(rowId, true);
                if (all != null)
                {
                    foreach (var kvp in all)
                    {
                        if (!string.IsNullOrEmpty(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                        {
                            dict[kvp.Key] = kvp.Value.Trim();
                        }
                    }
                }
            }
            catch { }
            return dict;
        }

        private static Dictionary<string, string> GetAllPropertiesDict(DataLinksManager dlm, ObjectId objId)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var all = dlm.GetAllProperties(objId, true);
                if (all != null)
                {
                    foreach (var kvp in all)
                    {
                        if (!string.IsNullOrEmpty(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                        {
                            dict[kvp.Key] = kvp.Value.Trim();
                        }
                    }
                }
            }
            catch { }
            return dict;
        }

        private static string GetProp(Dictionary<string, string> props, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (props.TryGetValue(k, out string? v) && !string.IsNullOrWhiteSpace(v))
                {
                    return v.Trim();
                }
            }
            return string.Empty;
        }

        private static bool TryGetConnectorPeers(
            Transaction tr,
            ConnectionManager cm,
            Connector conn,
            DataLinksManager? dlm,
            out ConnectorPeerSnapshot? peer1,
            out ConnectorPeerSnapshot? peer2)
        {
            peer1 = null;
            peer2 = null;

            var peers = new List<ConnectorPeerSnapshot>();
            try
            {
                ConnectionCollection? conns = cm.GetConnections(conn.ObjectId);
                if (conns == null) return false;

                foreach (Connection c in conns)
                {
                    ObjectId otherId;
                    P3dPort? otherPort;
                    P3dPort? connPort;

                    if (c.ObjectId1 == conn.ObjectId)
                    {
                        otherId = c.ObjectId2;
                        otherPort = c.Port2;
                        connPort = c.Port1;
                    }
                    else if (c.ObjectId2 == conn.ObjectId)
                    {
                        otherId = c.ObjectId1;
                        otherPort = c.Port1;
                        connPort = c.Port2;
                    }
                    else
                    {
                        continue;
                    }

                    if (otherId.IsNull || otherPort == null || connPort == null) continue;
                    if (!(tr.GetObject(otherId, OpenMode.ForRead) is P3dPart otherPart) || otherPart is Connector)
                    {
                        continue;
                    }

                    var portSpec = ExtractPlant3DPortSpec(otherPart, otherPort, dlm);
                    string specName = "";
                    string lineTag = "";
                    try { specName = otherPart.PartSizeProperties?.Spec ?? ""; } catch { }
                    if (dlm != null)
                    {
                        var peerProps = GetAllPropertiesDict(dlm, otherId);
                        if (string.IsNullOrWhiteSpace(specName)) specName = GetProp(peerProps, "Spec");
                        lineTag = GetProp(peerProps, "LineNumberTag");
                    }

                    peers.Add(new ConnectorPeerSnapshot
                    {
                        PartId = otherId,
                        PartPortName = otherPort.Name ?? "",
                        PartPortPos = otherPort.Position,
                        ConnPortName = connPort.Name ?? "",
                        ConnPortPos = connPort.Position,
                        PortSpec = portSpec,
                        SpecName = specName,
                        LineNumberTag = lineTag
                    });
                }
            }
            catch { }

            if (peers.Count < 2) return false;
            peer1 = peers[0];
            peer2 = peers[1];
            return true;
        }

        [CommandMethod("AP2P3D_CONNECTFLANGES")]
        public void ConnectFlangesCommand()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            var peo1 = new PromptEntityOptions("\nSelect first flanged Plant 3D component: ");
            peo1.SetRejectMessage("\nEntity must be a Plant 3D piping Part.");
            peo1.AddAllowedClass(typeof(P3dPart), false);
            var per1 = ed.GetEntity(peo1);
            if (per1.Status != PromptStatus.OK) return;

            var peo2 = new PromptEntityOptions("\nSelect second flanged Plant 3D component: ");
            peo2.SetRejectMessage("\nEntity must be a Plant 3D piping Part.");
            peo2.AddAllowedClass(typeof(P3dPart), false);
            var per2 = ed.GetEntity(peo2);
            if (per2.Status != PromptStatus.OK) return;

            if (per1.ObjectId == per2.ObjectId)
            {
                ed.WriteMessage("\n[AP2P3D] Please select two different components.\n");
                return;
            }

            DataLinksManager? pipingDlm = GetPipingDataLinksManager();

            using (DocumentLock docLock = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                if (!(tr.GetObject(per1.ObjectId, OpenMode.ForRead) is P3dPart partA) ||
                    !(tr.GetObject(per2.ObjectId, OpenMode.ForRead) is P3dPart partB))
                {
                    ed.WriteMessage("\n[AP2P3D] Both selected entities must be Plant 3D parts.\n");
                    return;
                }

                if (!TryFindClosestFlangedPortPair(partA, partB, pipingDlm, out P3dPort? portA, out P3dPort? portB) ||
                    portA == null || portB == null)
                {
                    ed.WriteMessage("\n[AP2P3D] No mating flanged ports found on the selected components.\n");
                    return;
                }

                var cm = new ConnectionManager();
                if (TryConnectPartsValidated(cm, partA, portA, partB, portB, pipingDlm, out string message))
                {
                    tr.Commit();
                    ed.WriteMessage($"\n[AP2P3D] {message}\n");
                }
                else
                {
                    tr.Abort();
                    ed.WriteMessage($"\n[AP2P3D] {message}\n");
                }
            }
        }

        /// <summary>
        /// Validates whether two Plant 3D ports satisfy the flanged connection rules:
        /// Same Size (Nominal Diameter), Same Facing, Same Pressure Class.
        /// </summary>
        public static bool CanConnectPlant3DFlangedPorts(
            P3dPart partA,
            P3dPort portA,
            P3dPart partB,
            P3dPort portB,
            DataLinksManager? dlm,
            out FlangedPortValidationResult validation)
        {
            var specA = ExtractPlant3DPortSpec(partA, portA, dlm);
            var specB = ExtractPlant3DPortSpec(partB, portB, dlm);

            bool isFlangedA = FlangedConnectionValidator.IsFlangedEndType(specA.EndType);
            bool isFlangedB = FlangedConnectionValidator.IsFlangedEndType(specB.EndType);

            validation = new FlangedPortValidationResult();
            if (!isFlangedA && !isFlangedB)
            {
                return true;
            }

            if (isFlangedA != isFlangedB)
            {
                validation.Violations.Add($"EndType mismatch (A={specA.EndType}, B={specB.EndType})");
                return false;
            }

            validation = FlangedConnectionValidator.ValidateFlangedPortPair(specA, specB);
            return validation.IsValid;
        }

        /// <summary>
        /// Guarded wrapper around ConnectionManager.Connect that blocks invalid flanged connections.
        /// </summary>
        public static bool TryConnectPartsValidated(
            ConnectionManager cm,
            P3dPart partA,
            P3dPort portA,
            P3dPart partB,
            P3dPort portB,
            DataLinksManager? dlm,
            out string message)
        {
            if (!CanConnectPlant3DFlangedPorts(partA, portA, partB, portB, dlm, out var validation))
            {
                message = $"Connection blocked by flanged rule (must match Size, Facing, Pressure Class): {validation.Summary}";
                return false;
            }

            var pairA = new Pair { ObjectId = partA.ObjectId, Port = portA };
            var pairB = new Pair { ObjectId = partB.ObjectId, Port = portB };

            var peerA = GetConnectedPeer(cm, pairA);
            if (peerA != null && peerA.ObjectId == partB.ObjectId &&
                string.Equals(peerA.Port?.Name, portB.Name, StringComparison.OrdinalIgnoreCase))
            {
                message = $"Ports {portA.Name} and {portB.Name} are already connected and satisfy all flanged rules.";
                return true;
            }

            if (cm.IsConnected(pairA) || cm.IsConnected(pairB))
            {
                message = $"Cannot connect {portA.Name} <-> {portB.Name}: one or both ports are already connected to another component.";
                return false;
            }

            cm.Connect(pairA, pairB);
            message = $"Connected flanged ports {portA.Name} <-> {portB.Name} (Size, Facing, and Pressure Class verified).";
            return true;
        }

        /// <summary>
        /// Extracts EndType, Nominal Size, Facing, and Pressure Class for a Plant 3D Part/Port
        /// using PartSizeProperties, per-port spec properties, and DataLinksManager.
        /// </summary>
        public static FlangedPortSpec ExtractPlant3DPortSpec(P3dPart part, P3dPort port, DataLinksManager? dlm)
        {
            string endType = "";
            string size = "";
            string facing = "";
            string pressureClass = "";
            string tag = "";
            string shortDesc = "";

            // 1. Dynamic port properties
            try
            {
                if (!string.IsNullOrWhiteSpace(port.EndType)) endType = port.EndType.Trim();
            }
            catch { }

            try
            {
                var pnd = port.NominalDiameter;
                if (pnd.Value > 0)
                {
                    size = FormatNominalDiameter(pnd);
                }
            }
            catch { }

            // 2. Per-port EndCondition and NominalDiameter from PartSizeProperties.Port(name)
            //    NOTE: Never call SpecPort.PropValue() — Plant 3D's C++/CLI wrapper dereferences NULL AcPpValue*
            //    (AccessViolationException) whenever a port property is missing or SQL NULL.
            try
            {
                var psp = part.PartSizeProperties;
                if (psp != null)
                {
                    try
                    {
                        var specPort = psp.Port(port.Name);
                        if (specPort != null)
                        {
                            if (string.IsNullOrEmpty(endType) && !string.IsNullOrWhiteSpace(specPort.EndCondition))
                            {
                                endType = specPort.EndCondition.Trim();
                            }
                            if (string.IsNullOrEmpty(size) && specPort.NominalDiameter.Value > 0)
                            {
                                size = FormatNominalDiameter(specPort.NominalDiameter);
                            }
                        }
                    }
                    catch { }

                    if (string.IsNullOrEmpty(size) && psp.NominalDiameter.Value > 0)
                    {
                        size = FormatNominalDiameter(psp.NominalDiameter);
                    }
                }
            }
            catch { }

            // 3. DataLinksManager (Piping.dcf) linked properties — NULL-safe and missing-column-safe
            if (dlm != null)
            {
                var props = GetAllPropertiesDict(dlm, part.ObjectId);
                if (string.IsNullOrEmpty(tag)) tag = GetProp(props, "Tag");
                if (string.IsNullOrEmpty(shortDesc)) shortDesc = GetProp(props, "ShortDescription");
                if (string.IsNullOrEmpty(size)) size = GetProp(props, "NominalDiameter");
                if (string.IsNullOrEmpty(endType)) endType = GetProp(props, "EndType");
                if (string.IsNullOrEmpty(facing)) facing = GetProp(props, "Facing");
                if (string.IsNullOrEmpty(pressureClass)) pressureClass = GetProp(props, "PressureClass", "PressureRating");
            }

            // 4. Fallback to PartSizeProperties only when DataLinksManager was unavailable
            if (dlm == null)
            {
                try
                {
                    var psp = part.PartSizeProperties;
                    if (psp != null)
                    {
                        if (string.IsNullOrEmpty(endType)) endType = ReadPartProp(psp, "EndType");
                        if (string.IsNullOrEmpty(facing)) facing = ReadPartProp(psp, "Facing");
                        if (string.IsNullOrEmpty(pressureClass)) pressureClass = ReadPartProp(psp, "PressureClass");
                        if (string.IsNullOrEmpty(shortDesc)) shortDesc = ReadPartProp(psp, "ShortDescription");
                    }
                }
                catch { }
            }

            string handle = part.Handle.ToString();
            string label = !string.IsNullOrEmpty(tag)
                ? $"{part.GetType().Name}({tag} #{handle})"
                : (!string.IsNullOrEmpty(shortDesc)
                    ? $"{shortDesc}(#{handle})"
                    : $"{part.GetType().Name}(#{handle})");

            return new FlangedPortSpec
            {
                ComponentId = handle,
                ComponentLabel = label,
                PortName = string.IsNullOrWhiteSpace(port.Name) ? "PORT" : port.Name,
                Location = port.Position,
                Direction = port.Direction,
                EndType = endType,
                Size = size,
                Facing = facing,
                PressureClass = pressureClass
            };
        }

        private static bool TryResolveMatingPart(
            Transaction tr,
            ConnectionManager cm,
            Pair pairA,
            out P3dPart? partB,
            out P3dPort? portB,
            out Connector? bridgeConnector)
        {
            partB = null;
            portB = null;
            bridgeConnector = null;

            Pair? firstConnected = GetConnectedPeer(cm, pairA);
            if (firstConnected == null || firstConnected.ObjectId.IsNull) return false;

            if (!(tr.GetObject(firstConnected.ObjectId, OpenMode.ForRead) is P3dPart neighbor))
            {
                return false;
            }

            // Direct PartA <-> PartB connection
            if (!(neighbor is Connector conn))
            {
                partB = neighbor;
                portB = firstConnected.Port;
                return true;
            }

            // Connector-bridged connection: PartA <-> Connector (Gasket/BoltSet) <-> PartB
            bridgeConnector = conn;
            try
            {
                var connPorts = conn.GetPorts(PortType.Static);
                if (connPorts != null)
                {
                    foreach (P3dPort cp in connPorts)
                    {
                        if (string.Equals(cp.Name, firstConnected.Port?.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var otherSide = new Pair { ObjectId = conn.ObjectId, Port = cp };
                        Pair? oppositePeer = GetConnectedPeer(cm, otherSide);
                        if (oppositePeer != null && !oppositePeer.ObjectId.IsNull && oppositePeer.ObjectId != pairA.ObjectId)
                        {
                            if (tr.GetObject(oppositePeer.ObjectId, OpenMode.ForRead) is P3dPart resolved && !(resolved is Connector))
                            {
                                partB = resolved;
                                portB = oppositePeer.Port;
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static Pair? GetConnectedPeer(ConnectionManager cm, Pair sourcePair)
        {
            try
            {
                ConnectionCollection conns = cm.GetConnections(sourcePair.ObjectId);
                if (conns == null) return null;

                foreach (Connection conn in conns)
                {
                    if (conn.ObjectId1 == sourcePair.ObjectId &&
                        string.Equals(conn.Port1?.Name, sourcePair.Port?.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return new Pair { ObjectId = conn.ObjectId2, Port = conn.Port2 };
                    }
                    if (conn.ObjectId2 == sourcePair.ObjectId &&
                        string.Equals(conn.Port2?.Name, sourcePair.Port?.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        return new Pair { ObjectId = conn.ObjectId1, Port = conn.Port1 };
                    }
                }
            }
            catch { }

            return null;
        }

        private static bool TryFindClosestFlangedPortPair(
            P3dPart partA,
            P3dPart partB,
            DataLinksManager? dlm,
            out P3dPort? bestPortA,
            out P3dPort? bestPortB)
        {
            bestPortA = null;
            bestPortB = null;
            double bestDist = double.MaxValue;

            PortCollection? portsA = null;
            PortCollection? portsB = null;
            try
            {
                portsA = partA.GetPorts(PortType.Static);
                portsB = partB.GetPorts(PortType.Static);
            }
            catch { }

            if (portsA == null || portsB == null) return false;

            foreach (P3dPort pa in portsA)
            {
                var sa = ExtractPlant3DPortSpec(partA, pa, dlm);
                if (!FlangedConnectionValidator.IsFlangedEndType(sa.EndType)) continue;

                foreach (P3dPort pb in portsB)
                {
                    var sb = ExtractPlant3DPortSpec(partB, pb, dlm);
                    if (!FlangedConnectionValidator.IsFlangedEndType(sb.EndType)) continue;

                    double d = pa.Position.DistanceTo(pb.Position);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestPortA = pa;
                        bestPortB = pb;
                    }
                }
            }

            return bestPortA != null && bestPortB != null;
        }

        private static P3dPort? FindPortByName(PortCollection? ports, string portName)
        {
            if (ports == null) return null;
            foreach (P3dPort p in ports)
            {
                if (string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            return ports.Count > 0 ? ports[0] : null;
        }

        private static DataLinksManager? GetPipingDataLinksManager()
        {
            try
            {
                if (PlantApplication.CurrentProject == null) return null;
                if (PlantApplication.CurrentProject.ProjectParts["Piping"] is PipingProject pp && pp.DataLinksManager != null)
                {
                    return pp.DataLinksManager;
                }

                DataLinksManagerCollection managers = PlantApplication.CurrentProject.DataLinksManagers;
                if (managers == null) return null;

                foreach (DataLinksManager dlm in managers)
                {
                    if (dlm?.Name != null && dlm.Name.IndexOf("Piping.dcf", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return dlm;
                    }
                }
            }
            catch { }

            return null;
        }

        private static DataLinksManager3d? GetPipingDataLinksManager3d(DataLinksManager? dlm)
        {
            try
            {
                if (PlantApplication.CurrentProject?.ProjectParts["Piping"] is PipingProject pp && pp.DataLinksManager3d != null)
                {
                    return pp.DataLinksManager3d;
                }
            }
            catch { }

            if (dlm != null)
            {
                try { return DataLinksManager3d.Get3dManager(dlm); } catch { }
            }
            return null;
        }

        private static string FormatNominalDiameter(RepoNominalDiameter nd)
        {
            string val = nd.Value.ToString("G", CultureInfo.InvariantCulture);
            try
            {
                string unit = nd.Units ?? "";
                if (!string.IsNullOrWhiteSpace(unit))
                {
                    return $"{val} {unit.Trim()}";
                }
            }
            catch { }
            return val;
        }

        private static string ReadPartProp(PartSizeProperties psp, string propName)
        {
            // Always verify PropNames before calling PartSizeProperties.PropValue to avoid native NULL AcPpValue* AV.
            try
            {
                StringCollection? names = psp.PropNames;
                if (names == null) return string.Empty;

                string? exactName = null;
                foreach (string? n in names)
                {
                    if (!string.IsNullOrEmpty(n) && string.Equals(n, propName, StringComparison.OrdinalIgnoreCase))
                    {
                        exactName = n;
                        break;
                    }
                }
                if (exactName == null) return string.Empty;

                object? val = psp.PropValue(exactName);
                return val?.ToString()?.Trim() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static Point3d Midpoint(Point3d a, Point3d b)
        {
            return new Point3d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5, (a.Z + b.Z) * 0.5);
        }
    }
}
