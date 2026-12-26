using System;
using System.Collections.Generic;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;
using MCPAutoCAD.Plugin.Handlers.Clean;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// orden_dibujo (Fallo 72, plugin 0.10.13). Cambia el orden de dibujo (DRAWORDER) de una o varias entidades en el espacio
    /// modelo o en un layout: al_fondo, al_frente, bajo_de o sobre_de. Sin confirmar: true solo previsualiza; con
    /// confirmar: true escribe en un único paso de deshacer.
    /// </summary>
    internal sealed class OrdenDibujoHandler : IToolHandler
    {
        private static readonly string[] Allowed = { "handles", "accion", "referencia", "confirmar", "preview" };

        public string Name => "orden_dibujo";

        public string Description =>
            "CAMBIA el orden de dibujo (DRAWORDER) de entidades existentes (1–500 handles) en el espacio modelo o un layout: " +
            "'al_fondo', 'al_frente', 'bajo_de' o 'sobre_de' (estas dos exigen 'referencia'). Sirve para mandar al fondo una " +
            "imagen OLE/raster que tapa textos o cotas. Sin confirmar: true solo previsualiza; con confirmar: true aplica en un " +
            "solo paso de deshacer.";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handles"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 500, ""items"": " + ParamReader.SchemaHandle + @", ""description"": ""Handles de las entidades a reordenar (1–500, sin repetidos), todas en el mismo espacio."" },
    ""accion"": { ""type"": ""string"", ""enum"": [""al_fondo"", ""al_frente"", ""bajo_de"", ""sobre_de""], ""description"": ""Acción de DRAWORDER a aplicar."" },
    ""referencia"": { ""type"": ""string"", ""pattern"": ""^[0-9A-Fa-f]{1,16}$"", ""description"": ""Handle de referencia en el mismo espacio (obligatorio con bajo_de/sobre_de; no puede estar en handles)."" },
    ""confirmar"": " + CleanWrite.SchemaConfirmar + @",
    ""preview"": " + CleanWrite.SchemaPreview + @"
  },
  ""required"": [""handles"", ""accion""],
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    " + CleanWrite.OutputHeader + @",
    ""handles"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""n"": { ""type"": ""integer"" },
    ""n_usuario"": { ""type"": ""integer"" },
    ""espacio"": { ""type"": ""string"" },
    ""capas"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""accion"": { ""type"": ""string"" },
    ""referencia"": { ""type"": [""string"", ""null""] }
  },
  ""required"": [""pid"", ""preview"", ""escrito"", ""insunits"", ""unidades"", ""advertencias"", ""handles"", ""n"", ""n_usuario"", ""espacio"", ""capas"", ""accion"", ""referencia""]
}");

        private sealed class Params
        {
            public Params(List<string> handles, string accion, string? referencia, CleanWrite.Common common)
            {
                Handles = handles;
                Accion = accion;
                Referencia = referencia;
                Common = common;
            }

            public List<string> Handles { get; }
            public string Accion { get; }
            public string? Referencia { get; }
            public CleanWrite.Common Common { get; }
        }

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static Params Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            List<string> handles = ParamReader.RequiredHandles(p, "handles", 1, PluginInfo.MaxHandlesPerCall);
            string accion = ParamReader.OptionalEnum(p, "accion", DrawOrderRules.Actions)
                ?? throw ToolException.InvalidParams("accion: obligatorio (al_fondo, al_frente, bajo_de o sobre_de)");
            string? referencia = ParamReader.OptionalHandle(p, "referencia")?.ToUpperInvariant();
            string? err = DrawOrderRules.Validate(accion, referencia, handles);
            if (err != null)
            {
                throw ToolException.InvalidParams(err);
            }

            CleanWrite.Common common = CleanWrite.ReadCommon(p);
            return new Params(handles, accion, referencia, common);
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            Params p = Parse(parameters);
            CleanWrite.Mode mode = CleanWrite.ResolveMode(p.Common.Confirmar, p.Common.Preview);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;
            int ins = CleanWrite.ReadUnits(db);
            var warnings = new List<string>(AcadUtil.UnitWarnings(db));

            string espacio;
            int nUsuario;
            List<string> capas;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(
                    db, tr, p.Handles, confirmar: true, warnings, permitirViewportsFlotantes: true);
                ResolveReference(db, tr, p.Referencia, res.OwnerId, res.Espacio);
                espacio = res.Espacio;
                nUsuario = res.NUsuario;
                capas = res.Capas;
                tr.Commit();
            }

            if (mode == CleanWrite.Mode.Preview)
            {
                if (nUsuario > 0)
                {
                    warnings.Add(
                        "confirmar: " + nUsuario + " de las " + p.Handles.Count
                        + " entidades no están en capas MCP-*; pase confirmar: true para aplicar el orden de dibujo.");
                }

                return BuildResponse(ctx.Pid, mode, ins, warnings, p, espacio, nUsuario, capas);
            }

            return UndoGroup.Run(doc, d =>
            {
                Database wdb = d.Database;
                using (Transaction tr = wdb.TransactionManager.StartTransaction())
                {
                    HandleGuard.Resolved res = HandleGuard.Resolve(
                        wdb, tr, p.Handles, confirmar: true, new List<string>(), permitirViewportsFlotantes: true);
                    ObjectId refId = ResolveReference(wdb, tr, p.Referencia, res.OwnerId, res.Espacio);
                    var space = (BlockTableRecord)tr.GetObject(res.OwnerId, OpenMode.ForRead);
                    var dot = (DrawOrderTable)tr.GetObject(space.DrawOrderTableId, OpenMode.ForWrite);
                    var ids = new ObjectIdCollection();
                    foreach (HandleGuard.Item item in res.Items)
                    {
                        ids.Add(item.Id);
                    }

                    switch (p.Accion)
                    {
                        case DrawOrderRules.AlFondo:
                            dot.MoveToBottom(ids);
                            break;
                        case DrawOrderRules.AlFrente:
                            dot.MoveToTop(ids);
                            break;
                        case DrawOrderRules.BajoDe:
                            dot.MoveBelow(ids, refId);
                            break;
                        case DrawOrderRules.SobreDe:
                            dot.MoveAbove(ids, refId);
                            break;
                    }

                    wdb.TransactionManager.QueueForGraphicsFlush();
                    tr.Commit();
                    d.Editor.UpdateScreen();
                    return BuildResponse(ctx.Pid, CleanWrite.Mode.Write, ins, warnings, p, res.Espacio, res.NUsuario, res.Capas);
                }
            });
        }

        private static ObjectId ResolveReference(Database db, Transaction tr, string? referencia, ObjectId ownerId, string espacio)
        {
            if (referencia == null)
            {
                return ObjectId.Null;
            }

            Entity? refEnt = AcadUtil.TryGetEntityByHandle(db, referencia, tr);
            if (refEnt == null)
            {
                throw ToolException.EntityNotFound(referencia);
            }

            if (refEnt.OwnerId != ownerId)
            {
                string refSpace = SpaceResolver.OwnerName(refEnt, tr) ?? "?";
                throw ToolException.InvalidParams(
                    "referencia: la entidad '" + referencia + "' está en '" + refSpace + "' y debe estar en el mismo espacio ('" + espacio + "')",
                    new Dictionary<string, object?> { ["referencia"] = referencia, ["espacio"] = espacio, ["espacio_referencia"] = refSpace });
            }

            return refEnt.ObjectId;
        }

        private static Dictionary<string, object?> BuildResponse(
            int pid, CleanWrite.Mode mode, int ins, List<string> warnings, Params p, string espacio, int nUsuario, List<string> capas)
        {
            Dictionary<string, object?> r = CleanWrite.Response(pid, mode, ins, warnings);
            r["handles"] = p.Handles;
            r["n"] = p.Handles.Count;
            r["n_usuario"] = nUsuario;
            r["espacio"] = espacio;
            r["capas"] = capas;
            r["accion"] = p.Accion;
            r["referencia"] = p.Referencia;
            return r;
        }
    }
}
