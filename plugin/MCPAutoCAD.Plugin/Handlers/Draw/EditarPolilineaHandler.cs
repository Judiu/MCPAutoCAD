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
using MCPAutoCAD.Plugin.Handlers.Clean;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// editar_polilinea (0.10.9, fallo 66b). Hilo principal; requiere documento; ESCRITURA (un CTRL+Z).
    /// Modifica vértices (y opcionalmente cerrada, bulges, ancho) de una LWPOLYLINE existente CONSERVANDO su handle/ObjectId
    /// y reevaluando cualquier HATCH asociativo que la use como contorno o hueco. Sin confirmar: true solo previsualiza.
    /// </summary>
    internal sealed class EditarPolilineaHandler : IToolHandler
    {
        private static readonly string[] Allowed =
        {
            "handle", "vertices", "cerrada", "bulges", "ancho", "forzar", "confirmar", "preview", "aceptar_sin_unidades",
        };

        public string Name => "editar_polilinea";

        public string Description =>
            "EDITA en el dibujo los vértices de una polilínea 2D (LWPOLYLINE) existente por handle CONSERVANDO su handle e " +
            "identidad, y reevalúa automáticamente cualquier sombreado (HATCH) asociativo que la tenga como contorno o hueco. " +
            "Sin confirmar: true solo PREVISUALIZA. Rechaza otros tipos, entidades dentro de bloques y capas bloqueadas o de xref.";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handle"": " + ParamReader.SchemaHandle + @",
    ""vertices"": { ""type"": ""array"", ""minItems"": 2, ""maxItems"": 1000, ""items"": " + PrimitiveSupport.PointSchema + @", ""description"": ""Nuevos vértices [x, y] en WCS (la z se ignora)."" },
    ""cerrada"": { ""type"": ""boolean"", ""description"": ""Opcional: true/false para cambiar si es cerrada (por defecto conserva el estado actual)."" },
    ""bulges"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""Bulge de cada tramo (misma longitud que vertices; por defecto todos 0)."" },
    ""ancho"": { ""type"": ""number"", ""minimum"": 0, ""description"": ""Nuevo ancho constante (opcional; por defecto conserva el actual)."" },
    ""forzar"": " + DrawWrite.SchemaForzar + @",
    ""confirmar"": " + CleanWrite.SchemaConfirmar + @",
    ""preview"": " + CleanWrite.SchemaPreview + @",
    ""aceptar_sin_unidades"": " + DrawWrite.SchemaAceptarSinUnidades + @"
  },
  ""required"": [""handle"", ""vertices""],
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
    ""antes"": { ""type"": ""object"" },
    ""despues"": { ""type"": ""object"" },
    ""hatches_actualizados"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } }
  },
  ""required"": [""pid"", ""preview"", ""escrito"", ""insunits"", ""unidades"", ""advertencias"", ""handle"", ""capa"", ""espacio"", ""n_usuario"", ""antes"", ""despues"", ""hatches_actualizados""]
}");

        private sealed class Params
        {
            public Params(
                string handle, List<(double x, double y)> vertices, bool? cerrada, List<double>? bulges,
                double? ancho, bool forzar, bool aceptarSinUnidades, bool zIgnored, CleanWrite.Common common)
            {
                Handle = handle;
                Vertices = vertices;
                Cerrada = cerrada;
                Bulges = bulges;
                Ancho = ancho;
                Forzar = forzar;
                AceptarSinUnidades = aceptarSinUnidades;
                ZIgnored = zIgnored;
                Common = common;
            }

            public string Handle { get; }
            public List<(double x, double y)> Vertices { get; }
            public bool? Cerrada { get; }
            public List<double>? Bulges { get; }
            public double? Ancho { get; }
            public bool Forzar { get; }
            public bool AceptarSinUnidades { get; }
            public bool ZIgnored { get; }
            public CleanWrite.Common Common { get; }
        }

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static Params Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            string handle = ParamReader.OptionalHandle(p, "handle")?.ToUpperInvariant()
                ?? throw ToolException.InvalidParams("handle: obligatorio");
            List<Point3> points = ParamReader.RequiredPoints(p, "vertices", 2, 1000);
            var vertices = new List<(double x, double y)>(points.Count);
            bool zIgnored = false;
            foreach (Point3 pt in points)
            {
                vertices.Add((pt.X, pt.Y));
                zIgnored |= pt.Z != 0;
            }

            bool? cerrada = ParamReader.OptionalBool(p, "cerrada");
            List<double>? bulges = PrimitiveSupport.OptionalNumberArray(p, "bulges");
            double? ancho = PrimitiveSupport.OptionalNonNegative(p, "ancho");
            bool forzar = ParamReader.OptionalBool(p, "forzar") ?? false;
            bool aceptar = ParamReader.OptionalBool(p, "aceptar_sin_unidades") ?? false;
            CleanWrite.Common common = CleanWrite.ReadCommon(p);
            return new Params(handle, vertices, cerrada, bulges, ancho, forzar, aceptar, zIgnored, common);
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            Params p = Parse(parameters);
            CleanWrite.Mode mode = CleanWrite.ResolveMode(p.Common.Confirmar, p.Common.Preview);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = DrawWrite.CheckUnits(db, p.AceptarSinUnidades, warnings);
            if (p.ZIgnored)
            {
                warnings.Add(PolylineValidator.ZIgnoredWarning);
            }

            string espacio;
            Dictionary<string, object?> antes;
            Dictionary<string, object?> propuesto;
            List<string> linkedHatches;
            string capa;
            int nUsuario;

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(db, tr, new List<string> { p.Handle }, true, warnings);
                Polyline pl = RequireLwPolyline(res.Items[0].Entity, p.Handle);
                bool effectiveClosed = p.Cerrada ?? pl.Closed;
                IReadOnlyList<string> errors = PolylineValidator.ValidateDetailed(p.Vertices, effectiveClosed, p.Bulges);
                if (errors.Count > 0)
                {
                    throw ToolException.InvalidParams(errors[0]);
                }

                espacio = res.Espacio;
                capa = pl.Layer;
                nUsuario = res.NUsuario;
                antes = Snapshot(pl);
                propuesto = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["n_vertices"] = p.Vertices.Count,
                    ["cerrada"] = effectiveClosed,
                    ["ancho"] = p.Ancho ?? AcadUtil.NumberOrNull(pl.ConstantWidth),
                    ["bbox"] = PrimitiveSupport.BoxOf(p.Vertices).ToArray2D(),
                };
                linkedHatches = FindAssociatedHatchHandles(tr, pl.OwnerId, pl.ObjectId);
                tr.Commit();
            }

            PlacementCheck.Run(db, espacio, new[] { PrimitiveSupport.BoxOf(p.Vertices) }, p.Forzar, "vertices", warnings);

            if (mode == CleanWrite.Mode.Preview)
            {
                if (nUsuario > 0)
                {
                    warnings.Add("editar_polilinea: entidad fuera de capas MCP-*; pase confirmar: true para aplicar.");
                }

                if (linkedHatches.Count > 0)
                {
                    warnings.Add("Se reevaluarán " + linkedHatches.Count + " sombreado(s) asociativo(s): " + string.Join(", ", linkedHatches) + ".");
                }

                return BuildResponse(ctx.Pid, mode, ins, warnings, p.Handle, capa, espacio, nUsuario, antes, propuesto, linkedHatches);
            }

            int pid = ctx.Pid;
            return UndoGroup.Run(doc, d => Write(d, p, pid, ins, warnings));
        }

        private static object Write(Document doc, Params p, int pid, int ins, List<string> warnings)
        {
            Database db = doc.Database;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                HandleGuard.Resolved res = HandleGuard.Resolve(db, tr, new List<string> { p.Handle }, true, new List<string>());
                Polyline pl = RequireLwPolyline(res.Items[0].Entity, p.Handle);
                bool effectiveClosed = p.Cerrada ?? pl.Closed;
                IReadOnlyList<string> errors = PolylineValidator.ValidateDetailed(p.Vertices, effectiveClosed, p.Bulges);
                if (errors.Count > 0)
                {
                    throw ToolException.InvalidParams(errors[0]);
                }

                Dictionary<string, object?> antes = Snapshot(pl);
                pl.UpgradeOpen();
                int oldCount = pl.NumberOfVertices;
                int newCount = p.Vertices.Count;
                int common = Math.Min(oldCount, newCount);
                for (int i = 0; i < common; i++)
                {
                    double bulge = p.Bulges == null ? 0.0 : p.Bulges[i];
                    pl.SetPointAt(i, new Point2d(p.Vertices[i].x, p.Vertices[i].y));
                    pl.SetBulgeAt(i, bulge);
                }

                for (int i = common; i < newCount; i++)
                {
                    double bulge = p.Bulges == null ? 0.0 : p.Bulges[i];
                    pl.AddVertexAt(i, new Point2d(p.Vertices[i].x, p.Vertices[i].y), bulge, 0, 0);
                }

                for (int i = oldCount - 1; i >= newCount; i--)
                {
                    pl.RemoveVertexAt(i);
                }

                pl.Closed = effectiveClosed;
                if (p.Ancho.HasValue)
                {
                    pl.ConstantWidth = p.Ancho.Value;
                }

                List<string> updatedHatches = EvaluateAssociatedHatches(tr, pl.OwnerId, pl.ObjectId, warnings);
                if (updatedHatches.Count > 0)
                {
                    db.TransactionManager.QueueForGraphicsFlush();
                }

                Dictionary<string, object?> despues = Snapshot(pl);
                string capa = pl.Layer;
                tr.Commit();
                if (updatedHatches.Count > 0)
                {
                    HatchHandler.TryUpdateScreen(doc);
                }

                return BuildResponse(pid, CleanWrite.Mode.Write, ins, warnings, p.Handle, capa, res.Espacio, res.NUsuario, antes, despues, updatedHatches);
            }
        }

        private static Polyline RequireLwPolyline(Entity e, string handle)
        {
            if (e is Polyline pl)
            {
                return pl;
            }

            string tipo = AcadUtil.DxfName(e);
            throw ToolException.InvalidParams(
                "handle: el tipo " + tipo + " no es una polilínea 2D (LWPOLYLINE)",
                new Dictionary<string, object?> { ["handle"] = handle, ["tipo"] = tipo });
        }

        private static Dictionary<string, object?> Snapshot(Polyline pl) => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["n_vertices"] = pl.NumberOfVertices,
            ["cerrada"] = pl.Closed,
            ["longitud"] = PrimitiveSupport.TryNumber(() => pl.Length),
            ["area"] = pl.Closed ? PrimitiveSupport.TryNumber(() => pl.Area) : null,
            ["ancho"] = AcadUtil.NumberOrNull(pl.ConstantWidth),
            ["bbox"] = PrimitiveSupport.Box2D(pl),
        };

        private static List<string> FindAssociatedHatchHandles(Transaction tr, ObjectId ownerId, ObjectId targetPolyId)
        {
            var result = new List<string>();
            if (ownerId.IsNull || ownerId.IsErased || tr.GetObject(ownerId, OpenMode.ForRead, false) is not BlockTableRecord btr)
            {
                return result;
            }

            Autodesk.AutoCAD.Runtime.RXClass hatchClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Hatch));
            foreach (ObjectId id in btr)
            {
                if (id.IsNull || id.IsErased || !id.ObjectClass.IsDerivedFrom(hatchClass))
                {
                    continue;
                }

                if (tr.GetObject(id, OpenMode.ForRead, false) is not Hatch h || !h.Associative)
                {
                    continue;
                }

                ObjectIdCollection assoc = h.GetAssociatedObjectIds();
                if (assoc != null && assoc.Contains(targetPolyId))
                {
                    result.Add(AcadUtil.HandleToString(h.Handle));
                }
            }

            return result;
        }

        private static List<string> EvaluateAssociatedHatches(Transaction tr, ObjectId ownerId, ObjectId targetPolyId, List<string> warnings)
        {
            var updated = new List<string>();
            if (ownerId.IsNull || ownerId.IsErased || tr.GetObject(ownerId, OpenMode.ForRead, false) is not BlockTableRecord btr)
            {
                return updated;
            }

            Autodesk.AutoCAD.Runtime.RXClass hatchClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Hatch));
            foreach (ObjectId id in btr)
            {
                if (id.IsNull || id.IsErased || !id.ObjectClass.IsDerivedFrom(hatchClass))
                {
                    continue;
                }

                if (tr.GetObject(id, OpenMode.ForRead, false) is not Hatch h || !h.Associative)
                {
                    continue;
                }

                ObjectIdCollection assoc = h.GetAssociatedObjectIds();
                if (assoc == null || !assoc.Contains(targetPolyId))
                {
                    continue;
                }

                string hatchHandle = AcadUtil.HandleToString(h.Handle);
                if (BorrarPorFiltroHandler.CapaProtegida(tr, h.LayerId))
                {
                    warnings.Add("El HATCH asociativo " + hatchHandle + " está en una capa bloqueada o de xref y no se pudo reevaluar.");
                    continue;
                }

                try
                {
                    h.UpgradeOpen();
                    h.EvaluateHatch(true);
                    h.RecordGraphicsModified(true);
                    updated.Add(hatchHandle);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                {
                    warnings.Add("No se pudo reevaluar el HATCH " + hatchHandle + ": " + ex.Message);
                }
            }

            return updated;
        }

        private static Dictionary<string, object?> BuildResponse(
            int pid, CleanWrite.Mode mode, int ins, List<string> warnings, string handle, string capa, string espacio,
            int nUsuario, Dictionary<string, object?> antes, Dictionary<string, object?> despues, List<string> hatches)
        {
            Dictionary<string, object?> d = CleanWrite.Response(pid, mode, ins, warnings);
            d["handle"] = handle;
            d["capa"] = capa;
            d["espacio"] = espacio;
            d["n_usuario"] = nUsuario;
            d["antes"] = antes;
            d["despues"] = despues;
            d["hatches_actualizados"] = hatches;
            return d;
        }
    }
}
