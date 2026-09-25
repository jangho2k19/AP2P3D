"""
main.py — AP2P3D Conversion Tool CLI

Command-line interface for converting Bentley AutoPLANT DWG/DXF models
to AutoCAD Plant 3D format, with support for:
- Single-drawing conversion (DWG/DXF -> DXF, PCF, SQLite, 3D HTML, CSV)
- Batch processing of drawing directories with multi-drawing continuity analysis
- Configurable spec translation dictionaries & part family overrides
- 2D P&ID line list cross-referencing and reconciliation audits

Usage:
    # Single drawing conversion
    python main.py --input model.dwg --output ./output/
    python main.py --input model.dxf --output ./output/ --config custom_config.json

    # With 2D P&ID verification
    python main.py --input model.dwg --output ./output/ --pid line_list.csv

    # Batch conversion of an entire facility directory
    python main.py --batch-dir ./models/ --output ./project_output/
    python main.py --batch-dir ./models/ --output ./project_output/ --pid master_line_list.csv

    # Generate configuration template
    python main.py --generate-config ap2p3d_config.json
"""

import argparse
import json
import logging
import os
import sys
from pathlib import Path
from datetime import datetime
from typing import Optional

# Force UTF-8 output on Windows
os.environ.setdefault("PYTHONIOENCODING", "utf-8")
try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

from rich.console import Console
from rich.table import Table
from rich.panel import Panel
from rich.progress import Progress, SpinnerColumn, TextColumn, BarColumn
from rich import print as rprint

from src.dwg_reader import DWGReader
from src.autoplant_extractor import AutoPLANTExtractor
from src.component_mapper import ComponentMapper
from src.plant3d_writer import Plant3DWriter
from src.report_generator import ReportGenerator
from src.config_manager import ConfigManager
from src.pid_validator import PIDValidator
from src.batch_processor import BatchProcessor

console = Console(force_terminal=True)


def setup_logging(verbose: bool = False, log_file: str = None):
    """Configure logging."""
    level = logging.DEBUG if verbose else logging.INFO
    handlers = [logging.StreamHandler()]

    if log_file:
        handlers.append(logging.FileHandler(log_file))

    logging.basicConfig(
        level=level,
        format="%(asctime)s [%(levelname)s] %(name)s: %(message)s",
        handlers=handlers,
    )


def print_banner():
    """Print the application banner."""
    banner = """
[bold blue]+===============================================================+[/]
[bold blue]|[/]  [bold white]AP2P3D[/] -- AutoPLANT to Plant 3D Conversion Suite  v1.1   [bold blue]|[/]
[bold blue]|[/]  [dim]Native 3D Mesh, PCF, SQLite, Batch Mode & P&ID Audit[/]       [bold blue]|[/]
[bold blue]+===============================================================+[/]
"""
    console.print(banner)


def print_summary(
    entities_count: int,
    components_count: int,
    mapped_count: int,
    unmapped_count: int,
    lines_count: int,
):
    """Print conversion summary table."""
    table = Table(title="Conversion Summary", show_header=False, border_style="blue")
    table.add_column("Metric", style="bold")
    table.add_column("Value", justify="right")

    table.add_row("Total DXF entities", str(entities_count))
    table.add_row("Piping components found", str(components_count))
    table.add_row("Successfully mapped", f"[green]{mapped_count}[/green]")
    table.add_row("Needs review", f"[yellow]{unmapped_count}[/yellow]")
    table.add_row(
        "Success rate",
        f"[{'green' if mapped_count/max(components_count,1)*100 >= 90 else 'yellow'}]"
        f"{mapped_count/max(components_count,1)*100:.1f}%[/]"
    )
    table.add_row("Unique pipelines", str(lines_count))

    console.print(table)


def run_analysis(args):
    """Run analysis-only mode -- inspect without converting."""
    console.print("\n[bold cyan]Analysis Mode[/]\n")

    input_path = Path(args.input).resolve()
    is_dwg = input_path.suffix.lower() == ".dwg"

    reader = DWGReader(oda_converter_path=args.oda_path)

    with Progress(
        SpinnerColumn(), TextColumn("[progress.description]{task.description}"),
        console=console,
    ) as progress:
        task = progress.add_task("Reading file...", total=None)
        entities = reader.read(str(input_path))
        progress.update(task, description=f"Read {len(entities)} entities")

    console.print(f"\n  Total entities extracted: [bold]{len(entities)}[/]\n")

    if is_dwg:
        from src.dwg_converter import get_dwg_version, extract_strings_from_dwg
        version_code, version_name = get_dwg_version(str(input_path))
        console.print(f"  DWG Version: [bold]{version_name}[/] ({version_code})\n")

        extracted = extract_strings_from_dwg(str(input_path))
        console.print("[bold]Extracted Strings by Category:[/]")
        for cat in ["block", "layer", "attribute", "line_number", "size"]:
            items = [e["value"] for e in extracted if cat in e["categories"]]
            if items:
                console.print(f"\n  [bold cyan]{cat.upper()}[/] ({len(items)} found):")
                for item in sorted(set(items)):
                    console.print(f"    - {item}")

        console.print(f"\n  [dim]Total categorized strings: {len(extracted)}[/]")

    # Show entities found
    if entities:
        console.print("\n[bold]Entities Found (sample):[/]")
        entity_table = Table(show_header=True, border_style="dim")
        entity_table.add_column("Handle")
        entity_table.add_column("Type")
        entity_table.add_column("Layer")
        entity_table.add_column("Block Name")
        entity_table.add_column("Attributes")
        for entity in entities[:50]:
            attr_str = ", ".join(
                f"{a.tag}={a.value}" for a in entity.attributes[:3]
            )
            if len(entity.attributes) > 3:
                attr_str += f" (+{len(entity.attributes)-3} more)"
            entity_table.add_row(
                entity.handle,
                entity.entity_type,
                entity.layer,
                entity.block_name or "-",
                attr_str or "-",
            )
        console.print(entity_table)
        if len(entities) > 50:
            console.print(f"  [dim]...and {len(entities)-50} more entities[/]")

    # Show attribute summary
    all_tags = set()
    for entity in entities:
        for attr in entity.attributes:
            all_tags.add(attr.tag)
    if all_tags:
        console.print("\n[bold]Attribute Tags Found:[/]")
        for tag in sorted(all_tags):
            console.print(f"  - {tag}")


def run_conversion(args, config: ConfigManager, pid_validator: Optional[PIDValidator] = None):
    """Run the single-drawing conversion pipeline."""
    console.print("\n[bold cyan]🔄 Converting single drawing...[/]\n")

    input_path = Path(args.input).resolve()
    output_dir = Path(args.output).resolve()
    project_name = args.project or input_path.stem

    tolerance = args.tolerance if args.tolerance is not None else config.tolerance
    unit_system = args.unit if args.unit is not None else config.units

    with Progress(
        SpinnerColumn(),
        TextColumn("[progress.description]{task.description}"),
        BarColumn(),
        console=console,
    ) as progress:

        # Step 1: Read DWG/DXF
        task = progress.add_task("Reading input file...", total=6 if pid_validator else 5)
        reader = DWGReader(oda_converter_path=args.oda_path)
        entities = reader.read(str(input_path))
        progress.advance(task)

        # Step 2: Extract AutoPLANT components
        progress.update(task, description="Extracting piping components...")
        extractor = AutoPLANTExtractor()
        components = extractor.extract(entities)
        progress.advance(task)

        if not components:
            console.print(
                "\n[bold yellow]⚠ No piping components found![/]\n"
                "This may mean:\n"
                "  • The file doesn't contain AutoPLANT piping data\n"
                "  • Try running with [bold]--analyze[/] to inspect the file\n"
            )
            return

        # Step 3: Build connectivity
        progress.update(task, description="Building connectivity...")
        connections = extractor.build_connectivity(components, tolerance=tolerance)
        progress.advance(task)

        # Step 4: Map to Plant 3D with ConfigManager
        progress.update(task, description="Mapping to Plant 3D (with catalog & spec rules)...")
        mapper = ComponentMapper(unit_system=unit_system, config=config)
        mapped = mapper.map_components(components)
        progress.advance(task)

        # Step 5: P&ID Reconciliation (if requested)
        pid_results = None
        if pid_validator:
            progress.update(task, description="Cross-referencing with 2D P&ID line list...")
            pid_results = pid_validator.reconcile(mapped)
            progress.advance(task)

        # Step 6: Write output
        progress.update(task, description="Writing Plant 3D output files...")
        writer = Plant3DWriter(str(output_dir), project_name)
        output_files = writer.write_all(mapped, connections)

        # If P&ID reconciliation active, export CSV
        if pid_validator and pid_results:
            pid_csv_path = output_dir / f"{project_name}_pid_reconciliation.csv"
            pid_validator.export_csv(pid_results, str(pid_csv_path))
            output_files["pid_reconciliation"] = str(pid_csv_path)

        report_gen = ReportGenerator(str(output_dir), project_name)
        report_files = report_gen.generate_all(
            components, mapped, source_file=input_path.name,
            connections=connections, pid_results=pid_results
        )
        output_files.update(report_files)
        progress.advance(task)

    # Print summary
    mapped_count = sum(1 for c in mapped if c.is_mapped)
    unmapped_count = len(mapped) - mapped_count
    line_numbers = set(
        c.properties.get("LineNumberTag", "")
        for c in mapped if c.properties.get("LineNumberTag")
    )

    print_summary(
        entities_count=len(entities),
        components_count=len(components),
        mapped_count=mapped_count,
        unmapped_count=unmapped_count,
        lines_count=len(line_numbers),
    )

    # P&ID Reconciliation summary if run
    if pid_results and pid_results.get("summary"):
        psum = pid_results["summary"]
        pid_table = Table(title="P&ID Line List Verification", show_header=False, border_style="green")
        pid_table.add_column("Metric", style="bold")
        pid_table.add_column("Value", justify="right")
        pid_table.add_row("Lines in 3D Model", str(psum.get("total_3d_lines", 0)))
        pid_table.add_row("Lines in P&ID Schedule", str(psum.get("total_pid_lines", 0)))
        pid_table.add_row("Fully Verified & Matched", f"[green]{psum.get('matched_lines', 0)}[/green]")
        pid_table.add_row("Spec / Size Discrepancies", f"[yellow]{psum.get('spec_mismatches', 0) + psum.get('size_mismatches', 0)}[/yellow]")
        pid_table.add_row("Compliance Rate", f"[bold green]{psum.get('compliance_rate', 0)}%[/bold green]")
        console.print("\n")
        console.print(pid_table)

    # Print output files
    console.print("\n[bold]Output Files Generated:[/]")
    for key, path in output_files.items():
        console.print(f"  📄 [dim]{key}:[/] {path}")

    console.print(
        f"\n[bold green]✅ Conversion complete![/] "
        f"Open [cyan]{output_files.get('html_report')}[/] in your browser."
    )


def run_batch(args, config: ConfigManager, pid_validator: Optional[PIDValidator] = None):
    """Run batch conversion across all drawings in a directory."""
    console.print("\n[bold cyan]🔄 Running Batch Conversion...[/]\n")

    input_dir = Path(args.batch_dir).resolve()
    output_dir = Path(args.output).resolve()
    project_name = args.project or input_dir.name

    patterns = [p.strip() for p in args.pattern.split(",")] if args.pattern else ["*.dwg", "*.dxf"]

    batch_proc = BatchProcessor(
        input_dir=str(input_dir),
        output_dir=str(output_dir),
        project_name=project_name,
        config=config,
        pid_validator=pid_validator,
        oda_path=args.oda_path,
        file_patterns=patterns,
        recursive=args.recursive,
    )

    files = batch_proc.discover_files()
    if not files:
        console.print(f"[bold yellow]⚠ No matching drawing files found in: {input_dir}[/]")
        return

    console.print(f"Discovered [bold]{len(files)}[/] drawing file(s) to process.\n")

    with Progress(
        SpinnerColumn(),
        TextColumn("[progress.description]{task.description}"),
        BarColumn(),
        console=console,
    ) as progress:
        task = progress.add_task("Converting batch drawings...", total=len(files))

        def on_step(idx, total, fname):
            progress.update(task, description=f"Processing [{idx}/{total}]: {fname}")
            progress.advance(task)

        results_data = batch_proc.process_all(progress_callback=on_step)

    # Print batch summary table
    summary = results_data.get("summary", {}).get("statistics", {})
    table = Table(title="Batch Conversion Summary", show_header=False, border_style="blue")
    table.add_column("Metric", style="bold")
    table.add_column("Value", justify="right")

    table.add_row("Total Drawings Processed", str(summary.get("total_drawings", 0)))
    table.add_row("Successful Drawings", f"[green]{summary.get('successful_drawings', 0)}[/green]")
    table.add_row("Total Piping Assets Found", str(summary.get("total_components", 0)))
    table.add_row("Successfully Mapped Assets", f"[green]{summary.get('mapped_components', 0)}[/green]")
    table.add_row(
        "Overall Success Rate",
        f"[{'green' if summary.get('overall_success_rate', 0) >= 90 else 'yellow'}]{summary.get('overall_success_rate', 0)}%[/]"
    )
    table.add_row("Unique Pipelines", str(summary.get("unique_pipelines", 0)))
    table.add_row("Cross-Drawing Continuity Lines", str(summary.get("cross_drawing_pipelines", 0)))

    console.print("\n")
    console.print(table)

    # Deliverables list
    console.print("\n[bold]Consolidated Project Deliverables:[/]")
    console.print(f"  📄 [dim]Master BOM CSV:[/] {output_dir / 'consolidated_components.csv'}")
    console.print(f"  📄 [dim]Master Pipeline Register CSV:[/] {output_dir / 'consolidated_lines.csv'}")
    console.print(f"  📄 [dim]Consolidated Project SQLite DB:[/] {output_dir / 'consolidated_project.db'}")
    console.print(f"  📄 [dim]Consolidated Interactive HTML Dashboard:[/] {results_data.get('consolidated_report')}")
    if (output_dir / "pid_reconciliation.csv").exists():
        console.print(f"  📄 [dim]P&ID Reconciliation Audit:[/] {output_dir / 'pid_reconciliation.csv'}")
    console.print(f"  📄 [dim]Project Machine Summary JSON:[/] {output_dir / 'project_summary.json'}")

    console.print(
        f"\n[bold green]✅ Batch conversion complete![/] "
        f"Open [cyan]{results_data.get('consolidated_report')}[/] for the complete project dashboard."
    )


def main():
    """Main entry point."""
    parser = argparse.ArgumentParser(
        prog="ap2p3d",
        description="AutoPLANT to AutoCAD Plant 3D Conversion Suite",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""
Examples:
  # Convert a single DWG/DXF
  python main.py --input test.dwg --output ./output/
  python main.py --input test.dxf --output ./output/ --config config.json

  # Convert with P&ID line list cross-referencing
  python main.py --input test.dwg --output ./output/ --pid pid_line_list.csv

  # Batch convert an entire models directory
  python main.py --batch-dir ./models/ --output ./batch_output/
  python main.py --batch-dir ./models/ --output ./batch_output/ --pid line_list.csv

  # Export default configuration template
  python main.py --generate-config ap2p3d_config.json
        """,
    )

    group = parser.add_mutually_exclusive_group(required=False)
    group.add_argument(
        "--input", "-i", default=None,
        help="Path to input AutoPLANT DWG or DXF file"
    )
    group.add_argument(
        "--batch-dir", "-b", default=None,
        help="Directory containing AutoPLANT DWG/DXF files for batch conversion"
    )
    group.add_argument(
        "--generate-config", default=None, metavar="CONFIG_PATH",
        help="Generate default configuration template file and exit"
    )

    parser.add_argument(
        "--output", "-o", default="./output",
        help="Output directory for Plant 3D deliverables (default: ./output)"
    )
    parser.add_argument(
        "--project", "-p", default=None,
        help="Project name (default: derived from input file or directory)"
    )
    parser.add_argument(
        "--config", "-c", default=None,
        help="Path to custom configuration file (.json or .yaml) for spec and part family mapping"
    )
    parser.add_argument(
        "--spec-map", default=None,
        help="CLI spec mapping override string, e.g. 'MMCS150=CS150_Metric;SS150=SS150'"
    )
    parser.add_argument(
        "--pid", default=None,
        help="Path to 2D P&ID Line List file (.csv or .xlsx) for cross-referencing & reconciliation"
    )
    parser.add_argument(
        "--pattern", default="*.dwg,*.dxf",
        help="Batch mode: file search pattern(s) comma-separated (default: *.dwg,*.dxf)"
    )
    parser.add_argument(
        "--recursive", "-r", action="store_true",
        help="Batch mode: search subdirectories recursively"
    )
    parser.add_argument(
        "--analyze", "-a", action="store_true",
        help="Analysis mode: inspect file structure without converting"
    )
    parser.add_argument(
        "--unit", "-u", choices=["imperial", "metric"], default=None,
        help="Unit system for size normalization (default: imperial or from config)"
    )
    parser.add_argument(
        "--tolerance", "-t", type=float, default=None,
        help="Connection tolerance in drawing units (default: 0.1 or from config)"
    )
    parser.add_argument(
        "--oda-path", default=None,
        help="Path to ODA File Converter executable (for DWG files if AutoCAD Core Console is unavailable)"
    )
    parser.add_argument(
        "--verbose", "-v", action="store_true",
        help="Enable verbose debug logging"
    )
    parser.add_argument(
        "--log-file", default=None,
        help="Write logs to file"
    )

    args = parser.parse_args()

    # Handle --generate-config early
    if args.generate_config:
        cfg = ConfigManager()
        out_cfg = cfg.export_template(args.generate_config)
        console.print(f"[bold green]Default configuration template created:[/] {out_cfg}")
        sys.exit(0)

    # Validate that either --input or --batch-dir is provided
    if not args.input and not args.batch_dir:
        parser.print_help()
        console.print("\n[bold red]Error:[/] You must specify either --input <file> or --batch-dir <folder>.")
        sys.exit(1)

    # Setup
    setup_logging(verbose=args.verbose, log_file=args.log_file)
    print_banner()

    # Initialize ConfigManager
    config = ConfigManager(config_source=args.config, spec_map_cli=args.spec_map)
    if args.unit:
        config.config["units"] = args.unit
    if args.tolerance is not None:
        config.config["tolerance"] = args.tolerance

    # Initialize PIDValidator if requested
    pid_validator = None
    if args.pid:
        pid_validator = PIDValidator(pid_file_path=args.pid, config=config)

    # Run selected mode
    try:
        if args.batch_dir:
            run_batch(args, config=config, pid_validator=pid_validator)
        elif args.analyze:
            run_analysis(args)
        else:
            run_conversion(args, config=config, pid_validator=pid_validator)
    except FileNotFoundError as e:
        console.print(f"[bold red]Error:[/] {e}")
        sys.exit(1)
    except RuntimeError as e:
        console.print(f"[bold red]Error:[/] {e}")
        sys.exit(1)
    except Exception as e:
        console.print(f"[bold red]Unexpected error:[/] {e}")
        if args.verbose:
            console.print_exception()
        sys.exit(1)


if __name__ == "__main__":
    main()
