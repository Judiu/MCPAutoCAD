using System;
using System.Globalization;
using System.IO;

namespace MCPAutoCAD.GeometryCore.Draw
{
    /// <summary>
    /// Reglas puras (sin AutoCAD) para variables de estilo/cota (DIMTMOVE, DIMTAD, DIMCLRD/DIMCLRE), tolerancia angular
    /// a ejes en cotas alineadas y validación de rutas JSON para lotes desde archivo.
    /// </summary>
    public static class DimStyleRules
    {
        public static bool IsValidDimtmove(int mode) => mode >= 0 && mode <= 2;

        public static bool TryParseDimtmove(string? word, out int mode)
        {
            string norm = (word ?? "").Trim().ToLowerInvariant();
            switch (norm)
            {
                case "mover_linea":
                    mode = 0;
                    return true;
                case "con_directriz":
                    mode = 1;
                    return true;
                case "texto_libre":
                    mode = 2;
                    return true;
                default:
                    mode = -1;
                    return false;
            }
        }

        public static string DescribeDimtmove(int mode) => mode switch
        {
            0 => "mover_linea",
            1 => "con_directriz",
            2 => "texto_libre",
            _ => mode.ToString(CultureInfo.InvariantCulture),
        };

        public static bool IsValidDimtad(int mode) => mode >= 0 && mode <= 4;

        public static bool TryParseDimtad(string? word, out int mode)
        {
            string norm = (word ?? "").Trim().ToLowerInvariant();
            switch (norm)
            {
                case "centrado":
                    mode = 0;
                    return true;
                case "arriba":
                    mode = 1;
                    return true;
                case "exterior":
                    mode = 2;
                    return true;
                case "jis":
                    mode = 3;
                    return true;
                case "abajo":
                    mode = 4;
                    return true;
                default:
                    mode = -1;
                    return false;
            }
        }

        public static string DescribeDimtad(int mode) => mode switch
        {
            0 => "centrado",
            1 => "arriba",
            2 => "exterior",
            3 => "jis",
            4 => "abajo",
            _ => mode.ToString(CultureInfo.InvariantCulture),
        };

        public static bool TryParseDimColorWord(string? word, out int aci)
        {
            string norm = (word ?? "").Trim().ToLowerInvariant();
            if (norm == "porcapa")
            {
                aci = 256;
                return true;
            }

            if (norm == "porbloque")
            {
                aci = 0;
                return true;
            }

            aci = -1;
            return false;
        }

        public static string DescribeDimColor(int aci) => aci switch
        {
            256 => "porcapa",
            0 => "porbloque",
            _ => LayerProps.FormatAci(aci),
        };

        /// <summary>
        /// Si el segmento p1-p2 está dentro de <paramref name="tolDeg"/> grados respecto al eje horizontal (0° / 180°) o
        /// vertical (90°), devuelve <c>true</c> y fija la rotación de cota lineal (<c>0</c> o <c>90</c>).
        /// </summary>
        public static bool TryResolveNearAxisRotation(Point3 p1, Point3 p2, double tolDeg, out double snappedRotDeg)
        {
            snappedRotDeg = 0.0;
            if (!double.IsFinite(tolDeg) || tolDeg <= 0.0)
            {
                return false;
            }

            double dx = p2.X - p1.X;
            double dy = p2.Y - p1.Y;
            if (Math.Abs(dx) <= 1e-12 && Math.Abs(dy) <= 1e-12)
            {
                return false;
            }

            double deg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            deg %= 180.0;
            if (deg < 0.0)
            {
                deg += 180.0;
            }

            double distHoriz = Math.Min(deg, 180.0 - deg);
            if (distHoriz <= tolDeg)
            {
                snappedRotDeg = 0.0;
                return true;
            }

            if (Math.Abs(deg - 90.0) <= tolDeg)
            {
                snappedRotDeg = 90.0;
                return true;
            }

            return false;
        }

        /// <summary>Valida la ruta de un JSON de entrada para lotes (<c>desde_archivo</c>).</summary>
        public static string? BatchJsonPathError(string? path, string fieldName = "desde_archivo")
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return fieldName + ": ruta obligatoria";
            }

            string trimmed = path.Trim();
            if (trimmed.IndexOf('*') >= 0 || trimmed.IndexOf('?') >= 0)
            {
                return fieldName + ": no se admiten comodines (* o ?)";
            }

            string[] segments = trimmed.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string seg in segments)
            {
                if (seg == "..")
                {
                    return fieldName + ": no se admite recorrido '..' en la ruta";
                }
            }

            if (!string.Equals(Path.GetExtension(trimmed), ".json", StringComparison.OrdinalIgnoreCase))
            {
                return fieldName + ": el archivo debe tener extensión .json";
            }

            return null;
        }
    }
}
