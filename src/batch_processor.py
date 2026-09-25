"""
batch_processor.py — Batch Processing & Consolidated Multi-Drawing Migration

Manages batch conversion of entire directories of AutoPLANT DWG/DXF files to
AutoCAD Plant 3D format, generating:
- Individual drawing conversions (DXF, PCF, SQLite, HTML report, CSV)
- Consolidated Project Master BOM (consolidated_components.csv)
- Master Pipeline Register (consolidated_lines.csv)
- Consolidated Project SQLite Database (consolidated_project.db)
- Interactive Multi-Drawing Project Dashboard (consolidated_report.html)
- Cross-Drawing Line Continuity & Interface Analysis
"""

import json
import logging
import os
import sqlite3
import time
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any, Optional

from jinja2 import Template

from .autoplant_extractor import AutoPLANTExtractor, PipingComponent
from .component_mapper import ComponentMapper, Plant3DComponent
from .config_manager import ConfigManager
from .dwg_reader import DWGReader
from .pcf_writer import PCFWriter
from .pid_validator import PIDValidator
from .plant3d_writer import Plant3DWriter
from .report_generator import ReportGenerator

logger = logging.getLogger(__name__)


@dataclass
class DrawingResult:
    """Results from converting a single drawing."""
    file_name: str
    file_path: Path
    status: str                  # "SUCCESS", "WARNING", "FAILED"
    error_message: str = ""
    entities_count: int = 0
    components_count: int = 0
    mapped_count: int = 0
    unmapped_count: int = 0
    lines_count: int = 0
    duration_sec: float = 0.0
    output_files: dict[str, str] = field(default_factory=dict)
    components: list[Plant3DComponent] = field(default_factory=list)
    connections: list[dict] = field(default_factory=list)
    report_rel_path: str = ""

    @property
    def success_rate(self) -> float:
        if self.components_count == 0:
            return 100.0 if self.status == "SUCCESS" else 0.0
        return round((self.mapped_count / self.components_count) * 100, 1)


CONSOLIDATED_HTML_TEMPLATE = """<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>{{ project_name }} — AP2P3D Consolidated Project Migration Report</title>
    <style>
        :root {
            --bg-primary: #0b1120;
            --bg-secondary: #131d31;
            --bg-card: #1e293b;
            --text-primary: #f8fafc;
            --text-secondary: #94a3b8;
            --accent-blue: #38bdf8;
            --accent-indigo: #818cf8;
            --accent-green: #34d399;
            --accent-red: #f87171;
            --accent-amber: #fbbf24;
            --border: #334155;
        }

        * { margin: 0; padding: 0; box-sizing: border-box; }

        body {
            font-family: 'Segoe UI', -apple-system, BlinkMacSystemFont, Roboto, sans-serif;
            background: var(--bg-primary);
            color: var(--text-primary);
            line-height: 1.6;
            padding: 2.5rem;
        }

        .container { max-width: 1350px; margin: 0 auto; }

        header {
            margin-bottom: 2.5rem;
            display: flex;
            justify-content: space-between;
            align-items: flex-start;
            border-bottom: 1px solid var(--border);
            padding-bottom: 1.8rem;
        }

        h1 {
            font-size: 2.4rem;
            font-weight: 800;
            background: linear-gradient(135deg, var(--accent-blue), var(--accent-indigo));
            -webkit-background-clip: text;
            -webkit-text-fill-color: transparent;
        }

        .subtitle {
            color: var(--text-secondary);
            margin-top: 0.4rem;
            font-size: 1rem;
        }

        .stats-grid {
            display: grid;
            grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
            gap: 1.25rem;
            margin-bottom: 2.5rem;
        }

        .stat-card {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 12px;
            padding: 1.5rem;
            text-align: center;
            box-shadow: 0 4px 6px -1px rgba(0, 0, 0, 0.2);
            transition: transform 0.2s, border-color 0.2s;
        }

        .stat-card:hover {
            transform: translateY(-2px);
            border-color: var(--accent-blue);
        }

        .stat-value {
            font-size: 2.2rem;
            font-weight: 800;
            color: var(--text-primary);
        }

        .stat-value.success { color: var(--accent-green); }
        .stat-value.warning { color: var(--accent-amber); }
        .stat-value.info { color: var(--accent-blue); }

        .stat-label {
            font-size: 0.85rem;
            color: var(--text-secondary);
            text-transform: uppercase;
            letter-spacing: 0.05em;
            margin-top: 0.25rem;
        }

        .section {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 12px;
            padding: 1.75rem;
            margin-bottom: 2rem;
            box-shadow: 0 4px 6px -1px rgba(0, 0, 0, 0.2);
        }

        .section h2 {
            font-size: 1.35rem;
            font-weight: 700;
            margin-bottom: 1.25rem;
            display: flex;
            align-items: center;
            gap: 0.6rem;
            color: var(--text-primary);
            border-bottom: 1px solid rgba(255,255,255,0.06);
            padding-bottom: 0.75rem;
        }

        table {
            width: 100%;
            border-collapse: collapse;
            font-size: 0.88rem;
        }

        th {
            background: var(--bg-card);
            padding: 0.85rem 1rem;
            text-align: left;
            border-bottom: 2px solid var(--border);
            color: var(--text-secondary);
            font-weight: 600;
            text-transform: uppercase;
            font-size: 0.76rem;
            letter-spacing: 0.05em;
        }

        td {
            padding: 0.75rem 1rem;
            border-bottom: 1px solid var(--border);
        }

        tr:hover { background: rgba(56, 189, 248, 0.04); }

        .badge {
            display: inline-block;
            padding: 0.25rem 0.65rem;
            border-radius: 9999px;
            font-size: 0.75rem;
            font-weight: 600;
        }

        .badge-green { background: rgba(52, 211, 153, 0.15); color: var(--accent-green); }
        .badge-amber { background: rgba(251, 191, 36, 0.15); color: var(--accent-amber); }
        .badge-red { background: rgba(248, 113, 113, 0.15); color: var(--accent-red); }
        .badge-blue { background: rgba(56, 189, 248, 0.15); color: var(--accent-blue); }
        .badge-gray { background: rgba(148, 163, 184, 0.15); color: var(--text-secondary); }

        a.dwg-link {
            color: var(--accent-blue);
            text-decoration: none;
            font-weight: 600;
        }

        a.dwg-link:hover {
            text-decoration: underline;
        }

        .deliverables-bar {
            display: flex;
            flex-wrap: wrap;
            gap: 1rem;
            margin-bottom: 2rem;
        }

        .deliv-btn {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 8px;
            padding: 0.75rem 1.25rem;
            color: var(--text-primary);
            text-decoration: none;
            font-size: 0.85rem;
            display: inline-flex;
            align-items: center;
            gap: 0.5rem;
            transition: all 0.2s;
        }

        .deliv-btn:hover {
            border-color: var(--accent-blue);
            background: var(--bg-card);
        }

        footer {
            text-align: center;
            padding: 2rem;
            color: var(--text-secondary);
            font-size: 0.8rem;
            border-top: 1px solid var(--border);
            margin-top: 3rem;
        }
    </style>
</head>
<body>
    <div class="container">
        <header>
            <div>
                <h1>{{ project_name }}</h1>
                <div class="subtitle">Consolidated Project Migration Report — Bentley AutoPLANT to AutoCAD Plant 3D</div>
            </div>
            <div style="text-align: right; color: var(--text-secondary); font-size: 0.85rem;">
                <div>Generated: {{ generated_at }}</div>
                <div>Source Folder: <code>{{ source_folder }}</code></div>
            </div>
        </header>

        <!-- KPI Metrics -->
        <div class="stats-grid">
            <div class="stat-card">
                <div class="stat-value info">{{ stats.total_drawings }}</div>
                <div class="stat-label">Model Drawings</div>
            </div>
            <div class="stat-card">
                <div class="stat-value">{{ stats.total_components }}</div>
                <div class="stat-label">Total Piping Assets</div>
            </div>
            <div class="stat-card">
                <div class="stat-value success">{{ stats.mapped_components }}</div>
                <div class="stat-label">Mapped to Plant 3D</div>
            </div>
            <div class="stat-card">
                <div class="stat-value success">{{ stats.success_rate }}%</div>
                <div class="stat-label">Success Rate</div>
            </div>
            <div class="stat-card">
                <div class="stat-value info">{{ stats.unique_lines }}</div>
                <div class="stat-label">Unique Pipelines</div>
            </div>
            <div class="stat-card">
                <div class="stat-value {% if stats.cross_drawing_lines > 0 %}info{% else %}warning{% endif %}">
                    {{ stats.cross_drawing_lines }}
                </div>
                <div class="stat-label">Cross-Drawing Lines</div>
            </div>
        </div>

        <!-- Deliverables Links -->
        <div class="deliverables-bar">
            <a href="consolidated_components.csv" class="deliv-btn" download>
                <span>📦</span> Master Project BOM (.csv)
            </a>
            <a href="consolidated_lines.csv" class="deliv-btn" download>
                <span>🏷️</span> Master Pipeline Register (.csv)
            </a>
            <a href="consolidated_project.db" class="deliv-btn" download>
                <span>🗄️</span> Consolidated Project DB (.sqlite)
            </a>
            {% if pid_csv_exists %}
            <a href="pid_reconciliation.csv" class="deliv-btn" download>
                <span>📋</span> P&ID Reconciliation Audit (.csv)
            </a>
            {% endif %}
            <a href="project_summary.json" class="deliv-btn" download>
                <span>📄</span> Machine Summary (.json)
            </a>
        </div>

        <!-- Drawings Matrix -->
        <div class="section">
            <h2>📁 Model Drawings Execution Matrix</h2>
            <table>
                <thead>
                    <tr>
                        <th>Drawing File</th>
                        <th>Status</th>
                        <th>Entities</th>
                        <th>Piping Items</th>
                        <th>Mapped</th>
                        <th>Needs Review</th>
                        <th>Success Rate</th>
                        <th>Lines</th>
                        <th>Time (s)</th>
                        <th>Inspection Report</th>
                    </tr>
                </thead>
                <tbody>
                    {% for dwg in drawings %}
                    <tr>
                        <td><strong>{{ dwg.file_name }}</strong></td>
                        <td>
                            <span class="badge {% if dwg.status == 'SUCCESS' %}badge-green{% elif dwg.status == 'WARNING' %}badge-amber{% else %}badge-red{% endif %}">
                                {{ dwg.status }}
                            </span>
                        </td>
                        <td>{{ dwg.entities_count }}</td>
                        <td>{{ dwg.components_count }}</td>
                        <td><span style="color: var(--accent-green)">{{ dwg.mapped_count }}</span></td>
                        <td>{{ dwg.unmapped_count }}</td>
                        <td><strong>{{ dwg.success_rate }}%</strong></td>
                        <td>{{ dwg.lines_count }}</td>
                        <td>{{ "%.1f"|format(dwg.duration_sec) }}</td>
                        <td>
                            {% if dwg.report_rel_path %}
                            <a href="{{ dwg.report_rel_path }}" class="dwg-link" target="_blank">View 3D Report ↗</a>
                            {% else %}
                            <span style="color: var(--text-secondary)">N/A</span>
                            {% endif %}
                        </td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>

        <!-- Master Project BOM -->
        <div class="section">
            <h2>📊 Master Project Bill of Materials (BOM)</h2>
            <p style="color: var(--text-secondary); font-size: 0.85rem; margin-bottom: 1rem;">
                Aggregated piping components across all model drawings
            </p>
            <table>
                <thead>
                    <tr>
                        <th>Plant 3D Class</th>
                        <th>Part Family</th>
                        <th>Nominal Size</th>
                        <th>Piping Spec</th>
                        <th>Total Quantity</th>
                    </tr>
                </thead>
                <tbody>
                    {% for item in master_bom %}
                    <tr>
                        <td>{{ item.plant3d_class }}</td>
                        <td><strong>{{ item.part_family }}</strong></td>
                        <td>{{ item.size }}</td>
                        <td>{{ item.spec }}</td>
                        <td><strong>{{ item.quantity }}</strong></td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>

        <!-- Master Pipeline Register & Cross-Drawing Continuity -->
        <div class="section">
            <h2>🔗 Master Pipeline Register & Continuity</h2>
            <p style="color: var(--text-secondary); font-size: 0.85rem; margin-bottom: 1rem;">
                Pipeline tracking across drawing boundaries and models
            </p>
            <table>
                <thead>
                    <tr>
                        <th>Line Number Tag</th>
                        <th>Spec</th>
                        <th>Size(s)</th>
                        <th>Total Assets</th>
                        <th>Drawings Located In</th>
                        <th>Continuity Status</th>
                    </tr>
                </thead>
                <tbody>
                    {% for line in pipeline_register %}
                    <tr>
                        <td><strong>{{ line.line_number }}</strong></td>
                        <td>{{ line.spec }}</td>
                        <td>{{ line.sizes|join(', ') }}</td>
                        <td>{{ line.component_count }}</td>
                        <td>{{ line.drawings|join(', ') }}</td>
                        <td>
                            {% if line.is_multi_drawing %}
                            <span class="badge badge-blue">Multi-Drawing ({{ line.drawings|length }})</span>
                            {% else %}
                            <span class="badge badge-gray">Single Drawing</span>
                            {% endif %}
                        </td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>

        <!-- P&ID Verification Audit (if available) -->
        {% if pid_summary %}
        <div class="section">
            <h2>📋 P&ID Engineering Reconciliation Audit</h2>
            <div class="stats-grid" style="margin-bottom: 1.5rem;">
                <div class="stat-card">
                    <div class="stat-value info">{{ pid_summary.total_3d_lines }}</div>
                    <div class="stat-label">3D Model Lines</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value info">{{ pid_summary.total_pid_lines }}</div>
                    <div class="stat-label">P&ID Line List Lines</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value success">{{ pid_summary.matched_lines }}</div>
                    <div class="stat-label">Fully Matched</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value warning">{{ pid_summary.spec_mismatches + pid_summary.size_mismatches }}</div>
                    <div class="stat-label">Attribute Discrepancies</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value success">{{ pid_summary.compliance_rate }}%</div>
                    <div class="stat-label">Line Compliance</div>
                </div>
            </div>

            <table>
                <thead>
                    <tr>
                        <th>Line Number</th>
                        <th>Status</th>
                        <th>3D Spec</th>
                        <th>P&ID Spec</th>
                        <th>3D Size</th>
                        <th>P&ID Size</th>
                        <th>P&ID Drawing</th>
                        <th>Audit Notes</th>
                    </tr>
                </thead>
                <tbody>
                    {% for item in pid_items[:100] %}
                    <tr>
                        <td><strong>{{ item.line_number }}</strong></td>
                        <td>
                            <span class="badge {{ item.status_badge }}">{{ item.status }}</span>
                        </td>
                        <td>{{ item.spec_3d }}</td>
                        <td>{{ item.spec_pid }}</td>
                        <td>{{ item.size_3d }}</td>
                        <td>{{ item.size_pid }}</td>
                        <td>{{ item.pid_drawing }}</td>
                        <td><span style="font-size: 0.8rem; color: var(--text-secondary);">{{ item.notes }}</span></td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
            {% if pid_items|length > 100 %}
            <div style="text-align: center; margin-top: 1rem; color: var(--text-secondary); font-size: 0.85rem;">
                Showing first 100 rows. Download <code>pid_reconciliation.csv</code> for complete audit trail.
            </div>
            {% endif %}
        </div>
        {% endif %}

        <footer>
            AP2P3D v1.0 — Enterprise AutoPLANT to AutoCAD Plant 3D Migration Suite<br>
            Designed for native Autodesk Plant 3D &amp; ISOGEN compatibility.
        </footer>
    </div>
</body>
</html>
"""


class BatchProcessor:
    """Processes directories of AutoPLANT DWG/DXF files and produces consolidated outputs."""

    def __init__(
        self,
        input_dir: str,
        output_dir: str,
        project_name: str = "Project",
        config: Optional[ConfigManager] = None,
        pid_validator: Optional[PIDValidator] = None,
        oda_path: Optional[str] = None,
        file_patterns: Optional[list[str]] = None,
        recursive: bool = False,
    ):
        self.input_dir = Path(input_dir).resolve()
        self.output_dir = Path(output_dir).resolve()
        self.project_name = project_name
        self.config = config or ConfigManager()
        self.pid_validator = pid_validator
        self.oda_path = oda_path
        self.file_patterns = file_patterns or ["*.dwg", "*.dxf"]
        self.recursive = recursive

        self.drawings_dir = self.output_dir / "drawings"

    def discover_files(self) -> list[Path]:
        """Find all matching DWG and DXF files in the input directory."""
        if not self.input_dir.exists():
            raise FileNotFoundError(f"Input directory does not exist: {self.input_dir}")

        found_files = []
        for pat in self.file_patterns:
            if self.recursive:
                matches = list(self.input_dir.rglob(pat))
            else:
                matches = list(self.input_dir.glob(pat))
            found_files.extend(matches)

        # De-duplicate while preserving case
        unique_files = []
        seen = set()
        for f in sorted(found_files):
            resolved = str(f.resolve()).lower()
            if resolved not in seen:
                seen.add(resolved)
                unique_files.append(f)

        return unique_files

    def process_all(self, progress_callback=None) -> dict[str, Any]:
        """Run batch conversion across all discovered files."""
        files = self.discover_files()
        if not files:
            logger.warning(f"No matching files found in {self.input_dir} with patterns {self.file_patterns}")
            return {"drawings": [], "summary": {}}

        self.output_dir.mkdir(parents=True, exist_ok=True)
        self.drawings_dir.mkdir(parents=True, exist_ok=True)

        results: list[DrawingResult] = []
        all_mapped_components: list[Plant3DComponent] = []
        all_connections: list[dict] = []

        total_files = len(files)
        logger.info(f"Starting batch conversion of {total_files} files...")

        for idx, file_path in enumerate(files, 1):
            if progress_callback:
                progress_callback(idx, total_files, file_path.name)

            res = self._process_single_drawing(file_path)
            results.append(res)

            for comp in res.components:
                # Attach source drawing name
                comp.properties["AP_SourceDrawing"] = file_path.name
                all_mapped_components.append(comp)

            for conn in res.connections:
                if isinstance(conn, (tuple, list)):
                    h1 = conn[0] if len(conn) > 0 else ""
                    h2 = conn[1] if len(conn) > 1 else ""
                    dist = float(conn[2]) if len(conn) > 2 else 0.0
                    conn_dict = {
                        "drawing": file_path.name,
                        "from_handle": str(h1),
                        "to_handle": str(h2),
                        "distance": dist,
                        "type": "JOINT_ID"
                    }
                elif isinstance(conn, dict):
                    conn_dict = dict(conn)
                    conn_dict["drawing"] = file_path.name
                else:
                    continue
                all_connections.append(conn_dict)

        # Aggregate Project Master BOM
        master_bom = self._aggregate_master_bom(all_mapped_components)

        # Aggregate Pipeline Register & Continuity
        pipeline_register = self._aggregate_pipeline_register(all_mapped_components)

        # Reconcile against P&ID if validator is available
        pid_results = None
        if self.pid_validator:
            pid_results = self.pid_validator.reconcile(all_mapped_components)
            pid_csv_path = self.output_dir / "pid_reconciliation.csv"
            self.pid_validator.export_csv(pid_results, str(pid_csv_path))

        # Write Consolidated Deliverables
        self._write_consolidated_components_csv(all_mapped_components)
        self._write_consolidated_lines_csv(pipeline_register)
        self._write_consolidated_database(all_mapped_components, all_connections)

        # Generate Consolidated HTML Report
        report_path = self._generate_consolidated_html(
            results, master_bom, pipeline_register, pid_results
        )

        # Generate Machine Summary JSON
        summary_data = self._generate_project_summary(
            results, master_bom, pipeline_register, pid_results
        )

        logger.info(f"Batch conversion completed for {total_files} drawings.")
        return {
            "drawings": results,
            "summary": summary_data,
            "consolidated_report": str(report_path),
            "output_dir": str(self.output_dir),
        }

    def _process_single_drawing(self, file_path: Path) -> DrawingResult:
        """Convert a single drawing file with error isolation."""
        start_time = time.time()
        dwg_stem = file_path.stem
        dwg_out_dir = self.drawings_dir / dwg_stem
        dwg_out_dir.mkdir(parents=True, exist_ok=True)

        res = DrawingResult(
            file_name=file_path.name,
            file_path=file_path,
            status="SUCCESS",
        )

        try:
            # 1. Read entities
            reader = DWGReader(oda_converter_path=self.oda_path)
            entities = reader.read(str(file_path))
            res.entities_count = len(entities)

            # 2. Extract AutoPLANT components
            extractor = AutoPLANTExtractor()
            components = extractor.extract(entities)
            res.components_count = len(components)

            if not components:
                res.status = "WARNING"
                res.error_message = "No piping components identified in file."
                res.duration_sec = time.time() - start_time
                return res

            # 3. Build connectivity
            connections = extractor.build_connectivity(
                components, tolerance=self.config.tolerance
            )
            res.connections = connections

            # 4. Map to Plant 3D
            mapper = ComponentMapper(
                unit_system=self.config.units,
                config=self.config,
            )
            mapped = mapper.map_components(components)
            res.components = mapped

            res.mapped_count = sum(1 for c in mapped if c.is_mapped)
            res.unmapped_count = len(mapped) - res.mapped_count

            line_numbers = set(
                c.properties.get("LineNumberTag", "")
                for c in mapped if c.properties.get("LineNumberTag")
            )
            res.lines_count = len(line_numbers)

            # 5. Write Plant 3D deliverables
            writer = Plant3DWriter(str(dwg_out_dir), dwg_stem)
            output_files = writer.write_all(mapped, connections)

            # 6. Generate individual drawing report
            report_gen = ReportGenerator(str(dwg_out_dir), dwg_stem)
            report_files = report_gen.generate_all(
                components, mapped, source_file=file_path.name, connections=connections
            )
            output_files.update(report_files)
            res.output_files = {k: str(v) for k, v in output_files.items()}

            html_rep = output_files.get("html_report")
            if html_rep:
                # Relative path from consolidated_report.html
                res.report_rel_path = f"drawings/{dwg_stem}/{Path(html_rep).name}"

        except Exception as e:
            logger.error(f"Error converting {file_path.name}: {e}", exc_info=True)
            res.status = "FAILED"
            res.error_message = str(e)

        res.duration_sec = time.time() - start_time
        return res

    def _aggregate_master_bom(
        self, components: list[Plant3DComponent]
    ) -> list[dict[str, Any]]:
        """Aggregate components into a master Bill of Materials."""
        bom_map: dict[tuple, int] = {}
        for comp in components:
            key = (
                comp.plant3d_class,
                comp.plant3d_part_family,
                comp.plant3d_part_size or "-",
                comp.properties.get("PipingSpec", "-"),
            )
            bom_map[key] = bom_map.get(key, 0) + 1

        master_bom = []
        for (p3d_cls, part_fam, sz, spec), qty in sorted(
            bom_map.items(), key=lambda x: (x[0][0], x[0][1], -x[1])
        ):
            master_bom.append({
                "plant3d_class": p3d_cls,
                "part_family": part_fam,
                "size": sz,
                "spec": spec,
                "quantity": qty,
            })
        return master_bom

    def _aggregate_pipeline_register(
        self, components: list[Plant3DComponent]
    ) -> list[dict[str, Any]]:
        """Aggregate pipelines and analyze cross-drawing continuity."""
        lines_dict: dict[str, dict[str, Any]] = {}

        for comp in components:
            ln = comp.properties.get("LineNumberTag", "")
            if not ln:
                continue
            dwg = comp.properties.get("AP_SourceDrawing", "")
            sz = comp.plant3d_part_size or comp.properties.get("NominalDiameter", "")
            spec = comp.properties.get("PipingSpec", "")

            if ln not in lines_dict:
                lines_dict[ln] = {
                    "line_number": ln,
                    "drawings": set(),
                    "sizes": set(),
                    "specs": set(),
                    "component_count": 0,
                }

            reg = lines_dict[ln]
            reg["component_count"] += 1
            if dwg:
                reg["drawings"].add(dwg)
            if sz:
                reg["sizes"].add(sz)
            if spec:
                reg["specs"].add(spec)

        register = []
        for ln, data in sorted(lines_dict.items()):
            dwgs = sorted(data["drawings"])
            register.append({
                "line_number": ln,
                "spec": ", ".join(sorted(data["specs"])),
                "sizes": sorted(data["sizes"]),
                "component_count": data["component_count"],
                "drawings": dwgs,
                "is_multi_drawing": len(dwgs) > 1,
            })

        return register

    def _write_consolidated_components_csv(self, components: list[Plant3DComponent]) -> Path:
        """Export master Bill of Materials across all drawings to CSV."""
        import csv
        csv_path = self.output_dir / "consolidated_components.csv"

        fieldnames = [
            "SourceDrawing", "SourceHandle", "SourceBlock", "Plant3DClass",
            "PartFamily", "PartSize", "PositionX", "PositionY", "PositionZ",
            "LineNumber", "PipingSpec", "Material", "Tag", "Description",
            "PortCount", "IsMapped", "MappingNotes"
        ]

        with open(csv_path, "w", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=fieldnames)
            writer.writeheader()
            for comp in components:
                writer.writerow({
                    "SourceDrawing": comp.properties.get("AP_SourceDrawing", ""),
                    "SourceHandle": comp.source_handle,
                    "SourceBlock": comp.source_block_name,
                    "Plant3DClass": comp.plant3d_class,
                    "PartFamily": comp.plant3d_part_family,
                    "PartSize": comp.plant3d_part_size,
                    "PositionX": comp.position[0],
                    "PositionY": comp.position[1],
                    "PositionZ": comp.position[2],
                    "LineNumber": comp.properties.get("LineNumberTag", ""),
                    "PipingSpec": comp.properties.get("PipingSpec", ""),
                    "Material": comp.properties.get("Material", ""),
                    "Tag": comp.properties.get("Tag", ""),
                    "Description": comp.properties.get("Description", ""),
                    "PortCount": len(comp.ports),
                    "IsMapped": "Yes" if comp.is_mapped else "No",
                    "MappingNotes": comp.mapping_notes,
                })

        logger.info(f"Consolidated CSV components written: {csv_path}")
        return csv_path

    def _write_consolidated_lines_csv(self, pipeline_register: list[dict[str, Any]]) -> Path:
        """Export master pipeline register to CSV."""
        import csv
        csv_path = self.output_dir / "consolidated_lines.csv"

        fieldnames = [
            "LineNumber", "PipingSpec", "NominalSizes", "ComponentCount",
            "Drawings", "IsMultiDrawing"
        ]

        with open(csv_path, "w", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=fieldnames)
            writer.writeheader()
            for row in pipeline_register:
                writer.writerow({
                    "LineNumber": row["line_number"],
                    "PipingSpec": row["spec"],
                    "NominalSizes": "; ".join(row["sizes"]),
                    "ComponentCount": row["component_count"],
                    "Drawings": "; ".join(row["drawings"]),
                    "IsMultiDrawing": "Yes" if row["is_multi_drawing"] else "No",
                })

        logger.info(f"Consolidated CSV lines written: {csv_path}")
        return csv_path

    def _write_consolidated_database(
        self, components: list[Plant3DComponent], connections: list[dict]
    ) -> Path:
        """Write consolidated SQLite database across all drawings."""
        db_path = self.output_dir / "consolidated_project.db"
        if db_path.exists():
            db_path.unlink()

        conn = sqlite3.connect(str(db_path))
        cursor = conn.cursor()

        # Schema with SourceDrawing column
        cursor.execute("""
            CREATE TABLE IF NOT EXISTS PipingComponents (
                PnPID INTEGER PRIMARY KEY AUTOINCREMENT,
                SourceDrawing TEXT,
                SourceHandle TEXT,
                SourceBlock TEXT,
                Plant3DClass TEXT,
                PartFamily TEXT,
                PartSize TEXT,
                PositionX REAL,
                PositionY REAL,
                PositionZ REAL,
                Rotation REAL,
                LineNumberTag TEXT,
                PipingSpec TEXT,
                Material TEXT,
                Tag TEXT,
                Description TEXT,
                IsMapped INTEGER,
                MappingNotes TEXT
            )
        """)

        cursor.execute("""
            CREATE TABLE IF NOT EXISTS Connections (
                ConnectionID INTEGER PRIMARY KEY AUTOINCREMENT,
                SourceDrawing TEXT,
                FromHandle TEXT,
                ToHandle TEXT,
                Distance REAL,
                ConnectionType TEXT
            )
        """)

        cursor.execute("""
            CREATE TABLE IF NOT EXISTS DrawingSummary (
                DrawingName TEXT PRIMARY KEY,
                TotalEntities INTEGER,
                TotalComponents INTEGER,
                MappedComponents INTEGER,
                SuccessRate REAL,
                DurationSec REAL
            )
        """)

        for comp in components:
            cursor.execute("""
                INSERT INTO PipingComponents (
                    SourceDrawing, SourceHandle, SourceBlock, Plant3DClass,
                    PartFamily, PartSize, PositionX, PositionY, PositionZ,
                    Rotation, LineNumberTag, PipingSpec, Material, Tag,
                    Description, IsMapped, MappingNotes
                ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """, (
                comp.properties.get("AP_SourceDrawing", ""),
                comp.source_handle,
                comp.source_block_name,
                comp.plant3d_class,
                comp.plant3d_part_family,
                comp.plant3d_part_size,
                comp.position[0],
                comp.position[1],
                comp.position[2],
                comp.rotation,
                comp.properties.get("LineNumberTag", ""),
                comp.properties.get("PipingSpec", ""),
                comp.properties.get("Material", ""),
                comp.properties.get("Tag", ""),
                comp.properties.get("Description", ""),
                1 if comp.is_mapped else 0,
                comp.mapping_notes,
            ))

        for c in connections:
            cursor.execute("""
                INSERT INTO Connections (
                    SourceDrawing, FromHandle, ToHandle, Distance, ConnectionType
                ) VALUES (?, ?, ?, ?, ?)
            """, (
                c.get("drawing", ""),
                c.get("from_handle", ""),
                c.get("to_handle", ""),
                c.get("distance", 0.0),
                c.get("type", "JOINT_ID"),
            ))

        conn.commit()
        conn.close()
        logger.info(f"Consolidated SQLite database written: {db_path}")
        return db_path

    def _generate_consolidated_html(
        self,
        drawings: list[DrawingResult],
        master_bom: list[dict],
        pipeline_register: list[dict],
        pid_results: Optional[dict] = None,
    ) -> Path:
        """Generate interactive HTML dashboard for the batch migration."""
        html_path = self.output_dir / "consolidated_report.html"

        total_drawings = len(drawings)
        total_comp = sum(d.components_count for d in drawings)
        total_mapped = sum(d.mapped_count for d in drawings)
        overall_rate = round((total_mapped / total_comp * 100), 1) if total_comp > 0 else 100.0
        unique_lines = len(pipeline_register)
        cross_lines = sum(1 for p in pipeline_register if p["is_multi_drawing"])

        stats = {
            "total_drawings": total_drawings,
            "total_components": total_comp,
            "mapped_components": total_mapped,
            "success_rate": overall_rate,
            "unique_lines": unique_lines,
            "cross_drawing_lines": cross_lines,
        }

        pid_summary = pid_results.get("summary") if pid_results else None
        pid_items = pid_results.get("items", []) if pid_results else []

        template = Template(CONSOLIDATED_HTML_TEMPLATE)
        html_out = template.render(
            project_name=self.project_name,
            generated_at=datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
            source_folder=str(self.input_dir),
            stats=stats,
            drawings=drawings,
            master_bom=master_bom,
            pipeline_register=pipeline_register,
            pid_summary=pid_summary,
            pid_items=pid_items,
            pid_csv_exists=(self.output_dir / "pid_reconciliation.csv").exists(),
        )

        with open(html_path, "w", encoding="utf-8") as f:
            f.write(html_out)

        logger.info(f"Consolidated HTML report written: {html_path}")
        return html_path

    def _generate_project_summary(
        self,
        drawings: list[DrawingResult],
        master_bom: list[dict],
        pipeline_register: list[dict],
        pid_results: Optional[dict] = None,
    ) -> dict[str, Any]:
        """Generate machine-readable project overview JSON."""
        json_path = self.output_dir / "project_summary.json"

        total_comp = sum(d.components_count for d in drawings)
        total_mapped = sum(d.mapped_count for d in drawings)

        data = {
            "project_name": self.project_name,
            "timestamp": datetime.now().isoformat(),
            "source_folder": str(self.input_dir),
            "statistics": {
                "total_drawings": len(drawings),
                "successful_drawings": sum(1 for d in drawings if d.status == "SUCCESS"),
                "total_components": total_comp,
                "mapped_components": total_mapped,
                "unmapped_components": total_comp - total_mapped,
                "overall_success_rate": round(total_mapped / total_comp * 100, 1) if total_comp > 0 else 100.0,
                "unique_pipelines": len(pipeline_register),
                "cross_drawing_pipelines": sum(1 for p in pipeline_register if p["is_multi_drawing"]),
            },
            "drawings": [
                {
                    "file_name": d.file_name,
                    "status": d.status,
                    "entities": d.entities_count,
                    "components": d.components_count,
                    "mapped": d.mapped_count,
                    "success_rate": d.success_rate,
                    "pipelines": d.lines_count,
                    "duration_sec": round(d.duration_sec, 2),
                    "error": d.error_message,
                }
                for d in drawings
            ],
            "master_bom_summary": [
                {
                    "class": b["plant3d_class"],
                    "family": b["part_family"],
                    "size": b["size"],
                    "spec": b["spec"],
                    "quantity": b["quantity"],
                }
                for b in master_bom
            ],
            "pipeline_register": [
                {
                    "line_number": p["line_number"],
                    "spec": p["spec"],
                    "sizes": p["sizes"],
                    "component_count": p["component_count"],
                    "drawings": p["drawings"],
                    "cross_drawing": p["is_multi_drawing"],
                }
                for p in pipeline_register
            ],
            "pid_reconciliation": pid_results.get("summary") if pid_results else None,
        }

        with open(json_path, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)

        logger.info(f"Project summary JSON written: {json_path}")
        return data
