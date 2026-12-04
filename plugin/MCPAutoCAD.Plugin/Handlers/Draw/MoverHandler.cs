using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using MCPAutoCAD.GeometryCore;
using MCPAutoCAD.GeometryCore.Audit;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// mover (protocol.md §5D.8, ampliado en 0.10.9 fallo 65c). Hilo principal; requiere documento; ESCRITURA (un CTRL+Z).
    /// Acepta forma simple (handles + desplazamiento) o lote (movimientos: 1–100 pares {handles, desplazamiento}, máx. 500
    /// handles en total) en una sola transacción. Desplazamiento todo cero → INVALID_PARAMS.
    /// </summary>
    internal sealed class MoverHandler : IToolHandler
    {
        private const int MaxGroups = 100;
        private static readonly string[] Allowed =
        {
            "handles", "desplazamiento", "movimientos", "confirmar", "forzar", "aceptar_sin_unidades",
        };
        private static readonly string[] GroupAllowed = { "handles", "desplazamiento" };

        public string Name => "mover";

        public string Description =>
            "Mueve entidades existentes (por handle) un desplazamiento [dx, dy(, dz)], o un lote de grupos distintos con " +
            "'movimientos: [{handles, desplazamiento}, ...]' (1–100 grupos, máx. 500 handles totales) en un solo paso de deshacer; " +
            "todo o nada. Si alguna entidad no está en una capa MCP-* exige confirmar: true; rechaza atributos, entidades de bloques, " +
            "viewports de papel, capas bloqueadas o de xref y destinos fuera de la extensión del espacio (salvo forzar: true).";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handles"": " + ModifySupport.SchemaHandles + @",
    ""desplazamiento"": " + ModifySupport.SchemaDesplazamiento + @",
    ""movimientos"": {
      ""type"": ""array"",
      ""minItems"": 1,
      ""maxItems"": 100,
      ""items"": {
        ""type"": ""object"",
        ""properties"": {
          ""handles"": " + ModifySupport.SchemaHandles + @",
          ""desplazamiento"": " + ModifySupport.SchemaDesplazamiento + @"
        },
        ""required"": [""handles"", ""desplazamiento""],
        ""additionalProperties"": false
      },
      ""description"": ""Modo lote (excluyente con handles y desplazamiento): lista de 1 a 100 traslaciones distintas en un solo paso de deshacer (máx. 500 handles sin repetidos en total).""
    },
    ""confirmar"": " + ModifySupport.SchemaConfirmar + @",
    ""forzar"": " + DrawWrite.SchemaForzar + @",
    ""aceptar_sin_unidades"": " + DrawWrite.SchemaAceptarSinUnidades + @"
  },
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = ModifySupport.BuildOutputSchema(@"
    ""desplazamiento"": { ""type"": ""array"", ""items"": { ""type"": ""number"" } },
    ""n_movimientos"": { ""type"": ""integer"" }");

        private sealed class BatchParams
        {
            public BatchParams(
                List<(List<string> Handles, Point3 Vector)> groups,
                List<string> allHandles,
                bool confirmar,
                bool forzar,
                bool aceptarSinUnidades)
            {
                Groups = groups;
                AllHandles = allHandles;
                Confirmar = confirmar;
                Forzar = forzar;
                AceptarSinUnidades = aceptarSinUnidades;
            }

            public List<(List<string> Handles, Point3 Vector)> Groups { get; }
            public List<string> AllHandles { get; }
            public bool Confirmar { get; }
            public bool Forzar { get; }
            public bool AceptarSinUnidades { get; }
        }

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static (ModifySupport.Common? simpleCommon, Point3? simpleDelta, BatchParams? batch) Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            bool hasBatch = ParamReader.Has(p, "movimientos");
            bool hasSimple = ParamReader.Has(p, "handles") || ParamReader.Has(p, "desplazamiento");
            if (hasBatch && hasSimple)
            {
                throw ToolException.InvalidParams("movimientos: no se puede combinar con handles ni desplazamiento");
            }

            if (!hasBatch && !hasSimple)
            {
                throw ToolException.InvalidParams("indique handles y desplazamiento, o movimientos");
            }

            bool confirmar = ParamReader.OptionalBool(p, "confirmar") ?? false;
            bool forzar = ParamReader.OptionalBool(p, "forzar") ?? false;
            bool aceptar = ParamReader.OptionalBool(p, "aceptar_sin_unidades") ?? false;

            if (!hasBatch)
            {
                ModifySupport.Common common = ModifySupport.ReadCommon(p);
                Point3 d = ModifySupport.ReadDisplacement(p, allowZero: false);
                return (common, d, null);
            }

            JsonElement arr = p.GetProperty("movimientos");
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 1 || arr.GetArrayLength() > MaxGroups)
            {
                throw ToolException.InvalidParams("movimientos: debe ser un array de 1 a " + MaxGroups + " objetos {handles, desplazamiento}");
            }

            var groups = new List<(List<string>, Point3)>(arr.GetArrayLength());
            var allHandles = new List<string>();
            var globalSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int gi = 0;
            foreach (JsonElement el in arr.EnumerateArray())
            {
                string prefix = "movimientos[" + gi.ToString(CultureInfo.InvariantCulture) + "].";
                if (el.ValueKind != JsonValueKind.Object)
                {
                    throw ToolException.InvalidParams(prefix.TrimEnd('.') + ": debe ser un objeto {handles, desplazamiento}");
                }

                ParamReader.RejectUnknown(el, GroupAllowed, prefix);
                List<string> hs;
                Point3 vec;
                try
                {
                    hs = ParamReader.RequiredHandles(el, "handles", 1, PluginInfo.MaxHandlesPerCall);
                    vec = ModifySupport.ReadDisplacement(el, allowZero: false);
                }
                catch (ToolException ex) when (ex.Code == ErrorCodes.InvalidParams)
                {
                    string det = ex.ExtraData.TryGetValue("detalle", out object? d) ? d?.ToString() ?? "" : "";
                    throw ToolException.InvalidParams(prefix + det);
                }

                foreach (string h in hs)
                {
                    if (!globalSeen.Add(h))
                    {
                        throw ToolException.InvalidParams(prefix + "handles: el handle '" + h + "' aparece repetido en otro movimiento");
                    }

                    allHandles.Add(h);
                }

                if (allHandles.Count > PluginInfo.MaxHandlesPerCall)
                {
                    throw ToolException.InvalidParams(
                        "movimientos: máximo " + PluginInfo.MaxHandlesPerCall + " handles en total por llamada");
                }

                groups.Add((hs, vec));
                gi++;
            }

            return (null, null, new BatchParams(groups, allHandles, confirmar, forzar, aceptar));
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            (ModifySupport.Common? c, Point3? d, BatchParams? batch) = Parse(parameters);
            if (batch == null)
            {
                return ModifySupport.Run(
                    ctx,
                    c!,
                    ModifySupport.Operation.Transform,
                    Transform2D.Translate(d!.Value.X, d.Value.Y),
                    Matrix3d.Displacement(ModifySupport.ToVector(d.Value)),
                    r => r["desplazamiento"] = new[] { d.Value.X, d.Value.Y, d.Value.Z });
            }

            return ExecuteBatch(ctx, batch);
        }

        private static object ExecuteBatch(ExecutionContext ctx, BatchParams batch)
        {
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = DrawWrite.CheckUnits(db, batch.AceptarSinUnidades, warnings);

            string espacio;
            var boxes = new List<BBox2>(batch.AllHandles.Count);
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                HandleGuard.Resolved first = HandleGuard.Resolve(db, tr, batch.AllHandles, batch.Confirmar, warnings);
                espacio = first.Espacio;
                int cursor = 0;
                foreach ((List<string> hs, Point3 vec) in batch.Groups)
                {
                    Affine2 tr2 = Transform2D.Translate(vec.X, vec.Y);
                    for (int k = 0; k < hs.Count; k++)
                    {
                        BBox2? b = AcadUtil.TryBBox2(first.Items[cursor++].Entity);
                        if (b.HasValue)
                        {
                            boxes.Add(Transform2D.TransformBox(b.Value, tr2));
                        }
                    }
                }

                tr.Commit();
            }

            if (boxes.Count > 0)
            {
                PlacementCheck.Run(db, espacio, boxes, batch.Forzar, "movimientos", warnings);
            }

            int pid = ctx.Pid;
            return UndoGroup.Run(doc, d => WriteBatch(d, batch, pid, ins, warnings));
        }

        private static object WriteBatch(Document doc, BatchParams batch, int pid, int ins, List<string> warnings)
        {
            Database db = doc.Database;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(db, tr, batch.AllHandles, batch.Confirmar, new List<string>());
                int cursor = 0;
                foreach ((List<string> hs, Point3 vec) in batch.Groups)
                {
                    Matrix3d m = Matrix3d.Displacement(ModifySupport.ToVector(vec));
                    for (int k = 0; k < hs.Count; k++)
                    {
                        Entity ent = res.Items[cursor++].Entity;
                        ent.UpgradeOpen();
                        ent.TransformBy(m);
                    }
                }

                tr.Commit();
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["pid"] = pid,
                    ["handles"] = batch.AllHandles,
                    ["n"] = batch.AllHandles.Count,
                    ["n_usuario"] = res.NUsuario,
                    ["n_movimientos"] = batch.Groups.Count,
                    ["espacio"] = res.Espacio,
                    ["capas"] = res.Capas,
                    ["insunits"] = ins,
                    ["unidades"] = UnitsTable.Name(ins),
                    ["advertencias"] = warnings,
                };
            }
        }
    }
}
