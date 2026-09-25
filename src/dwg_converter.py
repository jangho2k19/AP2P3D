"""
dwg_converter.py — DWG to DXF converter using multiple backends

Tries multiple approaches to convert DWG to DXF:
1. ODA File Converter (if installed)
2. ezdxf odafc addon
3. LibreDWG dwgread (if installed)
4. Manual binary DWG parsing (basic fallback)
"""

import os
import re
import struct
import logging
import subprocess
from pathlib import Path
from typing import Optional

logger = logging.getLogger(__name__)

# DWG version magic bytes → AutoCAD version
DWG_VERSIONS = {
    b"AC1009": "AutoCAD R12",
    b"AC1012": "AutoCAD R13",
    b"AC1014": "AutoCAD R14",
    b"AC1015": "AutoCAD 2000",
    b"AC1018": "AutoCAD 2004",
    b"AC1021": "AutoCAD 2007",
    b"AC1024": "AutoCAD 2010",
    b"AC1027": "AutoCAD 2013",
    b"AC1032": "AutoCAD 2018",
}


def get_dwg_version(dwg_path: str) -> tuple[str, str]:
    """Read the DWG version from file header."""
    with open(dwg_path, "rb") as f:
        magic = f.read(6)
    version_name = DWG_VERSIONS.get(magic, f"Unknown ({magic})")
    return magic.decode("ascii", errors="replace"), version_name


def convert_with_autocad(dwg_path: str, output_dir: str,
                         autocad_path: Optional[str] = None) -> Optional[str]:
    """
    Convert DWG to DXF using AutoCAD Core Console (accoreconsole.exe).
    AutoCAD is natively installed and provides 100% fidelity.
    """
    if not autocad_path:
        # Search common AutoCAD install locations
        candidates = [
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
        autodesk_dir = r"C:\Program Files\Autodesk"
        if os.path.isdir(autodesk_dir):
            for item in os.listdir(autodesk_dir):
                cand = os.path.join(autodesk_dir, item, "accoreconsole.exe")
                if cand not in candidates and os.path.isfile(cand):
                    candidates.append(cand)
        for c in candidates:
            if os.path.isfile(c):
                autocad_path = c
                break

    if not autocad_path or not os.path.isfile(autocad_path):
        return None

    dwg_path = Path(dwg_path).resolve()
    os.makedirs(output_dir, exist_ok=True)
    dxf_path = Path(output_dir) / dwg_path.with_suffix(".dxf").name
    dxf_path_cad = str(dxf_path).replace("\\", "/")

    # Create temporary AutoCAD script
    scr_path = Path(output_dir) / f"_convert_{dwg_path.stem}.scr"
    scr_content = f"""FILEDIA 0
DXFOUT
"{dxf_path_cad}"
16
QUIT
_Y
"""
    try:
        with open(scr_path, "w", encoding="utf-8") as f:
            f.write(scr_content)

        cmd = [autocad_path, "/i", str(dwg_path), "/s", str(scr_path)]
        result = subprocess.run(cmd, capture_output=True, text=True, timeout=60)

        if dxf_path.exists() and dxf_path.stat().st_size > 0:
            logger.info(f"AutoCAD Core Console conversion successful: {dxf_path}")
            return str(dxf_path)
    except Exception as e:
        logger.debug(f"AutoCAD conversion error: {e}")
    finally:
        if scr_path.exists():
            try:
                scr_path.unlink()
            except Exception:
                pass

    return None


def convert_with_oda(dwg_path: str, output_dir: str,
                     oda_path: Optional[str] = None) -> Optional[str]:
    """Try conversion using ODA File Converter."""
    if not oda_path:
        # Search common paths
        candidates = [
            r"C:\Program Files\ODA\ODAFileConverter\ODAFileConverter.exe",
            r"C:\Program Files (x86)\ODA\ODAFileConverter\ODAFileConverter.exe",
        ]
        # Also search Program Files for any version
        for pf in [r"C:\Program Files\ODA", r"C:\Program Files (x86)\ODA"]:
            if os.path.isdir(pf):
                for d in os.listdir(pf):
                    candidate = os.path.join(pf, d, "ODAFileConverter.exe")
                    candidates.append(candidate)

        for c in candidates:
            if os.path.isfile(c):
                oda_path = c
                break

    if not oda_path or not os.path.isfile(oda_path):
        return None

    dwg_path = Path(dwg_path).resolve()
    input_dir = str(dwg_path.parent)
    os.makedirs(output_dir, exist_ok=True)

    cmd = [
        oda_path, input_dir, output_dir,
        "ACAD2018", "1", "0", "1", dwg_path.name
    ]

    try:
        result = subprocess.run(cmd, capture_output=True, text=True, timeout=120)
        dxf_path = os.path.join(output_dir, dwg_path.with_suffix(".dxf").name)
        if os.path.exists(dxf_path):
            logger.info(f"ODA conversion successful: {dxf_path}")
            return dxf_path
    except Exception as e:
        logger.debug(f"ODA conversion failed: {e}")

    return None


def convert_with_ezdxf_odafc(dwg_path: str, output_dir: str) -> Optional[str]:
    """Try conversion using ezdxf's odafc addon."""
    try:
        from ezdxf.addons import odafc
        if not odafc.is_available():
            return None

        dxf_name = Path(dwg_path).with_suffix(".dxf").name
        dxf_path = os.path.join(output_dir, dxf_name)
        os.makedirs(output_dir, exist_ok=True)

        doc = odafc.readfile(dwg_path)
        doc.saveas(dxf_path)
        logger.info(f"ezdxf odafc conversion successful: {dxf_path}")
        return dxf_path
    except Exception as e:
        logger.debug(f"ezdxf odafc conversion failed: {e}")
        return None


def convert_with_libredwg(dwg_path: str, output_dir: str) -> Optional[str]:
    """Try conversion using LibreDWG's dwg2dxf tool."""
    try:
        dxf_name = Path(dwg_path).with_suffix(".dxf").name
        dxf_path = os.path.join(output_dir, dxf_name)
        os.makedirs(output_dir, exist_ok=True)

        result = subprocess.run(
            ["dwg2dxf", "-o", dxf_path, dwg_path],
            capture_output=True, text=True, timeout=120
        )
        if os.path.exists(dxf_path) and os.path.getsize(dxf_path) > 0:
            logger.info(f"LibreDWG conversion successful: {dxf_path}")
            return dxf_path
    except Exception as e:
        logger.debug(f"LibreDWG conversion failed: {e}")

    return None


def extract_strings_from_dwg(dwg_path: str) -> list[dict]:
    """
    Basic binary extraction of readable strings from DWG file.
    
    This is a fallback that extracts text content directly from
    the DWG binary. It can find block names, attribute values,
    layer names, and other string data even without full DWG parsing.
    
    Returns a list of dicts with extracted string data.
    """
    logger.info(f"Performing binary string extraction from: {dwg_path}")

    with open(dwg_path, "rb") as f:
        data = f.read()

    # Extract ASCII strings (4+ chars)
    ascii_pattern = re.compile(rb'[\x20-\x7e]{4,}')
    ascii_strings = [m.group().decode('ascii') for m in ascii_pattern.finditer(data)]

    # Extract Unicode/UTF-16LE strings (common in newer DWG) using regex
    unicode_strings = []
    try:
        utf16_pattern = re.compile(rb'(?:[\x20-\x7e]\x00){4,}')
        for m in utf16_pattern.finditer(data):
            try:
                s = m.group().decode('utf-16-le')
                unicode_strings.append(s)
            except Exception:
                pass
    except Exception:
        pass

    all_strings = list(set(ascii_strings + unicode_strings))

    # Categorize extracted strings
    results = []

    # Look for layer names (common AutoPLANT patterns)
    layer_patterns = [r'^AP[-_]', r'^PLT[-_]', r'PIPE', r'VALVE', r'FITTING',
                      r'EQUIP', r'INSUL', r'FLANGE']
    
    # Look for attribute-like strings
    attrib_patterns = [
        r'LINE.?NO|LINE.?NUMBER', r'SPEC', r'SIZE', r'TAG',
        r'MATERIAL|MATL', r'SCHEDULE|SCH', r'RATING',
        r'DESCRIPTION|DESC', r'INSUL',
    ]

    # Look for block name patterns
    block_patterns = [
        r'PIPE', r'ELBOW|ELL|ELB', r'TEE', r'VALVE|VLV',
        r'FLANGE|FLG', r'REDUCER|RED', r'CAP', r'GASKET',
    ]

    for s in all_strings:
        entry = {"value": s, "categories": []}

        for pattern in layer_patterns:
            if re.search(pattern, s, re.IGNORECASE):
                entry["categories"].append("layer")
                break

        for pattern in attrib_patterns:
            if re.search(pattern, s, re.IGNORECASE):
                entry["categories"].append("attribute")
                break

        for pattern in block_patterns:
            if re.search(pattern, s, re.IGNORECASE):
                entry["categories"].append("block")
                break

        # Check for line number patterns (e.g., 6"-CS150-001)
        if re.search(r'\d+["\-]\w+\-\d+', s):
            entry["categories"].append("line_number")

        # Check for size patterns
        if re.match(r'^\d+(\.\d+)?["\s]*(IN|MM|in|mm)?$', s.strip()):
            entry["categories"].append("size")

        if entry["categories"]:
            results.append(entry)

    logger.info(f"Extracted {len(results)} categorized strings from DWG binary")
    return results


def convert_dwg(dwg_path: str, output_dir: str,
                oda_path: Optional[str] = None) -> tuple[Optional[str], str]:
    """
    Convert DWG to DXF using the best available method.

    Tries converters in order:
    1. ODA File Converter
    2. ezdxf odafc addon
    3. LibreDWG
    4. Falls back to binary string extraction

    Args:
        dwg_path: Path to input DWG file.
        output_dir: Directory for output DXF.
        oda_path: Optional explicit ODA converter path.

    Returns:
        Tuple of (dxf_path_or_None, method_used).
    """
    version_code, version_name = get_dwg_version(dwg_path)
    logger.info(f"DWG version: {version_code} ({version_name})")

    # Try AutoCAD Core Console (if installed, 100% native fidelity)
    result = convert_with_autocad(dwg_path, output_dir)
    if result:
        return result, "AutoCAD Core Console"

    # Try ODA
    result = convert_with_oda(dwg_path, output_dir, oda_path)
    if result:
        return result, "ODA File Converter"

    # Try ezdxf odafc
    result = convert_with_ezdxf_odafc(dwg_path, output_dir)
    if result:
        return result, "ezdxf odafc"

    # Try LibreDWG
    result = convert_with_libredwg(dwg_path, output_dir)
    if result:
        return result, "LibreDWG"

    # Fallback: binary extraction
    logger.warning(
        "No DWG converter found. Using binary string extraction as fallback. "
        "For best results, install ODA File Converter from: "
        "https://www.opendesign.com/guestfiles/oda_file_converter"
    )
    return None, "binary_extraction"
