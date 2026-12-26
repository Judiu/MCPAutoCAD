using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using MCPAutoCAD.GeometryCore;
using MCPAutoCAD.GeometryCore.Audit;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;
using MCPAutoCAD.Plugin.Handlers.Clean;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// atributo_def (Fallo 82, plugin 0.10.13). Crea definiciones de atributo (ATTDEF) de una o varias líneas en el espacio
    /// modelo, un layout o dentro de una definición de bloque (singular o lote de 1–100 en un CTRL+Z), y edita un ATTDEF
    /// existente por handle (con previsualización antes/después y confirmar: true).
    /// </summary>
    internal sealed class AtributoDefHandler : IToolHandler
    {
        private static readonly string[] Allowed =
        {
            "handle", "atributos",
            "etiqueta", "mensaje", "valor", "posicion", "altura", "rotacion", "estilo", "justificacion",
            "multilinea", "ancho", "invisible", "constante", "verificar", "preestablecido", "posicion_bloqueada",
            "capa", "espacio", "bloque", "color", "color_rgb",
            "forzar", "aceptar_sin_unidades", "confirmar", "preview", "respuesta",
        };

        private static readonly string[] ItemAllowed =
        {
            "etiqueta", "mensaje", "valor", "posicion", "altura", "rotacion", "estilo", "justificacion",
            "multilinea", "ancho", "invisible", "constante", "verificar", "preestablecido", "posicion_bloqueada",
        };

        public string Name => "atributo_def";

        public string Description =>
            "CREA o EDITA definiciones de atributo (ATTDEF). Modo crear: singular (etiqueta, posicion, altura, ...) o lote ('atributos': 1–100) " +
            "en 'espacio' (modelo/layout, defecto el activo) o dentro de un 'bloque' existente, en un solo paso de deshacer. " +
            "Modo editar: indique 'handle' de un ATTDEF existente y los campos a cambiar (sin confirmar: true solo previsualiza antes/después; " +
            "con confirmar: true aplica).";

        public bool RequiresDocument => true;

        public bool IsWrite => true;

        public bool RunsOnPipeThread => false;

        // Sin "default" en parámetros opcionales/exclusivos para evitar inyecciones de clientes MCP (Fallo 68).
        private const string ItemSchema = @"{
        ""type"": ""object"",
        ""properties"": {
          ""etiqueta"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 255, ""description"": ""Tag del atributo (sin espacios)."" },
          ""mensaje"": { ""type"": ""string"", ""maxLength"": 2000, ""description"": ""Prompt/mensaje al insertar (por defecto igual a etiqueta)."" },
          ""valor"": { ""type"": ""string"", ""maxLength"": 2000, ""description"": ""Valor por defecto (por defecto vacío)."" },
          ""posicion"": " + PrimitiveSupport.PointSchema + @",
          ""altura"": { ""type"": ""number"", ""exclusiveMinimum"": 0, ""description"": ""Altura de texto (> 0)."" },
          ""rotacion"": { ""type"": ""number"", ""description"": ""Rotación en grados."" },
          ""estilo"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 255, ""description"": ""Estilo de texto existente."" },
          ""justificacion"": { ""type"": ""string"", ""enum"": [""izquierda"", ""centro"", ""derecha"", ""medio"", ""superior_izquierda"", ""superior_centro"", ""superior_derecha"", ""medio_izquierda"", ""medio_centro"", ""medio_derecha"", ""inferior_izquierda"", ""inferior_centro"", ""inferior_derecha""] },
          ""multilinea"": { ""type"": ""boolean"", ""description"": ""true = atributo multilínea (MTEXT)."" },
          ""ancho"": { ""type"": ""number"", ""minimum"": 0, ""description"": ""Ancho de ajuste para multilínea (0 = sin ajuste)."" },
          ""invisible"": { ""type"": ""boolean"" },
          ""constante"": { ""type"": ""boolean"" },
          ""verificar"": { ""type"": ""boolean"" },
          ""preestablecido"": { ""type"": ""boolean"" },
          ""posicion_bloqueada"": { ""type"": ""boolean"" }
        },
        ""required"": [""etiqueta"", ""posicion"", ""altura""],
        ""additionalProperties"": false
      }";

        public JsonElement InputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""handle"": { ""type"": ""string"", ""pattern"": ""^[0-9A-Fa-f]{1,16}$"", ""description"": ""Modo editar: handle del ATTDEF existente (en modelo, layout o definición de bloque). Excluyente con 'atributos'."" },
    ""atributos"": { ""type"": ""array"", ""minItems"": 1, ""maxItems"": 100, ""items"": " + ItemSchema + @", ""description"": ""Modo crear en lote: 1 a 100 ATTDEF en un solo paso de deshacer."" },
    ""etiqueta"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 255, ""description"": ""Tag del atributo (sin espacios)."" },
    ""mensaje"": { ""type"": ""string"", ""maxLength"": 2000, ""description"": ""Prompt/mensaje del atributo."" },
    ""valor"": { ""type"": ""string"", ""maxLength"": 2000, ""description"": ""Valor por defecto del atributo."" },
    ""posicion"": " + PrimitiveSupport.PointSchema + @",
    ""altura"": { ""type"": ""number"", ""exclusiveMinimum"": 0, ""description"": ""Altura de texto (> 0)."" },
    ""rotacion"": { ""type"": ""number"", ""description"": ""Rotación en grados."" },
    ""estilo"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 255, ""description"": ""Estilo de texto existente."" },
    ""justificacion"": { ""type"": ""string"", ""enum"": [""izquierda"", ""centro"", ""derecha"", ""medio"", ""superior_izquierda"", ""superior_centro"", ""superior_derecha"", ""medio_izquierda"", ""medio_centro"", ""medio_derecha"", ""inferior_izquierda"", ""inferior_centro"", ""inferior_derecha""] },
    ""multilinea"": { ""type"": ""boolean"", ""description"": ""true = atributo multilínea (MTEXT)."" },
    ""ancho"": { ""type"": ""number"", ""minimum"": 0, ""description"": ""Ancho de ajuste para multilínea (0 = sin ajuste)."" },
    ""invisible"": { ""type"": ""boolean"" },
    ""constante"": { ""type"": ""boolean"" },
    ""verificar"": { ""type"": ""boolean"" },
    ""preestablecido"": { ""type"": ""boolean"" },
    ""posicion_bloqueada"": { ""type"": ""boolean"" },
    ""capa"": " + DrawWrite.SchemaCapa + @",
    ""espacio"": " + DrawWrite.SchemaEspacio + @",
    ""bloque"": { ""type"": ""string"", ""minLength"": 1, ""maxLength"": 255, ""description"": ""Solo al crear: nombre de una definición de bloque existente donde insertar los ATTDEF (excluyente con espacio)."" },
    ""color"": " + EntityColor.SchemaColor + @",
    ""color_rgb"": " + EntityColor.SchemaColorRgb + @",
    ""forzar"": " + DrawWrite.SchemaForzar + @",
    ""aceptar_sin_unidades"": " + DrawWrite.SchemaAceptarSinUnidades + @",
    ""confirmar"": " + CleanWrite.SchemaConfirmar + @",
    ""preview"": " + CleanWrite.SchemaPreview + @",
    ""respuesta"": " + PrimitiveSupport.SchemaRespuesta + @"
  },
  ""additionalProperties"": false
}");

        public JsonElement? OutputSchema { get; } = Schema.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""pid"": { ""type"": ""integer"" },
    ""modo"": { ""type"": ""string"", ""enum"": [""crear"", ""editar""] },
    ""preview"": { ""type"": ""boolean"" },
    ""escrito"": { ""type"": ""boolean"" },
    ""handles"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""n"": { ""type"": ""integer"" },
    ""capa"": { ""type"": [""string"", ""null""] },
    ""capa_creada"": { ""type"": ""boolean"" },
    ""espacio"": { ""type"": ""string"" },
    ""entidades"": { ""type"": ""array"", ""items"": { ""type"": ""object"" } },
    ""antes"": { ""type"": ""object"" },
    ""despues"": { ""type"": ""object"" },
    ""insunits"": { ""type"": ""integer"" },
    ""unidades"": { ""type"": ""string"" },
    ""advertencias"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } }
  },
  ""required"": [""pid"", ""modo"", ""escrito"", ""insunits"", ""unidades"", ""advertencias""]
}");

        private sealed class CreateItem
        {
            public string Etiqueta = "";
            public string Mensaje = "";
            public string Valor = "";
            public Point3 Posicion;
            public double Altura;
            public double Rotacion;
            public string? Estilo;
            public string Justificacion = "izquierda";
            public bool Multilinea;
            public double Ancho;
            public bool Invisible;
            public bool Constante;
            public bool Verificar;
            public bool Preestablecido;
            public bool PosicionBloqueada;
        }

        private sealed class EditPatch
        {
            public string Handle = "";
            public string? Etiqueta;
            public string? Mensaje;
            public string? Valor;
            public Point3? Posicion;
            public double? Altura;
            public double? Rotacion;
            public string? Estilo;
            public string? Justificacion;
            public bool? Multilinea;
            public double? Ancho;
            public bool? Invisible;
            public bool? Constante;
            public bool? Verificar;
            public bool? Preestablecido;
            public bool? PosicionBloqueada;
            public string? Capa;
            public ColorSpec? Color;
            public CleanWrite.Common Common = new CleanWrite.Common(false, null);

            public bool Any =>
                Etiqueta != null || Mensaje != null || Valor != null || Posicion.HasValue || Altura.HasValue
                || Rotacion.HasValue || Estilo != null || Justificacion != null || Multilinea.HasValue || Ancho.HasValue
                || Invisible.HasValue || Constante.HasValue || Verificar.HasValue || Preestablecido.HasValue
                || PosicionBloqueada.HasValue || Capa != null || Color.HasValue;
        }

        private sealed class Params
        {
            public EditPatch? Edit;
            public List<CreateItem>? CreateItems;
            public DrawWrite.Common? Common;
            public string? Bloque;
            public ColorSpec? Color;
            public string Respuesta = PrimitiveSupport.RespuestaCompleta;
        }

        public void ValidateParams(JsonElement parameters) => Parse(parameters);

        private static Params Parse(JsonElement p)
        {
            ParamReader.RequireObject(p, Allowed);
            bool hasHandle = ParamReader.Has(p, "handle");
            bool hasBatch = ParamReader.Has(p, "atributos");
            bool hasSingleCreate = ParamReader.Has(p, "etiqueta") || ParamReader.Has(p, "posicion") || ParamReader.Has(p, "altura");
            bool hasEspacio = ParamReader.Has(p, "espacio");
            bool hasBloque = ParamReader.Has(p, "bloque");

            string? modeErr = AttributeDefRules.ValidateMode(hasHandle, hasBatch, hasHandle ? false : hasSingleCreate, hasEspacio, hasBloque);
            if (modeErr != null)
            {
                throw ToolException.InvalidParams(modeErr);
            }

            if (hasHandle)
            {
                var patch = new EditPatch
                {
                    Handle = ParamReader.OptionalHandle(p, "handle")!.ToUpperInvariant(),
                    Etiqueta = ParamReader.OptionalString(p, "etiqueta", 1, 255),
                    Mensaje = OptionalRawString(p, "mensaje", 2000),
                    Valor = OptionalRawString(p, "valor", 2000),
                    Posicion = ParamReader.OptionalPoint(p, "posicion"),
                    Altura = ParamReader.OptionalNumber(p, "altura", 0, double.PositiveInfinity, exclusiveMin: true),
                    Rotacion = PrimitiveSupport.OptionalFinite(p, "rotacion"),
                    Estilo = ParamReader.OptionalString(p, "estilo", 1, 255),
                    Justificacion = ParamReader.OptionalEnum(p, "justificacion", AttributeDefRules.Justifications),
                    Multilinea = ParamReader.OptionalBool(p, "multilinea"),
                    Ancho = ParamReader.OptionalNumber(p, "ancho", 0, double.PositiveInfinity),
                    Invisible = ParamReader.OptionalBool(p, "invisible"),
                    Constante = ParamReader.OptionalBool(p, "constante"),
                    Verificar = ParamReader.OptionalBool(p, "verificar"),
                    Preestablecido = ParamReader.OptionalBool(p, "preestablecido"),
                    PosicionBloqueada = ParamReader.OptionalBool(p, "posicion_bloqueada"),
                    Capa = ParamReader.OptionalString(p, "capa", 1, 255),
                    Color = EntityColor.Read(p),
                    Common = CleanWrite.ReadCommon(p),
                };
                if (patch.Etiqueta != null)
                {
                    string? tagErr = AttributeDefRules.ValidateTag(patch.Etiqueta);
                    if (tagErr != null)
                    {
                        throw ToolException.InvalidParams(tagErr);
                    }

                    patch.Etiqueta = patch.Etiqueta.Trim();
                }

                if (patch.Rotacion.HasValue)
                {
                    patch.Rotacion = Angles.Normalize360(patch.Rotacion.Value);
                }

                if (!patch.Any)
                {
                    throw ToolException.InvalidParams("atributo_def: indique al menos una propiedad a editar");
                }

                if (patch.Capa != null)
                {
                    DrawLayerFactory.Plan(patch.Capa, null);
                }

                return new Params { Edit = patch };
            }

            var items = new List<CreateItem>();
            if (hasBatch)
            {
                JsonElement arr = p.GetProperty("atributos");
                if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 1 || arr.GetArrayLength() > AttributeDefRules.MaxBatch)
                {
                    throw ToolException.InvalidParams("atributos: debe ser un array de 1 a 100 elementos");
                }

                int idx = 0;
                foreach (JsonElement el in arr.EnumerateArray())
                {
                    string prefix = string.Format(CultureInfo.InvariantCulture, "atributos[{0}].", idx);
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        throw ToolException.InvalidParams(prefix.TrimEnd('.') + ": debe ser un objeto");
                    }

                    ParamReader.RejectUnknown(el, ItemAllowed, prefix);
                    items.Add(ParseCreateItem(el, prefix));
                    idx++;
                }
            }
            else
            {
                items.Add(ParseCreateItem(p, ""));
            }

            string? bloque = ParamReader.OptionalString(p, "bloque", 1, 255);
            DrawWrite.Common common = DrawWrite.ReadCommon(p, null);
            ColorSpec? color = EntityColor.Read(p);
            string respuesta = PrimitiveSupport.ReadRespuesta(p);

            return new Params
            {
                CreateItems = items,
                Common = common,
                Bloque = bloque,
                Color = color,
                Respuesta = respuesta,
            };
        }

        private static CreateItem ParseCreateItem(JsonElement el, string prefix)
        {
            string etiqueta;
            Point3 posicion;
            double altura;
            string? mensaje;
            string? valor;
            double? rotacion;
            string? estilo;
            string? justificacion;
            bool? multilinea;
            double? ancho;
            bool? invisible;
            bool? constante;
            bool? verificar;
            bool? preestablecido;
            bool? posBloq;
            try
            {
                etiqueta = ParamReader.RequiredText(el, "etiqueta", 1, 255);
                posicion = ParamReader.RequiredPoint(el, "posicion");
                altura = ParamReader.RequiredNumber(el, "altura", 0, double.PositiveInfinity, exclusiveMin: true);
                mensaje = OptionalRawString(el, "mensaje", 2000);
                valor = OptionalRawString(el, "valor", 2000);
                rotacion = PrimitiveSupport.OptionalFinite(el, "rotacion");
                estilo = ParamReader.OptionalString(el, "estilo", 1, 255);
                justificacion = ParamReader.OptionalEnum(el, "justificacion", AttributeDefRules.Justifications);
                multilinea = ParamReader.OptionalBool(el, "multilinea");
                ancho = ParamReader.OptionalNumber(el, "ancho", 0, double.PositiveInfinity);
                invisible = ParamReader.OptionalBool(el, "invisible");
                constante = ParamReader.OptionalBool(el, "constante");
                verificar = ParamReader.OptionalBool(el, "verificar");
                preestablecido = ParamReader.OptionalBool(el, "preestablecido");
                posBloq = ParamReader.OptionalBool(el, "posicion_bloqueada");
            }
            catch (ToolException ex) when (prefix.Length > 0 && ex.Code == ErrorCodes.InvalidParams)
            {
                string det = ex.ExtraData.TryGetValue("detalle", out object? d) ? d?.ToString() ?? "" : ex.Message;
                throw ToolException.InvalidParams(prefix + det);
            }

            string? tagErr = AttributeDefRules.ValidateTag(etiqueta);
            if (tagErr != null)
            {
                throw ToolException.InvalidParams(prefix + tagErr);
            }

            string trimmedTag = etiqueta.Trim();
            return new CreateItem
            {
                Etiqueta = trimmedTag,
                Mensaje = mensaje ?? trimmedTag,
                Valor = valor ?? "",
                Posicion = posicion,
                Altura = altura,
                Rotacion = Angles.Normalize360(rotacion ?? 0.0),
                Estilo = estilo,
                Justificacion = justificacion ?? "izquierda",
                Multilinea = multilinea ?? false,
                Ancho = ancho ?? 0.0,
                Invisible = invisible ?? false,
                Constante = constante ?? false,
                Verificar = verificar ?? false,
                Preestablecido = preestablecido ?? false,
                PosicionBloqueada = posBloq ?? false,
            };
        }

        private static string? OptionalRawString(JsonElement obj, string name, int maxLen)
        {
            if (!obj.TryGetProperty(name, out JsonElement el))
            {
                return null;
            }

            if (el.ValueKind != JsonValueKind.String)
            {
                throw ToolException.InvalidParams(name + ": debe ser un texto");
            }

            string s = el.GetString() ?? "";
            if (s.Length > maxLen)
            {
                throw ToolException.InvalidParams(name + ": longitud máxima " + maxLen.ToString(CultureInfo.InvariantCulture));
            }

            return s;
        }

        public object Execute(JsonElement parameters, ExecutionContext ctx)
        {
            Params p = Parse(parameters);
            Document doc = ctx.RequireDocument();
            Database db = doc.Database;

            if (p.Edit != null)
            {
                return ExecuteEdit(doc, db, p.Edit, ctx.Pid);
            }

            return ExecuteCreate(doc, db, p, ctx.Pid);
        }

        private static object ExecuteCreate(Document doc, Database db, Params p, int pid)
        {
            List<CreateItem> items = p.CreateItems!;
            DrawWrite.Common common = p.Common!;
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = DrawWrite.CheckUnits(db, common.AceptarSinUnidades, warnings);

            // Validar estilos antes del UndoGroup.
            var checkedStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CreateItem item in items)
            {
                if (item.Estilo != null && checkedStyles.Add(item.Estilo))
                {
                    PrimitiveSupport.CheckTextStyle(db, item.Estilo);
                }
            }

            if (p.Bloque != null)
            {
                using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    if (BloquesHandler.FindBlock(db, tr, p.Bloque) == null)
                    {
                        throw ToolException.BlockNotFound(p.Bloque);
                    }

                    tr.Commit();
                }

                warnings.Add(
                    "Los ATTDEF se agregaron a la definición del bloque '" + p.Bloque
                    + "'. Si ya hay inserciones colocadas, ejecute ATTSYNC en AutoCAD para sincronizarlas.");
            }
            else
            {
                var boxes = items.Select(it => PlacementCheck.PointBox(it.Posicion)).ToList();
                PlacementCheck.Run(db, common.Espacio, boxes, common.Forzar, "entidades", warnings);
            }

            return UndoGroup.Run(doc, d =>
            {
                Database wdb = d.Database;
                using (Transaction tr = wdb.TransactionManager.StartTransaction())
                {
                    BlockTableRecord target;
                    string espacioNombre;
                    if (p.Bloque != null)
                    {
                        BlockTableRecord btr = BloquesHandler.FindBlock(wdb, tr, p.Bloque) ?? throw ToolException.BlockNotFound(p.Bloque);
                        btr.UpgradeOpen();
                        target = btr;
                        espacioNombre = SpaceResolver.BlockPrefix + btr.Name;
                    }
                    else
                    {
                        SpaceResolver.ResolvedSpace resolved = SpaceResolver.Resolve(wdb, tr, common.Espacio);
                        target = PrimitiveSupport.OpenForWrite(tr, resolved);
                        espacioNombre = resolved.Name;
                    }

                    DrawLayerFactory.Result layer = DrawLayerFactory.Ensure(wdb, tr, common.Capa, null, warnings);
                    var handles = new List<string>(items.Count);
                    var entidades = new List<Dictionary<string, object?>>(items.Count);

                    foreach (CreateItem item in items)
                    {
                        (ObjectId styleId, string styleName) = PrimitiveSupport.ResolveTextStyle(wdb, tr, item.Estilo);
                        var attdef = new AttributeDefinition();
                        DrawWrite.ApplyByLayer(attdef, wdb, layer.Id);
                        EntityColor.Apply(attdef, p.Color);
                        attdef.TextStyleId = styleId;
                        attdef.Height = item.Altura;
                        attdef.Rotation = Angles.ToRadians(item.Rotacion);
                        attdef.Tag = item.Etiqueta;
                        attdef.Prompt = item.Mensaje;
                        attdef.Invisible = item.Invisible;
                        attdef.Constant = item.Constante;
                        attdef.Verifiable = item.Verificar;
                        attdef.Preset = item.Preestablecido;
                        attdef.LockPositionInBlock = item.PosicionBloqueada;

                        var pt = AcadUtil.ToPoint3d(item.Posicion);
                        attdef.Position = pt;

                        if (item.Multilinea)
                        {
                            attdef.IsMTextAttributeDefinition = true;
                            MText mt = attdef.MTextAttributeDefinition;
                            mt.TextStyleId = styleId;
                            mt.TextHeight = item.Altura;
                            mt.Rotation = Angles.ToRadians(item.Rotacion);
                            mt.Width = item.Ancho;
                            mt.Attachment = ToAttachment(item.Justificacion);
                            mt.Location = pt;
                            mt.Contents = MTextEscape.Escape(item.Valor);
                            attdef.MTextAttributeDefinition = mt;
                            attdef.UpdateMTextAttributeDefinition();
                        }
                        else
                        {
                            string single = TextEscape.CollapseNewlines(item.Valor, out bool hadNl);
                            if (hadNl)
                            {
                                warnings.Add("etiqueta '" + item.Etiqueta + "': los saltos de línea se sustituyeron por espacios (use multilinea: true).");
                            }

                            attdef.TextString = TextEscape.EscapeDbText(single);
                            ApplySingleLineJustification(attdef, item.Justificacion, pt);
                        }

                        string handle = DrawWrite.Append(target, tr, attdef);
                        if (!item.Multilinea && item.Justificacion != "izquierda")
                        {
                            attdef.AdjustAlignment(wdb);
                        }

                        handles.Add(handle);
                        entidades.Add(Snapshot(attdef, handle, styleName, layer.Nombre));
                    }

                    tr.Commit();

                    var r = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["pid"] = pid,
                        ["modo"] = "crear",
                        ["preview"] = false,
                        ["escrito"] = true,
                        ["handles"] = handles,
                        ["n"] = handles.Count,
                        ["capa"] = layer.Nombre,
                        ["capa_creada"] = layer.Creada,
                        ["espacio"] = espacioNombre,
                        ["insunits"] = ins,
                        ["unidades"] = UnitsTable.Name(ins),
                        ["advertencias"] = warnings,
                    };
                    if (p.Respuesta == PrimitiveSupport.RespuestaCompleta)
                    {
                        r["entidades"] = entidades;
                    }

                    return r;
                }
            });
        }

        private static object ExecuteEdit(Document doc, Database db, EditPatch patch, int pid)
        {
            CleanWrite.Mode mode = CleanWrite.ResolveMode(patch.Common.Confirmar, patch.Common.Preview);
            List<string> warnings = AcadUtil.UnitWarnings(db);
            int ins = CleanWrite.ReadUnits(db);
            if (patch.Estilo != null)
            {
                PrimitiveSupport.CheckTextStyle(db, patch.Estilo);
            }

            Dictionary<string, object?> antes;
            Dictionary<string, object?> despues;
            string espacio;
            string capaActual;
            string? capaNueva = null;

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                (AttributeDefinition attdef, string ownerSpace, LayerTableRecord layerRec) = ResolveEditableAttdef(db, tr, patch.Handle);
                espacio = ownerSpace;
                capaActual = layerRec.Name;
                if (patch.Capa != null)
                {
                    capaNueva = DrawLayerFactory.Check(db, tr, patch.Capa, null, out bool _, warnings).Nombre;
                }

                antes = Snapshot(attdef, patch.Handle, SafeStyleName(attdef), capaActual);
                despues = BuildProposedSnapshot(antes, patch, capaNueva ?? capaActual);
                tr.Commit();
            }

            if (mode == CleanWrite.Mode.Preview)
            {
                if (!EntityProtection.IsMcpLayer(capaActual))
                {
                    warnings.Add("ATTDEF '" + patch.Handle + "' está en la capa '" + capaActual + "'; pase confirmar: true para aplicar los cambios.");
                }

                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["pid"] = pid,
                    ["modo"] = "editar",
                    ["preview"] = true,
                    ["escrito"] = false,
                    ["handles"] = new List<string> { patch.Handle },
                    ["n"] = 1,
                    ["capa"] = capaNueva ?? capaActual,
                    ["capa_creada"] = false,
                    ["espacio"] = espacio,
                    ["antes"] = antes,
                    ["despues"] = despues,
                    ["insunits"] = ins,
                    ["unidades"] = UnitsTable.Name(ins),
                    ["advertencias"] = warnings,
                };
            }

            return UndoGroup.Run(doc, d =>
            {
                Database wdb = d.Database;
                using (Transaction tr = wdb.TransactionManager.StartTransaction())
                {
                    (AttributeDefinition attdef, string ownerSpace, LayerTableRecord _) = ResolveEditableAttdef(wdb, tr, patch.Handle);
                    attdef.UpgradeOpen();

                    bool capaCreada = false;
                    string capaFinal = attdef.Layer;
                    if (patch.Capa != null)
                    {
                        DrawLayerFactory.Result lr = DrawLayerFactory.Ensure(wdb, tr, patch.Capa, null, warnings);
                        attdef.LayerId = lr.Id;
                        capaFinal = lr.Nombre;
                        capaCreada = lr.Creada;
                    }

                    if (patch.Color.HasValue)
                    {
                        EntityColor.Apply(attdef, patch.Color);
                    }

                    if (patch.Estilo != null)
                    {
                        (ObjectId styleId, string _) = PrimitiveSupport.ResolveTextStyle(wdb, tr, patch.Estilo);
                        attdef.TextStyleId = styleId;
                    }

                    if (patch.Etiqueta != null)
                    {
                        attdef.Tag = patch.Etiqueta;
                    }

                    if (patch.Mensaje != null)
                    {
                        attdef.Prompt = patch.Mensaje;
                    }

                    if (patch.Altura.HasValue)
                    {
                        attdef.Height = patch.Altura.Value;
                    }

                    if (patch.Rotacion.HasValue)
                    {
                        attdef.Rotation = Angles.ToRadians(patch.Rotacion.Value);
                    }

                    if (patch.Invisible.HasValue)
                    {
                        attdef.Invisible = patch.Invisible.Value;
                    }

                    if (patch.Constante.HasValue)
                    {
                        attdef.Constant = patch.Constante.Value;
                    }

                    if (patch.Verificar.HasValue)
                    {
                        attdef.Verifiable = patch.Verificar.Value;
                    }

                    if (patch.Preestablecido.HasValue)
                    {
                        attdef.Preset = patch.Preestablecido.Value;
                    }

                    if (patch.PosicionBloqueada.HasValue)
                    {
                        attdef.LockPositionInBlock = patch.PosicionBloqueada.Value;
                    }

                    if (patch.Multilinea.HasValue)
                    {
                        attdef.IsMTextAttributeDefinition = patch.Multilinea.Value;
                    }

                    if (patch.Posicion.HasValue)
                    {
                        var pt = AcadUtil.ToPoint3d(patch.Posicion.Value);
                        attdef.Position = pt;
                        if (!attdef.IsMTextAttributeDefinition && attdef.Justify != AttachmentPoint.BaseLeft)
                        {
                            attdef.AlignmentPoint = pt;
                        }
                    }

                    if (attdef.IsMTextAttributeDefinition)
                    {
                        MText mt = attdef.MTextAttributeDefinition;
                        if (patch.Estilo != null)
                        {
                            mt.TextStyleId = attdef.TextStyleId;
                        }

                        if (patch.Altura.HasValue)
                        {
                            mt.TextHeight = patch.Altura.Value;
                        }

                        if (patch.Rotacion.HasValue)
                        {
                            mt.Rotation = attdef.Rotation;
                        }

                        if (patch.Ancho.HasValue)
                        {
                            mt.Width = patch.Ancho.Value;
                        }

                        if (patch.Justificacion != null)
                        {
                            mt.Attachment = ToAttachment(patch.Justificacion);
                        }

                        if (patch.Posicion.HasValue)
                        {
                            mt.Location = AcadUtil.ToPoint3d(patch.Posicion.Value);
                        }

                        if (patch.Valor != null)
                        {
                            mt.Contents = MTextEscape.Escape(patch.Valor);
                        }

                        attdef.MTextAttributeDefinition = mt;
                        attdef.UpdateMTextAttributeDefinition();
                    }
                    else
                    {
                        if (patch.Valor != null)
                        {
                            string single = TextEscape.CollapseNewlines(patch.Valor, out bool hadNl);
                            if (hadNl)
                            {
                                warnings.Add("los saltos de línea se sustituyeron por espacios (use multilinea: true).");
                            }

                            attdef.TextString = TextEscape.EscapeDbText(single);
                        }

                        if (patch.Justificacion != null)
                        {
                            var anchor = patch.Posicion.HasValue
                                ? AcadUtil.ToPoint3d(patch.Posicion.Value)
                                : (attdef.Justify == AttachmentPoint.BaseLeft ? attdef.Position : attdef.AlignmentPoint);
                            ApplySingleLineJustification(attdef, patch.Justificacion, anchor);
                            attdef.AdjustAlignment(wdb);
                        }
                        else if (patch.Posicion.HasValue && attdef.Justify != AttachmentPoint.BaseLeft)
                        {
                            attdef.AdjustAlignment(wdb);
                        }
                    }

                    Dictionary<string, object?> finalSnap = Snapshot(attdef, patch.Handle, SafeStyleName(attdef), capaFinal);
                    if (ownerSpace.StartsWith(SpaceResolver.BlockPrefix, StringComparison.Ordinal))
                    {
                        warnings.Add(
                            "Se editó el ATTDEF dentro de '" + ownerSpace
                            + "'. Si ya existen inserciones del bloque, ejecute ATTSYNC en AutoCAD para actualizarlas.");
                    }

                    tr.Commit();
                    return new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["pid"] = pid,
                        ["modo"] = "editar",
                        ["preview"] = false,
                        ["escrito"] = true,
                        ["handles"] = new List<string> { patch.Handle },
                        ["n"] = 1,
                        ["capa"] = capaFinal,
                        ["capa_creada"] = capaCreada,
                        ["espacio"] = ownerSpace,
                        ["antes"] = antes,
                        ["despues"] = finalSnap,
                        ["insunits"] = ins,
                        ["unidades"] = UnitsTable.Name(ins),
                        ["advertencias"] = warnings,
                    };
                }
            });
        }

        private static (AttributeDefinition attdef, string espacio, LayerTableRecord layer) ResolveEditableAttdef(
            Database db, Transaction tr, string handle)
        {
            Entity? e = AcadUtil.TryGetEntityByHandle(db, handle, tr);
            if (e == null)
            {
                throw ToolException.EntityNotFound(handle);
            }

            if (!(e is AttributeDefinition attdef))
            {
                throw ToolException.InvalidParams(
                    "handle: la entidad '" + handle + "' no es una definición de atributo ATTDEF (" + AcadUtil.DxfName(e) + ")",
                    new Dictionary<string, object?> { ["handle"] = handle });
            }

            var layer = (LayerTableRecord)tr.GetObject(attdef.LayerId, OpenMode.ForRead);
            DrawLayerFactory.RequireWritable(layer, new List<string>());
            string espacio = SpaceResolver.OwnerName(attdef, tr) ?? "?";
            return (attdef, espacio, layer);
        }

        private static void ApplySingleLineJustification(AttributeDefinition attdef, string justificacion, Autodesk.AutoCAD.Geometry.Point3d pt)
        {
            if (justificacion == "izquierda")
            {
                attdef.HorizontalMode = TextHorizontalMode.TextLeft;
                attdef.VerticalMode = TextVerticalMode.TextBase;
                attdef.Position = pt;
                return;
            }

            (TextHorizontalMode h, TextVerticalMode v) = justificacion switch
            {
                "centro" => (TextHorizontalMode.TextCenter, TextVerticalMode.TextBase),
                "derecha" => (TextHorizontalMode.TextRight, TextVerticalMode.TextBase),
                "medio" => (TextHorizontalMode.TextMid, TextVerticalMode.TextBase),
                "superior_izquierda" => (TextHorizontalMode.TextLeft, TextVerticalMode.TextTop),
                "superior_centro" => (TextHorizontalMode.TextCenter, TextVerticalMode.TextTop),
                "superior_derecha" => (TextHorizontalMode.TextRight, TextVerticalMode.TextTop),
                "medio_izquierda" => (TextHorizontalMode.TextLeft, TextVerticalMode.TextVerticalMid),
                "medio_centro" => (TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid),
                "medio_derecha" => (TextHorizontalMode.TextRight, TextVerticalMode.TextVerticalMid),
                "inferior_izquierda" => (TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom),
                "inferior_centro" => (TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom),
                _ => (TextHorizontalMode.TextRight, TextVerticalMode.TextBottom),
            };
            attdef.HorizontalMode = h;
            attdef.VerticalMode = v;
            attdef.AlignmentPoint = pt;
        }

        private static AttachmentPoint ToAttachment(string justificacion) => justificacion switch
        {
            "superior_izquierda" => AttachmentPoint.TopLeft,
            "superior_centro" => AttachmentPoint.TopCenter,
            "superior_derecha" => AttachmentPoint.TopRight,
            "medio_izquierda" => AttachmentPoint.MiddleLeft,
            "medio_centro" => AttachmentPoint.MiddleCenter,
            "medio_derecha" => AttachmentPoint.MiddleRight,
            "inferior_izquierda" => AttachmentPoint.BottomLeft,
            "inferior_centro" => AttachmentPoint.BottomCenter,
            "inferior_derecha" => AttachmentPoint.BottomRight,
            "centro" => AttachmentPoint.BottomCenter,
            "derecha" => AttachmentPoint.BottomRight,
            "medio" => AttachmentPoint.MiddleCenter,
            _ => AttachmentPoint.TopLeft,
        };

        private static string SafeStyleName(AttributeDefinition attdef)
        {
            try
            {
                return attdef.TextStyleName;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static Dictionary<string, object?> Snapshot(AttributeDefinition a, string handle, string estilo, string capa)
        {
            bool multi = false;
            try
            {
                multi = a.IsMTextAttributeDefinition;
            }
            catch (Exception)
            {
                multi = false;
            }

            string valor = multi && a.MTextAttributeDefinition != null ? a.MTextAttributeDefinition.Text : a.TextString;
            double ancho = multi && a.MTextAttributeDefinition != null ? a.MTextAttributeDefinition.Width : 0.0;
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["handle"] = handle,
                ["capa"] = capa,
                ["etiqueta"] = a.Tag,
                ["mensaje"] = a.Prompt,
                ["valor"] = valor,
                ["posicion"] = AcadUtil.ToArray(a.Position),
                ["altura"] = a.Height,
                ["rotacion"] = AcadUtil.ToDegrees360(a.Rotation),
                ["estilo"] = estilo,
                ["justificacion"] = a.Justify.ToString(),
                ["multilinea"] = multi,
                ["ancho"] = ancho,
                ["invisible"] = a.Invisible,
                ["constante"] = a.Constant,
                ["verificar"] = a.Verifiable,
                ["preestablecido"] = a.Preset,
                ["posicion_bloqueada"] = a.LockPositionInBlock,
            };
        }

        private static Dictionary<string, object?> BuildProposedSnapshot(Dictionary<string, object?> antes, EditPatch p, string capa)
        {
            var d = new Dictionary<string, object?>(antes, StringComparer.Ordinal) { ["capa"] = capa };
            if (p.Etiqueta != null) d["etiqueta"] = p.Etiqueta;
            if (p.Mensaje != null) d["mensaje"] = p.Mensaje;
            if (p.Valor != null) d["valor"] = p.Valor;
            if (p.Posicion.HasValue) d["posicion"] = new[] { p.Posicion.Value.X, p.Posicion.Value.Y, p.Posicion.Value.Z };
            if (p.Altura.HasValue) d["altura"] = p.Altura.Value;
            if (p.Rotacion.HasValue) d["rotacion"] = p.Rotacion.Value;
            if (p.Estilo != null) d["estilo"] = p.Estilo;
            if (p.Justificacion != null) d["justificacion"] = p.Justificacion;
            if (p.Multilinea.HasValue) d["multilinea"] = p.Multilinea.Value;
            if (p.Ancho.HasValue) d["ancho"] = p.Ancho.Value;
            if (p.Invisible.HasValue) d["invisible"] = p.Invisible.Value;
            if (p.Constante.HasValue) d["constante"] = p.Constante.Value;
            if (p.Verificar.HasValue) d["verificar"] = p.Verificar.Value;
            if (p.Preestablecido.HasValue) d["preestablecido"] = p.Preestablecido.Value;
            if (p.PosicionBloqueada.HasValue) d["posicion_bloqueada"] = p.PosicionBloqueada.Value;
            return d;
        }
    }
}
