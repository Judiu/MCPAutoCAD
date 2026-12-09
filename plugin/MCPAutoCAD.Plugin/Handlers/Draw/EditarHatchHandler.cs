using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using MCPAutoCAD.GeometryCore;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;
using MCPAutoCAD.Plugin.Handlers.Clean;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// editar_hatch (0.10.10, Fallo 70). Hilo principal; requiere documento; ESCRITURA (un CTRL+Z).
    /// Modifica, reemplaza, añade o quita bucles de un HATCH existente (y opcionalmente su asociatividad)
    /// CONSERVANDO su handle/ObjectId y su orden de dibujo (draworder). Sin confirmar: true solo previsualiza.
    /// </summary>
    internal sealed class EditarHatchHandler : IToolHandler
    {
        private const string TipoExterior = "exterior";
        private const string TipoHueco = "hueco";
        private static readonly string[] LoopTypesAllowed = { TipoExterior, TipoHueco };

        private static readonly string[] Allowed =
        {
            "handle", "contorno", "reemplazar_bucle", "reemplazar_bucles",
            "anadir_bucles", "quitar_bucles", "reasociar", "estilo_islas",
            "confirmar", "preview", "aceptar_sin_unidades",
        };

        private static readonly string[] AllowedContour = { "handles", "huecos_handles" };
        private static readonly string[] AllowedReplace = { "indice", "handle_origen_viejo", "handle_nuevo", "tipo" };
        private static readonly string[] AllowedAddObj = { "handle", "tipo" };

        private const string ReplaceItemSchema = @"{
        ""type"": ""object"",
        ""properties"": {
          ""indice"": { ""type"": ""integer"", ""minimum"": 0, ""description"": ""Índice del bucle a reemplazar (ver propiedades.bucles). Excluyente con handle_origen_viejo."" },
          ""handle_origen_viejo"": { ""type"": ""string"", ""pattern"": ""^[0-9A-Fa-f]{1,16}$"", ""description"": ""Handle de la entidad origen del bucle a reemplazar (útil si el enlace aún existe o como identificador único). Excluyente con indice."" },
          ""handle_nuevo"": " + ParamReader.SchemaHandle + @",
          ""tipo"": { ""type"": ""string"", ""enum"": [""exterior"", ""hueco""], ""description"": ""Opcional: cambia si el bucle pasa a ser 'exterior' o 'hueco' (por defecto conserva el del bucle reemplazado)."" }
        },
        ""required"": [""handle_nuevo""],
        ""additionalProperties"": false
      }";

        public string Name => "editar_hatch";

        public string Description =>
            "EDITA los bucles de un sombreado (HATCH) existente CONSERVANDO su handle y orden de dibujo (draworder): " +
            "reemplaza bucles huérfanos o desactualizados (reemplazar_bucle / reemplazar_bucles), añade islas o contornos (anadir_bucles), " +
            "quita bucles por índice o handle origen (quitar_bucles), sustituye todo el contorno asociativo (contorno) o reasocia (reasociar). " +
            "Sin confirmar: true solo PREVISUALIZA.";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handle"": " + ParamReader.SchemaHandle + @",
    ""contorno"": {
      ""type"": ""object"",
      ""description"": ""Sustituye todos los bucles del HATCH por este contorno asociativo conservando handle y draworder: {handles: [1..50], huecos_handles?: [1..50]}. Excluyente con reemplazar_*, anadir_bucles y quitar_bucles."",
      ""properties"": {
        ""handles"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 50, ""items"": " + ParamReader.SchemaHandle + @" },
        ""huecos_handles"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 50, ""items"": " + ParamReader.SchemaHandle + @" }
      },
      ""required"": [""handles""],
      ""additionalProperties"": false
    },
    ""reemplazar_bucle"": " + ReplaceItemSchema + @",
    ""reemplazar_bucles"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 50, ""items"": " + ReplaceItemSchema + @", ""description"": ""Lista de reemplazos de bucles (1 a 50). Excluyente con reemplazar_bucle y contorno."" },
    ""anadir_bucles"": {
      ""type"": ""array"",
      ""minItems"": 1,
      ""maxItems"": 50,
      ""description"": ""Bucles a añadir (1 a 50): cada elemento es un handle string (entra como 'hueco') o {handle, tipo?: 'exterior'|'hueco'}. Excluyente con contorno."",
      ""items"": {
        ""anyOf"": [
          " + ParamReader.SchemaHandle + @",
          {
            ""type"": ""object"",
            ""properties"": {
              ""handle"": " + ParamReader.SchemaHandle + @",
              ""tipo"": { ""type"": ""string"", ""enum"": [""exterior"", ""hueco""], ""description"": ""Por defecto 'hueco'.""}
            },
            ""required"": [""handle""],
            ""additionalProperties"": false
          }
        ]
      }
    },
    ""quitar_bucles"": {
      ""type"": ""array"",
      ""minItems"": 1,
      ""maxItems"": 50,
      ""description"": ""Bucles a eliminar (1 a 50), por índice entero (>= 0) o handle de entidad origen. Excluyente con contorno."",
      ""items"": {
        ""anyOf"": [
          { ""type"": ""integer"", ""minimum"": 0 },
          " + ParamReader.SchemaHandle + @"
        ]
      }
    },
    ""reasociar"": { ""type"": ""boolean"", ""description"": ""true = exige y restablece asociatividad en todos los bucles; false = desasocia el HATCH. Omitido = conserva la asociatividad actual (o true con contorno)."" },
    ""estilo_islas"": " + HatchHandler.SchemaEstiloIslas + @",
    ""confirmar"": " + CleanWrite.SchemaConfirmar + @",
    ""preview"": " + CleanWrite.SchemaPreview + @",
    ""aceptar_sin_unidades"": " + DrawWrite.SchemaAceptarSinUnidades + @"
  },
  ""required"": [""handle""],
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    " + CleanWrite.OutputHeader + @",
    ""handle"": { ""type"": ""string"" },
    ""capa"": { ""type"": ""string"" },
    ""espacio"": { ""type"": ""string"" },
    ""n_usuario"": { ""type"": ""integer"" },
    ""orden_conservado"": { ""type"": ""boolean"" },
    ""antes"": { ""type"": ""object"" },
    ""despues"": { ""type"": ""object"" },
    ""cambios"": { ""type"": ""object"" }
  },
  ""required"": [""pid"", ""preview"", ""escrito"", ""insunits"", ""unidades"", ""advertencias"", ""handle"", ""capa"", ""espacio"", ""n_usuario"", ""orden_conservado"", ""antes"", ""despues"", ""cambios""]
}");

        private sealed class Params
        {
            public Params(
                string handle,
                List<string>? contourHandles,
                List<string>? contourHoleHandles,
                List<ReplaceLoopOp>? replacements,
                List<AddLoopOp>? additions,
                List<int>? removeIndices,
                List<string>? removeHandles,
                bool? reasociar,
                HatchStyle? estiloIslas,
                bool aceptarSinUnidades,
                CleanWrite.Common common)
            {
                Handle = handle;
                ContourHandles = contourHandles;
                ContourHoleHandles = contourHoleHandles;
                Replacements = replacements;
                Additions = additions;
                RemoveIndices = removeIndices;
                RemoveHandles = removeHandles;
                Reasociar = reasociar;
                EstiloIslas = estiloIslas;
                AceptarSinUnidades = aceptarSinUnidades;
                Common = common;
            }

            public string Handle { get; }
            public List<string>? ContourHandles { get; }
            public List<string>? ContourHoleHandles { get; }
            public List<ReplaceLoopOp>? Replacements { get; }
            public List<AddLoopOp>? Additions { get; }
            public List<int>? RemoveIndices { get; }
            public List<string>? RemoveHandles { get; }
            public bool? Reasociar { get; }
            public HatchStyle? EstiloIslas { get; }
            public bool AceptarSinUnidades { get; }
            public CleanWrite.Common Common { get; }
        }

        private sealed record LoopSnapshot(
            int Index,
            bool IsExternal,
            IReadOnlyList<string> OriginHandles,
            IReadOnlyList<ObjectId> OriginIds,
            bool AssocBroken);

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static Params Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            string handle = ParamReader.OptionalHandle(p, "handle")?.ToUpperInvariant()
                ?? throw ToolException.InvalidParams("handle: obligatorio");

            bool hasContorno = p.TryGetProperty("contorno", out JsonElement contornoEl);
            bool hasReemplazarUno = p.TryGetProperty("reemplazar_bucle", out JsonElement remUnoEl);
            bool hasReemplazarLista = p.TryGetProperty("reemplazar_bucles", out JsonElement remListaEl);
            bool hasAnadir = p.TryGetProperty("anadir_bucles", out JsonElement addEl);
            bool hasQuitar = p.TryGetProperty("quitar_bucles", out JsonElement quitEl);
            bool? reasociar = ParamReader.OptionalBool(p, "reasociar");
            HatchStyle? estiloIslas = HatchHandler.ParseIslandStyle(p);

            if (hasReemplazarUno && hasReemplazarLista)
            {
                throw ToolException.InvalidParams("reemplazar_bucle y reemplazar_bucles son excluyentes: use uno u otro");
            }

            bool hasIncremental = hasReemplazarUno || hasReemplazarLista || hasAnadir || hasQuitar;
            if (hasContorno && hasIncremental)
            {
                throw ToolException.InvalidParams("contorno: no se puede combinar con reemplazar_bucle, reemplazar_bucles, anadir_bucles o quitar_bucles");
            }

            if (!hasContorno && !hasIncremental && !reasociar.HasValue && !estiloIslas.HasValue)
            {
                throw ToolException.InvalidParams("indique al menos una operación: contorno, reemplazar_bucle, reemplazar_bucles, anadir_bucles, quitar_bucles, reasociar o estilo_islas");
            }

            List<string>? contourHandles = null;
            List<string>? contourHoleHandles = null;
            if (hasContorno)
            {
                if (contornoEl.ValueKind != JsonValueKind.Object)
                {
                    throw ToolException.InvalidParams("contorno: debe ser un objeto {handles, huecos_handles?}");
                }

                ParamReader.RejectUnknown(contornoEl, AllowedContour, "contorno.");
                if (!contornoEl.TryGetProperty("handles", out JsonElement chEl))
                {
                    throw ToolException.InvalidParams("contorno.handles: obligatorio");
                }

                contourHandles = HatchHandler.ReadHandles(chEl, "contorno.handles");
                if (contornoEl.TryGetProperty("huecos_handles", out JsonElement hhEl))
                {
                    contourHoleHandles = HatchHandler.ReadHandles(hhEl, "contorno.huecos_handles");
                }
            }

            List<ReplaceLoopOp>? replacements = null;
            if (hasReemplazarUno)
            {
                replacements = new List<ReplaceLoopOp> { ParseReplaceOp(remUnoEl, "reemplazar_bucle.") };
            }
            else if (hasReemplazarLista)
            {
                if (remListaEl.ValueKind != JsonValueKind.Array || remListaEl.GetArrayLength() < 1 || remListaEl.GetArrayLength() > HatchHandler.MaxContourHandles)
                {
                    throw ToolException.InvalidParams("reemplazar_bucles: debe ser un array de 1 a 50 elementos");
                }

                replacements = new List<ReplaceLoopOp>(remListaEl.GetArrayLength());
                int i = 0;
                foreach (JsonElement item in remListaEl.EnumerateArray())
                {
                    replacements.Add(ParseReplaceOp(item, "reemplazar_bucles[" + i.ToString(CultureInfo.InvariantCulture) + "]."));
                    i++;
                }
            }

            List<AddLoopOp>? additions = null;
            if (hasAnadir)
            {
                if (addEl.ValueKind != JsonValueKind.Array || addEl.GetArrayLength() < 1 || addEl.GetArrayLength() > HatchHandler.MaxContourHandles)
                {
                    throw ToolException.InvalidParams("anadir_bucles: debe ser un array de 1 a 50 elementos");
                }

                additions = new List<AddLoopOp>(addEl.GetArrayLength());
                int i = 0;
                foreach (JsonElement item in addEl.EnumerateArray())
                {
                    additions.Add(ParseAddOp(item, "anadir_bucles[" + i.ToString(CultureInfo.InvariantCulture) + "]"));
                    i++;
                }
            }

            List<int>? removeIndices = null;
            List<string>? removeHandles = null;
            if (hasQuitar)
            {
                if (quitEl.ValueKind != JsonValueKind.Array || quitEl.GetArrayLength() < 1 || quitEl.GetArrayLength() > HatchHandler.MaxContourHandles)
                {
                    throw ToolException.InvalidParams("quitar_bucles: debe ser un array de 1 a 50 elementos");
                }

                removeIndices = new List<int>();
                removeHandles = new List<string>();
                int i = 0;
                foreach (JsonElement item in quitEl.EnumerateArray())
                {
                    string prefix = "quitar_bucles[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int idx) && idx >= 0)
                    {
                        removeIndices.Add(idx);
                    }
                    else if (item.ValueKind == JsonValueKind.String)
                    {
                        removeHandles.Add(ParseHandleString(item.GetString(), prefix));
                    }
                    else
                    {
                        throw ToolException.InvalidParams(prefix + ": debe ser un índice entero >= 0 o un handle válido");
                    }

                    i++;
                }
            }

            bool aceptar = ParamReader.OptionalBool(p, "aceptar_sin_unidades") ?? false;
            CleanWrite.Common common = CleanWrite.ReadCommon(p);
            return new Params(handle, contourHandles, contourHoleHandles, replacements, additions, removeIndices, removeHandles, reasociar, estiloIslas, aceptar, common);
        }

        private static ReplaceLoopOp ParseReplaceOp(JsonElement el, string prefix)
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                throw ToolException.InvalidParams(prefix.TrimEnd('.') + ": debe ser un objeto");
            }

            ParamReader.RejectUnknown(el, AllowedReplace, prefix);
            int? indice = null;
            if (el.TryGetProperty("indice", out JsonElement idxEl))
            {
                if (idxEl.ValueKind != JsonValueKind.Number || !idxEl.TryGetInt32(out int idxVal) || idxVal < 0)
                {
                    throw ToolException.InvalidParams(prefix + "indice: debe ser un entero >= 0");
                }

                indice = idxVal;
            }

            string? oldHandle = null;
            if (el.TryGetProperty("handle_origen_viejo", out JsonElement oldEl))
            {
                if (oldEl.ValueKind != JsonValueKind.String)
                {
                    throw ToolException.InvalidParams(prefix + "handle_origen_viejo: debe ser un handle hexadecimal");
                }

                oldHandle = ParseHandleString(oldEl.GetString(), prefix + "handle_origen_viejo");
            }

            if (indice.HasValue == (oldHandle != null))
            {
                throw ToolException.InvalidParams(prefix.TrimEnd('.') + ": indique indice o handle_origen_viejo (solo uno)");
            }

            if (!el.TryGetProperty("handle_nuevo", out JsonElement newEl) || newEl.ValueKind != JsonValueKind.String)
            {
                throw ToolException.InvalidParams(prefix + "handle_nuevo: obligatorio (handle hexadecimal)");
            }

            string newHandle = ParseHandleString(newEl.GetString(), prefix + "handle_nuevo");
            bool? isExternal = null;
            if (el.TryGetProperty("tipo", out _))
            {
                try
                {
                    string? t = ParamReader.OptionalEnum(el, "tipo", LoopTypesAllowed);
                    if (t != null)
                    {
                        isExternal = string.Equals(t, TipoExterior, StringComparison.Ordinal);
                    }
                }
                catch (ToolException ex) when (ex.Code == ErrorCodes.InvalidParams)
                {
                    string det = ex.ExtraData.TryGetValue("detalle", out object? d) && d != null ? d.ToString()! : ex.Message;
                    throw ToolException.InvalidParams(prefix + det);
                }
            }

            return new ReplaceLoopOp(indice, oldHandle, newHandle, isExternal);
        }

        private static AddLoopOp ParseAddOp(JsonElement el, string prefix)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                return new AddLoopOp(ParseHandleString(el.GetString(), prefix), IsExternal: false);
            }

            if (el.ValueKind != JsonValueKind.Object)
            {
                throw ToolException.InvalidParams(prefix + ": debe ser un handle o un objeto {handle, tipo?}");
            }

            ParamReader.RejectUnknown(el, AllowedAddObj, prefix + ".");
            if (!el.TryGetProperty("handle", out JsonElement hEl) || hEl.ValueKind != JsonValueKind.String)
            {
                throw ToolException.InvalidParams(prefix + ".handle: obligatorio (handle hexadecimal)");
            }

            string handle = ParseHandleString(hEl.GetString(), prefix + ".handle");
            bool isExternal = false;
            if (el.TryGetProperty("tipo", out _))
            {
                try
                {
                    string? t = ParamReader.OptionalEnum(el, "tipo", LoopTypesAllowed);
                    isExternal = string.Equals(t, TipoExterior, StringComparison.Ordinal);
                }
                catch (ToolException ex) when (ex.Code == ErrorCodes.InvalidParams)
                {
                    string det = ex.ExtraData.TryGetValue("detalle", out object? d) && d != null ? d.ToString()! : ex.Message;
                    throw ToolException.InvalidParams(prefix + "." + det);
                }
            }

            return new AddLoopOp(handle, isExternal);
        }

        private static string ParseHandleString(string? raw, string label)
        {
            string value = raw ?? "";
            bool ok = value.Length >= 1 && value.Length <= 16;
            foreach (char c in value)
            {
                ok &= (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
            }

            if (!ok)
            {
                throw ToolException.InvalidParams(label + ": formato inválido");
            }

            return value.ToUpperInvariant();
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            Params p = Parse(parameters);
            CleanWrite.Mode mode = CleanWrite.ResolveMode(p.Common.Confirmar, p.Common.Preview);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = DrawWrite.CheckUnits(db, p.AceptarSinUnidades, warnings);

            string capa;
            string espacio;
            int nUsuario;
            Dictionary<string, object?> antes;
            Dictionary<string, object?> propuesto;
            Dictionary<string, object?> cambios;
            HatchEditSummary summary;

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(db, tr, new List<string> { p.Handle }, true, warnings);
                Hatch hatch = RequireHatch(res.Items[0].Entity, p.Handle);
                if (hatch.IsGradient)
                {
                    throw ToolException.InvalidParams(
                        "editar_hatch: el sombreado " + p.Handle + " es un gradiente; no está soportado",
                        new Dictionary<string, object?> { ["handle"] = p.Handle });
                }

                capa = hatch.Layer;
                espacio = res.Espacio;
                nUsuario = res.NUsuario;

                List<LoopSnapshot> snapshots = ReadLoopSnapshots(tr, hatch);
                var existing = snapshots
                    .Select(s => new ExistingHatchLoop(s.Index, s.IsExternal, s.OriginHandles, s.AssocBroken))
                    .ToList();

                ValidateNewBoundaryHandles(db, tr, hatch, CollectNewHandles(p));

                HatchEditSummary? planned = HatchEditPlan.Plan(
                    existing,
                    hatch.Associative,
                    p.Reasociar,
                    p.ContourHandles,
                    p.ContourHoleHandles,
                    p.Replacements,
                    p.Additions,
                    p.RemoveIndices,
                    p.RemoveHandles,
                    out string? error,
                    out string? errorCode);
                if (planned == null)
                {
                    throw new ToolException(errorCode ?? ErrorCodes.InvalidParams, error ?? "No se pudo planificar la edición del HATCH.");
                }

                HatchStyle effectiveStyle = p.EstiloIslas
                    ?? (planned.Loops.Any(l => !l.IsExternal) ? HatchStyle.Normal : hatch.HatchStyle);
                summary = planned;
                antes = BuildHatchSnapshot(hatch, snapshots);
                propuesto = BuildProposedSnapshot(summary, effectiveStyle);
                cambios = BuildChanges(summary, effectiveStyle);
                tr.Commit();
            }

            if (mode == CleanWrite.Mode.Preview)
            {
                if (nUsuario > 0)
                {
                    warnings.Add("editar_hatch: entidad fuera de capas MCP-*; pase confirmar: true para aplicar.");
                }

                if (summary.HasRemainingBrokenAssoc)
                {
                    warnings.Add("editar_hatch: quedan bucles conservados sin entidad de contorno viva (asociatividad parcial).");
                }

                return BuildResponse(ctx.Pid, mode, ins, warnings, p.Handle, capa, espacio, nUsuario, antes, propuesto, cambios);
            }

            int pid = ctx.Pid;
            return UndoGroup.Run(doc, d => Write(d, p, summary, pid, ins, warnings));
        }

        private static object Write(Document doc, Params p, HatchEditSummary summary, int pid, int ins, List<string> warnings)
        {
            Database db = doc.Database;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(db, tr, new List<string> { p.Handle }, true, new List<string>());
                Hatch hatch = RequireHatch(res.Items[0].Entity, p.Handle);
                Dictionary<string, object?> antes = BuildHatchSnapshot(hatch, ReadLoopSnapshots(tr, hatch));

                // Revalidación previa a mutar el HATCH en el Transaction de escritura.
                Dictionary<string, ObjectId> newIds = ValidateNewBoundaryHandles(db, tr, hatch, CollectNewHandles(p));
                Dictionary<int, List<ObjectId>> preservedIdsBySource = ResolvePreservedOriginIds(tr, hatch, summary);

                bool hasLoopChanges = p.ContourHandles != null || p.Replacements != null
                    || p.Additions != null || p.RemoveIndices != null || p.RemoveHandles != null || p.Reasociar == true;
                HatchStyle targetStyle = p.EstiloIslas
                    ?? (summary.Loops.Any(l => !l.IsExternal) ? HatchStyle.Normal : hatch.HatchStyle);
                if (!p.EstiloIslas.HasValue && hatch.HatchStyle != targetStyle)
                {
                    warnings.Add("editar_hatch: estilo_islas ajustado de '" + hatch.HatchStyle + "' a '" + targetStyle + "' por tener huecos.");
                }

                hatch.UpgradeOpen();
                hatch.HatchStyle = targetStyle;

                if (hasLoopChanges && summary.CanFullAssociativeRebuild)
                {
                    if (hatch.Associative)
                    {
                        hatch.Associative = false;
                    }

                    if (hatch.GetAssociatedObjectIds().Count > 0)
                    {
                        hatch.RemoveAssociatedObjectIds();
                    }

                    for (int i = hatch.NumberOfLoops - 1; i >= 0; i--)
                    {
                        hatch.RemoveLoopAt(i);
                    }

                    hatch.Associative = summary.TargetAssociative;

                    // Exteriores primero, huecos después para que AutoCAD calcule correctamente las islas.
                    foreach (HatchEditLoop loop in summary.Loops.Where(l => l.IsExternal))
                    {
                        AppendPlannedLoop(hatch, loop, newIds, preservedIdsBySource);
                    }

                    foreach (HatchEditLoop loop in summary.Loops.Where(l => !l.IsExternal))
                    {
                        AppendPlannedLoop(hatch, loop, newIds, preservedIdsBySource);
                    }
                }
                else
                {
                    var toRemove = new SortedSet<int>(summary.RemovedIndices);
                    foreach (int idx in summary.ReplacedIndices)
                    {
                        toRemove.Add(idx);
                    }

                    foreach (int idx in toRemove.Reverse())
                    {
                        hatch.RemoveLoopAt(idx);
                    }

                    if (p.Reasociar == false && hatch.Associative)
                    {
                        hatch.Associative = false;
                        if (hatch.GetAssociatedObjectIds().Count > 0)
                        {
                            hatch.RemoveAssociatedObjectIds();
                        }
                    }

                    IEnumerable<HatchEditLoop> loopsToAppend = summary.Loops
                        .Where(l => l.Action == "reemplazado" || l.Action == "anadido");
                    foreach (HatchEditLoop loop in loopsToAppend.Where(l => l.IsExternal))
                    {
                        AppendPlannedLoop(hatch, loop, newIds, preservedIdsBySource);
                    }

                    foreach (HatchEditLoop loop in loopsToAppend.Where(l => !l.IsExternal))
                    {
                        AppendPlannedLoop(hatch, loop, newIds, preservedIdsBySource);
                    }

                    if (summary.HasRemainingBrokenAssoc)
                    {
                        warnings.Add("editar_hatch: uno o más bucles conservados siguen con asociatividad rota.");
                    }
                }

                hatch.EvaluateHatch(true);
                hatch.RecordGraphicsModified(true);
                db.TransactionManager.QueueForGraphicsFlush();
                Dictionary<string, object?> despues = BuildHatchSnapshot(hatch, ReadLoopSnapshots(tr, hatch));
                string capa = hatch.Layer;
                tr.Commit();
                HatchHandler.TryUpdateScreen(doc);
                return BuildResponse(pid, CleanWrite.Mode.Write, ins, warnings, p.Handle, capa, res.Espacio, res.NUsuario, antes, despues, BuildChanges(summary, targetStyle));
            }
        }

        private static void AppendPlannedLoop(
            Hatch hatch,
            HatchEditLoop loop,
            IReadOnlyDictionary<string, ObjectId> newIds,
            IReadOnlyDictionary<int, List<ObjectId>> preservedIdsBySource)
        {
            var col = new ObjectIdCollection();
            if (loop.Action == "conservado" && loop.SourceIndex.HasValue
                && preservedIdsBySource.TryGetValue(loop.SourceIndex.Value, out List<ObjectId>? prevIds))
            {
                foreach (ObjectId id in prevIds)
                {
                    col.Add(id);
                }
            }
            else if (loop.NewHandles != null)
            {
                foreach (string h in loop.NewHandles)
                {
                    if (newIds.TryGetValue(h.ToUpperInvariant(), out ObjectId id))
                    {
                        col.Add(id);
                    }
                }
            }

            if (col.Count == 0)
            {
                throw ToolException.InvalidParams("editar_hatch: bucle sin entidad de contorno resoluble");
            }

            HatchLoopTypes loopType = loop.IsExternal ? HatchLoopTypes.External : HatchLoopTypes.Default;
            hatch.AppendLoop(loopType, col);
        }

        private static Dictionary<int, List<ObjectId>> ResolvePreservedOriginIds(
            Transaction tr, Hatch hatch, HatchEditSummary summary)
        {
            List<LoopSnapshot> current = ReadLoopSnapshots(tr, hatch);
            var map = new Dictionary<int, List<ObjectId>>();
            foreach (HatchEditLoop loop in summary.Loops)
            {
                if (loop.Action == "conservado" && loop.SourceIndex.HasValue && loop.SourceIndex.Value < current.Count)
                {
                    map[loop.SourceIndex.Value] = current[loop.SourceIndex.Value].OriginIds.ToList();
                }
            }

            return map;
        }

        private static List<string> CollectNewHandles(Params p)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            void AddRange(IEnumerable<string>? handles)
            {
                if (handles == null)
                {
                    return;
                }

                foreach (string h in handles)
                {
                    string u = h.ToUpperInvariant();
                    if (seen.Add(u))
                    {
                        result.Add(u);
                    }
                }
            }

            AddRange(p.ContourHandles);
            AddRange(p.ContourHoleHandles);
            if (p.Replacements != null)
            {
                AddRange(p.Replacements.Select(r => r.NewHandle));
            }

            if (p.Additions != null)
            {
                AddRange(p.Additions.Select(a => a.Handle));
            }

            return result;
        }

        private static Dictionary<string, ObjectId> ValidateNewBoundaryHandles(
            Database db, Transaction tr, Hatch hatch, IReadOnlyList<string> handles)
        {
            var resolved = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            string hatchSpace = SpaceResolver.OwnerName(hatch, tr) ?? "";
            for (int i = 0; i < handles.Count; i++)
            {
                string h = handles[i];
                Entity e = AcadUtil.TryGetEntityByHandle(db, h, tr) ?? throw ToolException.EntityNotFound(h);
                if (e.ObjectId == hatch.ObjectId)
                {
                    throw ToolException.InvalidParams("el propio HATCH (" + h + ") no puede usarse como su propio contorno");
                }

                if (e.OwnerId != hatch.OwnerId)
                {
                    throw ToolException.InvalidParams(
                        "el contorno '" + h + "' no pertenece al mismo espacio que el HATCH ('" + hatchSpace + "')",
                        new Dictionary<string, object?> { ["handle"] = h, ["espacio"] = hatchSpace });
                }

                if (!HatchHandler.IsClosedContour(e))
                {
                    throw ToolException.InvalidParams(
                        "el contorno '" + h + "' no es un contorno cerrado válido (" + AcadUtil.DxfName(e) + ")",
                        new Dictionary<string, object?> { ["handle"] = h });
                }

                HatchHandler.RequireBoundaryLayer(e, i, h, tr);
                resolved[h] = e.ObjectId;
            }

            return resolved;
        }

        private static Hatch RequireHatch(Entity e, string handle)
        {
            if (e is Hatch h)
            {
                return h;
            }

            string tipo = AcadUtil.DxfName(e);
            throw ToolException.InvalidParams(
                "handle: el tipo " + tipo + " no es un HATCH",
                new Dictionary<string, object?> { ["handle"] = handle, ["tipo"] = tipo });
        }

        private static List<LoopSnapshot> ReadLoopSnapshots(Transaction tr, Hatch h)
        {
            int n = h.NumberOfLoops;
            var list = new List<LoopSnapshot>(n);
            bool assoc = h.Associative;
            for (int i = 0; i < n; i++)
            {
                HatchLoop loop = h.GetLoopAt(i);
                bool isExt = (loop.LoopType & HatchLoopTypes.External) != 0;
                var handles = new List<string>();
                var ids = new List<ObjectId>();
                bool broken = false;

                if (assoc)
                {
                    try
                    {
                        ObjectIdCollection assocIds = h.GetAssociatedObjectIdsAt(i);
                        if (assocIds == null || assocIds.Count == 0)
                        {
                            broken = true;
                        }
                        else
                        {
                            foreach (ObjectId aid in assocIds)
                            {
                                if (aid.IsNull || aid.IsErased || tr.GetObject(aid, OpenMode.ForRead, false) == null)
                                {
                                    broken = true;
                                }
                                else
                                {
                                    handles.Add(AcadUtil.HandleToString(aid.Handle));
                                    ids.Add(aid);
                                }
                            }
                        }
                    }
                    catch (Exception)
                    {
                        broken = true;
                    }
                }

                list.Add(new LoopSnapshot(i, isExt, handles, ids, broken));
            }

            return list;
        }

        private static Dictionary<string, object?> BuildHatchSnapshot(Hatch h, IReadOnlyList<LoopSnapshot> loops) =>
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["area"] = PrimitiveSupport.TryNumber(() => h.Area),
                ["n_bucles"] = loops.Count,
                ["asociativo"] = h.Associative,
                ["asociatividad_rota"] = loops.Any(l => l.AssocBroken),
                ["estilo_islas"] = h.HatchStyle.ToString(),
                ["bbox"] = PrimitiveSupport.Box2D(h),
                ["bucles"] = loops.Select(l => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["indice"] = l.Index,
                    ["tipo"] = l.IsExternal ? TipoExterior : TipoHueco,
                    ["handles_origen"] = l.OriginHandles,
                    ["asociatividad_rota"] = l.AssocBroken,
                }).ToList(),
            };

        private static Dictionary<string, object?> BuildProposedSnapshot(HatchEditSummary summary, HatchStyle targetStyle) =>
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["n_bucles"] = summary.Loops.Count,
                ["asociativo"] = summary.TargetAssociative,
                ["asociatividad_rota"] = summary.HasRemainingBrokenAssoc,
                ["estilo_islas"] = targetStyle.ToString(),
                ["reconstruccion_asociativa_completa"] = summary.CanFullAssociativeRebuild,
                ["bucles"] = summary.Loops.Select((l, idx) => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["indice"] = idx,
                    ["indice_anterior"] = l.SourceIndex,
                    ["tipo"] = l.IsExternal ? TipoExterior : TipoHueco,
                    ["handles_origen"] = l.NewHandles ?? Array.Empty<string>(),
                    ["asociatividad_rota"] = l.AssocBroken,
                    ["accion"] = l.Action,
                }).ToList(),
            };

        private static Dictionary<string, object?> BuildChanges(HatchEditSummary summary, HatchStyle targetStyle) =>
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["reemplazados"] = summary.ReplacedIndices,
                ["anadidos"] = summary.AddedCount,
                ["quitados"] = summary.RemovedIndices,
                ["reasociado"] = summary.TargetAssociative,
                ["estilo_islas"] = targetStyle.ToString(),
            };

        private static Dictionary<string, object?> BuildResponse(
            int pid,
            CleanWrite.Mode mode,
            int ins,
            List<string> warnings,
            string handle,
            string capa,
            string espacio,
            int nUsuario,
            Dictionary<string, object?> antes,
            Dictionary<string, object?> despues,
            Dictionary<string, object?> cambios)
        {
            Dictionary<string, object?> r = CleanWrite.Response(pid, mode, ins, warnings);
            r["handle"] = handle;
            r["capa"] = capa;
            r["espacio"] = espacio;
            r["n_usuario"] = nUsuario;
            r["orden_conservado"] = true;
            r["antes"] = antes;
            r["despues"] = despues;
            r["cambios"] = cambios;
            return r;
        }
    }
}
