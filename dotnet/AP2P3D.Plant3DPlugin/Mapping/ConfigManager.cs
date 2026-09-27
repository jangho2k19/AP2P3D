using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AP2P3D.Plant3DPlugin.Mapping
{
    public class ConfigData
    {
        public string Units { get; set; } = "imperial";
        public double Tolerance { get; set; } = 0.1;
        public Dictionary<string, string> SpecMapping { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Services { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public class ConfigManager
    {
        private ConfigData _config = new ConfigData();

        public ConfigManager(string? configPath = null)
        {
            LoadConfig(configPath);
        }

        public void LoadConfig(string? configPath)
        {
            // Built-in enterprise default mappings
            _config.SpecMapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "MMCS150", "CS150_Metric" },
                { "CS150", "CS150" },
                { "CS300", "CS300" },
                { "CS600", "CS600" },
                { "150LB_CS", "CS150" },
                { "300LB_CS", "CS300" },
                { "SS150", "SS150_Metric" },
                { "SS300", "SS300_Metric" },
                { "SS304_150", "SS150" },
                { "SS316_150", "SS150" },
                { "304SS_150", "SS150" },
                { "316SS_150", "SS150" },
                { "DEFAULT", "CS150" }
            };

            if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
            {
                try
                {
                    string json = File.ReadAllText(configPath);
                    // Match key-value pairs: "KEY": "VAL"
                    var matches = Regex.Matches(json, "\"([^\"]+)\"\\s*:\\s*\"([^\"]+)\"");
                    foreach (Match m in matches)
                    {
                        string k = m.Groups[1].Value.Trim().ToUpperInvariant();
                        string v = m.Groups[2].Value.Trim();
                        if (k == "UNITS") _config.Units = v;
                        else _config.SpecMapping[k] = v;
                    }
                    var tolMatch = Regex.Match(json, "\"tolerance\"\\s*:\\s*([0-9.]+)");
                    if (tolMatch.Success && double.TryParse(tolMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double tol))
                    {
                        _config.Tolerance = tol;
                    }
                }
                catch { }
            }
        }

        public string ResolvePlant3DSpec(string autoPlantSpec, string defaultFallback = "CS150")
        {
            if (string.IsNullOrWhiteSpace(autoPlantSpec))
            {
                return _config.SpecMapping.TryGetValue("DEFAULT", out var def) ? def : defaultFallback;
            }

            string clean = autoPlantSpec.Trim().ToUpperInvariant();
            if (_config.SpecMapping.TryGetValue(clean, out var mapped))
            {
                return mapped;
            }

            return defaultFallback;
        }

        public double GetTolerance() => _config.Tolerance > 0 ? _config.Tolerance : 0.1;
    }
}
