"""
PCF Support Extractor
----------------------
Parses a PCF (Piping Component File) and extracts all SUPPORT blocks
(position, description, direction, item code, pipeline reference).

Outputs:
  1. A CSV file listing every support (for a checklist / spreadsheet review)
  2. An AutoCAD script (.scr) that draws a POINT + TEXT label at each
     support location in model space, so you can open it in AutoCAD /
     Plant 3D and SCRIPT-run it to visually see every support the PCF
     called for, then manually place real Plant 3D Support objects there.

Usage:
    python pcf_support_extractor.py input.pcf

Produces:
    input_supports.csv
    input_supports.scr
"""

import re
import sys
import csv
from pathlib import Path


def parse_pcf_supports(pcf_path: str):
    """Parse a PCF file and return a list of support dicts."""
    with open(pcf_path, "r", errors="ignore") as f:
        lines = f.readlines()

    supports = []
    current_pipeline = ""
    i = 0
    n = len(lines)

    while i < n:
        line = lines[i].rstrip("\n")
        stripped = line.strip()

        # Track which pipeline we're currently inside, for context
        if stripped.startswith("PIPELINE-REFERENCE"):
            parts = stripped.split(None, 1)
            current_pipeline = parts[1].strip() if len(parts) > 1 else ""

        # Found a SUPPORT block - it starts a new top-level keyword line
        # (no leading whitespace) equal to "SUPPORT"
        if line == "SUPPORT" or stripped == "SUPPORT" and not line.startswith(" "):
            support = {
                "pipeline": current_pipeline,
                "x": "",
                "y": "",
                "z": "",
                "bore": "",
                "item_code": "",
                "description": "",
                "direction": "",
                "skey": "",
                "line_tag": "",
            }
            i += 1
            # Read subsequent indented lines belonging to this SUPPORT block
            while i < n:
                sub = lines[i].rstrip("\n")
                if sub.strip() == "" :
                    i += 1
                    continue
                # A new top-level keyword (no leading spaces) ends this block
                if not sub.startswith(" ") and not sub.startswith("\t"):
                    break
                sub_stripped = sub.strip()

                if sub_stripped.startswith("CO-ORDS"):
                    nums = re.findall(r"[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?", sub_stripped)
                    if len(nums) >= 3:
                        support["x"], support["y"], support["z"] = nums[0], nums[1], nums[2]
                    if len(nums) >= 4:
                        support["bore"] = nums[3]
                elif sub_stripped.startswith("ITEM-CODE"):
                    support["item_code"] = sub_stripped.split(None, 1)[1].strip() if len(sub_stripped.split(None, 1)) > 1 else ""
                elif sub_stripped.startswith("ITEM-DESCRIPTION"):
                    support["description"] = sub_stripped.split(None, 1)[1].strip() if len(sub_stripped.split(None, 1)) > 1 else ""
                elif sub_stripped.startswith("SUPPORT-DIRECTION"):
                    support["direction"] = sub_stripped.split(None, 1)[1].strip() if len(sub_stripped.split(None, 1)) > 1 else ""
                elif sub_stripped.startswith("SKEY"):
                    support["skey"] = sub_stripped.split(None, 1)[1].strip() if len(sub_stripped.split(None, 1)) > 1 else ""
                elif sub_stripped.startswith("LINE-NUMBER-TAG") or sub_stripped.startswith("LINE-NUMBER"):
                    support["line_tag"] = sub_stripped.split(None, 1)[1].strip() if len(sub_stripped.split(None, 1)) > 1 else ""

                i += 1
            supports.append(support)
            continue

        i += 1

    return supports


def write_csv(supports, out_path: str):
    fields = ["pipeline", "x", "y", "z", "bore", "direction", "item_code", "description", "skey"]
    with open(out_path, "w", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=fields)
        writer.writeheader()
        for s in supports:
            writer.writerow({k: s.get(k, "") for k in fields})


def write_autocad_script(supports, out_path: str, text_height: float = 100.0):
    """
    Writes an AutoCAD .scr script that:
      - places a POINT entity at each support's X,Y,Z
      - places a TEXT label next to it with pipeline + description + direction
      - puts everything on a dedicated layer "PCF_SUPPORTS" so it's easy to
        isolate / freeze / delete later once real supports are placed.

    Run it in AutoCAD/Plant 3D with the SCRIPT command (or accoreconsole
    with /i and /s), in the SAME drawing/coordinate system the PCF came from.
    """
    lines = []
    lines.append("; Auto-generated PCF support marker script")
    lines.append("; Run with the SCRIPT command in the target drawing")
    lines.append("-LAYER")
    lines.append("M")
    lines.append("PCF_SUPPORTS")
    lines.append("C")
    lines.append("2")
    lines.append("PCF_SUPPORTS")
    lines.append("")
    lines.append("")

    for idx, s in enumerate(supports, start=1):
        if not s["x"] or not s["y"] or not s["z"]:
            continue
        x, y, z = s["x"], s["y"], s["z"]
        desc = (s["description"] or "SUPPORT").replace(",", " ").replace("\n", " ")
        direction = s["direction"] or ""
        pipeline = s["pipeline"] or ""
        label = f"{idx}: {desc} [{direction}] ({pipeline})"

        # POINT
        lines.append("-LAYER")
        lines.append("S")
        lines.append("PCF_SUPPORTS")
        lines.append("")
        lines.append("POINT")
        lines.append(f"{x},{y},{z}")

        # TEXT label, offset slightly in X so it doesn't sit on top of the point
        lines.append("TEXT")
        lines.append(f"{x},{y},{z}")
        lines.append(str(text_height))
        lines.append("0")
        lines.append(label)
        lines.append("")

    lines.append("ZOOM")
    lines.append("E")
    lines.append("")

    with open(out_path, "w") as f:
        f.write("\n".join(lines))


def main():
    if len(sys.argv) < 2:
        print("Usage: python pcf_support_extractor.py <input.pcf>")
        sys.exit(1)

    pcf_path = sys.argv[1]
    stem = Path(pcf_path).stem

    supports = parse_pcf_supports(pcf_path)
    print(f"Found {len(supports)} SUPPORT block(s) in {pcf_path}")

    csv_path = f"{stem}_supports.csv"
    scr_path = f"{stem}_supports.scr"

    write_csv(supports, csv_path)
    write_autocad_script(supports, scr_path)

    print(f"Wrote {csv_path}")
    print(f"Wrote {scr_path}")


if __name__ == "__main__":
    main()