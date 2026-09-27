# AP2P3D — Bentley AutoPLANT to AutoCAD Plant 3D Migration Suite

[![Python](https://img.shields.io/badge/Python-3.10%20%7C%203.11%20%7C%203.12-blue)](https://www.python.org/)
[![License](https://img.shields.io/badge/License-MIT-green)](LICENSE)
[![Plant 3D](https://img.shields.io/badge/AutoCAD%20Plant%203D-2018%20--%202025-orange)](https://www.autodesk.com/)

**AP2P3D** is an enterprise-grade migration pipeline that converts Bentley AutoPLANT 3D piping models (DWG and DXF) into native Autodesk AutoCAD Plant 3D deliverables.

---

## Key Features

1. **Native ObjectARX XDATA & Port Extraction**
   - Decodes AutoPLANT `AT_PORT_PORT*` Extended Entity Data (`1011 LOC`, `1013 DIR`, `1040 OD`, `1000 ND`, `1000 EC`).
   - Extracts joint connectivity from `AT_JNT_PORT*` and `AT_JNT_DATA` (`CCID`, `CID1`, `CID2`).
   - Extracts pipe contact points (`PIPEPT`) and centerline geometry (`CENTPT`).

2. **Topological Reconstruction & Connectivity Graph**
   - Multi-tier connection engine: Joint ID matching (excluding generic `_0` root handles) + 3D port-to-port spatial proximity + port-to-insert tolerance + collinear support attachment along pipe runs.

3. **Complete Plant 3D Deliverables**
   - **ISOGEN PCF (`.pcf`)**: Clean component topology with standard connection tokens (`BW`, `FLG`, `THD`, `SW`, `PL`) for direct 3D pipeline reconstruction via AutoCAD Plant 3D's `PLANTPCFTOPIPE` command.
   - **Plant 3D Solid Mesh DXF (`.dxf`)**: Generates 3D cylindrical polyface meshes for pipes, segmented toroidal bends for elbows, valve bodies with stems, weld rings, and centerlines on standard layers (`P3D-Pipe`, `P3D-Pipe-Ctr`, `P3D-Fitting`, `P3D-Valve`, `P3D-Support`).
   - **SQLite Project Database (`.db`)**: Conforms to Plant 3D project database schemas (`PipingComponents`, `Ports`, `EngineeringItems`, `Piping`, `Connections`).
   - **Interactive HTML 3D Report (`_report.html`)**: Self-contained (zero CDN dependencies) interactive 3D WebGL/Canvas spool viewer with 360° orbital rotation, zoom, pan, and real-time hover property inspection.
   - **Bill of Materials CSV (`_components.csv`)**: Full schedule of all piping components with coordinates, line numbers, specs, materials, and tags.

4. **Catalog & Spec Mapping Engine (`--config`, `--spec-map`)**
   - Customizable JSON/YAML mapping dictionaries translating AutoPLANT specs (e.g., `MMCS150`, `150LB_CS`) into Plant 3D project specs (e.g., `CS150_Metric`, `CS150`).
   - Keyword and block pattern overrides for valve types, specialty items, and inline assets.
   - Automatic fluid/service code extraction from line numbers (e.g., `CW` -> `Cooling Water`, `STM` -> `Steam`).

5. **2D P&ID Line List Reconciliation (`--pid`)**
   - Cross-references 3D extracted piping against 2D P&ID line schedules (`.csv` or `.xlsx`).
   - Automatically flags:
     - Verified matching pipelines
     - Specification discrepancies (e.g., 3D modeled in CS150 vs P&ID CS300)
     - Nominal diameter mismatches
     - 3D orphan lines (modeled in 3D but absent from P&ID)
     - Missing 3D lines (listed on P&ID but unmodeled in 3D)
   - Outputs an audit trail (`pid_reconciliation.csv`) and embeds visual metrics into reports.

6. **Batch Processing Mode (`--batch-dir`)**
   - Converts entire directories or facilities of AutoPLANT DWG/DXF files in a single automated run.
   - Analyzes **cross-drawing line continuity**, tracking pipelines spanning multiple drawing boundaries.
   - Generates consolidated project deliverables (`consolidated_report.html`, `consolidated_components.csv`, `consolidated_lines.csv`, `consolidated_project.db`, and `project_summary.json`).

7. **Multi-Backend DWG Conversion**
   - Uses Autodesk AutoCAD Core Console (`accoreconsole.exe`) for 100% native fidelity when AutoCAD is installed.
   - Automatic fallback to ODA File Converter or LibreDWG.

---

## Installation

```bash
# Clone the repository
git clone https://github.com/your-org/AP2P3D.git
cd AP2P3D

# Install dependencies
pip install -r requirements.txt
```

### Dependencies

- Python 3.10+
- `ezdxf` (DXF creation and manipulation)
- `pandas` (P&ID reconciliation and tabular data)
- `rich` (CLI terminal dashboard)
- `jinja2` (HTML report templating)
- `pyyaml` (YAML configuration support, optional)

---

## Quick Start & CLI Usage

### 1. Single Drawing Conversion

Convert an AutoPLANT DWG model to Plant 3D:

```bash
python main.py --input test.dwg --output ./output/
```

### 2. Single Drawing with Spec Mapping & P&ID Verification

```bash
python main.py --input test.dwg --output ./output/ --config ap2p3d_config.json --pid test_pid_line_list.csv
```

### 3. Batch Directory Conversion

Convert all AutoPLANT DWGs in a directory:

```bash
python main.py --batch-dir ./models/ --output ./batch_output/ --pid master_line_list.csv
```

### 4. Analysis Mode (Inspect without converting)

```bash
python main.py --input test.dwg --analyze
```

### 5. Generate Configuration Template

```bash
python main.py --generate-config my_custom_config.json
```

---

## Importing Deliverables into AutoCAD Plant 3D

> [!IMPORTANT]
> **Why `PLANTPCFTOPIPE` is required for Plant 3D Properties:**  
> AutoCAD Plant 3D uses proprietary ObjectARX C++ entities (`AcPpDbPipe`, `AcPpDbElbow`, `AcPpDbValve`) tied to the project database via internal `PnPId` keys.  
> Simply copying a converted DWG or DXF into the Project Manager only brings in **dumb AutoCAD blocks and meshes** — they will **NOT** display Plant 3D properties (such as `LineNumberTag`, `PipingSpec`, `NominalDiameter`), will not appear in the Plant 3D Data Manager, and cannot generate isometric drawings.  
> **Method 1 (`PLANTPCFTOPIPE`) is the ONLY Autodesk-supported method to generate true, intelligent Plant 3D piping assets with full properties.**

### Method 0: Direct DWG In-Process Plugin (Fastest & 1-Click Native)

For instant in-session migration without manual dialog steps, use the bundled [AP2P3D.Plant3DPlugin](file:///f:/VS/AP2P3D/dotnet/AP2P3D.Plant3DPlugin/README_PLUGIN.md):

1. Inside AutoCAD Plant 3D, load the plugin via `NETLOAD`:
   ```text
   NETLOAD -> AP2P3D.Plant3DPlugin.dll
   ```
2. Type command:
   ```text
   AP2P3D_MIGRATE
   ```
3. The plugin reads AutoPLANT XDATA directly from the DWG in memory, compiles the ISOGEN PCF deliverable, remembers the PCF path across sessions, and automatically invokes `_.-PLANTPCFTOPIPE` without prompting for the file name.
4. **Reconstruct anytime with remembered PCF:**
   ```text
   AP2P3D_TOPIPE
   ```
   Runs `PLANTPCFTOPIPE` with the remembered PCF deliverable in any drawing immediately with zero prompts!

### Method 1: Native Intelligent Piping Reconstruction via PCF (Recommended for CLI Pipelines)

This creates **live, fully intelligent AutoCAD Plant 3D components** with parametric routing grips, dynamic ports, and all properties populated in the Plant 3D Properties palette:

1. Open your project in AutoCAD Plant 3D.
2. In the **Project Manager** tree, expand **Plant 3D Drawings** and open (or create) a target drawing.
3. In the AutoCAD command line, type:
   ```text
   PLANTPCFTOPIPE
   ```
   *(Or click **PCF to Pipe** on the **Home** tab ribbon $\rightarrow$ **Part Insertion** panel).*
4. Select the generated `.pcf` file (e.g. `test.pcf` or `Unit100_Piping.pcf`).
5. In the **PCF-to-Pipe** dialog:
   - Check the pipeline(s) you wish to build.
   - Confirm or select your project's matching **Piping Specification** (e.g. `CS150` or `CS150_Metric`).
6. Click **Create** / **Build Pipe Run**.
7. Plant 3D automatically places true `AcPpDb` piping entities with full properties (`LineNumberTag`, `PipingSpec`, `NominalDiameter`, `Description`, `Weight`, etc.) in the Plant 3D Properties palette and Data Manager.

### Method 2: DXF 3D Mesh Reference (Visual & Coordination Only)

Use this method when you only need a 3D visual reference, clash detection in Navisworks, or coordination background:

1. In your Plant 3D drawing, type `DXFIN` (or use `INSERT` / `XREF`).
2. Select the generated `.dxf` file (e.g. `test.dxf`).
3. The components will appear as 3D solid meshes and centerlines on standard layers (`P3D-Pipe`, `P3D-Pipe-Ctr`, `P3D-Fitting`, `P3D-Valve`, `P3D-Support`).  
   *(Note: These are AutoCAD polyface meshes and block attributes, NOT live Plant 3D piping objects).*

### Method 3: Converting Centerlines to Live Pipe (`PLANTCONVERTLINETOPIPE`)

If you import the `.dxf` or `.dwg` centerlines:
1. Isolate the `P3D-Pipe-Ctr` layer containing 3D pipe centerlines.
2. Run the Plant 3D command:
   ```text
   PLANTCONVERTLINETOPIPE
   ```
3. Select the 3D centerlines, choose your project spec and nominal size, and Plant 3D will convert the line into a live Plant 3D pipe.

---

## In-Process AutoCAD Plant 3D .NET Plugin (`AP2P3D.Plant3DPlugin`)

For users working directly inside AutoCAD Plant 3D, the suite includes an **in-process .NET C# plugin** that executes direct DWG XDATA extraction and generates 100% native Plant 3D parametric components in a **single command**.

### 1. Load the Plugin
Inside AutoCAD Plant 3D:
```text
Command: NETLOAD
```
Select `F:\VS\AP2P3D\dotnet\AP2P3D.Plant3DPlugin\bin\Release\net48\AP2P3D.Plant3DPlugin.dll`.

### 2. Run Migration in One Command
```text
Command: AP2P3D_MIGRATE
```
1. Select your Bentley AutoPLANT DWG file.
2. Press **Enter** to accept the auto-mapped spec (e.g. `MMCS150`).
3. The plugin will:
   - Extract AutoPLANT XDATA in memory without intermediate DXF files.
   - Suppress dummy 3D AutoCAD solids.
   - Automatically compile the verified ISOGEN PCF deliverable (with full `MATERIALS` catalog metadata).
   - Automatically trigger Plant 3D's native `PLANTPCFTOPIPE` engine to generate **100% native Plant 3D parametric piping entities with dynamic grips and spec connections** in the current drawing.

### Plugin Command Reference
- `AP2P3D_MIGRATE`: Direct DWG extraction and automatic native Plant 3D piping generation in one command.
- `-AP2P3D_MIGRATE`: Command-line version of migration (scriptable, suppresses dialogs).
- `AP2P3D_TOPIPE`: Re-runs Plant 3D piping reconstruction from the remembered PCF deliverable with zero prompts.
- `-AP2P3D_TOPIPE`: Command-line version of PCF to Pipe.
- `AP2P3D_BATCH`: Batch migration across an entire folder of AutoPLANT models.
- `AP2P3D_CONFIG`: Interactive JSON configuration loader.
- `AP2P3D_ABOUT`: Version and build information.

---

## Test Suite

Run the end-to-end integration test suite:

```bash
python test_pipeline.py
```

This verifies:

1. Synthetic AutoPLANT component extraction and mapping.
2. 3D solid mesh and PCF file generation.
3. Spec mapping and service extraction via `ConfigManager`.
4. P&ID line list cross-referencing and reconciliation via `PIDValidator`.
5. Multi-drawing batch processing and cross-drawing continuity via `BatchProcessor`.

---

## License

MIT License.
