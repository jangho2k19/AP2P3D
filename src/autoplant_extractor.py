"""
autoplant_extractor.py — AutoPLANT-Specific Data Extraction

Identifies AutoPLANT piping components from DXF entities,
extracts piping-specific attributes, and builds a structured
component model with connectivity information.
"""

import re
import logging
from dataclasses import dataclass, field
from typing import Optional
from enum import Enum

from .dwg_reader import EntityData, BlockAttribute

logger = logging.getLogger(__name__)


class ComponentType(Enum):
    """Types of piping components found in AutoPLANT models."""
    PIPE = "Pipe"
    ELBOW = "Elbow"
    TEE = "Tee"
    REDUCER = "Reducer"
    FLANGE = "Flange"
    VALVE = "Valve"
    GASKET = "Gasket"
    BOLT_SET = "BoltSet"
    CAP = "Cap"
    COUPLING = "Coupling"
    CROSS = "Cross"
    OLET = "Olet"
    WELD = "Weld"
    SUPPORT = "Support"
    INSTRUMENT = "Instrument"
    EQUIPMENT_NOZZLE = "EquipmentNozzle"
    SPECIALTY = "Specialty"
    UNKNOWN = "Unknown"


@dataclass
class PipingComponent:
    """Represents a single piping component extracted from AutoPLANT."""
    handle: str
    component_type: ComponentType
    block_name: str
    layer: str

    # Position & orientation
    insert_point: tuple = (0.0, 0.0, 0.0)
    rotation: float = 0.0
    scale: tuple = (1.0, 1.0, 1.0)

    # Piping attributes
    line_number: str = ""
    spec: str = ""
    nominal_size: str = ""
    nominal_size_2: str = ""  # For reducers
    component_tag: str = ""
    material: str = ""
    schedule: str = ""
    rating: str = ""
    end_type: str = ""  # BW, SW, THD, FLG
    insulation_type: str = ""
    insulation_thickness: str = ""
    description: str = ""
    weight: str = ""
    commodity_code: str = ""

    # Additional properties
    all_attributes: dict = field(default_factory=dict)
    xdata: dict = field(default_factory=dict)
    connection_points: list = field(default_factory=list)
    ports: list = field(default_factory=list)
    joint_ids: list = field(default_factory=list)
    center_point: Optional[tuple] = None
    pipe_point: Optional[tuple] = None

    def to_dict(self) -> dict:
        """Convert to dictionary for JSON serialization."""
        return {
            "handle": self.handle,
            "component_type": self.component_type.value,
            "block_name": self.block_name,
            "layer": self.layer,
            "insert_point": list(self.insert_point),
            "rotation": self.rotation,
            "scale": list(self.scale),
            "line_number": self.line_number,
            "spec": self.spec,
            "nominal_size": self.nominal_size,
            "nominal_size_2": self.nominal_size_2,
            "component_tag": self.component_tag,
            "material": self.material,
            "schedule": self.schedule,
            "rating": self.rating,
            "end_type": self.end_type,
            "insulation_type": self.insulation_type,
            "insulation_thickness": self.insulation_thickness,
            "description": self.description,
            "weight": self.weight,
            "commodity_code": self.commodity_code,
            "all_attributes": self.all_attributes,
            "connection_points": self.connection_points,
            "ports": [
                {
                    "name": p.get("name", ""),
                    "location": list(p.get("location", (0, 0, 0))),
                    "direction": list(p.get("direction", (0, 0, 0))),
                    "nominal_size": p.get("nominal_size", ""),
                    "end_type": p.get("end_type", ""),
                    "outside_diameter": p.get("outside_diameter", 0.0),
                    "joint_id": p.get("joint_id", ""),
                }
                if isinstance(p, dict) else p
                for p in self.ports
            ],
            "joint_ids": self.joint_ids,
            "center_point": list(self.center_point) if self.center_point else None,
            "pipe_point": list(self.pipe_point) if self.pipe_point else None,
        }


class AutoPLANTExtractor:
    """
    Extracts piping component data from AutoPLANT DXF entities.

    Identifies AutoPLANT-specific block naming patterns, maps attribute
    tags to semantic piping properties, and builds connectivity.
    """

    # AutoPLANT component class (CLASS from AT_EXTDATA) → ComponentType mapping
    CLASS_PATTERNS: list[tuple[str, ComponentType]] = [
        (r"(?i)^AT_PIPE", ComponentType.PIPE),
        (r"(?i)^AT_ELBOW", ComponentType.ELBOW),
        (r"(?i)^AT_BEND", ComponentType.ELBOW),
        (r"(?i)^AT_TEE", ComponentType.TEE),
        (r"(?i)^AT_REDUCER", ComponentType.REDUCER),
        (r"(?i)^AT_FLANGE", ComponentType.FLANGE),
        (r"(?i)^AT_VALVE", ComponentType.VALVE),
        (r"(?i)^AT_BUTTWELD", ComponentType.WELD),
        (r"(?i)^AT_SOCKETWELD", ComponentType.WELD),
        (r"(?i)^AT_WELD", ComponentType.WELD),
        (r"(?i)^AT_SUPPORT", ComponentType.SUPPORT),
        (r"(?i)^AT_TOPWORKS", ComponentType.SPECIALTY),
        (r"(?i)^AT_GASKET", ComponentType.GASKET),
        (r"(?i)^AT_BOLT", ComponentType.BOLT_SET),
        (r"(?i)^AT_CAP", ComponentType.CAP),
        (r"(?i)^AT_COUPLING", ComponentType.COUPLING),
        (r"(?i)^AT_CROSS", ComponentType.CROSS),
        (r"(?i)^AT_OLET", ComponentType.OLET),
        (r"(?i)^AT_INSTRUMENT", ComponentType.INSTRUMENT),
    ]

    # AutoPLANT block name patterns → ComponentType mapping
    # AutoPLANT uses prefixes like AP_, PLT_, AT_, and descriptive names
    BLOCK_PATTERNS: list[tuple[str, ComponentType]] = [
        # AutoPLANT Master Piping blocks
        (r"(?i)AT_MASTER_PIPING", ComponentType.PIPE),
        # Pipe segments
        (r"(?i)(^|_)(PIPE|PIPING|TUBE)(_|$)", ComponentType.PIPE),
        # Elbows
        (r"(?i)(^|_)(ELBOW|ELL|ELB|BEND|LR|SR)(_|$)", ComponentType.ELBOW),
        # Tees
        (r"(?i)(^|_)(TEE|BRANCH)(_|$)", ComponentType.TEE),
        # Reducers
        (r"(?i)(^|_)(REDUCER|REDUC|RED|CONC|ECC)(_|$)", ComponentType.REDUCER),
        # Flanges
        (r"(?i)(^|_)(FLANGE|FLG|FLNG|WN|SO|BL|SW_FLG)(_|$)", ComponentType.FLANGE),
        # Valves
        (r"(?i)(^|_)(VALVE|VLV|GATE|GLOBE|CHECK|BALL|BUTTERFLY|PLUG|NEEDLE|DIAPHRAGM)(_|$)", ComponentType.VALVE),
        # Gaskets
        (r"(?i)(^|_)(GASKET|GSKT|GAK)(_|$)", ComponentType.GASKET),
        # Bolt sets
        (r"(?i)(^|_)(BOLT|STUD|NUT)(_|$)", ComponentType.BOLT_SET),
        # Caps
        (r"(?i)(^|_)(CAP|PLUG|BLIND)(_|$)", ComponentType.CAP),
        # Couplings
        (r"(?i)(^|_)(COUPLING|CPLG|UNION)(_|$)", ComponentType.COUPLING),
        # Crosses
        (r"(?i)(^|_)(CROSS)(_|$)", ComponentType.CROSS),
        # Olets
        (r"(?i)(^|_)(OLET|WELDOLET|SOCKOLET|THREADOLET|NIPOLET)(_|$)", ComponentType.OLET),
        # Welds
        (r"(?i)(^|_)(WELD|WLD)(_|$)", ComponentType.WELD),
        # Supports
        (r"(?i)(^|_)(SUPPORT|SUPP|HANGER|SHOE|GUIDE|ANCHOR|REST)(_|$)", ComponentType.SUPPORT),
        # Instruments
        (r"(?i)(^|_)(INSTR|GAUGE|METER|INDICATOR|TRANSMITTER|ORIFICE)(_|$)", ComponentType.INSTRUMENT),
        # Equipment nozzles
        (r"(?i)(^|_)(NOZZLE|NOZZ|EQUIP)(_|$)", ComponentType.EQUIPMENT_NOZZLE),
    ]

    # AutoPLANT attribute tag → semantic property mapping
    # Maps various AutoPLANT naming conventions to a unified property name
    ATTRIBUTE_MAP: dict[str, str] = {
        # Line number
        "LINE_NUMBER": "line_number",
        "LINE_NO": "line_number",
        "LINENO": "line_number",
        "LINE_NUM": "line_number",
        "LINENUMBER": "line_number",
        "PIPELINE": "line_number",
        "PIPE_LINE": "line_number",

        # Spec
        "SPEC": "spec",
        "PIPE_SPEC": "spec",
        "PIPESPEC": "spec",
        "SPECIFICATION": "spec",
        "PIPING_SPEC": "spec",
        "CLASS": "spec",
        "SPEC_NAME": "spec",

        # Size
        "SIZE": "nominal_size",
        "NOM_DIA": "nominal_size",
        "NOMINAL_DIAMETER": "nominal_size",
        "NOM_SIZE": "nominal_size",
        "NOMINALSIZE": "nominal_size",
        "PIPE_SIZE": "nominal_size",
        "DIAMETER": "nominal_size",
        "DIA": "nominal_size",
        "SIZE1": "nominal_size",
        "PRIMARY_SIZE": "nominal_size",

        # Secondary size (reducers)
        "SIZE2": "nominal_size_2",
        "SECONDARY_SIZE": "nominal_size_2",
        "SIZE_2": "nominal_size_2",
        "RED_SIZE": "nominal_size_2",

        # Tag
        "TAG": "component_tag",
        "ITEM_TAG": "component_tag",
        "COMP_TAG": "component_tag",
        "COMPONENT_TAG": "component_tag",
        "TAG_NUMBER": "component_tag",
        "TAG_NO": "component_tag",

        # Material
        "MATERIAL": "material",
        "MAT": "material",
        "MATERIAL_CODE": "material",
        "MAT_CODE": "material",
        "MATL": "material",

        # Schedule
        "SCHEDULE": "schedule",
        "SCH": "schedule",
        "SCHED": "schedule",
        "WALL_THICKNESS": "schedule",

        # Rating
        "RATING": "rating",
        "PRESS_RATING": "rating",
        "PRESSURE_RATING": "rating",
        "CLASS_RATING": "rating",

        # End type
        "END_TYPE": "end_type",
        "END_PREP": "end_type",
        "ENDTYPE": "end_type",
        "CONNECTION_TYPE": "end_type",
        "CONN_TYPE": "end_type",

        # Insulation
        "INSULATION": "insulation_type",
        "INSUL_TYPE": "insulation_type",
        "INSULATION_TYPE": "insulation_type",
        "INSUL": "insulation_type",
        "INSUL_THICK": "insulation_thickness",
        "INSULATION_THICKNESS": "insulation_thickness",
        "INS_THICK": "insulation_thickness",

        # Description
        "DESCRIPTION": "description",
        "DESC": "description",
        "COMP_DESC": "description",
        "COMPONENT_DESC": "description",

        # Weight
        "WEIGHT": "weight",
        "DRY_WEIGHT": "weight",
        "WT": "weight",

        # Commodity code
        "COMMODITY_CODE": "commodity_code",
        "COMM_CODE": "commodity_code",
        "IDENT_CODE": "commodity_code",
        "ITEM_CODE": "commodity_code",
        "SKEY": "commodity_code",
        "SHORT_CODE": "commodity_code",
    }

    # AutoPLANT layer naming patterns that indicate piping content
    PIPING_LAYER_PATTERNS = [
        r"(?i)^AP[-_]",      # AutoPLANT default prefix
        r"(?i)^PLT[-_]",     # AutoPLANT Plant prefix
        r"(?i)PIPE",
        r"(?i)PIPING",
        r"(?i)VALVE",
        r"(?i)FITTING",
        r"(?i)EQUIP",
        r"(?i)INSUL",
        r"(?i)INSTR",
        r"(?i)SUPPORT",
        r"(?i)NOZZLE",
        r"(?i)FLANGE",
    ]

    # AutoPLANT XDATA application IDs
    AUTOPLANT_XDATA_APPS = [
        "AUTOPLANT",
        "AP_PIPING",
        "AP_DATA",
        "PLANTMODELER",
        "REBIS",          # Bentley AutoPLANT internal
        "BENTLEY",
        "MICROSTATION",
    ]

    def __init__(self, layer_filter: Optional[list[str]] = None,
                 custom_attribute_map: Optional[dict[str, str]] = None):
        """
        Initialize the AutoPLANT extractor.

        Args:
            layer_filter: Optional list of layer name patterns to include.
                         If None, uses default piping layer patterns.
            custom_attribute_map: Optional additional attribute tag mappings
                                  to merge with the defaults.
        """
        self.layer_filter = layer_filter
        if custom_attribute_map:
            self.ATTRIBUTE_MAP.update(custom_attribute_map)

    def extract(self, entities: list[EntityData]) -> list[PipingComponent]:
        """
        Extract piping components from DXF entities.

        Filters for AutoPLANT-relevant entities, classifies them by
        component type, and extracts piping attributes.

        Args:
            entities: List of EntityData from DWGReader.

        Returns:
            List of PipingComponent objects.
        """
        components = []
        insert_entities = [e for e in entities if e.entity_type == "INSERT"]

        logger.info(
            f"Processing {len(insert_entities)} INSERT entities "
            f"(of {len(entities)} total)"
        )

        for entity in insert_entities:
            # Check if entity is on a piping-relevant layer or is an AutoPLANT component
            if not self._is_piping_entity(entity):
                continue

            component = self._extract_component(entity)
            components.append(component)

        logger.info(f"Extracted {len(components)} piping components")

        # Log component type distribution
        type_counts = {}
        for comp in components:
            type_name = comp.component_type.value
            type_counts[type_name] = type_counts.get(type_name, 0) + 1
        for ctype, count in sorted(type_counts.items()):
            logger.info(f"  {ctype}: {count}")

        return components

    def _is_piping_entity(self, entity: EntityData) -> bool:
        """Check if an entity represents an AutoPLANT piping component."""
        # Check if entity has AutoPLANT XDATA
        if entity.xdata:
            for app_id in entity.xdata:
                app_u = app_id.upper()
                if app_u.startswith("AT_") or any(ap in app_u for ap in self.AUTOPLANT_XDATA_APPS):
                    return True

        # Check block name
        if self._is_piping_block(entity.block_name):
            return True

        # Check layer
        if self._is_piping_layer(entity.layer):
            return True

        return False

    def _is_piping_layer(self, layer_name: str) -> bool:
        """Check if a layer name matches AutoPLANT piping layer patterns."""
        if self.layer_filter:
            return any(
                re.search(pattern, layer_name) for pattern in self.layer_filter
            )
        return any(
            re.search(pattern, layer_name)
            for pattern in self.PIPING_LAYER_PATTERNS
        )

    def _is_piping_block(self, block_name: str) -> bool:
        """Check if a block name matches AutoPLANT piping block patterns."""
        return any(
            re.search(pattern, block_name)
            for pattern, _ in self.BLOCK_PATTERNS
        )

    def _classify_component(self, block_name: str,
                             attributes: dict) -> ComponentType:
        """
        Classify a component based on AutoPLANT class, block name, and attributes.

        Args:
            block_name: The block reference name.
            attributes: Extracted attribute dictionary.

        Returns:
            ComponentType classification.
        """
        # Priority 1: Check AutoPLANT component class (from AT_EXTDATA)
        ap_class = attributes.get("autoplant_class", "").upper()
        if ap_class:
            for pattern, comp_type in self.CLASS_PATTERNS:
                if re.search(pattern, ap_class):
                    return comp_type

        # Priority 2: Check block name pattern matching
        for pattern, comp_type in self.BLOCK_PATTERNS:
            if re.search(pattern, block_name):
                return comp_type

        # Priority 3: Fall back to description-based classification
        desc = (attributes.get("description") or attributes.get("short_desc") or "").upper()
        for pattern, comp_type in self.BLOCK_PATTERNS:
            if re.search(pattern, desc):
                return comp_type

        # Priority 4: Check commodity/short code patterns
        skey = attributes.get("commodity_code", "").upper()
        if skey:
            if any(k in skey for k in ["PIPE", "TUBE"]):
                return ComponentType.PIPE
            if any(k in skey for k in ["ELL", "ELB", "ELBOW"]):
                return ComponentType.ELBOW
            if "TEE" in skey:
                return ComponentType.TEE
            if any(k in skey for k in ["RED", "REDUCER"]):
                return ComponentType.REDUCER
            if any(k in skey for k in ["FLG", "FLANGE"]):
                return ComponentType.FLANGE
            if any(k in skey for k in ["VLV", "VALVE"]):
                return ComponentType.VALVE

        return ComponentType.UNKNOWN

    def _extract_component(self, entity: EntityData) -> PipingComponent:
        """
        Extract a PipingComponent from an INSERT entity.

        Maps all attributes using the attribute map and classifies
        the component type.

        Args:
            entity: An INSERT EntityData object.

        Returns:
            PipingComponent with all extracted data.
        """
        # Build attribute dictionary from block attributes
        raw_attrs = {}
        for attr in entity.attributes:
            raw_attrs[attr.tag.upper()] = attr.value

        # Map raw attributes to semantic properties
        mapped_attrs = {}
        for raw_tag, value in raw_attrs.items():
            normalized = raw_tag.strip().upper().replace(" ", "_")
            if normalized in self.ATTRIBUTE_MAP:
                prop_name = self.ATTRIBUTE_MAP[normalized]
                mapped_attrs[prop_name] = value.strip()

        # Parse AutoPLANT XDATA
        xdata_props = {}
        connection_points = []
        ports = []
        joint_ids = []
        center_point = None
        pipe_point = None
        pts = {}

        for app_id, tags in entity.xdata.items():
            app_upper = app_id.upper()
            if app_upper.startswith("AT_") or any(ap in app_upper for ap in self.AUTOPLANT_XDATA_APPS):
                # 1. Parse bracketed { key val } pairs and key=val strings
                cur_key = None
                for t in tags:
                    code = t.get("code")
                    val = t.get("value")
                    if code == 1002:
                        cur_key = None
                    elif cur_key is None and code in (1000, 1001):
                        cur_key = str(val).strip().upper()
                    elif cur_key is not None:
                        xdata_props[cur_key] = val
                        cur_key = None
                    elif code == 1000 and "=" in str(val):
                        k, _, v = str(val).partition("=")
                        xdata_props[k.strip().upper()] = v.strip()

                # Parse joint IDs (welds, joints)
                if "JNT" in app_upper:
                    for i, t in enumerate(tags):
                        if t.get("code") == 1000 and str(t.get("value")).upper() in ("CID1", "CID2", "CCID"):
                            if i + 1 < len(tags):
                                jid = str(tags[i + 1].get("value", "")).strip()
                                if jid and not jid.endswith("_0") and jid not in joint_ids:
                                    joint_ids.append(jid)

                # Parse points from AT_PTS
                if app_upper == "AT_PTS":
                    for i, t in enumerate(tags):
                        if t.get("code") == 1000 and i + 1 < len(tags):
                            pt_name = str(t.get("value")).upper()
                            pt_val = tags[i + 1].get("value")
                            if isinstance(pt_val, (tuple, list)) and len(pt_val) >= 3:
                                pts[pt_name] = tuple(float(x) for x in pt_val[:3])

                # Parse port definitions from AT_PORT_PORT*
                if app_upper.startswith("AT_PORT_PORT"):
                    port_name = app_upper.replace("AT_PORT_", "")
                    loc = None
                    direction = (0.0, 0.0, 0.0)
                    nd = ""
                    ec = ""
                    od = 0.0
                    for i, t in enumerate(tags):
                        c = t.get("code")
                        v = t.get("value")
                        if c == 1000 and v == "LOC" and i + 1 < len(tags):
                            loc_val = tags[i + 1].get("value")
                            if isinstance(loc_val, (tuple, list)) and len(loc_val) >= 3:
                                loc = tuple(float(x) for x in loc_val[:3])
                        elif c == 1000 and v == "DIR" and i + 1 < len(tags):
                            dir_val = tags[i + 1].get("value")
                            if isinstance(dir_val, (tuple, list)) and len(dir_val) >= 3:
                                direction = tuple(float(x) for x in dir_val[:3])
                        elif c == 1000 and v == "ND" and i + 1 < len(tags):
                            nd = str(tags[i + 1].get("value", "")).strip()
                        elif c == 1000 and v == "EC" and i + 1 < len(tags):
                            ec = str(tags[i + 1].get("value", "")).strip()
                        elif c == 1000 and v == "OD" and i + 1 < len(tags):
                            try:
                                od = float(tags[i + 1].get("value", 0.0))
                            except (ValueError, TypeError):
                                pass

                    # Check for corresponding joint ID in AT_JNT_PORT*
                    jnt_app = f"AT_JNT_{port_name}"
                    port_jid = ""
                    if jnt_app in entity.xdata:
                        for i, t in enumerate(entity.xdata[jnt_app]):
                            if t.get("code") == 1000 and str(t.get("value")).upper() == "CCID" and i + 1 < len(entity.xdata[jnt_app]):
                                port_jid = str(entity.xdata[jnt_app][i + 1].get("value", "")).strip()
                                if port_jid and not port_jid.endswith("_0") and port_jid not in joint_ids:
                                    joint_ids.append(port_jid)

                    if loc:
                        ports.append({
                            "name": port_name,
                            "location": loc,
                            "direction": direction,
                            "nominal_size": nd,
                            "end_type": ec,
                            "outside_diameter": od,
                            "joint_id": port_jid,
                        })
                        if loc not in connection_points:
                            connection_points.append(loc)

        if "CP" in pts:
            center_point = pts["CP"]
        if "PIPEPT" in pts:
            pipe_point = pts["PIPEPT"]

        # Merge XDATA properties into mapped attributes
        for xk, xv in xdata_props.items():
            raw_attrs[f"XDATA_{xk}"] = str(xv)
            val_str = str(xv).strip()
            if xk == "CLASS":
                mapped_attrs["autoplant_class"] = val_str
            elif xk == "SHORT_DESC" and not mapped_attrs.get("description"):
                mapped_attrs["description"] = val_str
            elif xk == "LONG_DESCR" and val_str:
                mapped_attrs["description"] = val_str
            elif xk == "MAIN_SIZE" and val_str and val_str != "0":
                mapped_attrs["nominal_size"] = val_str
            elif xk == "RUN_SIZE" and val_str and not mapped_attrs.get("nominal_size"):
                mapped_attrs["nominal_size"] = val_str
            elif xk == "BRAN_SIZE" and val_str:
                mapped_attrs["nominal_size_2"] = val_str
            elif xk == "LINENUMBER" and val_str and not mapped_attrs.get("line_number"):
                mapped_attrs["line_number"] = val_str
            elif xk == "SPEC" and val_str and not mapped_attrs.get("spec"):
                mapped_attrs["spec"] = val_str
            elif xk == "SCHEDULE" and val_str and not mapped_attrs.get("schedule"):
                mapped_attrs["schedule"] = val_str
            elif xk == "RATING" and val_str and not mapped_attrs.get("rating"):
                mapped_attrs["rating"] = val_str
            elif xk == "MATERIAL" and val_str and not mapped_attrs.get("material"):
                mapped_attrs["material"] = val_str
            elif xk in ("PIECE_MARK", "TAG", "TAGNUMBER") and val_str and not mapped_attrs.get("component_tag"):
                mapped_attrs["component_tag"] = val_str
            elif xk == "INSULATION" and val_str and not mapped_attrs.get("insulation_type"):
                mapped_attrs["insulation_type"] = val_str
            elif xk == "INSTHICK" and val_str and not mapped_attrs.get("insulation_thickness"):
                mapped_attrs["insulation_thickness"] = val_str
            elif xk == "PAINT_CODE":
                mapped_attrs["paint_code"] = val_str
            elif xk == "PIPE_LEN" and val_str not in ("0", "0.0"):
                mapped_attrs["pipe_length"] = val_str
            elif xk == "CUT_LENGTH" and val_str not in ("0", "0.0"):
                mapped_attrs["cut_length"] = val_str

        # If line number still empty, check layer name for pipeline pattern
        if not mapped_attrs.get("line_number") and entity.layer:
            clean_layer = entity.layer.replace("_Welds", "")
            if re.search(r'\w+[-_]\d+[-_]', clean_layer):
                mapped_attrs["line_number"] = clean_layer

        # Classify component type
        comp_type = self._classify_component(entity.block_name, mapped_attrs)

        # Ensure insert point is in connection points if no ports
        if not ports and entity.insert_point not in connection_points:
            connection_points.append(entity.insert_point)

        return PipingComponent(
            handle=entity.handle,
            component_type=comp_type,
            block_name=entity.block_name,
            layer=entity.layer,
            insert_point=entity.insert_point,
            rotation=entity.rotation,
            scale=entity.scale,
            line_number=mapped_attrs.get("line_number", ""),
            spec=mapped_attrs.get("spec", ""),
            nominal_size=mapped_attrs.get("nominal_size", ""),
            nominal_size_2=mapped_attrs.get("nominal_size_2", ""),
            component_tag=mapped_attrs.get("component_tag", ""),
            material=mapped_attrs.get("material", ""),
            schedule=mapped_attrs.get("schedule", ""),
            rating=mapped_attrs.get("rating", ""),
            end_type=mapped_attrs.get("end_type", ""),
            insulation_type=mapped_attrs.get("insulation_type", ""),
            insulation_thickness=mapped_attrs.get("insulation_thickness", ""),
            description=mapped_attrs.get("description", ""),
            weight=mapped_attrs.get("weight", ""),
            commodity_code=mapped_attrs.get("commodity_code", ""),
            all_attributes=raw_attrs,
            xdata=entity.xdata,
            connection_points=connection_points,
            ports=ports,
            joint_ids=joint_ids,
            center_point=center_point,
            pipe_point=pipe_point,
        )

    def build_connectivity(self, components: list[PipingComponent],
                           tolerance: float = 0.1) -> list[tuple[str, str]]:
        """
        Build connectivity graph based on topological joints and spatial proximity.

        Uses a multi-tier matching strategy:
        1. AutoPLANT Joint ID matching (direct topological links from model database)
        2. Port-to-Port 3D proximity within tolerance
        3. Port-to-Insert proximity within tolerance
        4. Support/Fitting line attachment along pipe runs
        5. Insertion point proximity fallback

        Args:
            components: List of PipingComponent objects.
            tolerance: Maximum distance between connection points (in drawing units).

        Returns:
            List of (handle1, handle2) tuples representing connections.
        """
        connections = set()

        for i, comp_a in enumerate(components):
            for j, comp_b in enumerate(components):
                if j <= i:
                    continue

                connected = False

                # 1. Joint ID overlap (excluding generic _0 null IDs)
                if comp_a.joint_ids and comp_b.joint_ids:
                    shared_joints = set(comp_a.joint_ids) & set(comp_b.joint_ids)
                    if shared_joints:
                        connected = True

                # 2. Port to port proximity
                if not connected and comp_a.ports and comp_b.ports:
                    for p_a in comp_a.ports:
                        loc_a = p_a.get("location", (0, 0, 0))
                        for p_b in comp_b.ports:
                            loc_b = p_b.get("location", (0, 0, 0))
                            dist = (
                                (loc_a[0] - loc_b[0]) ** 2 +
                                (loc_a[1] - loc_b[1]) ** 2 +
                                (loc_a[2] - loc_b[2]) ** 2
                            ) ** 0.5
                            if dist <= tolerance:
                                connected = True
                                break
                        if connected:
                            break

                # 3. Port to insert proximity
                if not connected:
                    if comp_a.ports:
                        for p_a in comp_a.ports:
                            loc_a = p_a.get("location", (0, 0, 0))
                            dist = (
                                (loc_a[0] - comp_b.insert_point[0]) ** 2 +
                                (loc_a[1] - comp_b.insert_point[1]) ** 2 +
                                (loc_a[2] - comp_b.insert_point[2]) ** 2
                            ) ** 0.5
                            if dist <= tolerance:
                                connected = True
                                break
                    if not connected and comp_b.ports:
                        for p_b in comp_b.ports:
                            loc_b = p_b.get("location", (0, 0, 0))
                            dist = (
                                (comp_a.insert_point[0] - loc_b[0]) ** 2 +
                                (comp_a.insert_point[1] - loc_b[1]) ** 2 +
                                (comp_a.insert_point[2] - loc_b[2]) ** 2
                            ) ** 0.5
                            if dist <= tolerance:
                                connected = True
                                break

                # 4. Support attachment along pipe run
                if not connected:
                    supp = comp_a if comp_a.component_type == ComponentType.SUPPORT else (
                        comp_b if comp_b.component_type == ComponentType.SUPPORT else None
                    )
                    pipe = comp_b if supp is comp_a else (comp_a if supp is comp_b else None)
                    if supp and pipe and pipe.component_type == ComponentType.PIPE and len(pipe.ports) >= 2:
                        test_pt = supp.pipe_point or supp.insert_point
                        p1 = pipe.ports[0].get("location")
                        p2 = pipe.ports[1].get("location")
                        if test_pt and p1 and p2:
                            # Check collinearity and bounding box
                            v = (p2[0] - p1[0], p2[1] - p1[1], p2[2] - p1[2])
                            w = (test_pt[0] - p1[0], test_pt[1] - p1[1], test_pt[2] - p1[2])
                            len_v = sum(x**2 for x in v) ** 0.5
                            if len_v > 1e-4:
                                cross = (
                                    v[1] * w[2] - v[2] * w[1],
                                    v[2] * w[0] - v[0] * w[2],
                                    v[0] * w[1] - v[1] * w[0],
                                )
                                dist_to_line = (sum(x**2 for x in cross) ** 0.5) / len_v
                                dot = sum(v[k] * w[k] for k in range(3))
                                t_proj = dot / (len_v ** 2)
                                if dist_to_line <= max(tolerance, 1.0) and -0.05 <= t_proj <= 1.05:
                                    connected = True

                # 5. Insertion point proximity fallback
                if not connected:
                    dist = (
                        (comp_a.insert_point[0] - comp_b.insert_point[0]) ** 2 +
                        (comp_a.insert_point[1] - comp_b.insert_point[1]) ** 2 +
                        (comp_a.insert_point[2] - comp_b.insert_point[2]) ** 2
                    ) ** 0.5
                    if dist <= tolerance:
                        connected = True

                if connected:
                    pair = (comp_a.handle, comp_b.handle)
                    connections.add(pair)
                    if comp_b.handle not in comp_a.connection_points:
                        comp_a.connection_points.append(comp_b.handle)
                    if comp_a.handle not in comp_b.connection_points:
                        comp_b.connection_points.append(comp_a.handle)

        connection_list = sorted(list(connections))
        logger.info(f"Found {len(connection_list)} connections between components")
        return connection_list

    def group_by_line_number(
        self, components: list[PipingComponent]
    ) -> dict[str, list[PipingComponent]]:
        """
        Group components by their pipeline/line number.

        Args:
            components: List of PipingComponent objects.

        Returns:
            Dictionary mapping line numbers to their components.
        """
        groups: dict[str, list[PipingComponent]] = {}
        for comp in components:
            line_no = comp.line_number or "UNASSIGNED"
            if line_no not in groups:
                groups[line_no] = []
            groups[line_no].append(comp)
        return groups
