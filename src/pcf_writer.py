"""
pcf_writer.py — Piping Component Format (PCF) Generator for AutoCAD Plant 3D

Generates industry-standard PCF files from mapped piping components.
PCF files can be directly imported into AutoCAD Plant 3D using the built-in
PLANTPCFTOPIPE command to generate native 3D parametric piping solids and fittings.
"""

import logging
from pathlib import Path
from datetime import datetime
from typing import Optional

from .component_mapper import Plant3DComponent

logger = logging.getLogger(__name__)


class PCFWriter:
    """
    Generates industry-standard PCF files for AutoCAD Plant 3D import.
    """

    def __init__(self, output_dir: str, project_name: str = "AP2P3D_Conversion",
                 unit_system: str = "metric"):
        self.output_dir = Path(output_dir)
        self.project_name = project_name
        self.unit_system = unit_system.lower()
        self.output_dir.mkdir(parents=True, exist_ok=True)

    def write(self, components: list[Plant3DComponent]) -> Path:
        """
        Write all components to a master PCF file.
        Groups components by pipeline / LineNumberTag.
        """
        pcf_path = self.output_dir / f"{self.project_name}.pcf"

        # Group components by line number
        lines: dict[str, list[Plant3DComponent]] = {}
        for comp in components:
            line_no = comp.properties.get("LineNumberTag") or "UNASSIGNED"
            if line_no not in lines:
                lines[line_no] = []
            lines[line_no].append(comp)

        bore_unit = "MM" if self.unit_system == "metric" else "INCH"
        coord_unit = "MM" if self.unit_system == "metric" else "INCH"

        with open(pcf_path, "w", encoding="utf-8") as f:
            # Header
            f.write("ISOGEN-FILES ISOGEN.FLS\n")
            f.write(f"UNITS-BORE           {bore_unit}\n")
            f.write(f"UNITS-CO-ORDS        {coord_unit}\n")
            f.write(f"UNITS-BOLT-LENGTH    {coord_unit}\n")
            f.write(f"UNITS-BOLT-DIA       {coord_unit}\n")
            f.write("UNITS-WEIGHT         KGS\n")
            f.write("\n")

            for line_no, comps in lines.items():
                spec = ""
                for c in comps:
                    s = c.properties.get("PipingSpec")
                    if s:
                        spec = s
                        break

                f.write(f"PIPELINE-REFERENCE   {line_no}\n")
                f.write(f"    PROJECT-IDENTIFIER   {self.project_name}\n")
                if spec:
                    f.write(f"    PIPING-SPEC          {spec}\n")
                f.write(f"    DATE-DMY             {datetime.now().strftime('%d/%m/%Y')}\n")
                f.write("\n")

                for comp in comps:
                    self._write_component(f, comp)

        logger.info(f"PCF file written: {pcf_path}")
        return pcf_path

    def _write_component(self, f, comp: Plant3DComponent):
        """Write a single component block into the PCF file."""
        fam = comp.plant3d_part_family.upper()
        cls = comp.plant3d_class.upper()
        props = comp.properties
        size = comp.plant3d_part_size or "0"
        desc = props.get("Description", "")
        item_code = props.get("Tag") or props.get("PartSizeShortDescription") or comp.source_block_name
        spec = props.get("PipingSpec", "")
        material = props.get("Material", "")
        schedule = props.get("Schedule", "")

        ports = comp.ports
        p1 = ports[0].get("location") if len(ports) >= 1 else comp.position
        p2 = ports[1].get("location") if len(ports) >= 2 else comp.position
        end1 = ports[0].get("end_type", "BW") if len(ports) >= 1 else "BW"
        end2 = ports[1].get("end_type", "BW") if len(ports) >= 2 else "BW"
        if not end1:
            end1 = "BW"
        if not end2:
            end2 = "BW"
        end1 = end1.split(";")[0].strip()
        end2 = end2.split(";")[0].strip()

        # 1. Pipe
        if "PIPE" in fam and cls == "PIPERUN":
            f.write("PIPE\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            if material:
                f.write(f"    MATERIAL  {material}\n")
            if schedule:
                f.write(f"    SCHEDULE  {schedule}\n")
            f.write("\n")

        # 2. Elbow / Bend
        elif "ELBOW" in fam or "BEND" in fam:
            cp = comp.center_point or comp.position
            f.write("ELBOW\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            f.write(f"    CENTRE-POINT  {cp[0]:.4f} {cp[1]:.4f} {cp[2]:.4f}\n")
            angle = 9000 if ("90" in fam or "90" in desc) else (4500 if "45" in fam else 9000)
            f.write(f"    ANGLE  {angle}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")

        # 3. Valve
        elif cls == "VALVE" or "VALVE" in fam:
            valve_type = "GATE-VALVE" if "GATE" in fam else (
                "BALL-VALVE" if "BALL" in fam else (
                    "CHECK-VALVE" if "CHECK" in fam else (
                        "GLOBE-VALVE" if "GLOBE" in fam else "VALVE"
                    )
                )
            )
            f.write(f"{valve_type}\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            if comp.center_point:
                cp = comp.center_point
                f.write(f"    CENTRE-POINT  {cp[0]:.4f} {cp[1]:.4f} {cp[2]:.4f}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
                f.write(f"    TAG  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")

        # 4. Flange
        elif "FLANGE" in fam:
            f.write("FLANGE\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")

        # 5. Tee
        elif "TEE" in fam:
            p3 = ports[2].get("location") if len(ports) >= 3 else p2
            size2 = props.get("NominalDiameter2") or size
            f.write("TEE\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            f.write(f"    BRANCH1-POINT  {p3[0]:.4f} {p3[1]:.4f} {p3[2]:.4f}  {size2}  BW\n")
            if comp.center_point:
                cp = comp.center_point
                f.write(f"    CENTRE-POINT  {cp[0]:.4f} {cp[1]:.4f} {cp[2]:.4f}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")

        # 6. Reducer
        elif "REDUCER" in fam:
            size2 = props.get("NominalDiameter2") or size
            red_type = "REDUCER-ECCENTRIC" if "ECC" in fam else "REDUCER-CONCENTRIC"
            f.write(f"{red_type}\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size2}  {end2}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")

        # 7. Weld
        elif "WELD" in fam:
            f.write("WELD\n")
            pos = comp.position
            f.write(f"    END-POINT  {pos[0]:.4f} {pos[1]:.4f} {pos[2]:.4f}  {size}  BW\n")
            f.write("    CATEGORY  FABRICATION\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            f.write("\n")

        # 8. Support
        elif "SUPPORT" in fam or cls == "SUPPORT":
            pos = comp.pipe_point or comp.position
            f.write("SUPPORT\n")
            f.write(f"    CO-ORDS  {pos[0]:.4f} {pos[1]:.4f} {pos[2]:.4f}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            f.write("\n")

        # 9. Specialty / Instrument / Other
        else:
            item_type = "INSTRUMENT" if "INSTR" in fam else "SPECIALTY-ITEM"
            f.write(f"{item_type}\n")
            f.write(f"    END-POINT  {p1[0]:.4f} {p1[1]:.4f} {p1[2]:.4f}  {size}  {end1}\n")
            f.write(f"    END-POINT  {p2[0]:.4f} {p2[1]:.4f} {p2[2]:.4f}  {size}  {end2}\n")
            if item_code:
                f.write(f"    ITEM-CODE  {item_code}\n")
            if desc:
                f.write(f"    DESCRIPTION  {desc}\n")
            if spec:
                f.write(f"    PIPING-SPEC  {spec}\n")
            f.write("\n")
