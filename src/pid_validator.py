"""
pid_validator.py — P&ID Cross-Referencing & Line List Validation Module

Reconciles 3D AutoPLANT/Plant 3D models against 2D P&ID engineering line lists.
Identifies:
- Unmodeled P&ID lines (lines on P&ID but missing in 3D model)
- Orphan 3D lines (lines modeled in 3D but missing from P&ID line list)
- Spec discrepancies (e.g. 3D modeled in CS150, P&ID specifies CS300)
- Size discrepancies (e.g. 3D modeled in 4", P&ID specifies 6")
"""

import csv
import logging
import re
from pathlib import Path
from typing import Any, Optional

import pandas as pd

from .component_mapper import Plant3DComponent
from .config_manager import ConfigManager

logger = logging.getLogger(__name__)


class PIDValidator:
    """Reconciles 3D piping models with 2D P&ID line lists."""

    # Candidate column names for auto-detection
    COL_PATTERNS = {
        "line_number": [
            r"^line[_\s]*number", r"^line[_\s]*no", r"^line[_\s]*tag",
            r"^tag", r"^pipe[_\s]*line", r"^line[_\s]*id", r"^linenumber"
        ],
        "spec": [
            r"^piping[_\s]*spec", r"^spec(ification)?$", r"^class$", r"^pipingspec"
        ],
        "size": [
            r"^nominal[_\s]*size", r"^size$", r"^nps$", r"^diameter$",
            r"^dn$", r"^pipe[_\s]*size"
        ],
        "service": [
            r"^service[_\s]*desc", r"^service$", r"^fluid$", r"^medium$"
        ],
        "insulation": [
            r"^insul(ation)?([_\s]*type)?$", r"^insulation[_\s]*thickness"
        ],
        "pid_dwg": [
            r"^p&id([_\s]*dwg)?", r"^pid([_\s]*drawing)?$", r"^drawing$", r"^dwg[_\s]*no"
        ],
        "from_equip": [
            r"^from([_\s]*equip)?$", r"^origin$"
        ],
        "to_equip": [
            r"^to([_\s]*equip)?$", r"^destination$"
        ],
    }

    def __init__(self, pid_file_path: Optional[str] = None, config: Optional[ConfigManager] = None):
        """
        Initialize the P&ID validator.

        Args:
            pid_file_path: Path to CSV, TSV, or XLSX line list file.
            config: Optional ConfigManager for spec translation.
        """
        self.config = config or ConfigManager()
        self.pid_df: Optional[pd.DataFrame] = None
        self.column_map: dict[str, str] = {}

        if pid_file_path:
            self.load_pid_file(pid_file_path)

    @staticmethod
    def normalize_tag(tag: str) -> str:
        """
        Normalize a line number tag for comparison.
        E.g. '6"-CS150-001' -> '6-CS150-001', removes quotes, extra spaces, upper-cases.
        """
        if not tag:
            return ""
        s = str(tag).strip().upper()
        # Remove quotes and inch symbols
        s = re.sub(r'[\'"]', '', s)
        s = re.sub(r'\s+', '', s)
        return s

    def load_pid_file(self, file_path: str) -> None:
        """Load P&ID line list from file."""
        p = Path(file_path)
        if not p.exists():
            raise FileNotFoundError(f"P&ID line list file not found: {file_path}")

        suffix = p.suffix.lower()
        if suffix in (".xlsx", ".xls"):
            df = pd.read_excel(p)
        elif suffix in (".tsv", ".tab"):
            df = pd.read_csv(p, sep="\t")
        else:
            # Detect separator (comma or semicolon)
            with open(p, "r", encoding="utf-8", errors="replace") as f:
                first_line = f.readline()
                sep = ";" if ";" in first_line and "," not in first_line else ","
            df = pd.read_csv(p, sep=sep)

        # Clean string columns
        for col in df.columns:
            if df[col].dtype == object:
                df[col] = df[col].astype(str).str.strip()

        self.pid_df = df
        self._detect_columns()
        logger.info(f"Loaded P&ID line list with {len(df)} lines from: {file_path}")

    def _detect_columns(self) -> None:
        """Auto-detect columns in the P&ID dataframe."""
        if self.pid_df is None or self.pid_df.empty:
            return

        self.column_map = {}
        for std_key, patterns in self.COL_PATTERNS.items():
            for col in self.pid_df.columns:
                col_clean = str(col).strip()
                for pat in patterns:
                    if re.search(pat, col_clean, re.IGNORECASE):
                        self.column_map[std_key] = col
                        break
                if std_key in self.column_map:
                    break

        logger.debug(f"Detected P&ID columns: {self.column_map}")

    def reconcile(
        self, mapped_components: list[Plant3DComponent]
    ) -> dict[str, Any]:
        """
        Reconcile 3D components against the P&ID line list.

        Args:
            mapped_components: List of Plant3DComponent objects.

        Returns:
            Dictionary containing audit summary and reconciliation details.
        """
        if self.pid_df is None or self.pid_df.empty:
            return {
                "status": "NO_PID_DATA",
                "summary": {},
                "items": [],
            }

        line_col = self.column_map.get("line_number")
        if not line_col:
            logger.warning("No line number column identified in P&ID line list.")
            return {
                "status": "MISSING_LINE_COLUMN",
                "summary": {},
                "items": [],
            }

        # 1. Aggregate 3D line data
        lines_3d: dict[str, dict[str, Any]] = {}
        for comp in mapped_components:
            raw_ln = comp.properties.get("LineNumberTag", "")
            if not raw_ln:
                continue
            norm_ln = self.normalize_tag(raw_ln)
            if norm_ln not in lines_3d:
                lines_3d[norm_ln] = {
                    "raw_line": raw_ln,
                    "specs": set(),
                    "sizes": set(),
                    "services": set(),
                    "insulations": set(),
                    "component_count": 0,
                    "valves": 0,
                    "components": [],
                }
            item = lines_3d[norm_ln]
            item["component_count"] += 1
            spec = comp.properties.get("PipingSpec", "")
            if spec:
                item["specs"].add(spec)
            sz = comp.plant3d_part_size or comp.properties.get("NominalDiameter", "")
            if sz:
                item["sizes"].add(sz)
            srv = comp.properties.get("Service", "")
            if srv:
                item["services"].add(srv)
            ins = comp.properties.get("InsulationType", "")
            if ins:
                item["insulations"].add(ins)
            if comp.plant3d_class == "Valve":
                item["valves"] += 1

        # 2. Build normalized P&ID lookup
        pid_lookup: dict[str, dict[str, Any]] = {}
        spec_col = self.column_map.get("spec")
        size_col = self.column_map.get("size")
        service_col = self.column_map.get("service")
        insul_col = self.column_map.get("insulation")
        dwg_col = self.column_map.get("pid_dwg")
        from_col = self.column_map.get("from_equip")
        to_col = self.column_map.get("to_equip")

        for idx, row in self.pid_df.iterrows():
            raw_tag = str(row[line_col]).strip()
            norm_tag = self.normalize_tag(raw_tag)
            if not norm_tag or norm_tag.lower() == "nan":
                continue

            pid_lookup[norm_tag] = {
                "raw_line": raw_tag,
                "spec": str(row[spec_col]).strip() if spec_col and pd.notna(row[spec_col]) else "",
                "size": str(row[size_col]).strip() if size_col and pd.notna(row[size_col]) else "",
                "service": str(row[service_col]).strip() if service_col and pd.notna(row[service_col]) else "",
                "insulation": str(row[insul_col]).strip() if insul_col and pd.notna(row[insul_col]) else "",
                "pid_dwg": str(row[dwg_col]).strip() if dwg_col and pd.notna(row[dwg_col]) else "",
                "from": str(row[from_col]).strip() if from_col and pd.notna(row[from_col]) else "",
                "to": str(row[to_col]).strip() if to_col and pd.notna(row[to_col]) else "",
                "row_index": idx,
            }

        # 3. Reconcile both sets
        all_norm_lines = sorted(set(lines_3d.keys()) | set(pid_lookup.keys()))
        reconciliation_items = []

        matched_count = 0
        spec_mismatch_count = 0
        size_mismatch_count = 0
        not_in_pid_count = 0
        not_in_3d_count = 0

        for norm_ln in all_norm_lines:
            in_3d = norm_ln in lines_3d
            in_pid = norm_ln in pid_lookup

            data_3d = lines_3d.get(norm_ln, {})
            data_pid = pid_lookup.get(norm_ln, {})

            display_line = data_3d.get("raw_line") or data_pid.get("raw_line") or norm_ln

            if in_3d and in_pid:
                # Compare Spec
                p3d_specs = data_3d["specs"]
                pid_spec = data_pid["spec"]
                # Translate PID spec if config defines it
                mapped_pid_spec = self.config.map_spec(pid_spec) if pid_spec else ""
                spec_ok = True
                if pid_spec and p3d_specs:
                    spec_ok = any(
                        s.upper() == pid_spec.upper() or s.upper() == mapped_pid_spec.upper()
                        for s in p3d_specs
                    )

                # Compare Size
                p3d_sizes = data_3d["sizes"]
                pid_size = data_pid["size"]
                norm_pid_size = self.normalize_tag(pid_size)
                size_ok = True
                if pid_size and p3d_sizes:
                    size_ok = any(
                        self.normalize_tag(s) == norm_pid_size
                        for s in p3d_sizes
                    )

                if not spec_ok:
                    status = "SPEC_MISMATCH"
                    notes = f"Spec difference: 3D has {','.join(p3d_specs)}, P&ID specifies {pid_spec}"
                    spec_mismatch_count += 1
                elif not size_ok:
                    status = "SIZE_MISMATCH"
                    notes = f"Size difference: 3D has {','.join(p3d_sizes)}, P&ID specifies {pid_size}"
                    size_mismatch_count += 1
                else:
                    status = "MATCHED"
                    notes = "Fully verified against P&ID"
                    matched_count += 1

            elif in_3d and not in_pid:
                status = "3D_ONLY"
                notes = "Modeled in 3D AutoPLANT model, but not listed on P&ID line list"
                not_in_pid_count += 1
            else:
                status = "PID_ONLY"
                notes = "Listed on P&ID line list, but no 3D piping components found"
                not_in_3d_count += 1

            reconciliation_items.append({
                "line_number": display_line,
                "status": status,
                "status_badge": self._status_badge_class(status),
                "in_3d": in_3d,
                "in_pid": in_pid,
                "spec_3d": ", ".join(data_3d.get("specs", [])) if in_3d else "-",
                "spec_pid": data_pid.get("spec", "-") if in_pid else "-",
                "size_3d": ", ".join(data_3d.get("sizes", [])) if in_3d else "-",
                "size_pid": data_pid.get("size", "-") if in_pid else "-",
                "component_count_3d": data_3d.get("component_count", 0),
                "valves_3d": data_3d.get("valves", 0),
                "pid_drawing": data_pid.get("pid_dwg", "-") if in_pid else "-",
                "from_equip": data_pid.get("from", "-") if in_pid else "-",
                "to_equip": data_pid.get("to", "-") if in_pid else "-",
                "notes": notes,
            })

        total_3d = len(lines_3d)
        total_pid = len(pid_lookup)
        compliance_pct = round((matched_count / total_3d * 100), 1) if total_3d > 0 else 0.0

        summary = {
            "total_3d_lines": total_3d,
            "total_pid_lines": total_pid,
            "matched_lines": matched_count,
            "spec_mismatches": spec_mismatch_count,
            "size_mismatches": size_mismatch_count,
            "not_in_pid": not_in_pid_count,
            "not_in_3d": not_in_3d_count,
            "compliance_rate": compliance_pct,
        }

        return {
            "status": "SUCCESS",
            "summary": summary,
            "items": reconciliation_items,
        }

    @staticmethod
    def _status_badge_class(status: str) -> str:
        """CSS class helper for status badges."""
        mapping = {
            "MATCHED": "badge-green",
            "SPEC_MISMATCH": "badge-amber",
            "SIZE_MISMATCH": "badge-amber",
            "3D_ONLY": "badge-blue",
            "PID_ONLY": "badge-red",
        }
        return mapping.get(status, "badge-gray")

    def export_csv(self, reconciliation_result: dict[str, Any], output_path: str) -> Path:
        """Export reconciliation audit results to CSV."""
        out = Path(output_path)
        out.parent.mkdir(parents=True, exist_ok=True)

        items = reconciliation_result.get("items", [])
        fieldnames = [
            "LineNumber", "Status", "In3DModel", "InPIDLineList",
            "Spec_3D", "Spec_PID", "Size_3D", "Size_PID",
            "ComponentCount_3D", "Valves_3D", "PID_Drawing",
            "From_Equipment", "To_Equipment", "Notes"
        ]

        with open(out, "w", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=fieldnames)
            writer.writeheader()
            for it in items:
                writer.writerow({
                    "LineNumber": it["line_number"],
                    "Status": it["status"],
                    "In3DModel": "Yes" if it["in_3d"] else "No",
                    "InPIDLineList": "Yes" if it["in_pid"] else "No",
                    "Spec_3D": it["spec_3d"],
                    "Spec_PID": it["spec_pid"],
                    "Size_3D": it["size_3d"],
                    "Size_PID": it["size_pid"],
                    "ComponentCount_3D": it["component_count_3d"],
                    "Valves_3D": it["valves_3d"],
                    "PID_Drawing": it["pid_drawing"],
                    "From_Equipment": it["from_equip"],
                    "To_Equipment": it["to_equip"],
                    "Notes": it["notes"],
                })

        logger.info(f"P&ID reconciliation CSV written: {out}")
        return out
