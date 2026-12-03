using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Geometry;

namespace AP2P3D.Plant3DPlugin.Models
{
    public enum ComponentType
    {
        Pipe,
        Elbow,
        Tee,
        Reducer,
        Flange,
        Valve,
        Gasket,
        BoltSet,
        Cap,
        Coupling,
        Cross,
        Olet,
        Weld,
        Support,
        Instrument,
        EquipmentNozzle,
        Specialty,
        Unknown
    }

    public class PortData
    {
        public string Name { get; set; } = string.Empty;
        public Point3d Location { get; set; } = Point3d.Origin;
        public Vector3d Direction { get; set; } = Vector3d.ZAxis;
        public string NominalSize { get; set; } = string.Empty;
        public double OutsideDiameter { get; set; } = 0.0;
        public string EndType { get; set; } = string.Empty; // BW, SW, THD, FLG, FL
        public string Facing { get; set; } = string.Empty; // RF, FF, RTJ, etc.
        public string PressureClass { get; set; } = string.Empty; // 150, 300, 600, PN16, etc.
        public string JointId { get; set; } = string.Empty;
    }

    public class AutoPLANTComponent
    {
        public string Handle { get; set; } = string.Empty;
        public ComponentType Type { get; set; } = ComponentType.Unknown;
        public string BlockName { get; set; } = string.Empty;
        public string Layer { get; set; } = string.Empty;

        // Coordinates & transforms
        public Point3d InsertPoint { get; set; } = Point3d.Origin;
        public double Rotation { get; set; } = 0.0;
        public Scale3d Scale { get; set; } = new Scale3d(1.0, 1.0, 1.0);

        // Core Piping Attributes
        public string LineNumber { get; set; } = string.Empty;
        public string Spec { get; set; } = string.Empty;
        public string NominalSize { get; set; } = string.Empty;
        public string NominalSize2 { get; set; } = string.Empty; // For reducers/reducing tees
        public string ComponentTag { get; set; } = string.Empty;
        public string Material { get; set; } = string.Empty;
        public string Schedule { get; set; } = string.Empty;
        public string Rating { get; set; } = string.Empty;
        public string PressureClass { get; set; } = string.Empty;
        public string Facing { get; set; } = string.Empty;
        public string EndType { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Weight { get; set; } = string.Empty;
        public string CommodityCode { get; set; } = string.Empty;
        public string AutoPlantClass { get; set; } = string.Empty;
        public string UniqueComponentId { get; set; } = string.Empty;
        public string Skey { get; set; } = string.Empty;
        public string ItemCode { get; set; } = string.Empty;

        // Extended points
        public Point3d? CenterPoint { get; set; }
        public Point3d? PipePoint { get; set; }
        public Point3d? Point1 { get; set; }
        public Point3d? Point2 { get; set; }

        // Spindle & Shop/Field
        public string SpindleDirection { get; set; } = string.Empty;
        public string SpindleSkewDirection { get; set; } = string.Empty;
        public string ShopField { get; set; } = "1.0";

        // Ports and connectivity
        public List<PortData> Ports { get; set; } = new List<PortData>();
        public List<string> JointIds { get; set; } = new List<string>();
        public Dictionary<string, string> RawAttributes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> RawXData { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    }
}
