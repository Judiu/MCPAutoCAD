using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using MCPAutoCAD.GeometryCore;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// polilinea (protocol.md §5D.2). Hilo principal; requiere documento; ESCRITURA (un CTRL+Z).
    /// LWPOLYLINE (Polyline) en el plano XY del WCS, elevación 0: la z de los vértices se ignora (advertencia si ≠ 0).
    /// Forma simple (vertices, cerrada, bulges, ancho) o lote (polilineas: 1 a 100 objetos con esas mismas propiedades),
    /// nunca ambas. Validación pura en <see cref="PolylineValidator"/> (con el punto del cruce en la autointersección).
    /// R4: UNA caja por polilínea (la de sus vértices), etiqueta 'vertices' (forma simple) o 'polilineas' (lote).
    /// </summary>
    internal sealed class PolilineaHandler : IToolHandler
    {
        /// <summary>Máximo de polilíneas por lote.</summary>
        public const int MaxItems = 500;

        private static readonly string[] Own = { "vertices", "cerrada", "bulges", "ancho", "huecos" };
        private static readonly string[] Batch = { "polilineas", "desde_archivo" };
        private static readonly string[] ItemAllowed = { "vertices", "cerrada", "bulges", "ancho", "huecos" };
        private static readonly string[] Allowed = PrimitiveSupport.Concat(
            PrimitiveSupport.Concat(Own, Batch),
            PrimitiveSupport.Concat(PrimitiveSupport.Concat(DrawWrite.CommonParams, EntityColor.ParamNames), PrimitiveSupport.RespuestaParam));

        public string Name => "polilinea";

        public string Description =>
            "ESCRIBE en el dibujo: crea una polilínea 2D (LWPOLYLINE) con 2 a 1000 vértices [x, y] en WCS y unidades del dibujo, " +
            "opcionalmente cerrada (y con anillos interiores 'huecos' / islas), con arcos (bulges), ancho constante y color; o varias " +
            "(polilineas: 1 a 100) en un solo paso de deshacer. Capa por defecto MCP-DIBUJO (o un concepto de lps.json como 'muros'); " +
            "rechaza vértices duplicados y cerradas que se autointersecan o huecos fuera/cruzados.";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        private const string SchemaHuecos = @"{
          ""type"": ""array"",
          ""minItems"": 1,
          ""maxItems"": 50,
          ""items"": {
            ""type"": ""array"",
            ""minItems"": 3,
            ""maxItems"": 1000,
            ""items"": " + PrimitiveSupport.PointSchema + @"
          },
          ""description"": ""Solo con cerrada: true. De 1 a 50 anillos interiores (islas/huecos) estrictamente contenidos en el contorno exterior y sin cruzarse ni solaparse. Crea una polilínea cerrada por cada hueco (misma capa/color/ancho, un CTRL+Z) y devuelve handles_huecos, n_huecos, area_bruta, area_huecos y area neta.""
        }";

        private const string ItemSchema = @"{
        ""type"": ""object"",
        ""properties"": {
          ""vertices"": { ""type"": ""array"", ""minItems"": 2, ""maxItems"": 1000, ""items"": " + PrimitiveSupport.PointSchema + @", ""description"": ""Vértices [x, y] en WCS (la z se ignora)."" },
          ""cerrada"": { ""type"": ""boolean"", ""default"": false, ""description"": ""true = polilínea cerrada (no repita el primer vértice al final)."" },
          ""bulges"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""Bulge de cada tramo (misma longitud que vertices)."" },
          ""ancho"": { ""type"": ""number"", ""minimum"": 0, ""default"": 0, ""description"": ""Ancho constante en unidades del dibujo (0 = línea fina)."" },
          ""huecos"": " + SchemaHuecos + @"
        },
        ""required"": [""vertices""],
        ""additionalProperties"": false
      }";

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""vertices"": { ""type"": ""array"", ""minItems"": 2, ""maxItems"": 1000, ""items"": " + PrimitiveSupport.PointSchema + @", ""description"": ""Vértices [x, y] en WCS (si traen z se ignora: la polilínea queda en el plano XY). Forma simple: no combinar con polilineas."" },
    ""cerrada"": { ""type"": ""boolean"", ""description"": ""true = polilínea cerrada (defecto false; no repita el primer vértice al final)."" },
    ""bulges"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""Bulge de cada tramo (misma longitud que vertices): bulges[i] = tramo del vértice i al i+1 (el último, al cierre). 0 = recto; 1 = semicírculo antihorario. Cerrada con 2 vértices: válida si algún bulge ≠ 0 (p. ej. [1, 1] con ancho = DONUT)."" },
    ""ancho"": { ""type"": ""number"", ""minimum"": 0, ""description"": ""Ancho constante en unidades del dibujo (0 = línea fina por defecto)."" },
    ""huecos"": " + SchemaHuecos + @",
    ""polilineas"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 500, ""items"": " + ItemSchema + @", ""description"": ""Lote: 1 a 500 polilíneas con sus propias vertices/cerrada/bulges/ancho/huecos; todas comparten capa, espacio, color y forzar. No combinar con la forma simple ni desde_archivo. Un solo paso de deshacer; si una falla, no se crea ninguna."" },
    ""desde_archivo"": { ""type"": ""string"", ""minLength"": 5, ""maxLength"": 1000, ""description"": ""Ruta a archivo .json (array o {polilineas: [...]}) con 1 a 500 elementos del mismo esquema que 'polilineas'. Excluyente con 'polilineas' y forma simple."" },
    ""capa"": " + DrawWrite.SchemaCapa + @",
    ""espacio"": " + DrawWrite.SchemaEspacio + @",
    ""forzar"": " + DrawWrite.SchemaForzar + @",
    ""aceptar_sin_unidades"": " + DrawWrite.SchemaAceptarSinUnidades + @",
    ""color"": " + EntityColor.SchemaColor + @",
    ""color_rgb"": " + EntityColor.SchemaColorRgb + @",
    ""respuesta"": " + PrimitiveSupport.SchemaRespuesta + @"
  },
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = PrimitiveSupport.OutputSchema(@"{
      ""type"": ""object"",
      ""properties"": {
        ""handle"": { ""type"": ""string"" },
        ""n_vertices"": { ""type"": ""integer"" },
        ""cerrada"": { ""type"": ""boolean"" },
        ""longitud"": { ""type"": [""number"", ""null""] },
        ""area"": { ""type"": [""number"", ""null""] },
        ""handles_huecos"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
        ""n_huecos"": { ""type"": ""integer"" },
        ""area_bruta"": { ""type"": [""number"", ""null""] },
        ""area_huecos"": { ""type"": [""number"", ""null""] },
        ""bbox"": { ""type"": [""array"", ""null""] }
      }
    }");

        /// <summary>Una polilínea ya validada.</summary>
        private sealed class Item
        {
            public Item(
                List<(double x, double y)> vertices,
                bool closed,
                List<double>? bulges,
                double width,
                IReadOnlyList<IReadOnlyList<(double x, double y)>>? holes,
                bool zIgnored)
            {
                Vertices = vertices;
                Closed = closed;
                Bulges = bulges;
                Width = width;
                Holes = holes;
                ZIgnored = zIgnored;
            }

            public List<(double x, double y)> Vertices { get; }
            public bool Closed { get; }
            public List<double>? Bulges { get; }
            public double Width { get; }
            public IReadOnlyList<IReadOnlyList<(double x, double y)>>? Holes { get; }
            public bool ZIgnored { get; }
        }

        private sealed class Params
        {
            public Params(List<Item> items, bool batch, DrawWrite.Common common, ColorSpec? color)
            {
                Items = items;
                Batch = batch;
                Common = common;
                Color = color;
            }

            public List<Item> Items { get; }

            /// <summary>true si vino en la forma de lote (polilineas).</summary>
            public bool Batch { get; }

            /// <summary>Fallo 34: completa | resumen | handles.</summary>
            public string Respuesta { get; init; } = PrimitiveSupport.RespuestaCompleta;

            public DrawWrite.Common Common { get; }
            public ColorSpec? Color { get; }
        }

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static Params Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            bool hasPolilineas = ParamReader.Has(p, "polilineas");
            bool hasArchivo = ParamReader.Has(p, "desde_archivo");
            if (hasPolilineas && hasArchivo)
            {
                throw ToolException.InvalidParams("polilineas y desde_archivo son excluyentes: indique uno u otro");
            }

            bool hasBatch = hasPolilineas || hasArchivo;
            bool hasSimple = ParamReader.Has(p, "vertices")
                || (ParamReader.Has(p, "cerrada") && !PrimitiveSupport.IsFalseBool(p, "cerrada"))
                || ParamReader.Has(p, "bulges")
                || (ParamReader.Has(p, "ancho") && !PrimitiveSupport.IsZeroNumber(p, "ancho"))
                || ParamReader.Has(p, "huecos");
            if (hasBatch && hasSimple)
            {
                throw ToolException.InvalidParams("polilineas/desde_archivo: no se puede combinar con vertices, cerrada, bulges, ancho o huecos");
            }

            var items = new List<Item>();
            if (hasBatch)
            {
                JsonElement arr = hasPolilineas
                    ? p.GetProperty("polilineas")
                    : BatchFileLoader.LoadArray(ParamReader.RequiredText(p, "desde_archivo", 5, 1000), "polilineas");
                string batchLabel = hasPolilineas ? "polilineas" : "desde_archivo";
                if (arr.ValueKind != JsonValueKind.Array)
                {
                    throw ToolException.InvalidParams(batchLabel + ": debe ser un array de 1 a " + MaxItems + " objetos {vertices, ...}");
                }

                int n = arr.GetArrayLength();
                if (n < 1 || n > MaxItems)
                {
                    throw ToolException.InvalidParams(batchLabel + ": debe tener entre 1 y " + MaxItems + " elementos");
                }

                int i = 0;
                foreach (JsonElement el in arr.EnumerateArray())
                {
                    string prefix = batchLabel + "[" + i.ToString(CultureInfo.InvariantCulture) + "].";
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        throw ToolException.InvalidParams(prefix.TrimEnd('.') + ": debe ser un objeto {vertices, ...}");
                    }

                    ParamReader.RejectUnknown(el, ItemAllowed, prefix);
                    items.Add(ParseItem(el, prefix));
                    i++;
                }
            }
            else
            {
                if (!ParamReader.Has(p, "vertices"))
                {
                    throw ToolException.InvalidParams("vertices: obligatorio (o polilineas para varias)");
                }

                items.Add(ParseItem(p, ""));
            }

            DrawWrite.Common common = DrawWrite.ReadCommon(p, null);
            ColorSpec? color = EntityColor.Read(p);
            return new Params(items, hasBatch, common, color) { Respuesta = PrimitiveSupport.ReadRespuesta(p) };
        }

        /// <summary>
        /// Una polilínea (forma simple: <paramref name="src"/> = la raíz; lote: el objeto del elemento). En lote, cada
        /// rechazo se cita con el prefijo "polilineas[i]." (validación completa antes de escribir).
        /// </summary>
        private static Item ParseItem(JsonElement src, string prefix)
        {
            try
            {
                List<Point3> points = ParamReader.RequiredPoints(src, "vertices", 2, 1000);
                var vertices = new List<(double x, double y)>(points.Count);
                bool zIgnored = false;
                foreach (Point3 pt in points)
                {
                    vertices.Add((pt.X, pt.Y));
                    zIgnored |= pt.Z != 0;
                }

                bool closed = ParamReader.OptionalBool(src, "cerrada") ?? false;
                List<double>? bulges = PrimitiveSupport.OptionalNumberArray(src, "bulges");
                double width = PrimitiveSupport.OptionalNonNegative(src, "ancho") ?? 0.0;

                IReadOnlyList<string> errors = PolylineValidator.ValidateDetailed(vertices, closed, bulges);
                if (errors.Count > 0)
                {
                    throw ToolException.InvalidParams(errors[0]);
                }

                List<IReadOnlyList<(double x, double y)>>? holes = ReadOptionalHoles(src, "huecos", ref zIgnored);
                if (holes != null)
                {
                    if (!closed)
                    {
                        throw ToolException.InvalidParams("huecos: solo aplica a polilíneas cerradas (cerrada: true)");
                    }

                    string? holeErr = PolygonHoleRules.ValidateHoles(vertices, holes, "huecos");
                    if (holeErr != null)
                    {
                        throw ToolException.InvalidParams(holeErr);
                    }
                }

                return new Item(vertices, closed, bulges, width, holes, zIgnored);
            }
            catch (ToolException ex) when (prefix.Length > 0 && ex.Code == ErrorCodes.InvalidParams)
            {
                string detalle = ex.ExtraData.TryGetValue("detalle", out object? d) ? d?.ToString() ?? "" : "";
                throw ToolException.InvalidParams(prefix + detalle);
            }
        }

        internal static List<IReadOnlyList<(double x, double y)>>? ReadOptionalHoles(
            JsonElement src, string fieldName, ref bool zIgnored)
        {
            if (!src.TryGetProperty(fieldName, out JsonElement holesEl))
            {
                return null;
            }

            if (holesEl.ValueKind != JsonValueKind.Array || holesEl.GetArrayLength() < 1 || holesEl.GetArrayLength() > PolygonHoleRules.MaxHoles)
            {
                throw ToolException.InvalidParams(fieldName + ": debe ser un array de 1 a " + PolygonHoleRules.MaxHoles + " anillos");
            }

            var holes = new List<IReadOnlyList<(double x, double y)>>(holesEl.GetArrayLength());
            int hi = 0;
            foreach (JsonElement ringEl in holesEl.EnumerateArray())
            {
                string ringLabel = fieldName + "[" + hi.ToString(CultureInfo.InvariantCulture) + "]";
                if (ringEl.ValueKind != JsonValueKind.Array || ringEl.GetArrayLength() < 3 || ringEl.GetArrayLength() > 1000)
                {
                    throw ToolException.InvalidParams(ringLabel + ": debe ser un array de 3 a 1000 puntos");
                }

                var ring = new List<(double x, double y)>(ringEl.GetArrayLength());
                int pi = 0;
                foreach (JsonElement ptEl in ringEl.EnumerateArray())
                {
                    Point3 pt = ParamReader.ReadPoint(ptEl, ringLabel + "[" + pi.ToString(CultureInfo.InvariantCulture) + "]");
                    ring.Add((pt.X, pt.Y));
                    zIgnored |= pt.Z != 0;
                    pi++;
                }

                holes.Add(ring);
                hi++;
            }

            return holes;
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            Params p = Parse(parameters);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = DrawWrite.CheckUnits(db, p.Common.AceptarSinUnidades, warnings);

            var boxes = new List<BBox2>(p.Items.Count);
            foreach (Item item in p.Items)
            {
                boxes.Add(PrimitiveSupport.BoxOf(item.Vertices));
            }

            PlacementCheck.Run(db, p.Common.Espacio, boxes, p.Common.Forzar, p.Batch ? "polilineas" : "vertices", warnings);

            if (p.Items.Exists(it => it.ZIgnored))
            {
                warnings.Add(PolylineValidator.ZIgnoredWarning);
            }

            int pid = ctx.Pid;
            return UndoGroup.Run(doc, d => Write(d, p, pid, ins, warnings));
        }

        private static object Write(Document doc, Params p, int pid, int ins, List<string> warnings)
        {
            Database db = doc.Database;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                SpaceResolver.ResolvedSpace resolved = SpaceResolver.Resolve(db, tr, p.Common.Espacio);
                DrawLayerFactory.Result layer = DrawLayerFactory.Ensure(db, tr, p.Common.Capa, null, warnings);
                BlockTableRecord space = PrimitiveSupport.OpenForWrite(tr, resolved);

                var handles = new List<string>(p.Items.Count);
                var entidades = new List<object>(p.Items.Count);
                foreach (Item item in p.Items)
                {
                    var pl = new Polyline(item.Vertices.Count);
                    DrawWrite.ApplyByLayer(pl, db, layer.Id);
                    EntityColor.Apply(pl, p.Color);
                    for (int i = 0; i < item.Vertices.Count; i++)
                    {
                        double bulge = item.Bulges == null ? 0.0 : item.Bulges[i];
                        pl.AddVertexAt(i, new Point2d(item.Vertices[i].x, item.Vertices[i].y), bulge, 0, 0);
                    }

                    pl.Closed = item.Closed;
                    pl.Elevation = 0;
                    pl.Normal = Vector3d.ZAxis;
                    pl.ConstantWidth = item.Width;
                    string handle = DrawWrite.Append(space, tr, pl);
                    handles.Add(handle);

                    double? outerArea = item.Closed && PrimitiveSupport.TryNumber(() => pl.Area) is double oa ? oa : null;
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["handle"] = handle,
                        ["n_vertices"] = pl.NumberOfVertices,
                        ["cerrada"] = pl.Closed,
                        ["longitud"] = PrimitiveSupport.TryNumber(() => pl.Length),
                        ["area"] = outerArea,
                        ["bbox"] = PrimitiveSupport.Box2D(pl),
                    };

                    if (item.Holes != null)
                    {
                        var holeHandles = new List<string>(item.Holes.Count);
                        double holesArea = 0.0;
                        foreach (IReadOnlyList<(double x, double y)> hole in item.Holes)
                        {
                            var hpl = new Polyline(hole.Count);
                            DrawWrite.ApplyByLayer(hpl, db, layer.Id);
                            EntityColor.Apply(hpl, p.Color);
                            for (int hi = 0; hi < hole.Count; hi++)
                            {
                                hpl.AddVertexAt(hi, new Point2d(hole[hi].x, hole[hi].y), 0.0, 0, 0);
                            }

                            hpl.Closed = true;
                            hpl.Elevation = 0;
                            hpl.Normal = Vector3d.ZAxis;
                            hpl.ConstantWidth = item.Width;
                            string hHandle = DrawWrite.Append(space, tr, hpl);
                            handles.Add(hHandle);
                            holeHandles.Add(hHandle);
                            if (PrimitiveSupport.TryNumber(() => hpl.Area) is double hArea)
                            {
                                holesArea += hArea;
                            }
                        }

                        dict["handles_huecos"] = holeHandles;
                        dict["n_huecos"] = holeHandles.Count;
                        dict["area_bruta"] = outerArea;
                        dict["area_huecos"] = holesArea;
                        dict["area"] = outerArea.HasValue ? Math.Max(0.0, outerArea.Value - holesArea) : null;
                    }

                    entidades.Add(dict);
                }

                tr.Commit();
                Dictionary<string, object?> r = DrawWrite.Response(pid, handles, layer, resolved.Name, ins, warnings);
                PrimitiveSupport.PutEntities(r, entidades, p.Batch, p.Respuesta);

                return r;
            }
        }
    }

    /// <summary>
    /// Utilidades compartidas por los handlers de primitivas de Fase 3 (polilinea, circulo, arco, texto, mtext, hatch).
    /// Sin estado. Las piezas sin AutoCAD (lectura de parámetros) se pueden usar en ValidateParams.
    /// </summary>
    internal static class PrimitiveSupport
    {
        // ---- Fallo 34: forma de la respuesta de las herramientas de dibujo con lote ----

        public const string RespuestaCompleta = "completa";
        public const string RespuestaResumen = "resumen";
        public const string RespuestaHandles = "handles";
        public const int BatchMaxDetail = 20;
        public const int BatchAutoSummaryThreshold = 10;
        public const int BatchSummarySample = 3;

        public static readonly string[] RespuestaParam = { "respuesta" };

        private static readonly string[] RespuestaModos = { RespuestaCompleta, RespuestaResumen, RespuestaHandles };

        public const string SchemaRespuesta =
            @"{ ""type"": ""string"", ""enum"": [""completa"", ""resumen"", ""handles""], ""default"": ""completa"", ""description"": ""Detalle de la respuesta: completa (cada entidad con todos sus datos), resumen (handle y bbox con 4 decimales) o handles (solo la lista handles). En lotes grandes use resumen o handles para no gastar contexto."" }";

        public const string SchemaRespuestaEdicion =
            @"{ ""type"": ""string"", ""enum"": [""completa"", ""resumen"", ""handles""], ""description"": ""Detalle de la respuesta: completa (hasta 20 cambios detallados), resumen (muestra de 3) o handles. Sin especificar, lotes > 10 usan 'resumen' automáticamente para ahorrar contexto."" }";

        public static string ReadRespuesta(System.Text.Json.JsonElement p) =>
            ParamReader.OptionalEnum(p, "respuesta", RespuestaModos) ?? RespuestaCompleta;

        /// <summary>
        /// Resuelve el modo efectivo en herramientas de edición en lote (Fallo 71): si se omite 'respuesta' y el lote
        /// supera <see cref="BatchAutoSummaryThreshold"/>, cambia a 'resumen' y añade una advertencia explicativa.
        /// </summary>
        public static string ResolveBatchRespuesta(
            int count, string requestedMode, bool explicitMode, List<string> warnings, string noun)
        {
            if (!explicitMode && count > BatchAutoSummaryThreshold)
            {
                warnings.Add(
                    "Lote de " + count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + noun
                    + ": se devolvió respuesta 'resumen' (muestra de "
                    + BatchSummarySample.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ") para no saturar el contexto; pase respuesta='completa' (máx. "
                    + BatchMaxDetail.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ") o 'handles'.");
                return RespuestaResumen;
            }

            return requestedMode;
        }

        /// <summary>
        /// Pone 'entidad' (forma simple) o 'entidades' (lote) en la respuesta según el modo: completa = tal cual; resumen =
        /// solo handle y bbox redondeada a 4 decimales; handles = nada (la lista 'handles' ya está en la respuesta común).
        /// </summary>
        public static void PutEntities(Dictionary<string, object?> r, List<object> entidades, bool batch, string modo)
        {
            if (modo == RespuestaHandles)
            {
                return;
            }

            List<object> salida = entidades;
            if (modo == RespuestaResumen)
            {
                salida = new List<object>(entidades.Count);
                foreach (object o in entidades)
                {
                    if (o is not IDictionary<string, object?> e)
                    {
                        salida.Add(o);
                        continue;
                    }

                    salida.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["handle"] = e.TryGetValue("handle", out object? h) ? h : null,
                        ["bbox"] = e.TryGetValue("bbox", out object? b) ? Round4(b as double[][]) : null,
                    });
                }
            }

            if (batch)
            {
                r["entidades"] = salida;
            }
            else
            {
                r["entidad"] = salida[0];
            }
        }

        private static double[][]? Round4(double[][]? box)
        {
            if (box == null)
            {
                return null;
            }

            var res = new double[box.Length][];
            for (int i = 0; i < box.Length; i++)
            {
                res[i] = new double[box[i].Length];
                for (int j = 0; j < box[i].Length; j++)
                {
                    res[i][j] = Math.Round(box[i][j], 4, MidpointRounding.AwayFromZero) + 0.0; // + 0.0: sin -0
                }
            }

            return res;
        }

        public const string PointSchema =
            @"{ ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 3, ""description"": ""Punto [x, y] o [x, y, z] en WCS (z = 0 si se omite)."" }";

        public const string AngleSchema =
            @"{ ""type"": ""number"", ""description"": ""Grados, antihorarios desde +X (0 por defecto; se normaliza a [0, 360))."" }";

        public const string AngleSchemaDefault0 =
            @"{ ""type"": ""number"", ""default"": 0, ""description"": ""Grados, antihorarios desde +X (cualquier valor finito; se normaliza a [0, 360))."" }";

        /// <summary>True si el campo existe y es exactamente 0 (para ignorar defaults neutros inyectados por clientes en modo lote).</summary>
        public static bool IsZeroNumber(System.Text.Json.JsonElement obj, string name) =>
            obj.TryGetProperty(name, out System.Text.Json.JsonElement el)
            && el.ValueKind == System.Text.Json.JsonValueKind.Number
            && el.TryGetDouble(out double v)
            && v == 0.0;

        /// <summary>True si el campo existe y es exactamente false.</summary>
        public static bool IsFalseBool(System.Text.Json.JsonElement obj, string name) =>
            obj.TryGetProperty(name, out System.Text.Json.JsonElement el)
            && el.ValueKind == System.Text.Json.JsonValueKind.False;

        /// <summary>True si el campo existe y es cadena igual a <paramref name="expected"/>.</summary>
        public static bool IsStringValue(System.Text.Json.JsonElement obj, string name, string expected) =>
            obj.TryGetProperty(name, out System.Text.Json.JsonElement el)
            && el.ValueKind == System.Text.Json.JsonValueKind.String
            && string.Equals(el.GetString(), expected, StringComparison.Ordinal);

        /// <summary>Concatena dos listas de nombres de parámetros.</summary>
        public static string[] Concat(string[] a, string[] b)
        {
            var r = new string[a.Length + b.Length];
            a.CopyTo(r, 0);
            b.CopyTo(r, a.Length);
            return r;
        }

        /// <summary>
        /// OutputSchema R6 común + 'entidad' (forma simple) o 'entidades' (lote) con el schema dado. Ninguna de las dos es
        /// obligatoria: la forma de lote no trae 'entidad' y la simple no trae 'entidades'.
        /// </summary>
        public static JsonElement OutputSchema(string entidadSchema) => Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""pid"": { ""type"": ""integer"" },
    ""handles"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""capa"": { ""type"": ""string"" },
    ""capa_creada"": { ""type"": ""boolean"" },
    ""espacio"": { ""type"": ""string"", ""description"": ""'modelo' o nombre del layout."" },
    ""entidad"": " + entidadSchema + @",
    ""entidades"": { ""type"": ""array"", ""items"": " + entidadSchema + @", ""description"": ""Solo en la forma de lote, en el orden de la entrada."" },
    ""insunits"": { ""type"": ""integer"" },
    ""unidades"": { ""type"": ""string"" },
    ""advertencias"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } }
  },
  ""required"": [""pid"", ""handles"", ""capa"", ""capa_creada"", ""espacio"", ""insunits"", ""unidades"", ""advertencias""]
}");

        /// <summary>Número finito opcional (cualquier valor): "&lt;name&gt;: debe ser un número finito".</summary>
        public static double? OptionalFinite(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out JsonElement el))
            {
                return null;
            }

            if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out double v) || !double.IsFinite(v))
            {
                throw ToolException.InvalidParams(name + ": debe ser un número finito");
            }

            return v;
        }

        /// <summary>Número finito obligatorio (cualquier valor).</summary>
        public static double RequiredFinite(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out _))
            {
                throw ToolException.InvalidParams(name + ": obligatorio");
            }

            return OptionalFinite(obj, name)!.Value;
        }

        /// <summary>Número ≥ 0 opcional: "&lt;name&gt;: debe ser un número mayor o igual que 0".</summary>
        public static double? OptionalNonNegative(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out JsonElement el))
            {
                return null;
            }

            if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out double v) || !double.IsFinite(v) || v < 0)
            {
                throw ToolException.InvalidParams(name + ": debe ser un número mayor o igual que 0");
            }

            return v;
        }

        /// <summary>
        /// Array opcional de números (sin límite de longitud: la comprueba el validador). Elemento no numérico →
        /// "&lt;name&gt;[i]: debe ser un número finito".
        /// </summary>
        public static List<double>? OptionalNumberArray(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out JsonElement el))
            {
                return null;
            }

            if (el.ValueKind != JsonValueKind.Array)
            {
                throw ToolException.InvalidParams(name + ": debe ser un array de números");
            }

            var list = new List<double>(el.GetArrayLength());
            int i = 0;
            foreach (JsonElement item in el.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out double v) || !double.IsFinite(v))
                {
                    throw ToolException.InvalidParams(name + "[" + i.ToString(CultureInfo.InvariantCulture) + "]: debe ser un número finito");
                }

                list.Add(v);
                i++;
            }

            return list;
        }

        /// <summary>Caja XY de una lista de vértices 2D (no vacía).</summary>
        public static BBox2 BoxOf(IReadOnlyList<(double x, double y)> vertices)
        {
            double xmin = double.PositiveInfinity, ymin = double.PositiveInfinity;
            double xmax = double.NegativeInfinity, ymax = double.NegativeInfinity;
            foreach ((double x, double y) in vertices)
            {
                xmin = Math.Min(xmin, x);
                ymin = Math.Min(ymin, y);
                xmax = Math.Max(xmax, x);
                ymax = Math.Max(ymax, y);
            }

            return BBox2.FromCorners(xmin, ymin, xmax, ymax);
        }

        /// <summary>Caja de un círculo/arco completo: centro ± radio.</summary>
        public static BBox2 CircleBox(Point3 c, double r) => BBox2.FromCorners(c.X - r, c.Y - r, c.X + r, c.Y + r);

        /// <summary>Espacio destino abierto para escritura dentro de la transacción de escritura.</summary>
        public static BlockTableRecord OpenForWrite(Transaction tr, SpaceResolver.ResolvedSpace resolved) =>
            (BlockTableRecord)tr.GetObject(resolved.Btr.ObjectId, OpenMode.ForWrite);

        /// <summary>Caja 2D [[xmin, ymin], [xmax, ymax]] de la entidad (GeometricExtents) o null.</summary>
        public static double[][]? Box2D(Entity e) => AcadUtil.TryBBox2(e)?.ToArray2D();

        /// <summary>Valor numérico leído de AutoCAD, o null si lanza o no es finito.</summary>
        public static object? TryNumber(Func<double> read)
        {
            try
            {
                double v = read();
                return double.IsFinite(v) ? v : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Estilo de texto: <paramref name="name"/> null → el actual (Database.Textstyle); si no, un TextStyleTableRecord
        /// existente y no borrado (sin mayúsculas). Inexistente → NOT_FOUND "El estilo de texto '&lt;x&gt;' no existe en el
        /// dibujo." (data.estilo). Devuelve el id y el nombre real.
        /// </summary>
        public static (ObjectId id, string name) ResolveTextStyle(Database db, Transaction tr, string? name)
        {
            ObjectId id = ObjectId.Null;
            if (name == null)
            {
                id = db.Textstyle;
            }
            else
            {
                var table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                bool has;
                try
                {
                    has = table.Has(name);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                    has = false;
                }

                if (has)
                {
                    id = table[name];
                }

                if (!has || id.IsNull || id.IsErased)
                {
                    // TextStyleTable.Has no distingue mayúsculas; se recorre además por si el indexador no lo resuelve.
                    id = ObjectId.Null;
                    foreach (ObjectId candidate in table)
                    {
                        if (candidate.IsErased)
                        {
                            continue;
                        }

                        var rec = (TextStyleTableRecord)tr.GetObject(candidate, OpenMode.ForRead);
                        if (string.Equals(rec.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            id = candidate;
                            break;
                        }
                    }
                }

                if (id.IsNull)
                {
                    throw new ToolException(
                        ErrorCodes.NotFound,
                        "El estilo de texto '" + name + "' no existe en el dibujo.",
                        new Dictionary<string, object?> { ["estilo"] = name });
                }
            }

            var style = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
            return (id, style.Name);
        }

        /// <summary>Comprobación previa del estilo (lectura sin efectos, fuera del UndoGroup): NOT_FOUND sin paso de deshacer.</summary>
        public static void CheckTextStyle(Database db, string? name)
        {
            if (name == null)
            {
                return;
            }

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                ResolveTextStyle(db, tr, name);
                tr.Commit();
            }
        }
    }
}
