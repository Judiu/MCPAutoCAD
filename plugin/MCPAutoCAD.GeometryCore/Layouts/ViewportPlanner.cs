using System;
using System.Collections.Generic;
using System.Globalization;
using MCPAutoCAD.GeometryCore.Audit;
using MCPAutoCAD.GeometryCore.Draw;

namespace MCPAutoCAD.GeometryCore.Layouts
{
    /// <summary>Geometría de un viewport en planta (con giro opcional en grados): tamaño y centro en papel, centro en modelo y CustomScale.</summary>
    public sealed class ViewportGeometry
    {
        public ViewportGeometry(
            double customScale,
            double width,
            double height,
            double paperX,
            double paperY,
            double modelX,
            double modelY,
            double twistDegrees = 0)
        {
            CustomScale = customScale;
            Width = width;
            Height = height;
            PaperX = paperX;
            PaperY = paperY;
            ModelX = modelX;
            ModelY = modelY;
            TwistDegrees = Angles.Normalize360(twistDegrees);
        }

        /// <summary>Unidades de papel por unidad de modelo.</summary>
        public double CustomScale { get; }

        public double Width { get; }

        public double Height { get; }

        public double PaperX { get; }

        public double PaperY { get; }

        public double ModelX { get; }

        public double ModelY { get; }

        /// <summary>Giro de vista del viewport (DVIEW/TWIST) en grados antihorarios [0, 360).</summary>
        public double TwistDegrees { get; }

        /// <summary>Caja del viewport en el papel.</summary>
        public BBox2 PaperBox => BBox2.FromCorners(PaperX - Width / 2, PaperY - Height / 2, PaperX + Width / 2, PaperY + Height / 2);

        /// <summary>Ventana de modelo WCS que muestra (envolvente si hay giro).</summary>
        public BBox2 ModelWindow
        {
            get
            {
                double rad = Angles.ToRadians(TwistDegrees);
                return ViewportWindow.FromViewport(ModelX, ModelY, Height / CustomScale, Width, Height, rad);
            }
        }
    }

    /// <summary>
    /// Cálculos puros de crear_viewport / ajustar_viewport y ordenar_layouts (plugin 0.9.0, fase M2).
    /// </summary>
    public static class ViewportPlanner
    {
        /// <summary>Tamaño máximo de un viewport en unidades de papel (10 m de papel en mm).</summary>
        public const double MaxPaperSize = 10000;

        /// <summary>Tamaño mínimo de un viewport en unidades de papel.</summary>
        public const double MinPaperSize = 1e-3;

        /// <summary>Valores admitidos de unidades_modelo.</summary>
        public static readonly string[] ModelUnitNames = { "m", "cm", "mm" };

        /// <summary>Valores admitidos de unidades_papel (fallo 48).</summary>
        public static readonly string[] PaperUnitNames = { "mm", "m" };

        /// <summary>mm reales de papel por unidad de espacio papel: "mm" → 1, "m" → 1000; null si no es uno de ellos.</summary>
        public static double? PaperMmForUnit(string? name) => name switch
        {
            "mm" => 1.0,
            "m" => 1000.0,
            _ => null,
        };

        /// <summary>Metros por unidad para "m", "cm" o "mm"; null si no es uno de ellos.</summary>
        public static double? MetersPerModelUnit(string? name) => name switch
        {
            "m" => 1.0,
            "cm" => 0.01,
            "mm" => 0.001,
            _ => null,
        };

        /// <summary>
        /// Metros por unidad de modelo a usar: los de INSUNITS (<paramref name="insunitsMeters"/>, null con INSUNITS = 0 o
        /// sin equivalencia métrica) o los de <paramref name="unidadesModelo"/>. Si ambos existen y no coinciden → problema
        /// (no se adivina cuál es el correcto). Si no hay ninguno → problema. Devuelve null y el motivo en
        /// <paramref name="problem"/>.
        /// </summary>
        public static double? ResolveModelMeters(double? insunitsMeters, string? unidadesModelo, out string? problem)
        {
            problem = null;
            double? given = unidadesModelo == null ? null : MetersPerModelUnit(unidadesModelo);
            if (unidadesModelo != null && given == null)
            {
                problem = "unidades_modelo: debe ser m, cm o mm";
                return null;
            }

            if (insunitsMeters is double ins && ins > 0 && double.IsFinite(ins))
            {
                if (given != null && Math.Abs(given.Value - ins) > ins * 1e-9)
                {
                    problem = "unidades_modelo: '" + unidadesModelo + "' no coincide con las unidades que declara el dibujo (INSUNITS); omita unidades_modelo o corrija INSUNITS";
                    return null;
                }

                return ins;
            }

            if (given == null)
            {
                problem = "unidades_modelo: el dibujo no declara unidades métricas (INSUNITS); indique 'm', 'cm' o 'mm' para calcular la escala";
                return null;
            }

            return given;
        }

        /// <summary>
        /// Viewport que muestra <paramref name="window"/> a escala 1:<paramref name="denominator"/>, centrado en el papel en
        /// (<paramref name="paperX"/>, <paramref name="paperY"/>), con giro opcional en grados (Fallo 80). Lanza ArgumentException
        /// si la ventana tiene ancho o alto 0 o el viewport resultante queda fuera de [<see cref="MinPaperSize"/>, <see cref="MaxPaperSize"/>].
        /// </summary>
        public static ViewportGeometry FromWindow(
            BBox2 window, double denominator, double paperMmPerSpaceUnit, double modelMetersPerUnit, double paperX, double paperY, double twistDegrees = 0)
        {
            double cs = CheckedScale(denominator, paperMmPerSpaceUnit, modelMetersPerUnit);
            return FromWindowWithScale(window, cs, paperX, paperY, twistDegrees);
        }

        /// <summary>Como <see cref="FromWindow"/> con el CustomScale ya conocido.</summary>
        public static ViewportGeometry FromWindowWithScale(BBox2 window, double customScale, double paperX, double paperY, double twistDegrees = 0)
        {
            if (!(customScale > 0) || !double.IsFinite(customScale))
            {
                throw new ArgumentException("escala: factor de escala no válido");
            }

            if (!(window.Width > 0) || !(window.Height > 0))
            {
                throw new ArgumentException("ventana_modelo: debe tener ancho y alto mayores que 0");
            }

            if (!double.IsFinite(twistDegrees))
            {
                throw new ArgumentException("giro: debe ser un ángulo finito en grados");
            }

            CheckPaperPoint(paperX, paperY);
            double twist = Angles.Normalize360(twistDegrees);
            double rad = Angles.ToRadians(twist);
            double c = Math.Abs(Math.Cos(rad));
            double s = Math.Abs(Math.Sin(rad));
            double w = (c * window.Width + s * window.Height) * customScale;
            double h = (s * window.Width + c * window.Height) * customScale;
            CheckSize(w, h);
            return new ViewportGeometry(customScale, w, h, paperX, paperY, (window.Xmin + window.Xmax) / 2, (window.Ymin + window.Ymax) / 2, twist);
        }

        /// <summary>
        /// Nueva escala para un viewport existente que conserva su tamaño en papel y su centro de modelo (la ventana de
        /// modelo crece o encoge alrededor de ese centro).
        /// </summary>
        public static ViewportGeometry Rescale(
            double width, double height, double paperX, double paperY, double modelX, double modelY, double customScale, double twistDegrees = 0)
        {
            if (!(customScale > 0) || !double.IsFinite(customScale))
            {
                throw new ArgumentException("escala: factor de escala no válido");
            }

            if (!double.IsFinite(twistDegrees))
            {
                throw new ArgumentException("giro: debe ser un ángulo finito en grados");
            }

            CheckPaperPoint(paperX, paperY);
            CheckSize(width, height);
            if (!double.IsFinite(modelX) || !double.IsFinite(modelY))
            {
                throw new ArgumentException("el centro de modelo del viewport no es finito");
            }

            return new ViewportGeometry(customScale, width, height, paperX, paperY, modelX, modelY, twistDegrees);
        }

        /// <summary>
        /// Centro visible en WCS de un viewport en planta a partir de ViewTarget, ViewCenter (DCS) y TwistAngle (rad).
        /// </summary>
        public static (double x, double y) ViewportCenterWcs(
            double targetX, double targetY, double viewCenterX, double viewCenterY, double twistRad)
        {
            double c = Math.Cos(twistRad);
            double s = Math.Sin(twistRad);
            return (targetX + viewCenterX * c + viewCenterY * s, targetY - viewCenterX * s + viewCenterY * c);
        }

        /// <summary>
        /// Límites efectivos del papel de un layout (Fallo 78): si los límites almacenados (<c>Layout.Limits</c>) quedaron
        /// obsoletos (p. ej. el defecto [[0,0],[12,9]] en pulgadas o discrepan > 20 % respecto a la configuración de página),
        /// devuelve el rectángulo calculado del papel configurado en unidades del espacio papel.
        /// </summary>
        public static BBox2? EffectivePaperLimits(
            BBox2? storedLimits,
            double plotPaperWidthMm,
            double plotPaperHeightMm,
            bool rotated90Or270,
            double? paperMmPerSpaceUnit)
        {
            BBox2? paperBox = null;
            double wMm = rotated90Or270 ? plotPaperHeightMm : plotPaperWidthMm;
            double hMm = rotated90Or270 ? plotPaperWidthMm : plotPaperHeightMm;
            if (wMm > 0 && hMm > 0 && double.IsFinite(wMm) && double.IsFinite(hMm)
                && paperMmPerSpaceUnit is double pmm && pmm > 0 && double.IsFinite(pmm))
            {
                paperBox = BBox2.FromCorners(0, 0, wMm / pmm, hMm / pmm);
            }

            if (storedLimits == null)
            {
                return paperBox;
            }

            if (paperBox == null)
            {
                return storedLimits;
            }

            BBox2 s = storedLimits.Value;
            BBox2 p = paperBox.Value;
            bool isDefaultInches = Math.Abs(s.Xmin) < 1e-6 && Math.Abs(s.Ymin) < 1e-6
                && Math.Abs(s.Width - 12.0) < 0.05 && Math.Abs(s.Height - 9.0) < 0.05;
            bool disagreesSize = Math.Abs(s.Width - p.Width) > p.Width * 0.20
                || Math.Abs(s.Height - p.Height) > p.Height * 0.20;
            return (isDefaultInches || (Math.Abs(s.Xmin) < 1e-6 && Math.Abs(s.Ymin) < 1e-6 && disagreesSize))
                ? p
                : s;
        }

        /// <summary>CustomScale de 1:N con comprobaciones (ArgumentException si no es finito o no es positivo).</summary>
        public static double CheckedScale(double denominator, double paperMmPerSpaceUnit, double modelMetersPerUnit)
        {
            if (!(denominator > 0) || !(paperMmPerSpaceUnit > 0) || !(modelMetersPerUnit > 0))
            {
                throw new ArgumentException("escala: no se puede calcular el factor de escala");
            }

            double cs = LayoutRules.CustomScale(denominator, paperMmPerSpaceUnit, modelMetersPerUnit);
            if (!(cs > 0) || !double.IsFinite(cs))
            {
                throw new ArgumentException("escala: no se puede calcular el factor de escala");
            }

            return cs;
        }

        private static void CheckPaperPoint(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e7 || Math.Abs(y) > 1e7)
            {
                throw new ArgumentException("centro_papel: debe ser un punto finito con |x|, |y| ≤ 1e7");
            }
        }

        private static void CheckSize(double w, double h)
        {
            if (!double.IsFinite(w) || !double.IsFinite(h) || w > MaxPaperSize || h > MaxPaperSize)
            {
                throw new ArgumentException(
                    "el viewport resultante mide " + Fmt(w) + " × " + Fmt(h) + " unidades de papel (máximo "
                    + Fmt(MaxPaperSize) + "): use una escala menor (1:N con N mayor) o una ventana más pequeña");
            }

            if (w < MinPaperSize || h < MinPaperSize)
            {
                throw new ArgumentException(
                    "el viewport resultante mide " + Fmt(w) + " × " + Fmt(h) + " unidades de papel: use una escala mayor (1:N con N menor) o una ventana más grande");
            }
        }

        /// <summary>
        /// Nuevo orden de pestañas: los nombres de <paramref name="requested"/> primero, en ese orden, y después los demás
        /// layouts de <paramref name="current"/> en su orden actual. Comparación sin mayúsculas; devuelve los nombres tal
        /// como están en <paramref name="current"/>. ArgumentException si hay nombres repetidos, desconocidos o la lista
        /// está vacía.
        /// </summary>
        public static List<string> Reorder(IReadOnlyList<string> current, IReadOnlyList<string> requested)
        {
            if (requested == null || requested.Count == 0)
            {
                throw new ArgumentException("orden: debe tener al menos un layout");
            }

            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string c in current)
            {
                byKey[c] = c;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<string>();
            var result = new List<string>(current.Count);
            for (int i = 0; i < requested.Count; i++)
            {
                string r = requested[i];
                if (!seen.Add(r))
                {
                    throw new ArgumentException("orden[" + i.ToString(CultureInfo.InvariantCulture) + "]: layout repetido '" + r + "'");
                }

                if (byKey.TryGetValue(r, out string? real))
                {
                    result.Add(real);
                }
                else
                {
                    missing.Add(r);
                }
            }

            if (missing.Count > 0)
            {
                throw new ArgumentException(
                    "orden: layouts inexistentes: " + string.Join(", ", missing) + " (layouts del dibujo: " + string.Join(", ", current) + ")");
            }

            foreach (string c in current)
            {
                if (!seen.Contains(c))
                {
                    result.Add(c);
                }
            }

            return result;
        }

        /// <summary>true si las cajas se solapan con área (tocarse en un borde no cuenta).</summary>
        public static bool Overlaps(BBox2 a, BBox2 b) =>
            a.Xmin < b.Xmax && b.Xmin < a.Xmax && a.Ymin < b.Ymax && b.Ymin < a.Ymax;

        /// <summary>true si <paramref name="box"/> se sale de <paramref name="limits"/> más allá de <paramref name="tol"/>.</summary>
        public static bool IsOutsideLimits(BBox2 box, BBox2 limits, double tol = 1e-6) =>
            box.Xmin < limits.Xmin - tol || box.Ymin < limits.Ymin - tol || box.Xmax > limits.Xmax + tol || box.Ymax > limits.Ymax + tol;

        /// <summary>
        /// Heurística de detección (fallo 48): true si la hoja está configurada en mm (p. ej. A3 ≥ 100 mm) pero el
        /// marco/contenido del espacio papel mide entre 0,05 y 5,0 unidades (típico de planos dibujados en metros de papel).
        /// </summary>
        public static bool LooksLikeMeterPaper(double contentWidth, double contentHeight, double plotPaperWidthMm, double plotPaperHeightMm)
        {
            if (!double.IsFinite(contentWidth) || !double.IsFinite(contentHeight)
                || !double.IsFinite(plotPaperWidthMm) || !double.IsFinite(plotPaperHeightMm))
            {
                return false;
            }

            double maxContent = Math.Max(contentWidth, contentHeight);
            double maxPlot = Math.Max(plotPaperWidthMm, plotPaperHeightMm);
            return maxPlot >= 100.0 && maxContent >= 0.05 && maxContent <= 5.0;
        }

        private static string Fmt(double v) => double.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "∞";
    }
}
