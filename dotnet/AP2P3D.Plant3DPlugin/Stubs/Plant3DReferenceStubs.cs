// Plant3DReferenceStubs.cs — SDK Reference Contracts for compilation when Plant 3D SDK is not locally installed
#if !PLANT3D_REAL_SDK
using System;
using System.Collections;
using System.Collections.Specialized;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autodesk.ProcessPower.PlantInstance
{
    public class PlantApplication
    {
        public static PlantProject CurrentProject { get; set; } = new PlantProject();
    }

    public class PlantProject
    {
        public IDictionary ProjectParts { get; } = new Hashtable { { "Piping", new PipingProject() } };
    }

    public class PipingProject
    {
        public PnPDataLinks.DataLinksManager DataLinksManager { get; } = new PnPDataLinks.DataLinksManager();
    }
}

namespace Autodesk.ProcessPower.PnPDataLinks
{
    public class DataLinksManager
    {
        public virtual int MakeObjectProjectItem(ObjectId objId) => 1;
        public virtual void SetProperties(ObjectId objId, StringDictionary properties) { }
    }
}

namespace Autodesk.ProcessPower.PnP3dObjects
{
    public class Pipe : Entity
    {
        public Pipe() : base(IntPtr.Zero, false) { }
        public Point3d StartPoint { get; set; }
        public Point3d EndPoint { get; set; }
        public double LinearLength { get; set; }
        public double NominalDiameter { get; set; }
        public string PipingSpec { get; set; } = string.Empty;
        public string LineNumberTag { get; set; } = string.Empty;
    }

    public class Part : Entity
    {
        public Part() : base(IntPtr.Zero, false) { }
        public Point3d Position { get; set; }
        public double NominalDiameter { get; set; }
        public string PipingSpec { get; set; } = string.Empty;
        public string LineNumberTag { get; set; } = string.Empty;
        public string PartType { get; set; } = string.Empty;
    }

    public static class ConnectionManager
    {
        public static void Connect(ObjectId entId1, ObjectId entId2) { }
    }
}
#endif
