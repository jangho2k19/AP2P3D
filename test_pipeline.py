"""
test_pipeline.py — Integration test with a synthetic AutoPLANT DXF

Creates a sample DXF file mimicking AutoPLANT piping data,
then runs the full conversion pipeline to verify all modules work.
"""

import os
import sys
import tempfile
import ezdxf

from src.dwg_reader import DWGReader
from src.autoplant_extractor import AutoPLANTExtractor
from src.component_mapper import ComponentMapper
from src.plant3d_writer import Plant3DWriter
from src.report_generator import ReportGenerator
from src.config_manager import ConfigManager
from src.pid_validator import PIDValidator
from src.batch_processor import BatchProcessor

# -- Create a synthetic AutoPLANT-style DXF ----------------------------------

def create_sample_autoplant_dxf(output_path: str):
    """Create a DXF file with blocks and attributes mimicking AutoPLANT."""
    doc = ezdxf.new("R2018")
    msp = doc.modelspace()

    # Register AutoPLANT XDATA application
    doc.appids.new("AUTOPLANT")

    # Create AutoPLANT-style layers
    doc.layers.add("AP-PIPE", color=1)
    doc.layers.add("AP-FITTING", color=3)
    doc.layers.add("AP-VALVE", color=4)
    doc.layers.add("AP-FLANGE", color=5)

    # ---- Block: PIPE_SEGMENT ----
    pipe_block = doc.blocks.new("PIPE_SEGMENT")
    pipe_block.add_line((0, 0, 0), (10, 0, 0))
    pipe_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    pipe_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    pipe_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    pipe_block.add_attdef("MATERIAL", insert=(0, -2, 0), text="")
    pipe_block.add_attdef("SCHEDULE", insert=(0, -2.5, 0), text="")

    # ---- Block: ELBOW_LR_90 ----
    elbow_block = doc.blocks.new("ELBOW_LR_90")
    elbow_block.add_arc((0, 0, 0), radius=1, start_angle=0, end_angle=90)
    elbow_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    elbow_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    elbow_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    elbow_block.add_attdef("TAG", insert=(0, -2, 0), text="")
    elbow_block.add_attdef("DESCRIPTION", insert=(0, -2.5, 0), text="")

    # ---- Block: GATE_VALVE ----
    valve_block = doc.blocks.new("GATE_VALVE")
    valve_block.add_circle((0, 0, 0), radius=0.5)
    valve_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    valve_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    valve_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    valve_block.add_attdef("TAG", insert=(0, -2, 0), text="")
    valve_block.add_attdef("RATING", insert=(0, -2.5, 0), text="")
    valve_block.add_attdef("END_TYPE", insert=(0, -3, 0), text="")

    # ---- Block: FLANGE_WN ----
    flange_block = doc.blocks.new("FLANGE_WN")
    flange_block.add_circle((0, 0, 0), radius=0.75)
    flange_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    flange_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    flange_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    flange_block.add_attdef("RATING", insert=(0, -2, 0), text="")

    # ---- Block: REDUCER_CONC ----
    reducer_block = doc.blocks.new("REDUCER_CONC")
    reducer_block.add_line((0, 0, 0), (2, 0, 0))
    reducer_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    reducer_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    reducer_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    reducer_block.add_attdef("SIZE2", insert=(0, -2, 0), text="")

    # ---- Block: TEE_EQUAL ----
    tee_block = doc.blocks.new("TEE_EQUAL")
    tee_block.add_line((-1, 0, 0), (1, 0, 0))
    tee_block.add_line((0, 0, 0), (0, 1, 0))
    tee_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
    tee_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
    tee_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
    tee_block.add_attdef("TAG", insert=(0, -2, 0), text="")

    # ========================================================================
    # INSERT COMPONENTS INTO MODELSPACE (simulating an AutoPLANT piping run)
    # ========================================================================

    # Pipeline 1: 6"-CS150-001 — a 6" carbon steel line
    # Flange → Pipe → Elbow → Pipe → Valve → Pipe → Tee → Pipe → Flange

    # Flange at start
    ins = msp.add_blockref("FLANGE_WN", insert=(0, 0, 0), dxfattribs={"layer": "AP-FLANGE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "RATING": "150#",
    })

    # Pipe segment 1
    ins = msp.add_blockref("PIPE_SEGMENT", insert=(1, 0, 0), dxfattribs={"layer": "AP-PIPE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "MATERIAL": "A106 Gr.B",
        "SCHEDULE": "40",
    })

    # 90° LR Elbow
    ins = msp.add_blockref("ELBOW_LR_90", insert=(11, 0, 0), dxfattribs={"layer": "AP-FITTING"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "TAG": "EL-001",
        "DESCRIPTION": "90 DEG LR ELBOW BW",
    })

    # Pipe segment 2 (vertical)
    ins = msp.add_blockref("PIPE_SEGMENT", insert=(11, 1, 0), dxfattribs={"layer": "AP-PIPE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "MATERIAL": "A106 Gr.B",
        "SCHEDULE": "40",
    })

    # Gate Valve
    ins = msp.add_blockref("GATE_VALVE", insert=(11, 6, 0), dxfattribs={"layer": "AP-VALVE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "TAG": "XV-101",
        "RATING": "150#",
        "END_TYPE": "FLG",
    })

    # Pipe segment 3
    ins = msp.add_blockref("PIPE_SEGMENT", insert=(11, 8, 0), dxfattribs={"layer": "AP-PIPE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "MATERIAL": "A106 Gr.B",
        "SCHEDULE": "40",
    })

    # Tee (equal)
    ins = msp.add_blockref("TEE_EQUAL", insert=(11, 15, 0), dxfattribs={"layer": "AP-FITTING"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "6\"-CS150-001",
        "SPEC": "CS150",
        "SIZE": "6",
        "TAG": "TEE-001",
    })

    # Pipeline 2: 4"-CS150-002 — branch off the tee
    # Reducer → Pipe → Flange
    ins = msp.add_blockref("REDUCER_CONC", insert=(13, 15, 0), dxfattribs={"layer": "AP-FITTING"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "4\"-CS150-002",
        "SPEC": "CS150",
        "SIZE": "6",
        "SIZE2": "4",
    })

    ins = msp.add_blockref("PIPE_SEGMENT", insert=(15, 15, 0), dxfattribs={"layer": "AP-PIPE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "4\"-CS150-002",
        "SPEC": "CS150",
        "SIZE": "4",
        "MATERIAL": "A106 Gr.B",
        "SCHEDULE": "40",
    })

    ins = msp.add_blockref("FLANGE_WN", insert=(25, 15, 0), dxfattribs={"layer": "AP-FLANGE"})
    ins.add_auto_attribs({
        "LINE_NUMBER": "4\"-CS150-002",
        "SPEC": "CS150",
        "SIZE": "4",
        "RATING": "150#",
    })

    doc.saveas(output_path)
    print(f"[OK] Sample AutoPLANT DXF created: {output_path}")
    return output_path


# -- Run the conversion pipeline ----------------------------------------------

def run_test():
    """Run the full conversion pipeline on the sample DXF."""
    from src.dwg_reader import DWGReader
    from src.autoplant_extractor import AutoPLANTExtractor
    from src.component_mapper import ComponentMapper
    from src.plant3d_writer import Plant3DWriter
    from src.report_generator import ReportGenerator

    import logging
    logging.basicConfig(level=logging.INFO,
                        format="%(asctime)s [%(levelname)s] %(name)s: %(message)s")

    # Create sample DXF
    test_dir = os.path.join(os.path.dirname(__file__), "test_output")
    os.makedirs(test_dir, exist_ok=True)
    sample_dxf = os.path.join(test_dir, "sample_autoplant.dxf")
    create_sample_autoplant_dxf(sample_dxf)

    # Step 1: Read
    print("\n--- Step 1: Reading DXF ---")
    reader = DWGReader()
    entities = reader.read(sample_dxf)
    print(f"  Entities: {len(entities)}")

    # Step 2: Extract
    print("\n--- Step 2: Extracting AutoPLANT components ---")
    extractor = AutoPLANTExtractor()
    components = extractor.extract(entities)
    print(f"  Components: {len(components)}")
    for comp in components:
        print(f"    [{comp.component_type.value:12}] {comp.block_name:20} "
              f"Line: {comp.line_number:20} Size: {comp.nominal_size}")

    # Step 3: Connectivity
    print("\n--- Step 3: Building connectivity ---")
    connections = extractor.build_connectivity(components, tolerance=2.0)
    print(f"  Connections: {len(connections)}")

    # Step 4: Map
    print("\n--- Step 4: Mapping to Plant 3D ---")
    mapper = ComponentMapper(unit_system="imperial")
    mapped = mapper.map_components(components)
    for m in mapped:
        status = "[OK]" if m.is_mapped else "[!!]"
        print(f"    {status} {m.plant3d_class:16} {m.plant3d_part_family:25} "
              f"Size: {m.plant3d_part_size}")

    # Step 5: Write
    print("\n--- Step 5: Writing output ---")
    output_dir = os.path.join(test_dir, "plant3d_output")
    writer = Plant3DWriter(output_dir, project_name="TestConversion")
    files = writer.write_all(mapped, connections)

    report_gen = ReportGenerator(output_dir, project_name="TestConversion")
    report_files = report_gen.generate_all(components, mapped, source_file="sample_autoplant.dxf", connections=connections)
    files.update(report_files)

    print("\n--- Output Files ---")
    for key, path in files.items():
        print(f"  -> {key}: {path}")

    # Summary
    report = mapper.generate_mapping_report(mapped)
    print(f"\n--- Results ---")
    print(f"  Total:   {report['total_components']}")
    print(f"  Mapped:  {report['successfully_mapped']}")
    print(f"  Review:  {report['needs_review']}")
    print(f"  Rate:    {report['success_rate']}")

    print("\n[PASS] Single-drawing pipeline test passed!")
    return True


def test_config_and_pid(sample_dxf: str):
    """Test ConfigManager and PIDValidator reconciliation."""
    from src.config_manager import ConfigManager
    from src.pid_validator import PIDValidator

    print("\n=== Testing ConfigManager & PIDValidator ===")
    config = ConfigManager(spec_map_cli="CS150=CS150_Metric;MMCS150=CS150_Metric")
    assert config.map_spec("CS150") == "CS150_Metric", "CLI spec override failed"
    assert config.extract_service("6\"-CW-1001-CS150") == "Cooling Water", "Service extraction failed"

    # Test custom part family override
    override = config.match_part_family_override("VALVE_BALL_SPECIAL", "Ball Valve 150#")
    assert override is not None and override[1] == "Ball Valve", "Part family override failed"

    # Test P&ID Reconciliation
    reader = DWGReader()
    extractor = AutoPLANTExtractor()
    mapper = ComponentMapper(config=config)

    entities = reader.read(sample_dxf)
    components = extractor.extract(entities)
    mapped = mapper.map_components(components)

    pid_csv = os.path.join(os.path.dirname(__file__), "test_pid_line_list.csv")
    validator = PIDValidator(pid_csv, config=config)
    res = validator.reconcile(mapped)

    assert res["status"] == "SUCCESS", "Reconciliation did not succeed"
    assert res["summary"]["total_3d_lines"] >= 2, "Expected at least 2 lines in 3D"
    assert res["summary"]["matched_lines"] >= 2, "Expected at least 2 lines to match"
    print(f"[PASS] ConfigManager & PIDValidator test passed! ({res['summary']['matched_lines']} lines matched)")
    return True


def _ensure_batch_models(batch_dir: str):
    """Generate synthetic multi-drawing batch models for integration testing."""
    import shutil
    os.makedirs(batch_dir, exist_ok=True)
    root = os.path.dirname(__file__)

    # 1. Unit100_Piping.dwg
    dwg_src = os.path.join(root, "test.dwg")
    unit100 = os.path.join(batch_dir, "Unit100_Piping.dwg")
    if os.path.exists(dwg_src) and not os.path.exists(unit100):
        shutil.copy(dwg_src, unit100)

    # 2. Unit200_Piping.dxf
    sample_dxf = os.path.join(root, "test_output", "sample_autoplant.dxf")
    unit200 = os.path.join(batch_dir, "Unit200_Piping.dxf")
    if os.path.exists(sample_dxf) and not os.path.exists(unit200):
        shutil.copy(sample_dxf, unit200)

    # 3. Unit300_TieIns.dxf (testing cross-drawing pipeline continuity)
    unit300 = os.path.join(batch_dir, "Unit300_TieIns.dxf")
    if not os.path.exists(unit300):
        doc = ezdxf.new("R2018")
        msp = doc.modelspace()
        doc.layers.add("AP-PIPE", color=1)
        doc.layers.add("AP-VALVE", color=4)

        pipe_block = doc.blocks.new("PIPE_SEGMENT")
        pipe_block.add_line((0, 0, 0), (15, 0, 0))
        pipe_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
        pipe_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
        pipe_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")

        valve_block = doc.blocks.new("CHECK_VALVE")
        valve_block.add_circle((0, 0, 0), radius=0.6)
        valve_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
        valve_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
        valve_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
        valve_block.add_attdef("TAG", insert=(0, -2, 0), text="")

        ins = msp.add_blockref("PIPE_SEGMENT", insert=(1000, 660, 0), dxfattribs={"layer": "AP-PIPE"})
        ins.add_auto_attribs({"LINE_NUMBER": 'PO-1105-6"-AA-IH', "SPEC": "MMCS150", "SIZE": "6"})

        ins = msp.add_blockref("CHECK_VALVE", insert=(1015, 660, 0), dxfattribs={"layer": "AP-VALVE"})
        ins.add_auto_attribs({"LINE_NUMBER": 'PO-1105-6"-AA-IH', "SPEC": "MMCS150", "SIZE": "6", "TAG": "CKV-1105"})

        ins = msp.add_blockref("PIPE_SEGMENT", insert=(500, 500, 0), dxfattribs={"layer": "AP-PIPE"})
        ins.add_auto_attribs({"LINE_NUMBER": '3"-CW-2001-CS150', "SPEC": "CS150", "SIZE": "3"})

        doc.saveas(unit300)


def test_batch_processor():
    """Test BatchProcessor across multi-drawing model directory."""
    from src.batch_processor import BatchProcessor
    from src.config_manager import ConfigManager

    print("\n=== Testing BatchProcessor Multi-Drawing Suite ===")
    batch_dir = os.path.join(os.path.dirname(__file__), "batch_models")
    _ensure_batch_models(batch_dir)

    out_dir = os.path.join(os.path.dirname(__file__), "test_output", "batch_test_out")
    cfg = ConfigManager()
    batch_proc = BatchProcessor(
        input_dir=batch_dir,
        output_dir=out_dir,
        project_name="BatchIntegrationTest",
        config=cfg,
    )

    results = batch_proc.process_all()
    stats = results["summary"]["statistics"]
    assert stats["total_drawings"] >= 3, f"Expected 3 drawings, found {stats['total_drawings']}"
    assert stats["successful_drawings"] == stats["total_drawings"], "Expected all drawings to succeed"
    assert stats["total_components"] >= 20, "Expected >= 20 components across drawings"
    assert stats["cross_drawing_pipelines"] >= 1, "Expected at least 1 cross-drawing line detected"

    assert os.path.exists(os.path.join(out_dir, "consolidated_components.csv")), "Master BOM CSV missing"
    assert os.path.exists(os.path.join(out_dir, "consolidated_lines.csv")), "Master lines CSV missing"
    assert os.path.exists(os.path.join(out_dir, "consolidated_project.db")), "Consolidated SQLite DB missing"
    assert os.path.exists(os.path.join(out_dir, "consolidated_report.html")), "Consolidated HTML report missing"

    print(f"[PASS] BatchProcessor test passed! ({stats['total_drawings']} drawings, {stats['total_components']} components)")
    return True


if __name__ == "__main__":
    success = run_test()
    sample_dxf = os.path.join(os.path.dirname(__file__), "test_output", "sample_autoplant.dxf")
    success = success and test_config_and_pid(sample_dxf)
    success = success and test_batch_processor()
    if success:
        print("\n==========================================")
        print("  ALL AP2P3D INTEGRATION TESTS PASSED!    ")
        print("==========================================")
    sys.exit(0 if success else 1)

