using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MCPAutoCAD.GeometryCore
{
    /// <summary>
    /// Traduce la versión interna de AutoCAD (p. ej. "25.1.60.0" o "R25.1") a una etiqueta legible
    /// con el año comercial y la serie interna (Fallo 69).
    /// </summary>
    public static class AutocadVersionLabel
    {
        private static readonly Regex SeriesRegex = new(@"^[Rr]?(\d+)\.(\d+)(?:$|\.|s(?:\s|$)|\s)", RegexOptions.Compiled);

        private static readonly IReadOnlyDictionary<string, string> YearBySeries =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["26.0"] = "2027",
                ["25.1"] = "2026",
                ["25.0"] = "2025",
                ["24.3"] = "2024",
                ["24.2"] = "2023",
                ["24.1"] = "2022",
                ["24.0"] = "2021",
            };

        /// <summary>
        /// Formatea <paramref name="rawVersion"/> como "AutoCAD &lt;año&gt; (R&lt;M&gt;.&lt;m&gt;)" o "AutoCAD (R&lt;M&gt;.&lt;m&gt;)"
        /// si la serie no está en el catálogo. Devuelve null si <paramref name="rawVersion"/> es nula o vacía.
        /// </summary>
        public static string? Format(string? rawVersion)
        {
            if (string.IsNullOrWhiteSpace(rawVersion))
            {
                return null;
            }

            string trimmed = rawVersion.Trim();
            Match m = SeriesRegex.Match(trimmed);
            if (!m.Success)
            {
                return trimmed;
            }

            string series = m.Groups[1].Value + "." + m.Groups[2].Value;
            return YearBySeries.TryGetValue(series, out string? year)
                ? $"AutoCAD {year} (R{series})"
                : $"AutoCAD (R{series})";
        }
    }
}
