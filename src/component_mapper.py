"""
component_mapper.py — AutoPLANT → Plant 3D Component Mapping

Maps AutoPLANT component types, attributes, and naming conventions
to their AutoCAD Plant 3D equivalents.
"""

import logging
from dataclasses import dataclass, field
from typing import Optional

from .autoplant_extractor import PipingComponent, ComponentType
from .config_manager import ConfigManager

logger = logging.getLogger(__name__)


@dataclass
class Plant3DComponent:
    """Represents a component mapped to Plant 3D format."""
    # Source reference
    source_handle: str
    source_block_name: str

    # Plant 3D identity
    plant3d_class: str         # e.g., "PipeRun", "PipeElbow", "PipeTee"
    plant3d_part_family: str   # e.g., "Elbow - LR", "Tee - Equal"
    plant3d_part_size: str     # e.g., "4"

    # Position & orientation
    position: tuple = (0.0, 0.0, 0.0)
    rotation: float = 0.0

    # Plant 3D properties
    properties: dict = field(default_factory=dict)

    # Mapping status
    is_mapped: bool = True
    mapping_notes: str = ""

    # Ports and geometry
    ports: list = field(default_factory=list)
    center_point: Optional[tuple] = None
    pipe_point: Optional[tuple] = None
    component_type: str = ""

    def to_dict(self) -> dict:
        """Convert to dictionary for JSON serialization."""
        return {
            "source_handle": self.source_handle,
            "source_block_name": self.source_block_name,
            "plant3d_class": self.plant3d_class,
            "plant3d_part_family": self.plant3d_part_family,
            "plant3d_part_size": self.plant3d_part_size,
            "position": list(self.position),
            "rotation": self.rotation,
            "properties": self.properties,
            "is_mapped": self.is_mapped,
            "mapping_notes": self.mapping_notes,
            "ports": self.ports,
            "center_point": list(self.center_point) if self.center_point else None,
            "pipe_point": list(self.pipe_point) if self.pipe_point else None,
            "component_type": self.component_type,
        }


class ComponentMapper:
    """
    Maps AutoPLANT piping components to AutoCAD Plant 3D equivalents.

    Handles component type mapping, attribute translation, size normalization,
    and unit conversion.
    """

    # AutoPLANT ComponentType → Plant 3D class mapping
    COMPONENT_TYPE_MAP: dict[ComponentType, dict] = {
        ComponentType.PIPE: {
            "class": "PipeRun",
            "part_family": "Pipe",
            "catalog_part": "Pipe",
        },
        ComponentType.ELBOW: {
            "class": "PipeFitting",
            "part_family": "Elbow - LR",
            "catalog_part": "Elbow",
        },
        ComponentType.TEE: {
            "class": "PipeFitting",
            "part_family": "Tee - Equal",
            "catalog_part": "Tee",
        },
        ComponentType.REDUCER: {
            "class": "PipeFitting",
            "part_family": "Reducer - Concentric",
            "catalog_part": "Reducer",
        },
        ComponentType.FLANGE: {
            "class": "PipeFitting",
            "part_family": "Flange - Weld Neck",
            "catalog_part": "Flange",
        },
        ComponentType.VALVE: {
            "class": "Valve",
            "part_family": "Gate Valve",
            "catalog_part": "Valve",
        },
        ComponentType.GASKET: {
            "class": "PipeFitting",
            "part_family": "Gasket",
            "catalog_part": "Gasket",
        },
        ComponentType.BOLT_SET: {
            "class": "PipeFitting",
            "part_family": "Bolt Set",
            "catalog_part": "BoltSet",
        },
        ComponentType.CAP: {
            "class": "PipeFitting",
            "part_family": "Cap",
            "catalog_part": "Cap",
        },
        ComponentType.COUPLING: {
            "class": "PipeFitting",
            "part_family": "Coupling",
            "catalog_part": "Coupling",
        },
        ComponentType.CROSS: {
            "class": "PipeFitting",
            "part_family": "Cross",
            "catalog_part": "Cross",
        },
        ComponentType.OLET: {
            "class": "PipeFitting",
            "part_family": "Weldolet",
            "catalog_part": "Olet",
        },
        ComponentType.WELD: {
            "class": "PipeFitting",
            "part_family": "Weld",
            "catalog_part": "Weld",
        },
        ComponentType.SUPPORT: {
            "class": "Support",
            "part_family": "Pipe Support",
            "catalog_part": "Support",
        },
        ComponentType.INSTRUMENT: {
            "class": "InlineAsset",
            "part_family": "Instrument",
            "catalog_part": "Instrument",
        },
        ComponentType.EQUIPMENT_NOZZLE: {
            "class": "EquipmentNozzle",
            "part_family": "Nozzle",
            "catalog_part": "Nozzle",
        },
        ComponentType.SPECIALTY: {
            "class": "InlineAsset",
            "part_family": "Specialty Item",
            "catalog_part": "Specialty",
        },
        ComponentType.UNKNOWN: {
            "class": "InlineAsset",
            "part_family": "Unknown",
            "catalog_part": "Unknown",
        },
    }

    # AutoPLANT attribute → Plant 3D property name mapping
    PROPERTY_MAP: dict[str, str] = {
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
    }

    # Plant 3D end type mapping
    END_TYPE_MAP: dict[str, str] = {
        "BW": "Butt-Weld",
        "BUTT WELD": "Butt-Weld",
        "BUTTWELD": "Butt-Weld",
        "SW": "Socket-Weld",
        "SOCKET WELD": "Socket-Weld",
        "SOCKETWELD": "Socket-Weld",
        "THD": "Threaded",
        "THREAD": "Threaded",
        "THREADED": "Threaded",
        "SCREWED": "Threaded",
        "FLG": "Flanged",
        "FLANGE": "Flanged",
        "FLANGED": "Flanged",
        "GROOVED": "Grooved",
        "GRV": "Grooved",
        "COMP": "Compression",
        "COMPRESSION": "Compression",
    }

    # Valve type refinement based on block name or description
    VALVE_TYPE_MAP: dict[str, str] = {
        "GATE": "Gate Valve",
        "GLOBE": "Globe Valve",
        "CHECK": "Check Valve",
        "BALL": "Ball Valve",
        "BUTTERFLY": "Butterfly Valve",
        "PLUG": "Plug Valve",
        "NEEDLE": "Needle Valve",
        "DIAPHRAGM": "Diaphragm Valve",
        "RELIEF": "Relief Valve",
        "SAFETY": "Safety Valve",
        "CONTROL": "Control Valve",
    }

    # Elbow type refinement
    ELBOW_TYPE_MAP: dict[str, str] = {
        "LR": "Elbow - LR",       # Long radius
        "SR": "Elbow - SR",       # Short radius
        "45": "Elbow - 45 Deg",
        "90": "Elbow - 90 Deg",
        "3D": "Elbow - 3D",       # 3D bend
        "5D": "Elbow - 5D",       # 5D bend
    }

    def __init__(self, unit_system: str = "imperial",
                 custom_type_map: Optional[dict] = None,
                 custom_property_map: Optional[dict] = None,
                 config: Optional[ConfigManager] = None):
        """
        Initialize the component mapper.

        Args:
            unit_system: "imperial" or "metric". Used for size normalization.
            custom_type_map: Optional overrides for component type mapping.
            custom_property_map: Optional overrides for property mapping.
            config: Optional ConfigManager instance for spec/family/service rules.
        """
        self.config = config or ConfigManager()
        if unit_system:
            self.unit_system = unit_system
        else:
            self.unit_system = self.config.units

        if custom_type_map:
            self.COMPONENT_TYPE_MAP.update(custom_type_map)
        if custom_property_map:
            self.PROPERTY_MAP.update(custom_property_map)
        elif self.config:
            self.PROPERTY_MAP.update(self.config.get_property_mapping())

    def map_components(
        self, components: list[PipingComponent]
    ) -> list[Plant3DComponent]:
        """
        Map a list of AutoPLANT components to Plant 3D format.

        Args:
            components: List of PipingComponent objects from extractor.

        Returns:
            List of Plant3DComponent objects.
        """
        mapped = []
        unmapped_count = 0

        for comp in components:
            p3d_comp = self._map_single_component(comp)
            mapped.append(p3d_comp)
            if not p3d_comp.is_mapped:
                unmapped_count += 1

        logger.info(
            f"Mapped {len(mapped)} components: "
            f"{len(mapped) - unmapped_count} successful, "
            f"{unmapped_count} need review"
        )
        return mapped

    def _map_single_component(
        self, comp: PipingComponent
    ) -> Plant3DComponent:
        """
        Map a single AutoPLANT component to Plant 3D format.

        Args:
            comp: PipingComponent from extractor.

        Returns:
            Plant3DComponent with mapped properties.
        """
        # 1. Check custom part family override from configuration
        override = self.config.match_part_family_override(comp.block_name, comp.description)
        if override:
            p3d_class, part_family = override
        else:
            # Get base mapping from component type
            type_info = self.COMPONENT_TYPE_MAP.get(
                comp.component_type,
                self.COMPONENT_TYPE_MAP[ComponentType.UNKNOWN]
            )
            p3d_class = type_info["class"]
            # Refine part family based on specific component characteristics
            part_family = self._refine_part_family(comp, type_info["part_family"])

        # Map properties
        properties = self._map_properties(comp)

        # Normalize size
        override_sz = self.config.get_nominal_size_override(comp.nominal_size)
        size_str = override_sz if override_sz else self._normalize_size(comp.nominal_size)

        # Determine mapping status
        is_mapped = comp.component_type != ComponentType.UNKNOWN or bool(override)
        mapping_notes = ""
        if not is_mapped:
            mapping_notes = (
                f"Unknown component type. Block: {comp.block_name}, "
                f"Layer: {comp.layer}. Needs manual mapping."
            )
        elif not comp.nominal_size:
            mapping_notes = "No size attribute found. May need manual assignment."

        return Plant3DComponent(
            source_handle=comp.handle,
            source_block_name=comp.block_name,
            plant3d_class=p3d_class,
            plant3d_part_family=part_family,
            plant3d_part_size=size_str,
            position=comp.insert_point,
            rotation=comp.rotation,
            properties=properties,
            is_mapped=is_mapped,
            mapping_notes=mapping_notes,
            ports=comp.ports,
            center_point=comp.center_point,
            pipe_point=comp.pipe_point,
            component_type=comp.component_type.value,
        )

    def _refine_part_family(self, comp: PipingComponent,
                             base_family: str) -> str:
        """Refine the part family based on component details."""
        block_upper = comp.block_name.upper()
        desc_upper = comp.description.upper()
        combined = f"{block_upper} {desc_upper}"

        # Refine valve type
        if comp.component_type == ComponentType.VALVE:
            for pattern, valve_family in self.VALVE_TYPE_MAP.items():
                if pattern in combined:
                    return valve_family

        # Refine elbow type
        if comp.component_type == ComponentType.ELBOW:
            for pattern, elbow_family in self.ELBOW_TYPE_MAP.items():
                if pattern in combined:
                    return elbow_family

        # Refine reducer type
        if comp.component_type == ComponentType.REDUCER:
            if "ECC" in combined or "ECCENTRIC" in combined:
                return "Reducer - Eccentric"
            return "Reducer - Concentric"

        # Refine flange type
        if comp.component_type == ComponentType.FLANGE:
            if "WN" in combined or "WELD NECK" in combined:
                return "Flange - Weld Neck"
            if "SO" in combined or "SLIP ON" in combined:
                return "Flange - Slip On"
            if "BL" in combined or "BLIND" in combined:
                return "Flange - Blind"
            if "SW" in combined or "SOCKET" in combined:
                return "Flange - Socket Weld"
            if "LAP" in combined or "LJ" in combined:
                return "Flange - Lap Joint"

        # Refine tee type
        if comp.component_type == ComponentType.TEE:
            if comp.nominal_size_2 and comp.nominal_size != comp.nominal_size_2:
                return "Tee - Reducing"

        return base_family

    def _map_properties(self, comp: PipingComponent) -> dict:
        """Map AutoPLANT attributes to Plant 3D properties."""
        properties = {}

        # Map standard properties
        for ap_attr, p3d_prop in self.PROPERTY_MAP.items():
            value = getattr(comp, ap_attr, "")
            if value:
                # Apply value transformations
                if ap_attr == "end_type":
                    value = self.config.map_end_type(value) or self._map_end_type(value)
                elif ap_attr == "spec":
                    value = self.config.map_spec(value)
                elif ap_attr in ("nominal_size", "nominal_size_2"):
                    override_sz = self.config.get_nominal_size_override(value)
                    value = override_sz if override_sz else self._normalize_size(value)

                properties[p3d_prop] = value

        # Ensure PipingSpec has a default if missing
        if not properties.get("PipingSpec"):
            properties["PipingSpec"] = self.config.map_spec(getattr(comp, "spec", ""))

        # Extract Service if not explicitly defined
        if "Service" not in properties:
            line_no = properties.get("LineNumberTag") or getattr(comp, "line_number", "")
            service = self.config.extract_service(line_no)
            if service:
                properties["Service"] = service

        # Add source tracking properties
        properties["AP_SourceBlock"] = comp.block_name
        properties["AP_SourceLayer"] = comp.layer
        properties["AP_SourceHandle"] = comp.handle

        return properties

    def _map_end_type(self, end_type: str) -> str:
        """Map AutoPLANT end type codes to Plant 3D end type names."""
        normalized = end_type.strip().upper()
        return self.END_TYPE_MAP.get(normalized, end_type)

    def _normalize_size(self, size: str) -> str:
        """
        Normalize size string to Plant 3D format.

        AutoPLANT sizes may be in various formats:
        - "4", "4\"", "4 IN", "4in" → "4"
        - "100", "100mm", "100 MM" → "4" (if imperial) or "100" (if metric)
        - "1/2", "0.5" → "1/2"
        """
        if not size:
            return ""

        size = size.strip().upper()

        # Remove unit suffixes
        for suffix in ['"', 'IN', 'INCH', 'INCHES', 'MM', 'MILLIMETER']:
            size = size.replace(suffix, '').strip()

        # Handle metric to imperial conversion if needed
        if self.unit_system == "imperial":
            try:
                mm_val = float(size)
                if mm_val > 24:  # Likely millimeters (no pipe > 24")
                    return self._mm_to_nps(mm_val)
            except ValueError:
                pass

        # Handle fractional sizes
        size = size.replace("1/8", "⅛").replace("1/4", "¼").replace("3/8", "⅜")
        size = size.replace("1/2", "½").replace("3/4", "¾")
        # Revert — Plant 3D typically uses fractional notation
        size = size.replace("⅛", "1/8").replace("¼", "1/4").replace("⅜", "3/8")
        size = size.replace("½", "1/2").replace("¾", "3/4")

        return size

    def _mm_to_nps(self, mm: float) -> str:
        """Convert millimeter pipe size to NPS (Nominal Pipe Size) string."""
        mm_to_nps = {
            6: "1/8", 8: "1/4", 10: "3/8", 15: "1/2", 20: "3/4",
            25: "1", 32: "1-1/4", 40: "1-1/2", 50: "2", 65: "2-1/2",
            80: "3", 90: "3-1/2", 100: "4", 125: "5", 150: "6",
            200: "8", 250: "10", 300: "12", 350: "14", 400: "16",
            450: "18", 500: "20", 550: "22", 600: "24", 650: "26",
            700: "28", 750: "30", 800: "32", 850: "34", 900: "36",
            950: "38", 1000: "40", 1050: "42", 1100: "44", 1200: "48",
            1400: "56", 1500: "60",
        }

        # Find closest standard size
        closest = min(mm_to_nps.keys(), key=lambda x: abs(x - mm))
        if abs(closest - mm) <= 5:  # Within 5mm tolerance
            return mm_to_nps[closest]

        # No standard size found, return raw
        return str(int(mm))

    def generate_mapping_report(
        self, mapped_components: list[Plant3DComponent]
    ) -> dict:
        """
        Generate a summary of the mapping results.

        Args:
            mapped_components: List of Plant3DComponent objects.

        Returns:
            Dictionary with mapping statistics and details.
        """
        total = len(mapped_components)
        successful = sum(1 for c in mapped_components if c.is_mapped)
        failed = total - successful

        # Group by Plant 3D class
        by_class = {}
        for comp in mapped_components:
            cls = comp.plant3d_class
            if cls not in by_class:
                by_class[cls] = 0
            by_class[cls] += 1

        # Group by part family
        by_family = {}
        for comp in mapped_components:
            fam = comp.plant3d_part_family
            if fam not in by_family:
                by_family[fam] = 0
            by_family[fam] += 1

        # Collect unmapped items
        unmapped = [
            {
                "handle": c.source_handle,
                "block": c.source_block_name,
                "notes": c.mapping_notes,
            }
            for c in mapped_components if not c.is_mapped
        ]

        return {
            "total_components": total,
            "successfully_mapped": successful,
            "needs_review": failed,
            "success_rate": f"{(successful/total*100):.1f}%" if total > 0 else "N/A",
            "by_plant3d_class": by_class,
            "by_part_family": by_family,
            "unmapped_items": unmapped,
        }
