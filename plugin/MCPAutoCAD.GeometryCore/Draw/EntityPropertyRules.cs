using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MCPAutoCAD.GeometryCore.Draw
{
    /// <summary>Tipo de color pedido para una entidad.</summary>
    public enum ColorKind
    {
        /// <summary>ByLayer (ACI 256 o 'porcapa').</summary>
        PorCapa,

        /// <summary>ByBlock (ACI 0 o 'porbloque').</summary>
        PorBloque,

        /// <summary>Índice ACI 1–255.</summary>
        Aci,

        /// <summary>Color verdadero RGB.</summary>
        Rgb,
    }

    /// <summary>Color pedido: tipo + ACI (si Kind = Aci) o componentes RGB (si Kind = Rgb).</summary>
    public readonly record struct ColorSpec(ColorKind Kind, int Aci, int R, int G, int B);

    /// <summary>
    /// Reglas puras de color (protocol.md §5D.2–§5D.7, parámetros color / color_rgb). Sin AutoCAD: el plugin lee el
    /// JSON y traduce el <see cref="ColorSpec"/> a Autodesk.AutoCAD.Colors.Color. Textos de error en español.
    /// </summary>
    public static class ColorRules
    {
        /// <summary>ACI de ByBlock (0) y de ByLayer (256), como en AutoCAD.</summary>
        public const int AciByBlock = 0;

        public const int AciByLayer = 256;

        public const string ColorAndRgb = "color: no se puede combinar con color_rgb";

        public const string AciRange =
            "color: debe ser un entero entre 0 y 256 (0 = porbloque, 256 = porcapa), 'porcapa' o 'porbloque'";

        public const string RgbFormat = "color_rgb: debe ser un array de 3 enteros entre 0 y 255";

        /// <summary>true si el número es un ACI válido (entero 0–256; 0 = ByBlock, 256 = ByLayer).</summary>
        public static bool IsAci(double v) =>
            double.IsFinite(v) && Math.Floor(v) == v && v >= 0 && v <= AciByLayer;

        /// <summary>Color desde ACI (0 = PorBloque, 256 = PorCapa). Lanza <see cref="ArgumentOutOfRangeException"/>.</summary>
        public static ColorSpec FromAci(int aci)
        {
            if (aci < 0 || aci > AciByLayer)
            {
                throw new ArgumentOutOfRangeException(nameof(aci), AciRange);
            }

            if (aci == AciByBlock)
            {
                return new ColorSpec(ColorKind.PorBloque, 0, 0, 0, 0);
            }

            if (aci == AciByLayer)
            {
                return new ColorSpec(ColorKind.PorCapa, 0, 0, 0, 0);
            }

            return new ColorSpec(ColorKind.Aci, aci, 0, 0, 0);
        }

        /// <summary>'porcapa' / 'porbloque' (sin distinguir mayúsculas, sin espacios); null si es otra cadena.</summary>
        public static ColorSpec? FromWord(string text)
        {
            string w = (text ?? "").Trim();
            if (string.Equals(w, "porcapa", StringComparison.OrdinalIgnoreCase))
            {
                return new ColorSpec(ColorKind.PorCapa, 0, 0, 0, 0);
            }

            if (string.Equals(w, "porbloque", StringComparison.OrdinalIgnoreCase))
            {
                return new ColorSpec(ColorKind.PorBloque, 0, 0, 0, 0);
            }

            return null;
        }

        /// <summary>Color RGB; cada componente entre 0 y 255 o <see cref="ArgumentOutOfRangeException"/>.</summary>
        public static ColorSpec FromRgb(int r, int g, int b)
        {
            foreach (int c in new[] { r, g, b })
            {
                if (c < 0 || c > 255)
                {
                    throw new ArgumentOutOfRangeException(nameof(r), RgbFormat);
                }
            }

            return new ColorSpec(ColorKind.Rgb, 0, r, g, b);
        }

        /// <summary>Texto corto para respuestas: "porcapa", "porbloque", "ACI 9", "RGB(1,2,3)".</summary>
        public static string Describe(ColorSpec c)
        {
            switch (c.Kind)
            {
                case ColorKind.PorCapa:
                    return "porcapa";
                case ColorKind.PorBloque:
                    return "porbloque";
                case ColorKind.Aci:
                    return "ACI " + c.Aci.ToString(CultureInfo.InvariantCulture);
                default:
                    return "RGB(" + c.R.ToString(CultureInfo.InvariantCulture) + "," + c.G.ToString(CultureInfo.InvariantCulture)
                        + "," + c.B.ToString(CultureInfo.InvariantCulture) + ")";
            }
        }
    }

    /// <summary>
    /// Reglas puras de grosor, transparencia y escala de tipo de línea (cambiar_propiedades y parámetros de dibujo).
    /// </summary>
    public static class EntityPropertyRules
    {
        /// <summary>Máximo de handles de cambiar_propiedades por llamada.</summary>
        public const int MaxHandles = 500;

        /// <summary>Transparencia máxima pedida (%). 0 = opaco.</summary>
        public const double MaxTransparencyPercent = 90.0;

        /// <summary>
        /// Grosores válidos de AutoCAD (LineWeight, centésimas de mm). Cada valor se nombra LineWeightNNN en el enum.
        /// </summary>
        public static readonly int[] LineWeightHundredths =
        {
            0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211,
        };

        public const string NoProperties =
            "propiedades: indique al menos una de color, color_rgb, tipo_linea, escala_tipo_linea, grosor, transparencia";

        public const string Grosores =
            "0, 0.05, 0.09, 0.13, 0.15, 0.18, 0.20, 0.25, 0.30, 0.35, 0.40, 0.50, 0.53, 0.60, 0.70, 0.80, 0.90, 1.00, 1.06, 1.20, 1.40, 1.58, 2.00, 2.11";

        /// <summary>Grosor en mm (0.25) → centésimas (25) si es uno de los válidos.</summary>
        public static bool TryLineWeightHundredths(double mm, out int hundredths)
        {
            hundredths = 0;
            if (!double.IsFinite(mm) || mm < 0)
            {
                return false;
            }

            double scaled = Math.Round(mm * 100.0, 6);
            int candidate = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
            if (Math.Abs(scaled - candidate) > 1e-6)
            {
                return false;
            }

            foreach (int valid in LineWeightHundredths)
            {
                if (valid == candidate)
                {
                    hundredths = valid;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Mensaje de grosor no válido (cita los valores permitidos).</summary>
        public static string BadLineWeight(double mm) =>
            "grosor: " + mm.ToString("0.###", CultureInfo.InvariantCulture)
            + " no es un grosor de línea válido; use porcapa, porbloque, defecto o uno de: " + Grosores + " (mm)";

        /// <summary>Transparencia (%) válida: número finito entre 0 y 90.</summary>
        public static bool IsTransparencyPercent(double pct) =>
            double.IsFinite(pct) && pct >= 0 && pct <= MaxTransparencyPercent;

        /// <summary>
        /// Alfa de AutoCAD (0–255, 255 = opaco) para una transparencia en %: alfa = 255 · (100 − %) / 100.
        /// [Probable] convención de AutoCAD (alfa = opacidad); verificar en vivo.
        /// </summary>
        public static byte AlphaFromPercent(double pct)
        {
            if (!IsTransparencyPercent(pct))
            {
                throw new ArgumentOutOfRangeException(nameof(pct), "transparencia fuera de 0–90");
            }

            return (byte)Math.Round(255.0 * (100.0 - pct) / 100.0, MidpointRounding.AwayFromZero);
        }

        /// <summary>Transparencia % a partir del alfa (inverso de <see cref="AlphaFromPercent"/>), redondeada a entero.</summary>
        public static int PercentFromAlpha(byte alpha) =>
            (int)Math.Round(100.0 - 100.0 * alpha / 255.0, MidpointRounding.AwayFromZero);

        /// <summary>
        /// Lista de nombres de tipo de línea de los que se puede pedir la carga: MEASUREMENT 1 = métrico (acadiso.lin),
        /// otro valor = imperial (acad.lin).
        /// </summary>
        public static string LinetypeFileFor(int measurement) => measurement == 1 ? "acadiso.lin" : "acad.lin";

        /// <summary>Fichero estándar alternativo de tipos de línea para fallback si el principal no contiene el patrón.</summary>
        public static string AlternateLinetypeFileFor(int measurement) => measurement == 1 ? "acad.lin" : "acadiso.lin";

        /// <summary>
        /// Solo permite los ficheros estándar de AutoCAD (<c>acadiso.lin</c> o <c>acad.lin</c>), sin rutas ni subcarpetas.
        /// </summary>
        public static bool IsAllowedStandardLinetypeFile(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            return string.Equals(trimmed, "acadiso.lin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "acad.lin", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Ficheros estándar a intentar al cargar un tipo de línea: el explícito (si se indica y es válido) o el primario
        /// según MEASUREMENT seguido del alternativo.
        /// </summary>
        public static string[] LinetypeFilesToTry(int measurement, string? requestedFile)
        {
            if (!string.IsNullOrWhiteSpace(requestedFile))
            {
                if (!IsAllowedStandardLinetypeFile(requestedFile))
                {
                    throw new ArgumentException("archivo: solo se admiten 'acadiso.lin' o 'acad.lin'", nameof(requestedFile));
                }

                return new[] { requestedFile.Trim().ToLowerInvariant() };
            }

            return new[] { LinetypeFileFor(measurement), AlternateLinetypeFileFor(measurement) };
        }

        /// <summary>Caracteres que AutoCAD no admite en nombres de símbolos (tipos de línea, capas, …).</summary>
        public const string InvalidSymbolChars = "*?~,[]|<>/\\\":;=`'";

        /// <summary>
        /// Nombre de tipo de línea admisible (sin comodines ni caracteres inválidos), o el motivo de rechazo. Se comprueba
        /// antes de intentar cargarlo del fichero de tipos.
        /// </summary>
        public static string? LinetypeNameError(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "tipo_linea: debe tener al menos 1 carácter(es)";
            }

            foreach (char c in name)
            {
                if (InvalidSymbolChars.IndexOf(c) >= 0 || char.IsControl(c))
                {
                    return "tipo_linea: '" + name + "' contiene caracteres no válidos (* ? ~ , [ ] | < > / \\ \" : ; = ` ')";
                }
            }

            return null;
        }

        /// <summary>Escala de tipo de línea: número finito > 0.</summary>
        public static bool IsLinetypeScale(double v) => double.IsFinite(v) && v > 0;

        /// <summary>Nombres de palabra clave de propiedad ByLayer / ByBlock / defecto para grosor.</summary>
        public static bool IsLineWeightWord(string text, out string word)
        {
            word = (text ?? "").Trim().ToLowerInvariant();
            return word == "porcapa" || word == "porbloque" || word == "defecto";
        }

        // ---- Fallo 77: equivalencias EN <-> ES y lectura de archivos .lin localizados ----

        /// <summary>Definición leída de un archivo <c>.lin</c> de AutoCAD.</summary>
        public sealed record LinEntry(string Name, string Description, string PatternLine);

        /// <summary>Pares estándar EN ↔ ES de AutoCAD (acad.lin / acadiso.lin localizados).</summary>
        public static readonly IReadOnlyList<(string En, string Es)> StandardLinetypePairs = new (string, string)[]
        {
            ("BORDER", "MORSE_G"),
            ("BORDER2", "MORSE_G2"),
            ("BORDERX2", "MORSE_2"),
            ("CENTER", "CENTRO"),
            ("CENTER2", "CENTRO2"),
            ("CENTERX2", "CENTROX2"),
            ("DASHDOT", "TRAZO_Y_PUNTO"),
            ("DASHDOT2", "TRAZO_Y_PUNTO2"),
            ("DASHDOTX2", "TRAZO_Y_PUNTOX2"),
            ("DASHED", "TRAZOS"),
            ("DASHED2", "TRAZOS2"),
            ("DASHEDX2", "TRAZOSX2"),
            ("DIVIDE", "MORSE_D"),
            ("DIVIDE2", "MORSE_D2"),
            ("DIVIDEX2", "MORSE_DX2"),
            ("DOT", "PUNTOS"),
            ("DOT2", "PUNTOS2"),
            ("DOTX2", "PUNTOSX2"),
            ("HIDDEN", "LÍNEAS_OCULTAS"),
            ("HIDDEN2", "LÍNEAS_OCULTAS2"),
            ("HIDDENX2", "LÍNEAS_OCULTASX2"),
            ("PHANTOM", "VALS"),
            ("PHANTOM2", "VALS2"),
            ("PHANTOMX2", "VALSX2"),
            ("FENCELINE1", "LÍMITE1"),
            ("FENCELINE2", "LÍMITE2"),
            ("TRACKS", "VÍAS"),
            ("BATTING", "AISLAMIENTO"),
            ("HOT_WATER_SUPPLY", "AGUA_CALIENTE"),
            ("GAS_LINE", "GAS"),
        };

        /// <summary>Quita diacríticos (p. ej. <c>LÍNEAS_OCULTAS</c> → <c>LINEAS_OCULTAS</c>) para comparar nombres de .lin.</summary>
        public static string StripDiacritics(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            string formD = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>
        /// Alias equivalentes EN ↔ ES para <paramref name="name"/> (sin mayúsculas ni tildes al comparar).
        /// </summary>
        public static IReadOnlyList<string> LinetypeAliases(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Array.Empty<string>();
            }

            string key = StripDiacritics(name.Trim());
            var aliases = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach ((string en, string es) in StandardLinetypePairs)
            {
                string enKey = StripDiacritics(en);
                string esKey = StripDiacritics(es);
                if (string.Equals(key, enKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (seen.Add(es))
                    {
                        aliases.Add(es);
                    }

                    string esNoAcc = StripDiacritics(es);
                    if (seen.Add(esNoAcc))
                    {
                        aliases.Add(esNoAcc);
                    }
                }
                else if (string.Equals(key, esKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (seen.Add(en))
                    {
                        aliases.Add(en);
                    }
                }
            }

            return aliases;
        }

        /// <summary>
        /// Extrae todas las definiciones (<c>*NOMBRE,descripcion</c> + siguiente línea de patrón <c>A,...</c>) de un archivo <c>.lin</c>.
        /// </summary>
        public static List<LinEntry> ParseLinFile(string content)
        {
            var entries = new List<LinEntry>();
            if (string.IsNullOrEmpty(content))
            {
                return entries;
            }

            string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length < 2 || line[0] != '*' || line.StartsWith(";;", StringComparison.Ordinal))
                {
                    continue;
                }

                int comma = line.IndexOf(',');
                string name = (comma >= 0 ? line.Substring(1, comma - 1) : line.Substring(1)).Trim();
                string desc = comma >= 0 ? line.Substring(comma + 1).Trim() : "";
                if (name.Length == 0)
                {
                    continue;
                }

                string? pattern = null;
                for (int j = i + 1; j < lines.Length; j++)
                {
                    string next = lines[j].Trim();
                    if (next.Length == 0 || next.StartsWith(";;", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (next[0] == '*')
                    {
                        break;
                    }

                    pattern = next;
                    i = j;
                    break;
                }

                if (pattern != null)
                {
                    entries.Add(new LinEntry(name, desc, pattern));
                }
            }

            return entries;
        }

        /// <summary>
        /// Busca <paramref name="requestedName"/> en <paramref name="entries"/>: (1) coincidencia exacta sin mayúsculas,
        /// (2) sin diacríticos, (3) por alias estándar EN ↔ ES (<see cref="LinetypeAliases"/>).
        /// </summary>
        public static LinEntry? FindInLinEntries(IReadOnlyList<LinEntry> entries, string requestedName, out bool viaAlias)
        {
            viaAlias = false;
            if (entries == null || entries.Count == 0 || string.IsNullOrWhiteSpace(requestedName))
            {
                return null;
            }

            string target = requestedName.Trim();
            foreach (LinEntry e in entries)
            {
                if (string.Equals(e.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    return e;
                }
            }

            string targetNoAcc = StripDiacritics(target);
            foreach (LinEntry e in entries)
            {
                if (string.Equals(StripDiacritics(e.Name), targetNoAcc, StringComparison.OrdinalIgnoreCase))
                {
                    viaAlias = !string.Equals(e.Name, target, StringComparison.OrdinalIgnoreCase);
                    return e;
                }
            }

            IReadOnlyList<string> aliases = LinetypeAliases(target);
            foreach (string alias in aliases)
            {
                string aliasNoAcc = StripDiacritics(alias);
                foreach (LinEntry e in entries)
                {
                    if (string.Equals(e.Name, alias, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(StripDiacritics(e.Name), aliasNoAcc, StringComparison.OrdinalIgnoreCase))
                    {
                        viaAlias = true;
                        return e;
                    }
                }
            }

            return null;
        }

        /// <summary>Contenido mínimo de un archivo <c>.lin</c> temporal para cargar <paramref name="source"/> con el nombre <paramref name="targetName"/>.</summary>
        public static string BuildAliasedLinContent(string targetName, LinEntry source) =>
            "*" + targetName.Trim() + "," + source.Description + "\r\n" + source.PatternLine + "\r\n";
    }
}
