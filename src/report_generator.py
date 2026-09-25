"""
report_generator.py — Conversion Report Generator with Interactive 3D Viewer

Creates detailed HTML and CSV reports of the conversion results,
including an interactive 3D WebGL/Canvas piping viewer, component mapping
statistics, topological flow sequences, and pipeline summaries.
"""

import csv
import json
import logging
from pathlib import Path
from datetime import datetime
from typing import Optional

from jinja2 import Template

from .autoplant_extractor import PipingComponent
from .component_mapper import Plant3DComponent

logger = logging.getLogger(__name__)


# HTML report template with embedded Interactive 3D Piping Viewer
HTML_TEMPLATE = """<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>{{ title }} — AP2P3D Conversion Report</title>
    <style>
        :root {
            --bg-primary: #0b1120;
            --bg-secondary: #131d31;
            --bg-card: #1e293b;
            --text-primary: #f8fafc;
            --text-secondary: #94a3b8;
            --accent-blue: #38bdf8;
            --accent-indigo: #818cf8;
            --accent-green: #34d399;
            --accent-red: #f87171;
            --accent-amber: #fbbf24;
            --border: #334155;
        }

        * { margin: 0; padding: 0; box-sizing: border-box; }

        body {
            font-family: 'Segoe UI', -apple-system, BlinkMacSystemFont, Roboto, sans-serif;
            background: var(--bg-primary);
            color: var(--text-primary);
            line-height: 1.6;
            padding: 2rem;
        }

        .container { max-width: 1250px; margin: 0 auto; }

        header {
            margin-bottom: 2rem;
            display: flex;
            justify-content: space-between;
            align-items: flex-start;
            border-bottom: 1px solid var(--border);
            padding-bottom: 1.5rem;
        }

        h1 {
            font-size: 2.2rem;
            font-weight: 800;
            background: linear-gradient(135deg, var(--accent-blue), var(--accent-indigo));
            -webkit-background-clip: text;
            -webkit-text-fill-color: transparent;
        }

        .subtitle {
            color: var(--text-secondary);
            margin-top: 0.3rem;
            font-size: 0.95rem;
        }

        .deliverables-grid {
            display: grid;
            grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
            gap: 1rem;
            margin-bottom: 2rem;
        }

        .deliv-card {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 10px;
            padding: 1rem 1.25rem;
            display: flex;
            align-items: center;
            gap: 0.85rem;
            transition: transform 0.2s, border-color 0.2s;
        }

        .deliv-card:hover {
            transform: translateY(-2px);
            border-color: var(--accent-blue);
        }

        .deliv-icon {
            font-size: 1.8rem;
            line-height: 1;
        }

        .deliv-info h4 {
            font-size: 0.95rem;
            color: var(--text-primary);
        }

        .deliv-info p {
            font-size: 0.75rem;
            color: var(--text-secondary);
        }

        .stats-grid {
            display: grid;
            grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
            gap: 1rem;
            margin-bottom: 2rem;
        }

        .stat-card {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 12px;
            padding: 1.5rem;
            text-align: center;
        }

        .stat-value {
            font-size: 2.5rem;
            font-weight: 800;
        }

        .stat-value.success { color: var(--accent-green); }
        .stat-value.warning { color: var(--accent-amber); }
        .stat-value.error { color: var(--accent-red); }
        .stat-value.info { color: var(--accent-blue); }

        .stat-label {
            color: var(--text-secondary);
            font-size: 0.85rem;
            text-transform: uppercase;
            letter-spacing: 0.05em;
            margin-top: 0.25rem;
        }

        .section {
            background: var(--bg-secondary);
            border: 1px solid var(--border);
            border-radius: 12px;
            padding: 1.75rem;
            margin-bottom: 2rem;
        }

        .section h2 {
            font-size: 1.3rem;
            margin-bottom: 1.25rem;
            color: var(--accent-blue);
            display: flex;
            align-items: center;
            gap: 0.5rem;
        }

        /* 3D Canvas Viewer */
        .viewer-container {
            position: relative;
            background: #050811;
            border: 1px solid var(--border);
            border-radius: 8px;
            overflow: hidden;
            width: 100%;
            height: 480px;
        }

        #pipeCanvas {
            width: 100%;
            height: 100%;
            display: block;
            cursor: grab;
        }

        #pipeCanvas:active {
            cursor: grabbing;
        }

        .viewer-controls {
            position: absolute;
            top: 12px;
            right: 12px;
            display: flex;
            gap: 8px;
            background: rgba(19, 29, 49, 0.85);
            padding: 6px 10px;
            border-radius: 6px;
            border: 1px solid var(--border);
            font-size: 0.75rem;
            color: var(--text-secondary);
            backdrop-filter: blur(4px);
        }

        .viewer-btn {
            background: var(--bg-card);
            color: var(--text-primary);
            border: 1px solid var(--border);
            padding: 4px 10px;
            border-radius: 4px;
            cursor: pointer;
            font-size: 0.75rem;
        }

        .viewer-btn:hover {
            background: var(--accent-blue);
            color: #000;
        }

        .viewer-tooltip {
            position: absolute;
            bottom: 12px;
            left: 12px;
            background: rgba(15, 23, 42, 0.9);
            border: 1px solid var(--accent-blue);
            border-radius: 6px;
            padding: 8px 12px;
            font-size: 0.8rem;
            color: var(--text-primary);
            pointer-events: none;
            display: none;
            backdrop-filter: blur(4px);
            max-width: 320px;
        }

        /* Flow Sequence */
        .flow-chain {
            display: flex;
            flex-wrap: wrap;
            gap: 0.75rem;
            align-items: center;
            padding: 1rem 0;
        }

        .flow-node {
            background: var(--bg-card);
            border: 1px solid var(--border);
            border-radius: 8px;
            padding: 0.6rem 0.9rem;
            font-size: 0.85rem;
        }

        .flow-node.pipe { border-color: var(--accent-blue); }
        .flow-node.elbow { border-color: var(--accent-amber); }
        .flow-node.valve { border-color: #c084fc; }
        .flow-node.weld { border-color: #94a3b8; }
        .flow-node.support { border-color: var(--accent-green); }

        .flow-arrow {
            color: var(--accent-blue);
            font-weight: bold;
            font-size: 1.1rem;
        }

        table {
            width: 100%;
            border-collapse: collapse;
            font-size: 0.85rem;
        }

        th {
            background: var(--bg-card);
            padding: 0.75rem 1rem;
            text-align: left;
            border-bottom: 2px solid var(--border);
            color: var(--text-secondary);
            font-weight: 600;
            text-transform: uppercase;
            font-size: 0.75rem;
            letter-spacing: 0.05em;
        }

        td {
            padding: 0.65rem 1rem;
            border-bottom: 1px solid var(--border);
        }

        tr:hover { background: rgba(56, 189, 248, 0.04); }

        .badge {
            display: inline-block;
            padding: 0.2rem 0.6rem;
            border-radius: 9999px;
            font-size: 0.75rem;
            font-weight: 600;
        }

        .badge-success { background: rgba(52, 211, 153, 0.15); color: var(--accent-green); }
        .badge-warning { background: rgba(251, 191, 36, 0.15); color: var(--accent-amber); }
        .badge-error { background: rgba(248, 113, 113, 0.15); color: var(--accent-red); }
        .badge-green { background: rgba(52, 211, 153, 0.15); color: var(--accent-green); }
        .badge-amber { background: rgba(251, 191, 36, 0.15); color: var(--accent-amber); }
        .badge-red { background: rgba(248, 113, 113, 0.15); color: var(--accent-red); }
        .badge-blue { background: rgba(56, 189, 248, 0.15); color: var(--accent-blue); }
        .badge-gray { background: rgba(148, 163, 184, 0.15); color: var(--text-secondary); }

        .bar-chart { margin-top: 0.5rem; }

        .bar-row {
            display: flex;
            align-items: center;
            margin-bottom: 0.5rem;
        }

        .bar-label {
            width: 220px;
            font-size: 0.85rem;
            color: var(--text-secondary);
            flex-shrink: 0;
        }

        .bar-container {
            flex: 1;
            height: 24px;
            background: var(--bg-card);
            border-radius: 4px;
            overflow: hidden;
            margin: 0 0.75rem;
        }

        .bar-fill {
            height: 100%;
            background: linear-gradient(90deg, var(--accent-blue), var(--accent-indigo));
            border-radius: 4px;
            transition: width 0.5s ease;
            display: flex;
            align-items: center;
            padding-left: 0.5rem;
            font-size: 0.75rem;
            font-weight: 600;
            min-width: 35px;
        }

        .bar-count {
            font-size: 0.85rem;
            color: var(--text-secondary);
            width: 40px;
            text-align: right;
        }

        .footer {
            text-align: center;
            color: var(--text-secondary);
            font-size: 0.85rem;
            padding: 2rem 0;
            border-top: 1px solid var(--border);
            margin-top: 2rem;
        }
    </style>
</head>
<body>
    <div class="container">
        <header>
            <div>
                <h1>{{ title }}</h1>
                <p class="subtitle">
                    Bentley AutoPLANT to AutoCAD Plant 3D Migration Report &nbsp;|&nbsp;
                    Source: <strong>{{ source_file }}</strong> &nbsp;|&nbsp;
                    {{ generated_at }}
                </p>
            </div>
            <div style="text-align: right;">
                <span class="badge badge-success" style="font-size: 0.85rem; padding: 0.4rem 0.8rem;">
                    AP2P3D v1.0
                </span>
            </div>
        </header>

        <!-- Deliverables Grid -->
        <div class="deliverables-grid">
            <div class="deliv-card">
                <div class="deliv-icon">📄</div>
                <div class="deliv-info">
                    <h4>PCF Model (.pcf)</h4>
                    <p>Plant 3D PLANTPCFTOPIPE import</p>
                </div>
            </div>
            <div class="deliv-card">
                <div class="deliv-icon">📐</div>
                <div class="deliv-info">
                    <h4>Plant 3D Drawing (.dxf)</h4>
                    <p>3D Meshes, Centerlines & XDATA</p>
                </div>
            </div>
            <div class="deliv-card">
                <div class="deliv-icon">🗄️</div>
                <div class="deliv-info">
                    <h4>SQLite Database (.db)</h4>
                    <p>Plant 3D Piping.dcf schema & Ports</p>
                </div>
            </div>
            <div class="deliv-card">
                <div class="deliv-icon">🌐</div>
                <div class="deliv-info">
                    <h4>Model Topology (.json)</h4>
                    <p>Component graph & connection pairs</p>
                </div>
            </div>
            <div class="deliv-card">
                <div class="deliv-icon">📊</div>
                <div class="deliv-info">
                    <h4>BOM Catalog (.csv)</h4>
                    <p>Tabular component schedule</p>
                </div>
            </div>
        </div>

        <!-- Summary Stats -->
        <div class="stats-grid">
            <div class="stat-card">
                <div class="stat-value info">{{ stats.total }}</div>
                <div class="stat-label">Total Piping Components</div>
            </div>
            <div class="stat-card">
                <div class="stat-value success">{{ stats.mapped }}</div>
                <div class="stat-label">Successfully Mapped</div>
            </div>
            <div class="stat-card">
                <div class="stat-value warning">{{ stats.unmapped }}</div>
                <div class="stat-label">Needs Review</div>
            </div>
            <div class="stat-card">
                <div class="stat-value {% if stats.rate_num >= 90 %}success{% elif stats.rate_num >= 70 %}warning{% else %}error{% endif %}">
                    {{ stats.rate }}
                </div>
                <div class="stat-label">Success Rate</div>
            </div>
        </div>

        <!-- Interactive 3D Viewer -->
        <div class="section">
            <h2>🕹️ Interactive 3D Piping Spool Viewer</h2>
            <p style="color: var(--text-secondary); font-size: 0.85rem; margin-bottom: 0.75rem;">
                Left-click & drag to rotate in 3D &nbsp;|&nbsp; Scroll wheel to zoom &nbsp;|&nbsp; Hover over elements to inspect properties
            </p>
            <div class="viewer-container">
                <canvas id="pipeCanvas" width="1100" height="480"></canvas>
                <div class="viewer-controls">
                    <span>Rotate: Drag</span>
                    <span>•</span>
                    <span>Zoom: Wheel</span>
                    <span>•</span>
                    <button class="viewer-btn" id="btnReset">Reset View</button>
                    <button class="viewer-btn" id="btnIso">Iso View</button>
                </div>
                <div class="viewer-tooltip" id="tooltip"></div>
            </div>
        </div>

        <!-- Component Distribution -->
        <div class="section">
            <h2>Component Distribution by Family</h2>
            <div class="bar-chart">
                {% for item in type_distribution %}
                <div class="bar-row">
                    <span class="bar-label">{{ item.name }}</span>
                    <div class="bar-container">
                        <div class="bar-fill" style="width: {{ item.percent }}%">
                            {{ item.percent }}%
                        </div>
                    </div>
                    <span class="bar-count">{{ item.count }}</span>
                </div>
                {% endfor %}
            </div>
        </div>

        <!-- Pipeline Summary -->
        {% if pipelines %}
        <div class="section">
            <h2>Pipeline Summary</h2>
            <table>
                <thead>
                    <tr>
                        <th>Line Number</th>
                        <th>Spec</th>
                        <th>Nominal Size</th>
                        <th>Components</th>
                    </tr>
                </thead>
                <tbody>
                    {% for pipeline in pipelines %}
                    <tr>
                        <td><strong>{{ pipeline.line_number }}</strong></td>
                        <td>{{ pipeline.spec }}</td>
                        <td>{{ pipeline.size }}</td>
                        <td>{{ pipeline.count }}</td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>
        {% endif %}
 
        <!-- P&ID Verification Audit -->
        {% if pid_summary %}
        <div class="section">
            <h2>📋 P&ID Engineering Reconciliation Audit</h2>
            <div class="stats-grid" style="margin-bottom: 1.5rem;">
                <div class="stat-card">
                    <div class="stat-value">{{ pid_summary.total_3d_lines }}</div>
                    <div class="stat-label">3D Model Lines</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value">{{ pid_summary.total_pid_lines }}</div>
                    <div class="stat-label">P&ID Line List Lines</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value success">{{ pid_summary.matched_lines }}</div>
                    <div class="stat-label">Matched</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value warning">{{ pid_summary.spec_mismatches + pid_summary.size_mismatches }}</div>
                    <div class="stat-label">Discrepancies</div>
                </div>
                <div class="stat-card">
                    <div class="stat-value {% if pid_summary.compliance_rate >= 90 %}success{% elif pid_summary.compliance_rate >= 70 %}warning{% else %}error{% endif %}">
                        {{ pid_summary.compliance_rate }}%
                    </div>
                    <div class="stat-label">Compliance Rate</div>
                </div>
            </div>
            <table>
                <thead>
                    <tr>
                        <th>Line Number</th>
                        <th>Status</th>
                        <th>3D Spec</th>
                        <th>P&ID Spec</th>
                        <th>3D Size</th>
                        <th>P&ID Size</th>
                        <th>P&ID Drawing</th>
                        <th>Audit Notes</th>
                    </tr>
                </thead>
                <tbody>
                    {% for item in pid_items %}
                    <tr>
                        <td><strong>{{ item.line_number }}</strong></td>
                        <td><span class="badge {{ item.status_badge }}">{{ item.status }}</span></td>
                        <td>{{ item.spec_3d }}</td>
                        <td>{{ item.spec_pid }}</td>
                        <td>{{ item.size_3d }}</td>
                        <td>{{ item.size_pid }}</td>
                        <td>{{ item.pid_drawing }}</td>
                        <td><span style="font-size: 0.8rem; color: var(--text-secondary);">{{ item.notes }}</span></td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>
        {% endif %}

        <!-- Component Details -->
        <div class="section">
            <h2>Component Schedule & Mapping Details</h2>
            <table>
                <thead>
                    <tr>
                        <th>Handle</th>
                        <th>Source Block</th>
                        <th>Plant 3D Class</th>
                        <th>Part Family</th>
                        <th>Size</th>
                        <th>Line Number</th>
                        <th>Ports</th>
                        <th>Status</th>
                    </tr>
                </thead>
                <tbody>
                    {% for comp in components %}
                    <tr>
                        <td><code>{{ comp.handle }}</code></td>
                        <td>{{ comp.source_block }}</td>
                        <td>{{ comp.plant3d_class }}</td>
                        <td><strong>{{ comp.part_family }}</strong></td>
                        <td>{{ comp.size }}</td>
                        <td>{{ comp.line_number }}</td>
                        <td>{{ comp.port_count }}</td>
                        <td>
                            {% if comp.is_mapped %}
                            <span class="badge badge-success">Mapped</span>
                            {% else %}
                            <span class="badge badge-warning">Review</span>
                            {% endif %}
                        </td>
                    </tr>
                    {% endfor %}
                </tbody>
            </table>
        </div>

        <div class="footer">
            Generated with AP2P3D v1.0 &nbsp;•&nbsp; Automated AutoPLANT to AutoCAD Plant 3D Migration Engine
        </div>
    </div>

    <!-- Embedded 3D Viewer Script -->
    <script>
        const components = {{ components_json | safe }};

        const canvas = document.getElementById('pipeCanvas');
        const ctx = canvas.getContext('2d');
        const tooltip = document.getElementById('tooltip');

        // Bounding box
        let minX = Infinity, minY = Infinity, minZ = Infinity;
        let maxX = -Infinity, maxY = -Infinity, maxZ = -Infinity;

        components.forEach(c => {
            const pts = [];
            if (c.ports && c.ports.length > 0) {
                c.ports.forEach(p => pts.push(p.location));
            } else {
                pts.push(c.position);
            }
            if (c.center_point) pts.push(c.center_point);
            if (c.pipe_point) pts.push(c.pipe_point);

            pts.forEach(p => {
                if (p[0] < minX) minX = p[0];
                if (p[0] > maxX) maxX = p[0];
                if (p[1] < minY) minY = p[1];
                if (p[1] > maxY) maxY = p[1];
                if (p[2] < minZ) minZ = p[2];
                if (p[2] > maxZ) maxZ = p[2];
            });
        });

        if (!isFinite(minX)) {
            minX = minY = minZ = -10;
            maxX = maxY = maxZ = 10;
        }

        const center = [
            (minX + maxX) / 2,
            (minY + maxY) / 2,
            (minZ + maxZ) / 2,
        ];
        const span = Math.max(maxX - minX, maxY - minY, maxZ - minZ, 10);

        let angleX = -0.55;
        let angleY = 0.75;
        let baseZoom = 300 / span;
        let zoom = baseZoom;
        let panX = 0;
        let panY = 0;
        let isDragging = false;
        let lastMouseX = 0;
        let lastMouseY = 0;

        function project(x, y, z) {
            // Translate to center
            let dx = (x - center[0]) * zoom;
            let dy = (y - center[1]) * zoom;
            let dz = (z - center[2]) * zoom;

            // Rotate around Y
            let x1 = dx * Math.cos(angleY) + dz * Math.sin(angleY);
            let y1 = dy;
            let z1 = -dx * Math.sin(angleY) + dz * Math.cos(angleY);

            // Rotate around X
            let x2 = x1;
            let y2 = y1 * Math.cos(angleX) - z1 * Math.sin(angleX);
            let z2 = y1 * Math.sin(angleX) + z1 * Math.cos(angleX);

            // Screen projection
            return {
                x: canvas.width / 2 + x2 + panX,
                y: canvas.height / 2 - y2 + panY,
                z: z2
            };
        }

        function draw() {
            ctx.clearRect(0, 0, canvas.width, canvas.height);

            // Draw grid
            ctx.strokeStyle = '#152033';
            ctx.lineWidth = 1;
            const gridStep = span / 5;
            for (let i = -3; i <= 3; i++) {
                const pA = project(center[0] - span * 0.7, center[1] + i * gridStep, minZ);
                const pB = project(center[0] + span * 0.7, center[1] + i * gridStep, minZ);
                ctx.beginPath();
                ctx.moveTo(pA.x, pA.y);
                ctx.lineTo(pB.x, pB.y);
                ctx.stroke();

                const pC = project(center[0] + i * gridStep, center[1] - span * 0.7, minZ);
                const pD = project(center[0] + i * gridStep, center[1] + span * 0.7, minZ);
                ctx.beginPath();
                ctx.moveTo(pC.x, pC.y);
                ctx.lineTo(pD.x, pD.y);
                ctx.stroke();
            }

            // Draw components
            components.forEach(c => {
                const fam = (c.plant3d_part_family || '').toUpperCase();
                const cls = (c.plant3d_class || '').toUpperCase();
                const ports = c.ports || [];

                let color = '#38bdf8'; // Pipe cyan
                let lineWidth = 10 * (zoom / baseZoom);

                if (fam.includes('ELBOW') || fam.includes('BEND')) {
                    color = '#fbbf24'; // Elbow amber
                    lineWidth = 12 * (zoom / baseZoom);
                } else if (cls.includes('VALVE') || fam.includes('VALVE')) {
                    color = '#c084fc'; // Valve purple
                    lineWidth = 14 * (zoom / baseZoom);
                } else if (fam.includes('WELD')) {
                    color = '#94a3b8'; // Weld slate
                    lineWidth = 6 * (zoom / baseZoom);
                } else if (cls.includes('SUPPORT') || fam.includes('SUPPORT')) {
                    color = '#34d399'; // Support emerald
                    lineWidth = 4 * (zoom / baseZoom);
                }

                ctx.strokeStyle = color;
                ctx.fillStyle = color;
                ctx.lineWidth = Math.max(lineWidth, 3);
                ctx.lineCap = 'round';
                ctx.lineJoin = 'round';

                if (ports.length >= 2) {
                    const pA = project(ports[0].location[0], ports[0].location[1], ports[0].location[2]);
                    const pB = project(ports[1].location[0], ports[1].location[1], ports[1].location[2]);

                    if (c.center_point && (fam.includes('ELBOW') || fam.includes('BEND'))) {
                        const pC = project(c.center_point[0], c.center_point[1], c.center_point[2]);
                        ctx.beginPath();
                        ctx.moveTo(pA.x, pA.y);
                        ctx.quadraticCurveTo(pC.x, pC.y, pB.x, pB.y);
                        ctx.stroke();
                    } else {
                        ctx.beginPath();
                        ctx.moveTo(pA.x, pA.y);
                        ctx.lineTo(pB.x, pB.y);
                        ctx.stroke();
                    }

                    // End rings
                    ctx.beginPath();
                    ctx.arc(pA.x, pA.y, lineWidth / 2, 0, Math.PI * 2);
                    ctx.arc(pB.x, pB.y, lineWidth / 2, 0, Math.PI * 2);
                    ctx.fill();

                } else {
                    const pos = c.pipe_point || c.position;
                    const p = project(pos[0], pos[1], pos[2]);

                    if (cls.includes('SUPPORT')) {
                        // Draw support T-marker
                        const s = 15;
                        ctx.beginPath();
                        ctx.moveTo(p.x - s, p.y);
                        ctx.lineTo(p.x + s, p.y);
                        ctx.moveTo(p.x, p.y);
                        ctx.lineTo(p.x, p.y + s * 1.5);
                        ctx.stroke();
                    } else {
                        ctx.beginPath();
                        ctx.arc(p.x, p.y, Math.max(lineWidth, 5), 0, Math.PI * 2);
                        ctx.fill();
                    }
                }
            });
        }

        // Mouse interaction
        canvas.addEventListener('mousedown', e => {
            isDragging = true;
            lastMouseX = e.clientX;
            lastMouseY = e.clientY;
        });

        window.addEventListener('mouseup', () => { isDragging = false; });

        window.addEventListener('mousemove', e => {
            if (isDragging) {
                const dx = e.clientX - lastMouseX;
                const dy = e.clientY - lastMouseY;
                angleY += dx * 0.01;
                angleX += dy * 0.01;
                lastMouseX = e.clientX;
                lastMouseY = e.clientY;
                draw();
            } else {
                // Tooltip hit test
                const rect = canvas.getBoundingClientRect();
                const mx = e.clientX - rect.left;
                const my = e.clientY - rect.top;

                let hovered = null;
                for (let c of components) {
                    const pts = (c.ports && c.ports.length > 0)
                        ? c.ports.map(p => p.location)
                        : [c.position];
                    for (let p of pts) {
                        const s = project(p[0], p[1], p[2]);
                        const dist = Math.hypot(s.x - mx, s.y - my);
                        if (dist < 18) {
                            hovered = c;
                            break;
                        }
                    }
                    if (hovered) break;
                }

                if (hovered) {
                    tooltip.style.display = 'block';
                    tooltip.style.left = (mx + 15) + 'px';
                    tooltip.style.top = (my + 15) + 'px';
                    tooltip.innerHTML = `
                        <strong>${hovered.plant3d_part_family || 'Component'}</strong><br/>
                        <span style="color:var(--text-secondary)">Class:</span> ${hovered.plant3d_class}<br/>
                        <span style="color:var(--text-secondary)">Size:</span> ${hovered.plant3d_part_size || '-'}"<br/>
                        <span style="color:var(--text-secondary)">Handle:</span> ${hovered.source_handle}<br/>
                        <span style="color:var(--text-secondary)">Line:</span> ${hovered.properties?.LineNumberTag || '-'}
                    `;
                } else {
                    tooltip.style.display = 'none';
                }
            }
        });

        canvas.addEventListener('wheel', e => {
            e.preventDefault();
            const factor = e.deltaY < 0 ? 1.15 : 0.85;
            zoom *= factor;
            draw();
        });

        document.getElementById('btnReset').addEventListener('click', () => {
            angleX = -0.55;
            angleY = 0.75;
            zoom = baseZoom;
            panX = 0;
            panY = 0;
            draw();
        });

        document.getElementById('btnIso').addEventListener('click', () => {
            angleX = -Math.PI / 6;
            angleY = Math.PI / 4;
            draw();
        });

        // Initial draw
        draw();
    </script>
</body>
</html>
"""


class ReportGenerator:
    """
    Generates HTML and CSV conversion reports with interactive 3D viewer.
    """

    def __init__(self, output_dir: str, project_name: str = "AP2P3D_Conversion"):
        self.output_dir = Path(output_dir)
        self.project_name = project_name
        self.output_dir.mkdir(parents=True, exist_ok=True)

    def generate_all(
        self,
        source_components: list[PipingComponent],
        mapped_components: list[Plant3DComponent],
        source_file: str = "",
        connections: Optional[list[tuple[str, str]]] = None,
        pid_results: Optional[dict] = None,
    ) -> dict:
        reports = {}

        html_path = self.generate_html(
            source_components, mapped_components, source_file, connections, pid_results=pid_results
        )
        reports["html_report"] = str(html_path)

        csv_path = self.generate_csv(mapped_components)
        reports["csv_report"] = str(csv_path)

        return reports

    def generate_html(
        self,
        source_components: list[PipingComponent],
        mapped_components: list[Plant3DComponent],
        source_file: str = "",
        connections: Optional[list[tuple[str, str]]] = None,
        pid_results: Optional[dict] = None,
    ) -> Path:
        html_path = self.output_dir / f"{self.project_name}_report.html"

        total = len(mapped_components)
        mapped = sum(1 for c in mapped_components if c.is_mapped)
        unmapped = total - mapped
        rate = f"{(mapped/total*100):.1f}%" if total > 0 else "N/A"
        rate_num = (mapped / total * 100) if total > 0 else 0

        type_counts: dict[str, int] = {}
        for comp in mapped_components:
            fam = comp.plant3d_part_family
            type_counts[fam] = type_counts.get(fam, 0) + 1

        type_distribution = [
            {
                "name": name,
                "count": count,
                "percent": round(count / total * 100, 1) if total > 0 else 0,
            }
            for name, count in sorted(
                type_counts.items(), key=lambda x: x[1], reverse=True
            )
        ]

        pipelines_dict: dict[str, dict] = {}
        for comp in mapped_components:
            ln = comp.properties.get("LineNumberTag", "")
            if not ln:
                continue
            if ln not in pipelines_dict:
                pipelines_dict[ln] = {
                    "line_number": ln,
                    "spec": comp.properties.get("PipingSpec", ""),
                    "size": comp.properties.get("NominalDiameter", ""),
                    "count": 0,
                }
            pipelines_dict[ln]["count"] += 1

        pipelines = sorted(pipelines_dict.values(), key=lambda x: x["line_number"])

        components = []
        for comp in mapped_components:
            components.append({
                "handle": comp.source_handle,
                "source_block": comp.source_block_name,
                "plant3d_class": comp.plant3d_class,
                "part_family": comp.plant3d_part_family,
                "size": comp.plant3d_part_size,
                "line_number": comp.properties.get("LineNumberTag", ""),
                "port_count": len(comp.ports),
                "is_mapped": comp.is_mapped,
            })

        unmapped_items = [
            {
                "handle": c.source_handle,
                "source_block": c.source_block_name,
                "notes": c.mapping_notes,
            }
            for c in mapped_components if not c.is_mapped
        ]

        components_json = json.dumps([c.to_dict() for c in mapped_components])
        connections_json = json.dumps(connections or [])

        template = Template(HTML_TEMPLATE)
        html_content = template.render(
            title=self.project_name,
            generated_at=datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
            source_file=source_file or "N/A",
            stats={
                "total": total,
                "mapped": mapped,
                "unmapped": unmapped,
                "rate": rate,
                "rate_num": rate_num,
            },
            type_distribution=type_distribution,
            pipelines=pipelines,
            components=components,
            unmapped_items=unmapped_items,
            components_json=components_json,
            connections_json=connections_json,
            pid_summary=pid_results.get("summary") if pid_results else None,
            pid_items=pid_results.get("items", []) if pid_results else [],
        )

        with open(html_path, "w", encoding="utf-8") as f:
            f.write(html_content)

        logger.info(f"HTML report written: {html_path}")
        return html_path

    def generate_csv(self, mapped_components: list[Plant3DComponent]) -> Path:
        csv_path = self.output_dir / f"{self.project_name}_components.csv"

        fieldnames = [
            "SourceHandle", "SourceBlock", "Plant3DClass", "PartFamily",
            "PartSize", "PositionX", "PositionY", "PositionZ", "Rotation",
            "LineNumber", "PipingSpec", "Material", "Tag", "Description",
            "PortCount", "IsMapped", "MappingNotes",
        ]

        with open(csv_path, "w", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=fieldnames)
            writer.writeheader()

            for comp in mapped_components:
                writer.writerow({
                    "SourceHandle": comp.source_handle,
                    "SourceBlock": comp.source_block_name,
                    "Plant3DClass": comp.plant3d_class,
                    "PartFamily": comp.plant3d_part_family,
                    "PartSize": comp.plant3d_part_size,
                    "PositionX": comp.position[0],
                    "PositionY": comp.position[1],
                    "PositionZ": comp.position[2],
                    "Rotation": comp.rotation,
                    "LineNumber": comp.properties.get("LineNumberTag", ""),
                    "PipingSpec": comp.properties.get("PipingSpec", ""),
                    "Material": comp.properties.get("Material", ""),
                    "Tag": comp.properties.get("Tag", ""),
                    "Description": comp.properties.get("Description", ""),
                    "PortCount": len(comp.ports),
                    "IsMapped": "Yes" if comp.is_mapped else "No",
                    "MappingNotes": comp.mapping_notes,
                })

        logger.info(f"CSV report written: {csv_path}")
        return csv_path
