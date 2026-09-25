"""
config_manager.py — Configuration and Spec/Catalog Mapping Manager

Handles loading, validating, and applying custom configurations for:
- AutoPLANT Spec -> Plant 3D Spec mapping
- Block name / keyword -> Plant 3D Part Family overrides
- Custom attribute-to-property mapping
- End-type translation mapping
- Nominal size normalization overrides
- Service code extraction & description mapping
"""

import json
import logging
import os
import re
from pathlib import Path
from typing import Any, Optional

logger = logging.getLogger(__name__)

# Optional PyYAML support
try:
    import yaml
    HAS_YAML = True
except ImportError:
    HAS_YAML = False


DEFAULT_CONFIG: dict[str, Any] = {
    "version": "1.0",
    "description": "AP2P3D AutoPLANT to AutoCAD Plant 3D Mapping Configuration",
    "units": "imperial",         # "imperial" or "metric"
    "tolerance": 0.1,             # Drawing connection tolerance

    # AutoPLANT Spec -> Plant 3D Spec mapping
    "spec_mapping": {
        "MMCS150": "CS150_Metric",
        "CS150": "CS150",
        "CS300": "CS300",
        "CS600": "CS600",
        "150LB_CS": "CS150",
        "300LB_CS": "CS300",
        "SS150": "SS150_Metric",
        "SS300": "SS300_Metric",
        "SS304_150": "SS150",
        "SS316_150": "SS150",
        "304SS_150": "SS150",
        "316SS_150": "SS150",
        "DEFAULT": "CS150",       # Fallback spec if source spec is empty or unmapped
    },

    # Service code definitions (extracted from line number prefixes e.g. "6\"-CW-1001-CS150")
    "services": {
        "CW": "Cooling Water",
        "CWR": "Cooling Water Return",
        "CWS": "Cooling Water Supply",
        "PW": "Potable Water",
        "RW": "Raw Water",
        "FW": "Fire Water",
        "STM": "Steam",
        "LPS": "Low Pressure Steam",
        "MPS": "Medium Pressure Steam",
        "HPS": "High Pressure Steam",
        "SC": "Steam Condensate",
        "IA": "Instrument Air",
        "PA": "Plant Air",
        "N2": "Nitrogen",
        "FG": "Fuel Gas",
        "FO": "Fuel Oil",
        "P": "Process",
        "DR": "Drain",
        "VENT": "Vent",
        "FLR": "Flare",
    },

    # Custom part family overrides based on block name patterns or description keywords
    "part_family_overrides": [
        {
            "match_block": ["*BALL*", "*BV*"],
            "match_description": ["*BALL*"],
            "plant3d_class": "Valve",
            "part_family": "Ball Valve",
        },
        {
            "match_block": ["*GATE*", "*GV*"],
            "match_description": ["*GATE*"],
            "plant3d_class": "Valve",
            "part_family": "Gate Valve",
        },
        {
            "match_block": ["*GLOBE*", "*GLV*"],
            "match_description": ["*GLOBE*"],
            "plant3d_class": "Valve",
            "part_family": "Globe Valve",
        },
        {
            "match_block": ["*CHECK*", "*CV*", "*NRV*"],
            "match_description": ["*CHECK*", "*NON RETURN*"],
            "plant3d_class": "Valve",
            "part_family": "Check Valve",
        },
        {
            "match_block": ["*BFV*", "*BUTTERFLY*"],
            "match_description": ["*BUTTERFLY*"],
            "plant3d_class": "Valve",
            "part_family": "Butterfly Valve",
        },
        {
            "match_block": ["*STRAINER*", "*STR*"],
            "match_description": ["*STRAINER*", "*Y-STR*"],
            "plant3d_class": "InlineAsset",
            "part_family": "Strainer - Y Type",
        },
        {
            "match_block": ["*EXP*JNT*", "*FLEX*"],
            "match_description": ["*EXPANSION JOINT*", "*FLEXIBLE*"],
            "plant3d_class": "InlineAsset",
            "part_family": "Expansion Joint",
        },
    ],

    # Custom AutoPLANT attribute -> Plant 3D property name mappings
    "property_mapping": {
        "line_number": "LineNumberTag",
        "spec": "PipingSpec",
        "nominal_size": "NominalDiameter",
        "nominal_size_2": "NominalDiameter2",
        "component_tag": "Tag",
        "material": "Material",
        "schedule": "Schedule",
        "rating": "PressureRating",
        "end_type": "EndType1",
        "insulation_type": "InsulationType",
        "insulation_thickness": "InsulationThickness",
        "description": "Description",
        "weight": "Weight",
        "commodity_code": "PartSizeShortDescription",
    },

    # End type code translations
    "end_type_mapping": {
        "BW": "Butt-Weld",
        "SW": "Socket-Weld",
        "THD": "Threaded",
        "SCR": "Threaded",
        "FLG": "Flanged",
        "FF": "Flat Face Flanged",
        "RF": "Raised Face Flanged",
        "RTJ": "Ring Type Joint Flanged",
        "GRV": "Grooved",
        "COMP": "Compression",
        "PL": "Plain End",
        "PE": "Plain End",
        "BE": "Beveled End",
    },

    # Custom nominal size overrides (e.g. non-standard conversions)
    "nominal_size_overrides": {},
}


class ConfigManager:
    """Manages AP2P3D configuration and mapping rules."""

    def __init__(self, config_source: Optional[Any] = None, spec_map_cli: Optional[str] = None):
        """
        Initialize the configuration manager.

        Args:
            config_source: Path to JSON/YAML file, or dict of configuration options.
            spec_map_cli: Optional CLI spec mapping string, e.g. "MMCS150=CS150_Metric;SS150=SS150".
        """
        # Start with a deep copy of the default config
        self.config = json.loads(json.dumps(DEFAULT_CONFIG))

        if config_source:
            self.load(config_source)

        if spec_map_cli:
            self._apply_spec_map_cli(spec_map_cli)

    def load(self, config_source: Any) -> None:
        """Load configuration from a file or dictionary."""
        if isinstance(config_source, dict):
            self._merge_config(self.config, config_source)
            logger.info("Loaded in-memory configuration dictionary")
            return

        path = Path(config_source)
        if not path.exists():
            raise FileNotFoundError(f"Configuration file not found: {path}")

        content = path.read_text(encoding="utf-8")
        loaded_data = None

        if path.suffix.lower() in (".yaml", ".yml"):
            if not HAS_YAML:
                raise ImportError(
                    "PyYAML is required to parse YAML config files. "
                    "Install with: pip install pyyaml"
                )
            loaded_data = yaml.safe_load(content)
        else:
            loaded_data = json.loads(content)

        if isinstance(loaded_data, dict):
            self._merge_config(self.config, loaded_data)
            logger.info(f"Loaded configuration from: {path}")
        else:
            raise ValueError(f"Invalid config structure in {path}; must be a JSON/YAML object.")

    def _merge_config(self, base: dict, override: dict) -> None:
        """Recursively merge override dictionary into base."""
        for key, val in override.items():
            if isinstance(val, dict) and key in base and isinstance(base[key], dict):
                self._merge_config(base[key], val)
            else:
                base[key] = val

    def _apply_spec_map_cli(self, spec_map_cli: str) -> None:
        """Parse and apply CLI spec mapping string like 'A=B;C=D' or 'A=B,C=D'."""
        pairs = re.split(r"[;,]", spec_map_cli)
        spec_mapping = self.config.setdefault("spec_mapping", {})
        for pair in pairs:
            if "=" in pair:
                src, dst = pair.split("=", 1)
                src = src.strip().upper()
                dst = dst.strip()
                if src and dst:
                    spec_mapping[src] = dst
                    logger.debug(f"CLI Spec override: '{src}' -> '{dst}'")

    @property
    def units(self) -> str:
        return self.config.get("units", "imperial")

    @property
    def tolerance(self) -> float:
        return float(self.config.get("tolerance", 0.1))

    def map_spec(self, ap_spec: str) -> str:
        """
        Map AutoPLANT spec name to Plant 3D spec name.

        Args:
            ap_spec: AutoPLANT spec string (e.g. "MMCS150", "CS150", "150LB_CS").

        Returns:
            Mapped Plant 3D spec name.
        """
        if not ap_spec:
            return self.config.get("spec_mapping", {}).get("DEFAULT", "CS150")

        clean_spec = ap_spec.strip()
        upper_spec = clean_spec.upper()
        mapping = self.config.get("spec_mapping", {})

        # Direct exact match (case-insensitive)
        for k, v in mapping.items():
            if k.upper() == upper_spec:
                return v

        # Fuzzy matching: check if any key is contained in spec
        for k, v in mapping.items():
            if k != "DEFAULT" and k.upper() in upper_spec:
                return v

        # Fallback to original spec or default
        return clean_spec if clean_spec else mapping.get("DEFAULT", "CS150")

    def match_part_family_override(
        self, block_name: str, description: str = ""
    ) -> Optional[tuple[str, str]]:
        """
        Check if any custom part family override applies.

        Returns:
            (plant3d_class, part_family) or None.
        """
        block_upper = (block_name or "").upper()
        desc_upper = (description or "").upper()

        overrides = self.config.get("part_family_overrides", [])
        for rule in overrides:
            match_block = rule.get("match_block", [])
            match_desc = rule.get("match_description", [])

            block_matched = False
            if match_block:
                for pat in match_block:
                    regex = "^" + pat.replace("*", ".*").replace("?", ".") + "$"
                    if re.match(regex, block_upper):
                        block_matched = True
                        break

            desc_matched = False
            if match_desc:
                for pat in match_desc:
                    regex = "^" + pat.replace("*", ".*").replace("?", ".") + "$"
                    if re.match(regex, desc_upper):
                        desc_matched = True
                        break

            if block_matched or desc_matched:
                p3d_class = rule.get("plant3d_class", "PipeFitting")
                part_fam = rule.get("part_family", "")
                if part_fam:
                    return p3d_class, part_fam

        return None

    def map_end_type(self, end_type: str) -> str:
        """Map end-type code to descriptive Plant 3D string."""
        if not end_type:
            return ""
        clean = end_type.strip().upper()
        mapping = self.config.get("end_type_mapping", {})
        return mapping.get(clean, end_type)

    def extract_service(self, line_number: str) -> str:
        """
        Extract and translate service description from a line number.

        E.g.: "6\"-CW-1001-CS150" -> "Cooling Water"
              "P-1002" -> "Process"
        """
        if not line_number:
            return ""

        services = self.config.get("services", {})
        # Split tokens by hyphens, underscores, or spaces
        tokens = re.split(r"[-_\s/]+", line_number.strip().upper())

        for token in tokens:
            if token in services:
                return services[token]

        return ""

    def get_property_mapping(self) -> dict[str, str]:
        """Return the dictionary of AutoPLANT -> Plant 3D property mappings."""
        return self.config.get("property_mapping", {})

    def get_nominal_size_override(self, raw_size: str) -> Optional[str]:
        """Check for custom nominal size overrides."""
        clean = raw_size.strip().upper()
        return self.config.get("nominal_size_overrides", {}).get(clean)

    def export_template(self, output_path: str) -> Path:
        """Write out a formatted default configuration template file."""
        out_file = Path(output_path)
        out_file.parent.mkdir(parents=True, exist_ok=True)

        if out_file.suffix.lower() in (".yaml", ".yml") and HAS_YAML:
            with open(out_file, "w", encoding="utf-8") as f:
                yaml.dump(self.config, f, default_flow_style=False, sort_keys=False)
        else:
            with open(out_file, "w", encoding="utf-8") as f:
                json.dump(self.config, f, indent=2)

        logger.info(f"Generated default configuration template at: {out_file}")
        return out_file
