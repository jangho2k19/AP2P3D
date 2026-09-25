"""
setup_batch_test.py — Prepare multi-drawing model directory to test batch processing
"""

import os
import shutil
from pathlib import Path
import ezdxf

batch_dir = Path("f:/VS/AP2P3D/batch_models")
batch_dir.mkdir(parents=True, exist_ok=True)

# 1. Copy test.dwg as Unit100_Piping.dwg
shutil.copy("f:/VS/AP2P3D/test.dwg", batch_dir / "Unit100_Piping.dwg")

# 2. Copy sample_autoplant.dxf as Unit200_Piping.dxf
shutil.copy("f:/VS/AP2P3D/test_output/sample_autoplant.dxf", batch_dir / "Unit200_Piping.dxf")

# 3. Create Unit300_TieIns.dxf with shared line PO-1105-6"-AA-IH (testing multi-drawing continuity)
doc = ezdxf.new("R2018")
msp = doc.modelspace()
doc.layers.add("AP-PIPE", color=1)
doc.layers.add("AP-VALVE", color=4)

# Pipe block
pipe_block = doc.blocks.new("PIPE_SEGMENT")
pipe_block.add_line((0, 0, 0), (15, 0, 0))
pipe_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
pipe_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
pipe_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")

# Valve block
valve_block = doc.blocks.new("CHECK_VALVE")
valve_block.add_circle((0, 0, 0), radius=0.6)
valve_block.add_attdef("LINE_NUMBER", insert=(0, -0.5, 0), text="")
valve_block.add_attdef("SPEC", insert=(0, -1, 0), text="")
valve_block.add_attdef("SIZE", insert=(0, -1.5, 0), text="")
valve_block.add_attdef("TAG", insert=(0, -2, 0), text="")

# Insert Pipe on line PO-1105-6"-AA-IH (spans from Unit 100 into Unit 300!)
ins = msp.add_blockref("PIPE_SEGMENT", insert=(1000, 660, 0), dxfattribs={"layer": "AP-PIPE"})
ins.add_auto_attribs({
    "LINE_NUMBER": 'PO-1105-6"-AA-IH',
    "SPEC": "MMCS150",
    "SIZE": "6",
})

# Insert Check Valve on line PO-1105-6"-AA-IH
ins = msp.add_blockref("CHECK_VALVE", insert=(1015, 660, 0), dxfattribs={"layer": "AP-VALVE"})
ins.add_auto_attribs({
    "LINE_NUMBER": 'PO-1105-6"-AA-IH',
    "SPEC": "MMCS150",
    "SIZE": "6",
    "TAG": "CKV-1105",
})

# Insert a new line: 3"-CW-2001
ins = msp.add_blockref("PIPE_SEGMENT", insert=(500, 500, 0), dxfattribs={"layer": "AP-PIPE"})
ins.add_auto_attribs({
    "LINE_NUMBER": '3"-CW-2001-CS150',
    "SPEC": "CS150",
    "SIZE": "3",
})

doc.saveas(batch_dir / "Unit300_TieIns.dxf")
print("Batch test models setup successfully in:", batch_dir)
