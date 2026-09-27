# AP2P3D.Plant3DPlugin — In-Process AutoCAD Plant 3D Native Engine

An enterprise-grade C# / .NET in-process plugin for **Autodesk AutoCAD Plant 3D (2018 – 2025+)** that extracts Bentley AutoPLANT DWG models directly in-memory and reconstructs **100% native Plant 3D piping objects** with dynamic routing grips, spec validation, and project database registration.

---

## ⚡ Highlights

1. **Direct DWG Extraction (Zero DXF Dependency)**
   - Reads external Bentley AutoPLANT `.dwg` models directly into memory using AutoCAD's `Database.ReadDwgFile`.
   - Decodes `AT_PORT_PORT*`, `AT_JNT_DATA`, and `AT_EXTDATA` Extended Entity Data (`1011` World Coordinates, `1013` Direction Vectors, `1040` Outside Diameters, `1000` End Conditions & Sizes).
   - Zero temporary DXF files, zero loss of object handles or nested proxy entity data.

2. **100% Native Plant 3D Assets**
   - Creates true `Autodesk.ProcessPower.PnP3dObjects.Pipe` and `Part` entities.
   - Dynamic routing grips (+ / compass / continuation arrows) enabled automatically.
   - Live port-to-port topological connectivity established via `ConnectionManager.Connect`.

3. **Active Project Spec Alignment**
   - Integrates with `PlantApplication.CurrentProject.ProjectParts["Piping"]`.
   - Translates legacy AutoPLANT specs (e.g. `MMCS150`, `150LB_CS`) into active Plant 3D project specs (e.g. `CS150_Metric`, `CS150`) using `ap2p3d_config.json`.

4. **Bi-Directional Database Linkage (`DataLinksManager`)**
   - Automatically registers every created item in Plant 3D's project database (`ProcessPower.dcf` / `Metric_Pipings.dcf`).
   - Populates properties in the Plant 3D **Data Manager** and **Properties palette** (`LineNumberTag`, `PipingSpec`, `NominalDiameter`, `Description`, `Material`, `Schedule`, `PressureClass`).

---

## 🏗️ Architecture

```
[AutoPLANT DWG]
       │
       ▼ (Database.ReadDwgFile & XDATA Parser)
[AutoPLANTComponent Models + Ports + Vectors]
       │
       ▼ (ConfigManager & Spec Resolver)
[Resolved Plant 3D Specs & Part Classes]
       │
       ▼ (Plant3DReconstructor & ConnectionManager)
[100% Native Plant 3D Drawing + Database Registration]
   ├── AcPpDbPipe & AcPpDbPart Entities
   ├── Dynamic Grips & Continuous Centerlines
   └── ProcessPower.dcf SQLite Sync
```

---

## 📦 Building the Plugin

The project is pre-configured with official Autodesk NuGet packages (`AutoCAD.NET`) and smart SDK detection, allowing it to build immediately on any development or CI machine without requiring hardcoded local paths.

### Standard Build (Zero Configuration)
```bash
cd dotnet/AP2P3D.Plant3DPlugin
dotnet build -c Release
```
This compiles `AP2P3D.Plant3DPlugin.dll` with 0 errors and 0 warnings into `bin\Release\net48\`.

### Targeted Production Build (Linking to Live Plant 3D SDK)
If you are compiling directly on a machine where AutoCAD Plant 3D is installed, specify the installation path to link directly against Autodesk's proprietary Plant 3D assemblies (`PnP3dObjectsMgd.dll`, `PnPDataLinks.dll`, etc.):
```bash
dotnet build -c Release /p:AutoCADPath="C:\Program Files\Autodesk\AutoCAD 2024"
```
*(The build system automatically detects if `PLNT3D\PnP3dObjectsMgd.dll` exists and switches from reference contracts to live assemblies).*

---

## 🚀 Deployment & Installation

### Option 1: Direct Command-Line Loading (`NETLOAD`)
1. Open AutoCAD Plant 3D.
2. In the command prompt, type:
   ```text
   NETLOAD
   ```
3. Browse and select the compiled `AP2P3D.Plant3DPlugin.dll`.

### Option 2: Autoloader Bundle (Zero-Click Auto-Load)
Copy or symlink the plugin folder into Autodesk's ApplicationPlugins directory:
```text
%APPDATA%\Autodesk\ApplicationPlugins\AP2P3D.bundle\
```
Ensure `PackageContents.xml` is in the root of `AP2P3D.bundle`. AutoCAD Plant 3D will automatically load the plugin on startup.

---

## 🛠️ AutoCAD Commands

| Command | Description |
|---|---|
| `AP2P3D_MIGRATE` | Opens file picker for an AutoPLANT DWG, extracts data, and builds live 3D piping in the current drawing. |
| `AP2P3D_BATCH` | Batch migrates an entire directory of AutoPLANT DWGs into the project. |
| `AP2P3D_CONFIG` | Loads a custom spec mapping configuration file (`ap2p3d_config.json`). |
| `AP2P3D_ABOUT` | Displays plugin version and migration engine details. |

---

## 📋 Example Usage

1. Open your target Plant 3D project in AutoCAD Plant 3D.
2. Open or create a piping drawing under **Plant 3D Drawings** in the **Project Manager**.
3. Type `AP2P3D_MIGRATE`.
4. Select your legacy Bentley AutoPLANT `.dwg` file.
5. Press `Enter` to use automated spec mapping (or enter an override like `CS150`).
6. The drawing instantly populates with live, parametric Plant 3D pipes, fittings, and valves with grips and data properties intact.
