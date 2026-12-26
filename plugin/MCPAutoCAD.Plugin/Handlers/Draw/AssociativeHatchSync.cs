using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using MCPAutoCAD.Plugin.Logging;
using AcRuntimeException = Autodesk.AutoCAD.Runtime.Exception;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>
    /// Sincroniza los sombreados asociativos con su contorno después de mover/rotar/escalar (gate en vivo de Fase 3).
    /// Hecho verificado: con TransformBy del contorno desde la API (transacción en contexto de comando) AutoCAD NO
    /// recalcula el HATCH asociativo, ni tras REGEN; con el MOVE nativo sí. Por eso, en la MISMA transacción (mismo
    /// paso de deshacer), cada HATCH asociativo que reacciona a una entidad transformada se reconstruye desde su
    /// contorno en una subtransacción atómica por sombreado: si AutoCAD rechaza algún bucle degenerado o huérfano
    /// (p. ej. eInvalidInput en HATCH de área 0), la subtransacción se revierte conservando el sombreado transformado
    /// y se advierte sin abortar todo el lote. No se toca un HATCH en capa bloqueada ni uno con contornos ausentes/borrados.
    /// </summary>
    internal static class AssociativeHatchSync
    {
        private const int MaxIndividualFailureWarnings = 5;
        private static readonly RXClass HatchClass = RXObject.GetClass(typeof(Hatch));

        public static void AfterTransform(Transaction tr, IEnumerable<ObjectId> transformed, List<string> warnings)
        {
            var hatchIds = new List<ObjectId>();
            var seen = new HashSet<ObjectId>();
            foreach (ObjectId id in transformed)
            {
                if (id.IsNull || id.IsErased)
                {
                    continue;
                }

                ObjectIdCollection? reactors;
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead, false) is Entity ent))
                    {
                        continue;
                    }

                    reactors = ent.GetPersistentReactorIds();
                }
                catch (AcRuntimeException)
                {
                    continue;
                }

                if (reactors == null)
                {
                    continue;
                }

                foreach (ObjectId r in reactors)
                {
                    if (!r.IsNull && !r.IsErased && r.ObjectClass.IsDerivedFrom(HatchClass) && seen.Add(r))
                    {
                        hatchIds.Add(r);
                    }
                }
            }

            var failed = new List<(string Handle, string Detail)>();
            foreach (ObjectId hid in hatchIds)
            {
                Rebuild(tr, hid, warnings, failed);
            }

            int shown = Math.Min(failed.Count, MaxIndividualFailureWarnings);
            for (int i = 0; i < shown; i++)
            {
                warnings.Add(
                    "El sombreado asociativo " + failed[i].Handle
                    + " no se pudo reconstruir tras la transformación (" + failed[i].Detail
                    + ") y se conservó sin recalcular.");
            }

            if (failed.Count > MaxIndividualFailureWarnings)
            {
                warnings.Add(
                    "Otros " + (failed.Count - MaxIndividualFailureWarnings)
                    + " sombreado(s) asociativo(s) tampoco se pudieron reconstruir y se conservaron sin recalcular.");
            }
        }

        private static void Rebuild(
            Transaction tr,
            ObjectId hatchId,
            List<string> warnings,
            List<(string Handle, string Detail)> failed)
        {
            if (hatchId.IsNull || hatchId.IsErased)
            {
                return;
            }

            Hatch? hatch;
            try
            {
                hatch = tr.GetObject(hatchId, OpenMode.ForRead, false) as Hatch;
            }
            catch (AcRuntimeException)
            {
                return;
            }

            if (hatch == null || !hatch.Associative)
            {
                return;
            }

            string handle = AcadUtil.HandleToString(hatch.Handle);
            var layer = (LayerTableRecord)tr.GetObject(hatch.LayerId, OpenMode.ForRead);
            if (layer.IsLocked)
            {
                warnings.Add("El sombreado asociativo " + handle + " está en la capa bloqueada '" + layer.Name
                    + "' y no se actualizó con su contorno.");
                return;
            }

            int n = hatch.NumberOfLoops;
            if (n <= 0)
            {
                return;
            }

            var loops = new List<(HatchLoopTypes Type, ObjectIdCollection Ids)>(n);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    ObjectIdCollection? ids = hatch.GetAssociatedObjectIdsAt(i);
                    if (ids == null || ids.Count == 0)
                    {
                        warnings.Add("El sombreado asociativo " + handle + " tiene un bucle sin objetos de contorno y no se actualizó.");
                        return;
                    }

                    foreach (ObjectId oid in ids)
                    {
                        if (oid.IsNull || oid.IsErased || oid.IsEffectivelyErased)
                        {
                            warnings.Add("El sombreado asociativo " + handle + " tiene un contorno borrado o huérfano y no se actualizó.");
                            return;
                        }
                    }

                    // Solo los bits de clase de bucle; Default (0) representa islas interiores y debe conservarse salvo que no exista contorno exterior.
                    HatchLoopTypes cls = hatch.LoopTypeAt(i) & (HatchLoopTypes.External | HatchLoopTypes.Outermost);
                    loops.Add((cls, ids));
                }
            }
            catch (AcRuntimeException ex)
            {
                PluginLog.Warn("AssociativeHatchSync: error leyendo contornos de HATCH " + handle + " (" + ex.ErrorStatus + "): " + ex.Message);
                failed.Add((handle, ex.ErrorStatus.ToString()));
                return;
            }

            bool hasOuter = loops.Any(l => l.Type != HatchLoopTypes.Default);
            if (!hasOuter && loops.Count > 0)
            {
                loops[0] = (HatchLoopTypes.External, loops[0].Ids);
            }

            // AppendLoop exige los bucles exteriores (External/Outermost) antes que las islas interiores (Default).
            var orderedLoops = new List<(HatchLoopTypes Type, ObjectIdCollection Ids)>(loops.Count);
            foreach ((HatchLoopTypes Type, ObjectIdCollection Ids) loop in loops)
            {
                if (loop.Type != HatchLoopTypes.Default)
                {
                    orderedLoops.Add(loop);
                }
            }

            foreach ((HatchLoopTypes Type, ObjectIdCollection Ids) loop in loops)
            {
                if (loop.Type == HatchLoopTypes.Default)
                {
                    orderedLoops.Add(loop);
                }
            }

            Database? db = hatch.Database;
            if (db == null)
            {
                return;
            }

            using (Transaction subTr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    var subHatch = (Hatch)subTr.GetObject(hatchId, OpenMode.ForWrite);
                    for (int i = n - 1; i >= 0; i--)
                    {
                        subHatch.RemoveLoopAt(i);
                    }

                    foreach ((HatchLoopTypes type, ObjectIdCollection ids) in orderedLoops)
                    {
                        subHatch.AppendLoop(type, ids);
                    }

                    subHatch.EvaluateHatch(true);
                    subHatch.RecordGraphicsModified(true);
                    subTr.Commit();
                }
                catch (AcRuntimeException ex)
                {
                    subTr.Abort();
                    PluginLog.Warn("AssociativeHatchSync: no se pudo reconstruir HATCH " + handle + " (" + ex.ErrorStatus + "): " + ex.Message);
                    failed.Add((handle, ex.ErrorStatus.ToString()));
                }
            }
        }
    }
}
