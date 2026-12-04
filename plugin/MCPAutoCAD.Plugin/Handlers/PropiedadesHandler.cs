using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using MCPAutoCAD.Plugin.Bridge;

namespace MCPAutoCAD.Plugin.Handlers
{
    /// <summary>
    /// propiedades (protocol.md §5B.2). Hilo principal; requiere documento; solo lectura. Fallo 45 (0.10.4): handle (una
    /// entidad, respuesta plana como siempre) o handles (1–<see cref="MaxHandles"/>, respuesta en 'entidades'; los que no
    /// existen van a 'no_encontrados' sin hacer fallar la llamada). Uno de los dos, no ambos.
    /// </summary>
    internal sealed class PropiedadesHandler : IToolHandler
    {
        /// <summary>Tope de handles por llamada (cada entidad trae su geometría completa).</summary>
        public const int MaxHandles = 100;

        /// <summary>
        /// Auditoría L1/R4: presupuesto de bytes JSON de 'entidades' (1 MiB: lo que un cliente LLM puede leer). Las que no
        /// caben van a 'no_incluidos' para pedirlas en otra llamada.
        /// </summary>
        public const int MaxResponseBytes = 1024 * 1024;

        private static readonly string[] Allowed = { "handle", "handles", "campos", "respuesta" };

        private static readonly HashSet<string> SummaryKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "handle", "tipo", "capa", "bbox", "propietario",
            "n_vertices", "cerrada", "longitud", "area",
            "texto", "altura", "posicion", "rotacion", "estilo",
            "medida", "patron", "n_bucles", "asociativo", "asociatividad_rota",
            "nombre", "n_atributos", "filas", "columnas", "fondo_texto",
        };

        public string Name => "propiedades";

        public string Description =>
            "Devuelve todas las propiedades de una entidad del dibujo activo a partir de su handle (geometría, propietario, " +
            "color, tipo de línea, grosor, transparencia y extras: en DIMENSION incluye caja_texto, rotacion_texto y variables_cota; " +
            "en HATCH incluye bucles con vértices, handles_origen y asociatividad_rota). Con handles (1–100) devuelve 'entidades' " +
            "y 'no_encontrados'. Admite 'campos' (filtro de campos) y respuesta: 'completa' | 'resumen' para reducir el tamaño.";

        public bool RequiresDocument => true;

        public bool IsWrite => false;

        public bool RunsOnPipeThread => false;

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handle"": " + ParamReader.SchemaHandle + @",
    ""handles"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 100, ""items"": { ""type"": ""string"", ""pattern"": ""^[0-9A-Fa-f]{1,16}$"" }, ""description"": ""En lugar de handle: 1–100 handles sin repetidos. La respuesta trae 'entidades' (una por handle encontrado, en el mismo orden) y 'no_encontrados'."" },
    ""campos"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 30, ""items"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 64 }, ""description"": ""Opcional: devuelve solo handle, tipo y estos campos concretos (p. ej. ['vertices', 'area', 'capa'])."" },
    ""respuesta"": { ""type"": ""string"", ""enum"": [""completa"", ""resumen""], ""default"": ""completa"", ""description"": ""completa (todos los campos, defecto) o resumen (solo datos principales, sin vertices/bulges/bucles/atributos largos)."" }
  },
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""pid"": { ""type"": ""integer"" },
    ""handle"": { ""type"": ""string"" },
    ""tipo"": { ""type"": ""string"" },
    ""capa"": { ""type"": [""string"", ""null""] },
    ""bbox"": { ""type"": [""array"", ""null""] },
    ""propietario"": { ""type"": [""string"", ""null""] },
    ""color"": { ""type"": [""integer"", ""null""] },
    ""color_true"": { ""type"": [""string"", ""null""] },
    ""tipo_linea"": { ""type"": [""string"", ""null""] },
    ""escala_tipo_linea"": { ""type"": [""number"", ""null""] },
    ""grosor"": { ""type"": [""integer"", ""null""] },
    ""transparencia"": { ""type"": [""integer"", ""null""] },
    ""visible"": { ""type"": [""boolean"", ""null""] },
    ""espacio_papel"": { ""type"": ""boolean"" },
    ""entidades"": { ""type"": ""array"", ""items"": { ""type"": ""object"" }, ""description"": ""Solo con handles: propiedades de cada entidad encontrada (mismo formato que la respuesta con handle)."" },
    ""no_encontrados"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Solo con handles: handles que no existen o no son entidades."" },
    ""no_incluidos"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Solo con handles: entidades que existen pero no caben en la respuesta (geometría muy grande); pídalas en otra llamada."" },
    ""origen_texto"": { ""type"": ""string"", ""const"": ""contenido_del_plano"" },
    ""insunits"": { ""type"": ""integer"" },
    ""unidades"": { ""type"": ""string"" },
    ""advertencias"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } }
  },
  ""required"": [""pid"", ""origen_texto"", ""insunits"", ""unidades"", ""advertencias""]
}");

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        /// <summary>handle (una entidad) o handles (varias); exactamente uno de los dos.</summary>
        private static (string? handle, List<string>? handles, HashSet<string>? campos, string respuesta) Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            bool hayUno = p.TryGetProperty("handle", out _);
            bool hayVarios = p.TryGetProperty("handles", out _);
            if (hayUno && hayVarios)
            {
                throw ToolException.InvalidParams("handle y handles: use solo uno de los dos");
            }

            List<string>? camposList = ParamReader.OptionalStringArray(p, "campos", 1, 30, 1);
            HashSet<string>? campos = camposList == null ? null : new HashSet<string>(camposList, StringComparer.OrdinalIgnoreCase);
            string respuesta = ParamReader.OptionalEnum(p, "respuesta", new[] { "completa", "resumen" }) ?? "completa";

            if (hayVarios)
            {
                return (null, ParamReader.RequiredHandles(p, "handles", 1, MaxHandles), campos, respuesta);
            }

            return (ParamReader.OptionalHandle(p, "handle") ?? throw ToolException.InvalidParams("handle o handles: obligatorio"), null, campos, respuesta);
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            (string? handle, List<string>? handles, HashSet<string>? campos, string respuesta) = Parse(parameters);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;

            var result = new Dictionary<string, object?> { ["pid"] = ctx.Pid };
            string? aviso = null;
            int brokenHatches = 0;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                if (handles == null)
                {
                    Entity ent = AcadUtil.TryGetEntityByHandle(db, handle!, tr) ?? throw ToolException.EntityNotFound(handle!);
                    Dictionary<string, object?> formatted = EntityFormatter.Full(ent, tr);
                    if (formatted.TryGetValue("asociatividad_rota", out object? br) && br is true)
                    {
                        brokenHatches++;
                    }

                    foreach (KeyValuePair<string, object?> kv in FilterFields(formatted, campos, respuesta))
                    {
                        result[kv.Key] = kv.Value;
                    }
                }
                else
                {
                    var entidades = new List<Dictionary<string, object?>>(handles.Count);
                    var noEncontrados = new List<string>();
                    var noIncluidos = new List<string>();
                    long bytes = 0;
                    foreach (string h in handles)
                    {
                        Entity? ent = AcadUtil.TryGetEntityByHandle(db, h, tr);
                        if (ent == null)
                        {
                            noEncontrados.Add(h);
                            continue;
                        }

                        if (noIncluidos.Count > 0)
                        {
                            noIncluidos.Add(h);   // ya desbordó: no se formatea
                            continue;
                        }

                        Dictionary<string, object?> fullItem = EntityFormatter.Full(ent, tr);
                        if (fullItem.TryGetValue("asociatividad_rota", out object? br) && br is true)
                        {
                            brokenHatches++;
                        }

                        Dictionary<string, object?> item = FilterFields(fullItem, campos, respuesta);
                        long tam = TamanoJson(item);
                        if (entidades.Count > 0 && bytes + tam > MaxResponseBytes)
                        {
                            noIncluidos.Add(h);   // en orden: a partir de la primera que no cabe, ninguna más
                            continue;
                        }

                        bytes += tam;
                        entidades.Add(item);
                    }

                    result["entidades"] = entidades;
                    result["no_encontrados"] = noEncontrados;
                    result["no_incluidos"] = noIncluidos;
                    if (noIncluidos.Count > 0)
                    {
                        aviso = (aviso == null ? "" : aviso + " ") + noIncluidos.Count.ToString(CultureInfo.InvariantCulture)
                            + " entidad(es) no caben en la respuesta: pídalas en otra llamada (ver no_incluidos).";
                    }
                    if (noEncontrados.Count > 0)
                    {
                        aviso = (aviso == null ? "" : aviso + " ") + noEncontrados.Count.ToString(CultureInfo.InvariantCulture)
                            + " handle(s) no existen o no son entidades: ver no_encontrados.";
                    }
                }

                if (brokenHatches > 0)
                {
                    aviso = (aviso == null ? "" : aviso + " ") + brokenHatches.ToString(CultureInfo.InvariantCulture)
                        + " sombreado(s) asociativo(s) tienen bucles cuya entidad de contorno fue borrada (ver asociatividad_rota y bucles).";
                }

                tr.Commit();
            }

            result["origen_texto"] = "contenido_del_plano";
            AcadUtil.AddUnitFields(result, db);
            if (aviso != null)
            {
                AnadirAdvertencia(result, aviso);
            }

            return result;
        }

        private static Dictionary<string, object?> FilterFields(
            Dictionary<string, object?> full, HashSet<string>? campos, string respuesta)
        {
            if (campos != null)
            {
                var d = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> kv in full)
                {
                    if (kv.Key == "handle" || kv.Key == "tipo" || campos.Contains(kv.Key))
                    {
                        d[kv.Key] = kv.Value;
                    }
                }

                return d;
            }

            if (respuesta == "resumen")
            {
                var d = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> kv in full)
                {
                    if (SummaryKeys.Contains(kv.Key))
                    {
                        d[kv.Key] = kv.Value;
                    }
                }

                return d;
            }

            return full;
        }

        /// <summary>Bytes JSON de una entidad formateada (si no se puede medir, se cuenta como presupuesto lleno).</summary>
        private static long TamanoJson(Dictionary<string, object?> item)
        {
            try
            {
                return JsonSerializer.SerializeToUtf8Bytes(item, JsonRpcResponse.SerializerOptions).LongLength;
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException || ex is ArgumentException)
            {
                return MaxResponseBytes;
            }
        }

        /// <summary>Añade <paramref name="aviso"/> a 'advertencias' (la lista que dejó AddUnitFields).</summary>
        private static void AnadirAdvertencia(Dictionary<string, object?> result, string aviso)
        {
            if (result.TryGetValue("advertencias", out object? actual) && actual is List<string> lista)
            {
                lista.Add(aviso);
            }
            else
            {
                result["advertencias"] = new List<string> { aviso };
            }
        }
    }
}
