"""
dwg_reader.py — DWG/DXF File Reader

Reads AutoPLANT DWG/DXF files using ezdxf and extracts all entities,
block references, attributes, and extended entity data (XDATA).
"""

import os
import subprocess
import logging
from pathlib import Path
from dataclasses import dataclass, field
from typing import Optional

import ezdxf
from ezdxf.entities import Insert, Attrib

logger = logging.getLogger(__name__)


@dataclass
class BlockAttribute:
    """Represents a single attribute attached to a block reference."""
    tag: str
    value: str
    layer: str = ""


@dataclass
class EntityData:
    """Represents a single extracted entity from the DWG/DXF file."""
    handle: str
    entity_type: str
    layer: str
    block_name: str = ""
    insert_point: tuple = (0.0, 0.0, 0.0)
    rotation: float = 0.0
    scale: tuple = (1.0, 1.0, 1.0)
    attributes: list = field(default_factory=list)
    xdata: dict = field(default_factory=dict)
    color: int = 0
    linetype: str = ""


class DWGReader:
    """
    Reads DWG/DXF files and extracts entity data.
    
    For DWG files, uses ODA File Converter to convert to DXF first.
    For DXF files, reads directly with ezdxf.
    """

    # Common ODA File Converter installation paths
    ODA_CONVERTER_PATHS = [
        r"C:\Program Files\ODA\ODAFileConverter\ODAFileConverter.exe",
        r"C:\Program Files (x86)\ODA\ODAFileConverter\ODAFileConverter.exe",
        r"C:\Program Files\ODA\ODAFileConverter 25.12\ODAFileConverter.exe",
        r"C:\Program Files\ODA\ODAFileConverter 24.12\ODAFileConverter.exe",
    ]

    def __init__(self, oda_converter_path: Optional[str] = None):
        """
        Initialize the DWG reader.

        Args:
            oda_converter_path: Optional path to ODA File Converter executable.
                                If not provided, searches common installation paths.
        """
        self.oda_converter_path = oda_converter_path or self._find_oda_converter()

    def _find_oda_converter(self) -> Optional[str]:
        """Search for ODA File Converter in common installation paths."""
        for path in self.ODA_CONVERTER_PATHS:
            if os.path.isfile(path):
                logger.info(f"Found ODA File Converter at: {path}")
                return path

        # Check if AutoCAD Core Console is available before warning
        from .dwg_converter import convert_with_autocad
        acad_candidates = [
            r"C:\Program Files\Autodesk\AutoCAD 2019\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2020\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2021\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2022\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2024\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2025\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2018\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2017\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2016\accoreconsole.exe",
            r"C:\Program Files\Autodesk\AutoCAD 2015\accoreconsole.exe",
        ]
        if any(os.path.isfile(p) for p in acad_candidates):
            logger.info("AutoCAD Core Console is available for native DWG conversion.")
            return None

        logger.warning(
            "Neither AutoCAD nor ODA File Converter found. DWG files may need manual conversion to DXF. "
            "Download ODA from: https://www.opendesign.com/guestfiles/oda_file_converter"
        )
        return None

    def convert_dwg_to_dxf(self, dwg_path: str, output_dir: Optional[str] = None) -> str:
        """
        Convert a DWG file to DXF using ODA File Converter.

        Args:
            dwg_path: Path to the input DWG file.
            output_dir: Output directory for the DXF file. Defaults to same directory.

        Returns:
            Path to the converted DXF file.

        Raises:
            FileNotFoundError: If ODA File Converter is not available.
            RuntimeError: If conversion fails.
        """
        if not self.oda_converter_path:
            raise FileNotFoundError(
                "ODA File Converter not found. Please install it from "
                "https://www.opendesign.com/guestfiles/oda_file_converter "
                "or provide the path via oda_converter_path parameter."
            )

        dwg_path = Path(dwg_path).resolve()
        if not dwg_path.exists():
            raise FileNotFoundError(f"DWG file not found: {dwg_path}")

        input_dir = str(dwg_path.parent)
        output_dir = output_dir or input_dir

        os.makedirs(output_dir, exist_ok=True)

        # ODA File Converter CLI:
        # ODAFileConverter <input_dir> <output_dir> <output_version> <output_type>
        #   <recursive> <audit> <input_filter>
        # Output type: 0=DWG, 1=DXF, 2=DST  
        # Output version: "ACAD2018" for AutoCAD 2018 format
        cmd = [
            self.oda_converter_path,
            input_dir,
            output_dir,
            "ACAD2018",  # Output version
            "1",         # Output type: DXF
            "0",         # Non-recursive
            "1",         # Audit and fix
            dwg_path.name  # Input filter: specific file
        ]

        logger.info(f"Converting DWG to DXF: {dwg_path.name}")
        try:
            result = subprocess.run(
                cmd, capture_output=True, text=True, timeout=120
            )
            if result.returncode != 0:
                raise RuntimeError(
                    f"ODA conversion failed (exit code {result.returncode}): "
                    f"{result.stderr}"
                )
        except subprocess.TimeoutExpired:
            raise RuntimeError("ODA conversion timed out after 120 seconds.")

        dxf_path = Path(output_dir) / dwg_path.with_suffix(".dxf").name
        if not dxf_path.exists():
            raise RuntimeError(
                f"Conversion completed but DXF file not found at: {dxf_path}"
            )

        logger.info(f"DXF file created: {dxf_path}")
        return str(dxf_path)

    def read(self, file_path: str) -> list[EntityData]:
        """
        Read a DWG or DXF file and extract all entity data.

        Automatically converts DWG to DXF if needed using multiple backends.
        Falls back to binary string extraction if no converter is available.

        Args:
            file_path: Path to the DWG or DXF file.

        Returns:
            List of EntityData objects representing all extracted entities.
        """
        from .dwg_converter import convert_dwg, extract_strings_from_dwg, get_dwg_version

        file_path = Path(file_path).resolve()

        if not file_path.exists():
            raise FileNotFoundError(f"File not found: {file_path}")

        # Convert DWG to DXF if necessary
        if file_path.suffix.lower() == ".dwg":
            version_code, version_name = get_dwg_version(str(file_path))
            logger.info(f"DWG file detected: {version_name} ({version_code})")

            output_dir = str(file_path.parent / "_converted")
            dxf_path, method = convert_dwg(
                str(file_path), output_dir, self.oda_converter_path
            )

            if dxf_path:
                logger.info(f"DWG converted to DXF using {method}")
                return self._read_dxf(dxf_path)
            else:
                # Fallback: binary extraction
                logger.warning(
                    "No DWG→DXF converter available. "
                    "Using binary string extraction (limited data)."
                )
                return self._read_dwg_binary(str(file_path))

        elif file_path.suffix.lower() == ".dxf":
            return self._read_dxf(str(file_path))
        else:
            raise ValueError(f"Unsupported file format: {file_path.suffix}")

    def _read_dwg_binary(self, dwg_path: str) -> list[EntityData]:
        """
        Extract entity data from DWG using binary string parsing.

        This is a fallback when no proper DWG converter is available.
        Extracts readable strings and constructs EntityData objects
        from identifiable patterns.

        Args:
            dwg_path: Path to the DWG file.

        Returns:
            List of EntityData objects (limited compared to full DXF parsing).
        """
        from .dwg_converter import extract_strings_from_dwg

        extracted = extract_strings_from_dwg(dwg_path)

        entities = []
        block_names_seen = set()

        for i, item in enumerate(extracted):
            value = item["value"]
            categories = item["categories"]

            # Create entity entries for block-like strings
            if "block" in categories:
                if value not in block_names_seen:
                    block_names_seen.add(value)
                    entities.append(EntityData(
                        handle=f"BIN_{i:04X}",
                        entity_type="INSERT",
                        layer="EXTRACTED",
                        block_name=value,
                        attributes=[],
                    ))

        # Try to associate attributes with blocks
        # Look for attribute-value pairs near block entries
        for item in extracted:
            if "attribute" in item["categories"]:
                # Add as attribute to the most recent block entity
                for entity in reversed(entities):
                    if entity.entity_type == "INSERT":
                        entity.attributes.append(BlockAttribute(
                            tag=item["value"],
                            value="",
                            layer="EXTRACTED",
                        ))
                        break

            if "line_number" in item["categories"]:
                for entity in reversed(entities):
                    if entity.entity_type == "INSERT":
                        entity.attributes.append(BlockAttribute(
                            tag="LINE_NUMBER",
                            value=item["value"],
                            layer="EXTRACTED",
                        ))
                        break

        logger.info(
            f"Binary extraction found {len(entities)} potential block references "
            f"and {len(extracted)} categorized strings"
        )
        return entities

    def _read_dxf(self, dxf_path: str) -> list[EntityData]:
        """
        Parse a DXF file and extract entity data.

        Args:
            dxf_path: Path to the DXF file.

        Returns:
            List of EntityData objects.
        """
        logger.info(f"Reading DXF file: {dxf_path}")

        try:
            doc = ezdxf.readfile(dxf_path)
        except ezdxf.DXFError as e:
            raise RuntimeError(f"Failed to read DXF file: {e}")

        entities = []
        msp = doc.modelspace()

        for entity in msp:
            try:
                entity_data = self._extract_entity(entity)
                if entity_data:
                    entities.append(entity_data)
            except Exception as e:
                logger.warning(
                    f"Error extracting entity {entity.dxf.handle}: {e}"
                )

        logger.info(f"Extracted {len(entities)} entities from DXF file")
        return entities

    def _extract_entity(self, entity) -> Optional[EntityData]:
        """
        Extract data from a single DXF entity.

        Focuses on INSERT entities (block references) which represent
        piping components in AutoPLANT.

        Args:
            entity: An ezdxf entity object.

        Returns:
            EntityData object or None if entity is not relevant.
        """
        dxf = entity.dxf

        if entity.dxftype() == "INSERT":
            return self._extract_insert(entity)

        # Also capture LINE, POLYLINE, 3DSOLID for geometry context
        if entity.dxftype() in ("LINE", "POLYLINE", "LWPOLYLINE", "3DSOLID",
                                 "CIRCLE", "ARC", "SPLINE"):
            return EntityData(
                handle=dxf.handle,
                entity_type=entity.dxftype(),
                layer=dxf.get("layer", "0"),
                color=dxf.get("color", 0),
                linetype=dxf.get("linetype", ""),
            )

        return None

    def _extract_insert(self, entity: Insert) -> EntityData:
        """
        Extract data from an INSERT entity (block reference).

        This is the primary entity type for AutoPLANT piping components.
        Extracts block name, insertion point, rotation, scale, attributes,
        and extended entity data.

        Args:
            entity: An ezdxf INSERT entity.

        Returns:
            EntityData object with all extracted information.
        """
        dxf = entity.dxf

        # Extract basic properties
        insert_point = (
            dxf.get("insert", (0, 0, 0)).x if hasattr(dxf.get("insert", (0, 0, 0)), 'x')
            else dxf.get("insert", (0, 0, 0))[0],
            dxf.get("insert", (0, 0, 0)).y if hasattr(dxf.get("insert", (0, 0, 0)), 'y')
            else dxf.get("insert", (0, 0, 0))[1],
            dxf.get("insert", (0, 0, 0)).z if hasattr(dxf.get("insert", (0, 0, 0)), 'z')
            else dxf.get("insert", (0, 0, 0))[2],
        )

        # Extract attributes
        attributes = []
        if entity.attribs:
            for attrib in entity.attribs:
                attributes.append(BlockAttribute(
                    tag=attrib.dxf.tag,
                    value=attrib.dxf.text,
                    layer=attrib.dxf.get("layer", "0"),
                ))

        # Extract XDATA (extended entity data)
        xdata = {}
        try:
            if entity.xdata:
                data_dict = entity.xdata.data if hasattr(entity.xdata, "data") else entity.xdata
                if hasattr(data_dict, "items"):
                    for app_id, tags in data_dict.items():
                        xdata[app_id] = [
                            {"code": getattr(tag, "code", 1000), "value": getattr(tag, "value", str(tag))}
                            for tag in tags
                        ]
        except Exception as e:
            logger.debug(f"No XDATA for entity {dxf.handle}: {e}")

        return EntityData(
            handle=dxf.handle,
            entity_type="INSERT",
            layer=dxf.get("layer", "0"),
            block_name=dxf.get("name", ""),
            insert_point=insert_point,
            rotation=dxf.get("rotation", 0.0),
            scale=(
                dxf.get("xscale", 1.0),
                dxf.get("yscale", 1.0),
                dxf.get("zscale", 1.0),
            ),
            attributes=attributes,
            xdata=xdata,
            color=dxf.get("color", 0),
            linetype=dxf.get("linetype", ""),
        )

    def get_block_definitions(self, file_path: str) -> dict:
        """
        Extract all block definitions from the DXF file.

        Useful for understanding what component templates are available.

        Args:
            file_path: Path to the DXF file.

        Returns:
            Dictionary mapping block names to their entity counts and layers.
        """
        file_path = Path(file_path).resolve()
        if file_path.suffix.lower() == ".dwg":
            file_path = Path(self.convert_dwg_to_dxf(str(file_path)))

        doc = ezdxf.readfile(str(file_path))
        blocks = {}

        for block in doc.blocks:
            if block.name.startswith("*"):  # Skip anonymous blocks
                continue
            entities_in_block = list(block)
            layers = set()
            for ent in entities_in_block:
                layer = ent.dxf.get("layer", "0")
                layers.add(layer)

            blocks[block.name] = {
                "entity_count": len(entities_in_block),
                "layers": list(layers),
            }

        return blocks

    def get_layers(self, file_path: str) -> list[dict]:
        """
        Get all layers from the DXF file.

        Args:
            file_path: Path to the DXF file.

        Returns:
            List of dictionaries with layer information.
        """
        file_path = Path(file_path).resolve()
        if file_path.suffix.lower() == ".dwg":
            file_path = Path(self.convert_dwg_to_dxf(str(file_path)))

        doc = ezdxf.readfile(str(file_path))
        layers = []

        for layer in doc.layers:
            layers.append({
                "name": layer.dxf.name,
                "color": layer.dxf.get("color", 7),
                "linetype": layer.dxf.get("linetype", "Continuous"),
                "is_on": layer.is_on(),
                "is_frozen": layer.is_frozen(),
            })

        return layers
