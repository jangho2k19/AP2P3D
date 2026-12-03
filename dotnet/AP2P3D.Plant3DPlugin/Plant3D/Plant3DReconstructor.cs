using System;
using System.Collections.Generic;
using System.IO;
using AP2P3D.Plant3DPlugin.Models;
using AP2P3D.Plant3DPlugin.Mapping;

namespace AP2P3D.Plant3DPlugin.Plant3D
{
    public class ReconstructionReport
    {
        public int PipesCreated { get; set; }
        public int ElbowsCreated { get; set; }
        public int ValvesCreated { get; set; }
        public int WeldsCreated { get; set; }
        public int SupportsCreated { get; set; }
        public int FittingsCreated { get; set; }
        public int FlangedJointsChecked { get; set; }
        public int FlangedJointsValid { get; set; }
        public List<FlangedConnectionIssue> FlangedConnectionIssues { get; set; } = new List<FlangedConnectionIssue>();
        public string PcfFilePath { get; set; } = string.Empty;
        public string PipelineReference { get; set; } = string.Empty;
        public string PipingSpec { get; set; } = string.Empty;
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Messages { get; set; } = new List<string>();
    }

    public class Plant3DReconstructor
    {
        private readonly ConfigManager _config;

        public Plant3DReconstructor(ConfigManager config)
        {
            _config = config;
        }

        /// <summary>
        /// Compiles extracted AutoPLANT components into verified ISOGEN PCF for native Plant 3D reconstruction.
        /// </summary>
        public ReconstructionReport Reconstruct(
            List<AutoPLANTComponent> components,
            string overrideSpec = "",
            string drawingFolder = "")
        {
            var report = new ReconstructionReport();

            if (string.IsNullOrEmpty(drawingFolder))
            {
                drawingFolder = Path.GetTempPath();
            }

            // 1. Tally extracted piping components and identify line/spec
            foreach (var comp in components)
            {
                if (comp.Type == ComponentType.Specialty && comp.AutoPlantClass.IndexOf("TOPWORKS", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue; // Skip topworks; represented on valve
                }

                if (string.IsNullOrEmpty(report.PipelineReference) && !string.IsNullOrEmpty(comp.LineNumber))
                {
                    report.PipelineReference = comp.LineNumber;
                }
                if (string.IsNullOrEmpty(report.PipingSpec) && !string.IsNullOrEmpty(comp.Spec))
                {
                    report.PipingSpec = comp.Spec;
                }

                switch (comp.Type)
                {
                    case ComponentType.Pipe:
                        report.PipesCreated++;
                        break;
                    case ComponentType.Elbow:
                        report.ElbowsCreated++;
                        break;
                    case ComponentType.Valve:
                        report.ValvesCreated++;
                        break;
                    case ComponentType.Weld:
                        report.WeldsCreated++;
                        break;
                    case ComponentType.Support:
                        report.SupportsCreated++;
                        break;
                    default:
                        report.FittingsCreated++;
                        break;
                }
            }

            if (!string.IsNullOrEmpty(overrideSpec))
            {
                report.PipingSpec = overrideSpec;
            }
            if (string.IsNullOrEmpty(report.PipingSpec))
            {
                report.PipingSpec = "MMCS150";
            }
            if (string.IsNullOrEmpty(report.PipelineReference))
            {
                report.PipelineReference = "UNASSIGNED";
            }

            // 2. Validate flanged connections (same Size, same Facing, same Pressure Class)
            var flangeValidation = FlangedConnectionValidator.ValidateAutoPlantComponents(components, 5.0);
            report.FlangedJointsChecked = flangeValidation.JointsChecked;
            report.FlangedJointsValid = flangeValidation.ValidJoints;
            report.FlangedConnectionIssues.AddRange(flangeValidation.Issues);
            foreach (var issue in flangeValidation.Issues)
            {
                report.Errors.Add(issue.FormatMessage());
            }

            // 3. Generate standard ISOGEN PCF deliverable
            try
            {
                var pcfBuilder = new PcfBuilder();
                string pcfName = "AP2P3D_Migrated";
                if (!string.IsNullOrEmpty(report.PipelineReference) && report.PipelineReference != "UNASSIGNED")
                {
                    string clean = report.PipelineReference.Replace("\"", "").Replace("/", "-").Replace("\\", "-");
                    pcfName = clean;
                }

                report.PcfFilePath = pcfBuilder.WritePcf(components, drawingFolder, pcfName, report.PipingSpec);
                report.Messages.Add($"[PCF] Generated ISOGEN PCF: {report.PcfFilePath}");
            }
            catch (Exception ex)
            {
                report.Errors.Add($"Error generating PCF: {ex.Message}");
            }

            return report;
        }
    }
}
