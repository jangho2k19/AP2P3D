"""
plant3d_writer.py — Plant 3D Output Generator

Generates AutoCAD Plant 3D-compatible DXF files and project database
entries from mapped component data.
"""

import json
import math
import logging
import sqlite3
from pathlib import Path
from datetime import datetime
from typing import Optional

import ezdxf
from ezdxf import colors

from .component_mapper import Plant3DComponent
from .pcf_writer import PCFWriter

logger = logging.getLogger(__name__)


class Plant3DWriter:
    """
    Generates Plant 3D-compatible output files.

    Creates:
    1. DXF file with mapped block references and attributes
    2. JSON intermediate model for inspection/debugging
    3. SQLite database matching Plant 3D's project schema
    """

    # Plant 3D standard layers
    PLANT3D_LAYERS = {
        "P3D-Pipe": {"color": 1, "description": "Pipe runs"},
        "P3D-Pipe-Ctr": {"color": 5, "description": "Pipe centerlines"},
        "P3D-Fitting": {"color": 3, "description": "Pipe fittings"},
        "P3D-Valve": {"color": 4, "description": "Valves"},
        "P3D-Equipment": {"color": 6, "description": "Equipment"},
        "P3D-Support": {"color": 8, "description": "Supports"},
        "P3D-Insulation": {"color": 41, "description": "Insulation"},
        "P3D-Instrument": {"color": 140, "description": "Instruments"},
        "P3D-Annotation": {"color": 7, "description": "Annotations"},
    }

    # Component class → Plant 3D layer mapping
    CLASS_TO_LAYER = {
        "PipeRun": "P3D-Pipe",
        "PipeFitting": "P3D-Fitting",
        "Valve": "P3D-Valve",
        "Support": "P3D-Support",
        "InlineAsset": "P3D-Instrument",
        "EquipmentNozzle": "P3D-Equipment",
    }

    def __init__(self, output_dir: str, project_name: str = "AP2P3D_Conversion"):
        """
        Initialize the Plant 3D writer.

        Args:
            output_dir: Directory to write output files.
            project_name: Name for the Plant 3D project.
        """
        self.output_dir = Path(output_dir)
        self.project_name = project_name
        self.output_dir.mkdir(parents=True, exist_ok=True)

    def write_all(self, components: list[Plant3DComponent],
                  connections: Optional[list[tuple[str, str]]] = None) -> dict:
        """
        Write all output files.

        Args:
            components: List of mapped Plant3DComponent objects.
            connections: Optional list of (handle1, handle2) connection pairs.

        Returns:
            Dictionary with paths to all generated files.
        """
        files = {}

        # 1. Write intermediate JSON model
        json_path = self.write_json(components, connections)
        files["json_model"] = str(json_path)

        # 2. Write DXF file
        dxf_path = self.write_dxf(components)
        files["dxf_model"] = str(dxf_path)

        # 3. Write PCF file (for Plant 3D PLANTPCFTOPIPE import)
        pcf_path = self.write_pcf(components)
        files["pcf_model"] = str(pcf_path)

        # 4. Write SQLite database
        db_path = self.write_database(components, connections)
        files["sqlite_database"] = str(db_path)

        logger.info(f"All output files written to: {self.output_dir}")
        return files

    def write_pcf(self, components: list[Plant3DComponent]) -> Path:
        """
        Write industry-standard PCF file for Plant 3D PLANTPCFTOPIPE import.

        Args:
            components: List of Plant3DComponent objects.

        Returns:
            Path to the generated PCF file.
        """
        pcf_writer = PCFWriter(str(self.output_dir), self.project_name)
        return pcf_writer.write(components)

    def write_json(self, components: list[Plant3DComponent],
                   connections: Optional[list[tuple[str, str]]] = None) -> Path:
        """
        Write the intermediate JSON model.

        This is the primary debugging/inspection output. Contains all
        component data, mappings, and metadata.

        Args:
            components: List of Plant3DComponent objects.
            connections: Optional connection pairs.

        Returns:
            Path to the generated JSON file.
        """
        json_path = self.output_dir / f"{self.project_name}_model.json"

        model = {
            "project": self.project_name,
            "generated_at": datetime.now().isoformat(),
            "generator": "AP2P3D Conversion Tool v1.0",
            "statistics": {
                "total_components": len(components),
                "mapped": sum(1 for c in components if c.is_mapped),
                "unmapped": sum(1 for c in components if not c.is_mapped),
            },
            "components": [comp.to_dict() for comp in components],
            "connections": connections or [],
        }

        with open(json_path, "w", encoding="utf-8") as f:
            json.dump(model, f, indent=2, ensure_ascii=False)

        logger.info(f"JSON model written: {json_path}")
        return json_path

    def write_dxf(self, components: list[Plant3DComponent]) -> Path:
        """
        Write a Plant 3D-compatible DXF file.

        Creates a DXF with:
        - Standard Plant 3D layers
        - Block references for each component
        - Attributes containing Plant 3D properties
        - XDATA with Plant 3D metadata

        Args:
            components: List of Plant3DComponent objects.

        Returns:
            Path to the generated DXF file.
        """
        dxf_path = self.output_dir / f"{self.project_name}.dxf"

        doc = ezdxf.new("R2018")  # AutoCAD 2018 format
        msp = doc.modelspace()

        # Create Plant 3D standard layers
        for layer_name, layer_info in self.PLANT3D_LAYERS.items():
            doc.layers.add(
                layer_name,
                color=layer_info["color"],
            )

        # Create block definitions for each unique part family
        block_defs = self._create_block_definitions(doc, components)

        # Insert components into modelspace
        for comp in components:
            self._insert_component(doc, msp, comp, block_defs)
            self._add_3d_geometry(doc, msp, comp)

        doc.saveas(str(dxf_path))
        logger.info(f"DXF file written: {dxf_path}")
        return dxf_path

    def _create_block_definitions(
        self, doc: ezdxf.document.Drawing,
        components: list[Plant3DComponent]
    ) -> dict:
        """
        Create DXF block definitions for each unique component family.

        Each block includes attribute definitions for Plant 3D properties.

        Returns:
            Dictionary mapping part_family to block name.
        """
        block_defs = {}
        seen_families = set()

        for comp in components:
            family = comp.plant3d_part_family
            if family in seen_families:
                continue
            seen_families.add(family)

            # Create a clean block name
            block_name = f"P3D_{family.replace(' ', '_').replace('-', '_')}"
            block_name = "".join(c for c in block_name if c.isalnum() or c == "_")

            if block_name in doc.blocks:
                block_defs[family] = block_name
                continue

            block = doc.blocks.new(name=block_name)

            # Add a simple marker geometry (point at origin)
            # Plant 3D will replace this with proper parametric geometry
            block.add_point((0, 0, 0))

            # Add attribute definitions for Plant 3D properties
            attrib_defs = [
                ("TAG", "Tag", (0, 0, 0)),
                ("LINE_NUMBER", "LineNumberTag", (0, -0.5, 0)),
                ("SPEC", "PipingSpec", (0, -1.0, 0)),
                ("SIZE", "NominalDiameter", (0, -1.5, 0)),
                ("MATERIAL", "Material", (0, -2.0, 0)),
                ("DESCRIPTION", "Description", (0, -2.5, 0)),
                ("P3D_CLASS", "Plant3DClass", (0, -3.0, 0)),
                ("P3D_FAMILY", "PartFamily", (0, -3.5, 0)),
            ]

            for tag, prompt, insert in attrib_defs:
                block.add_attdef(
                    tag=tag,
                    insert=insert,
                    text=prompt,
                    dxfattribs={"height": 0.25, "layer": "P3D-Annotation"},
                )

            block_defs[family] = block_name

        logger.info(f"Created {len(block_defs)} block definitions")
        return block_defs

    def _insert_component(
        self, doc: ezdxf.document.Drawing, msp,
        comp: Plant3DComponent, block_defs: dict
    ):
        """
        Insert a single component into the DXF modelspace.

        Creates an INSERT entity with attributes and XDATA.
        """
        family = comp.plant3d_part_family
        block_name = block_defs.get(family)

        if not block_name:
            logger.warning(f"No block definition for family: {family}")
            return

        # Determine layer
        layer = self.CLASS_TO_LAYER.get(comp.plant3d_class, "P3D-Fitting")

        # Create INSERT entity
        insert = msp.add_blockref(
            block_name,
            insert=comp.position,
            dxfattribs={
                "layer": layer,
                "rotation": comp.rotation,
            },
        )

        # Add attributes
        props = comp.properties
        attrib_values = {
            "TAG": props.get("Tag", ""),
            "LINE_NUMBER": props.get("LineNumberTag", ""),
            "SPEC": props.get("PipingSpec", ""),
            "SIZE": props.get("NominalDiameter", comp.plant3d_part_size),
            "MATERIAL": props.get("Material", ""),
            "DESCRIPTION": props.get("Description", ""),
            "P3D_CLASS": comp.plant3d_class,
            "P3D_FAMILY": comp.plant3d_part_family,
        }

        # Auto-fill attributes from block definition
        try:
            insert.add_auto_attribs(attrib_values)
        except Exception as e:
            logger.debug(f"Could not add auto attribs: {e}")
            # Fall back to manual attribute addition
            for tag, value in attrib_values.items():
                if value:
                    try:
                        insert.add_attrib(tag=tag, text=str(value))
                    except Exception:
                        pass

        # Add XDATA with all Plant 3D properties
        try:
            app_id = "PLANT3D"
            if app_id not in doc.appids:
                doc.appids.new(app_id)

            xdata_tags = [(1000, f"CLASS={comp.plant3d_class}")]
            xdata_tags.append((1000, f"FAMILY={comp.plant3d_part_family}"))
            xdata_tags.append((1000, f"SOURCE_HANDLE={comp.source_handle}"))
            xdata_tags.append((1000, f"SOURCE_BLOCK={comp.source_block_name}"))

            for key, value in props.items():
                if value:
                    xdata_tags.append((1000, f"{key}={value}"))

            insert.set_xdata(app_id, xdata_tags)
        except Exception as e:
            logger.debug(f"Could not add XDATA: {e}")

    def _add_3d_geometry(self, doc, msp, comp: Plant3DComponent):
        """
        Add 3D centerline and 3D mesh representation to modelspace.
        """
        ports = comp.ports
        fam = comp.plant3d_part_family.upper()
        cls = comp.plant3d_class

        # Determine pipe radius (in drawing units)
        r = 25.0
        size_str = comp.properties.get("NominalDiameter") or comp.plant3d_part_size
        try:
            s_val = float(str(size_str).replace('"', '').replace('IN', '').strip())
            if s_val > 15:
                r = s_val / 2.0
            elif s_val > 0:
                r = (s_val * 25.4 / 2.0) if abs(comp.position[0]) > 50 or abs(comp.position[1]) > 50 else (s_val / 2.0)
        except Exception:
            pass

        if ports and ports[0].get("outside_diameter"):
            try:
                od = float(ports[0]["outside_diameter"])
                if od > 0:
                    r = od / 2.0
            except Exception:
                pass

        try:
            # 1. PipeRun / Pipe
            if cls == "PipeRun" or "PIPE" in fam:
                if len(ports) >= 2:
                    p1 = tuple(ports[0]["location"])
                    p2 = tuple(ports[1]["location"])
                    msp.add_line(p1, p2, dxfattribs={"layer": "P3D-Pipe-Ctr", "color": 5})
                    self._create_cylinder_mesh(msp, p1, p2, r, layer="P3D-Pipe", color=1)

            # 2. Elbow / Bend
            elif "ELBOW" in fam or "BEND" in fam:
                if len(ports) >= 2:
                    p1 = tuple(ports[0]["location"])
                    p2 = tuple(ports[1]["location"])
                    cp = tuple(comp.center_point) if comp.center_point else comp.position
                    msp.add_line(p1, cp, dxfattribs={"layer": "P3D-Pipe-Ctr", "color": 5})
                    msp.add_line(cp, p2, dxfattribs={"layer": "P3D-Pipe-Ctr", "color": 5})
                    self._create_elbow_mesh(msp, p1, p2, cp, r, layer="P3D-Fitting", color=3)

            # 3. Valve
            elif cls == "Valve" or "VALVE" in fam:
                if len(ports) >= 2:
                    p1 = tuple(ports[0]["location"])
                    p2 = tuple(ports[1]["location"])
                    msp.add_line(p1, p2, dxfattribs={"layer": "P3D-Pipe-Ctr", "color": 5})
                    self._create_valve_mesh(msp, p1, p2, r, comp.center_point, layer="P3D-Valve", color=4)

            # 4. Flange / Fitting
            elif cls == "PipeFitting":
                if len(ports) >= 2:
                    p1 = tuple(ports[0]["location"])
                    p2 = tuple(ports[1]["location"])
                    msp.add_line(p1, p2, dxfattribs={"layer": "P3D-Pipe-Ctr", "color": 5})
                    self._create_cylinder_mesh(msp, p1, p2, r * 1.25, layer="P3D-Fitting", color=3)
                elif "WELD" in fam:
                    pos = comp.position
                    msp.add_circle(pos, radius=r * 1.05, dxfattribs={"layer": "P3D-Fitting", "color": 3})

            # 5. Support
            elif cls == "Support" or "SUPPORT" in fam:
                pos = comp.position
                s = max(r * 1.5, 40.0)
                msp.add_line((pos[0] - s, pos[1], pos[2]), (pos[0] + s, pos[1], pos[2]),
                             dxfattribs={"layer": "P3D-Support", "color": 8})
                msp.add_line((pos[0], pos[1] - s, pos[2]), (pos[0], pos[1] + s, pos[2]),
                             dxfattribs={"layer": "P3D-Support", "color": 8})
                msp.add_line((pos[0], pos[1], pos[2]), (pos[0], pos[1], pos[2] - s),
                             dxfattribs={"layer": "P3D-Support", "color": 8})
        except Exception as e:
            logger.debug(f"Could not generate 3D mesh for {comp.source_handle}: {e}")

    def _create_cylinder_mesh(self, msp, p1: tuple, p2: tuple, r: float,
                              layer: str = "P3D-Pipe", color: int = 1, segments: int = 8):
        """Create a 3D cylinder surface mesh between two points."""
        dx, dy, dz = p2[0] - p1[0], p2[1] - p1[1], p2[2] - p1[2]
        length = math.sqrt(dx * dx + dy * dy + dz * dz)
        if length < 1e-4:
            return

        w = (dx / length, dy / length, dz / length)
        up = (0, 1, 0) if abs(w[0]) > 0.9 else (1, 0, 0)

        ux = up[1] * w[2] - up[2] * w[1]
        uy = up[2] * w[0] - up[0] * w[2]
        uz = up[0] * w[1] - up[1] * w[0]
        u_len = math.sqrt(ux * ux + uy * uy + uz * uz)
        if u_len < 1e-6:
            return
        u = (ux / u_len, uy / u_len, uz / u_len)

        v = (w[1] * u[2] - w[2] * u[1], w[2] * u[0] - w[0] * u[2], w[0] * u[1] - w[1] * u[0])

        vertices = []
        for i in range(segments):
            theta = 2 * math.pi * i / segments
            cos_t = math.cos(theta)
            sin_t = math.sin(theta)
            pt1 = (p1[0] + r * (cos_t * u[0] + sin_t * v[0]),
                   p1[1] + r * (cos_t * u[1] + sin_t * v[1]),
                   p1[2] + r * (cos_t * u[2] + sin_t * v[2]))
            pt2 = (p2[0] + r * (cos_t * u[0] + sin_t * v[0]),
                   p2[1] + r * (cos_t * u[1] + sin_t * v[1]),
                   p2[2] + r * (cos_t * u[2] + sin_t * v[2]))
            vertices.append(pt1)
            vertices.append(pt2)

        faces = []
        for i in range(segments):
            next_i = (i + 1) % segments
            faces.append([2 * i, 2 * next_i, 2 * next_i + 1, 2 * i + 1])

        mesh = msp.add_mesh(dxfattribs={"layer": layer, "color": color})
        with mesh.edit_data() as data:
            data.vertices = vertices
            data.faces = faces

    def _create_elbow_mesh(self, msp, p1: tuple, p2: tuple, cp: tuple, r: float,
                           layer: str = "P3D-Fitting", color: int = 3, rings: int = 6, segments: int = 8):
        """Create a 3D toroidal segmented mesh for an elbow."""
        arc_points = []
        for t in [i / rings for i in range(rings + 1)]:
            bx = (1 - t) ** 2 * p1[0] + 2 * (1 - t) * t * cp[0] + t ** 2 * p2[0]
            by = (1 - t) ** 2 * p1[1] + 2 * (1 - t) * t * cp[1] + t ** 2 * p2[1]
            bz = (1 - t) ** 2 * p1[2] + 2 * (1 - t) * t * cp[2] + t ** 2 * p2[2]
            arc_points.append((bx, by, bz))

        for i in range(len(arc_points) - 1):
            self._create_cylinder_mesh(msp, arc_points[i], arc_points[i + 1], r,
                                       layer=layer, color=color, segments=segments)

    def _create_valve_mesh(self, msp, p1: tuple, p2: tuple, r: float,
                           center_point: Optional[tuple] = None,
                           layer: str = "P3D-Valve", color: int = 4):
        """Create a 3D valve body and bonnet representation."""
        mid = center_point or (
            (p1[0] + p2[0]) / 2.0,
            (p1[1] + p2[1]) / 2.0,
            (p1[2] + p2[2]) / 2.0,
        )
        self._create_cylinder_mesh(msp, p1, mid, r * 1.15, layer=layer, color=color)
        self._create_cylinder_mesh(msp, mid, p2, r * 1.15, layer=layer, color=color)
        stem_top = (mid[0], mid[1], mid[2] + r * 2.5)
        msp.add_line(mid, stem_top, dxfattribs={"layer": layer, "color": color})
        msp.add_circle(stem_top, radius=r * 0.8, dxfattribs={"layer": layer, "color": color})

    def write_database(
        self, components: list[Plant3DComponent],
        connections: Optional[list[tuple[str, str]]] = None
    ) -> Path:
        """
        Write a SQLite database matching Plant 3D's project schema.

        Plant 3D uses SQLite databases to store piping component data,
        ports, line numbers, specs, and project metadata.

        Args:
            components: List of Plant3DComponent objects.
            connections: Optional connection pairs.

        Returns:
            Path to the generated SQLite database.
        """
        db_path = self.output_dir / f"{self.project_name}.db"
        if db_path.exists():
            try:
                db_path.unlink()
            except Exception:
                pass

        conn = sqlite3.connect(str(db_path))
        cursor = conn.cursor()

        # Create tables
        self._create_tables(cursor)

        # Insert project metadata
        cursor.execute(
            "INSERT INTO ProjectInfo (Key, Value) VALUES (?, ?)",
            ("ProjectName", self.project_name)
        )
        cursor.execute(
            "INSERT INTO ProjectInfo (Key, Value) VALUES (?, ?)",
            ("ConversionDate", datetime.now().isoformat())
        )
        cursor.execute(
            "INSERT INTO ProjectInfo (Key, Value) VALUES (?, ?)",
            ("Generator", "AP2P3D Conversion Tool v1.0")
        )

        # Insert components
        for i, comp in enumerate(components):
            cursor.execute("""
                INSERT INTO PipingComponents (
                    ComponentId, SourceHandle, SourceBlock, Plant3DClass,
                    PartFamily, PartSize, PositionX, PositionY, PositionZ,
                    Rotation, IsMapped, MappingNotes
                ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """, (
                i + 1,
                comp.source_handle,
                comp.source_block_name,
                comp.plant3d_class,
                comp.plant3d_part_family,
                comp.plant3d_part_size,
                comp.position[0],
                comp.position[1],
                comp.position[2],
                comp.rotation,
                1 if comp.is_mapped else 0,
                comp.mapping_notes,
            ))

            # Insert properties
            for key, value in comp.properties.items():
                if value:
                    cursor.execute("""
                        INSERT INTO ComponentProperties (
                            ComponentId, PropertyName, PropertyValue
                        ) VALUES (?, ?, ?)
                    """, (i + 1, key, str(value)))

            # Insert ports
            for p in comp.ports:
                loc = p.get("location", (0, 0, 0))
                dir_v = p.get("direction", (0, 0, 0))
                cursor.execute("""
                    INSERT INTO Ports (
                        ComponentId, PortName, LocationX, LocationY, LocationZ,
                        DirectionX, DirectionY, DirectionZ, NominalDiameter, EndType, JointId
                    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                """, (
                    i + 1,
                    p.get("name", ""),
                    loc[0], loc[1], loc[2],
                    dir_v[0], dir_v[1], dir_v[2],
                    str(p.get("nominal_size", "")),
                    str(p.get("end_type", "")),
                    str(p.get("joint_id", ""))
                ))

            # Insert into standard Plant 3D schema tables
            cursor.execute("""
                INSERT INTO EngineeringItems (PnPId, Tag, Description, Status)
                VALUES (?, ?, ?, ?)
            """, (i + 1, comp.properties.get("Tag", ""), comp.properties.get("Description", ""), "Active"))

            cursor.execute("""
                INSERT INTO Piping (PnPId, LineNumberTag, PipingSpec, NominalDiameter, PartFamily, Plant3DClass)
                VALUES (?, ?, ?, ?, ?, ?)
            """, (
                i + 1,
                comp.properties.get("LineNumberTag", ""),
                comp.properties.get("PipingSpec", ""),
                comp.properties.get("NominalDiameter", comp.plant3d_part_size),
                comp.plant3d_part_family,
                comp.plant3d_class
            ))

        # Insert line numbers
        line_numbers = set()
        for comp in components:
            ln = comp.properties.get("LineNumberTag", "")
            if ln and ln not in line_numbers:
                line_numbers.add(ln)
                spec = comp.properties.get("PipingSpec", "")
                size = comp.properties.get("NominalDiameter", "")
                cursor.execute("""
                    INSERT INTO LineNumbers (
                        LineNumber, PipingSpec, NominalSize
                    ) VALUES (?, ?, ?)
                """, (ln, spec, size))

        # Insert connections
        if connections:
            for handle1, handle2 in connections:
                cursor.execute("""
                    INSERT INTO Connections (Handle1, Handle2) VALUES (?, ?)
                """, (handle1, handle2))

        conn.commit()
        conn.close()

        logger.info(f"SQLite database written: {db_path}")
        return db_path

    def _create_tables(self, cursor):
        """Create the Plant 3D project database schema."""
        cursor.executescript("""
            CREATE TABLE IF NOT EXISTS ProjectInfo (
                Key TEXT PRIMARY KEY,
                Value TEXT
            );

            CREATE TABLE IF NOT EXISTS PipingComponents (
                ComponentId INTEGER PRIMARY KEY,
                SourceHandle TEXT,
                SourceBlock TEXT,
                Plant3DClass TEXT,
                PartFamily TEXT,
                PartSize TEXT,
                PositionX REAL,
                PositionY REAL,
                PositionZ REAL,
                Rotation REAL,
                IsMapped INTEGER DEFAULT 1,
                MappingNotes TEXT
            );

            CREATE TABLE IF NOT EXISTS ComponentProperties (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ComponentId INTEGER,
                PropertyName TEXT,
                PropertyValue TEXT,
                FOREIGN KEY (ComponentId) REFERENCES PipingComponents(ComponentId)
            );

            CREATE TABLE IF NOT EXISTS Ports (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ComponentId INTEGER,
                PortName TEXT,
                LocationX REAL,
                LocationY REAL,
                LocationZ REAL,
                DirectionX REAL,
                DirectionY REAL,
                DirectionZ REAL,
                NominalDiameter TEXT,
                EndType TEXT,
                JointId TEXT,
                FOREIGN KEY (ComponentId) REFERENCES PipingComponents(ComponentId)
            );

            CREATE TABLE IF NOT EXISTS EngineeringItems (
                PnPId INTEGER PRIMARY KEY,
                Tag TEXT,
                Description TEXT,
                Status TEXT
            );

            CREATE TABLE IF NOT EXISTS Piping (
                PnPId INTEGER PRIMARY KEY,
                LineNumberTag TEXT,
                PipingSpec TEXT,
                NominalDiameter TEXT,
                PartFamily TEXT,
                Plant3DClass TEXT
            );

            CREATE TABLE IF NOT EXISTS LineNumbers (
                LineNumber TEXT PRIMARY KEY,
                PipingSpec TEXT,
                NominalSize TEXT
            );

            CREATE TABLE IF NOT EXISTS Connections (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Handle1 TEXT,
                Handle2 TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_comp_props
                ON ComponentProperties(ComponentId);
            CREATE INDEX IF NOT EXISTS idx_comp_class
                ON PipingComponents(Plant3DClass);
            CREATE INDEX IF NOT EXISTS idx_ports_comp
                ON Ports(ComponentId);
        """)
