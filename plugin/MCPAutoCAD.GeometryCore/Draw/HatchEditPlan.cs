using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MCPAutoCAD.GeometryCore.Draw
{
    /// <summary>Resumen puro de un bucle existente leído de un HATCH antes de planificar la edición.</summary>
    public sealed record ExistingHatchLoop(int Index, bool IsExternal, IReadOnlyList<string> OriginHandles, bool AssocBroken);

    /// <summary>Operación de reemplazo de un bucle (por índice o por handle de entidad de contorno anterior).</summary>
    public sealed record ReplaceLoopOp(int? Index, string? OldOriginHandle, string NewHandle, bool? IsExternal);

    /// <summary>Operación de adición de un nuevo bucle por handle.</summary>
    public sealed record AddLoopOp(string Handle, bool IsExternal);

    /// <summary>Bucle resultante planificado para <see cref="HatchEditSummary"/>.</summary>
    public sealed record HatchEditLoop(
        int? SourceIndex,
        bool IsExternal,
        IReadOnlyList<string>? NewHandles,
        bool PreservedGeometry,
        bool AssocBroken,
        string Action);

    /// <summary>Plan completo y validado para editar los bucles y la asociatividad de un HATCH.</summary>
    public sealed record HatchEditSummary(
        IReadOnlyList<HatchEditLoop> Loops,
        IReadOnlyList<int> RemovedIndices,
        IReadOnlyList<int> ReplacedIndices,
        int AddedCount,
        bool HasRemainingBrokenAssoc,
        bool CanFullAssociativeRebuild,
        bool TargetAssociative);

    /// <summary>
    /// Planificador puro (sin dependencias de AutoCAD) para la edición de bucles de un HATCH existente (Fallo 70).
    /// </summary>
    public static class HatchEditPlan
    {
        public static HatchEditSummary? Plan(
            IReadOnlyList<ExistingHatchLoop> existing,
            bool currentAssociative,
            bool? reasociar,
            IReadOnlyList<string>? contourHandles,
            IReadOnlyList<string>? contourHoleHandles,
            IReadOnlyList<ReplaceLoopOp>? replacements,
            IReadOnlyList<AddLoopOp>? additions,
            IReadOnlyList<int>? removeIndices,
            IReadOnlyList<string>? removeHandles,
            out string? error,
            out string? errorCode)
        {
            if (existing == null)
            {
                throw new ArgumentNullException(nameof(existing));
            }

            error = null;
            errorCode = null;

            if (contourHandles != null)
            {
                return PlanFullContour(existing, reasociar, contourHandles, contourHoleHandles, out error, out errorCode);
            }

            bool targetAssociative = reasociar ?? currentAssociative;

            var removedSet = new HashSet<int>();
            var removedList = new List<int>();
            if (removeIndices != null)
            {
                foreach (int idx in removeIndices)
                {
                    if (idx < 0 || idx >= existing.Count)
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "quitar_bucles: índice " + idx.ToString(CultureInfo.InvariantCulture)
                            + " fuera de rango (0.." + (existing.Count - 1).ToString(CultureInfo.InvariantCulture) + ")";
                        return null;
                    }

                    if (!removedSet.Add(idx))
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "quitar_bucles: índice repetido " + idx.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }

                    removedList.Add(idx);
                }
            }

            if (removeHandles != null)
            {
                foreach (string rawH in removeHandles)
                {
                    int idx = ResolveByOriginHandle(rawH, existing, "quitar_bucles", out error, out errorCode);
                    if (idx < 0)
                    {
                        return null;
                    }

                    if (!removedSet.Add(idx))
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "quitar_bucles: el bucle " + idx.ToString(CultureInfo.InvariantCulture)
                            + " (handle '" + rawH.ToUpperInvariant() + "') está repetido";
                        return null;
                    }

                    removedList.Add(idx);
                }
            }

            var replacedByIndex = new Dictionary<int, (string NewHandle, bool IsExternal)>();
            var replacedList = new List<int>();
            if (replacements != null)
            {
                for (int i = 0; i < replacements.Count; i++)
                {
                    ReplaceLoopOp op = replacements[i];
                    bool hasIdx = op.Index.HasValue;
                    bool hasHandle = !string.IsNullOrWhiteSpace(op.OldOriginHandle);
                    if (hasIdx == hasHandle)
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "reemplazar_bucles[" + i.ToString(CultureInfo.InvariantCulture)
                            + "]: indique indice o handle_origen_viejo (solo uno)";
                        return null;
                    }

                    int idx;
                    if (hasIdx)
                    {
                        idx = op.Index!.Value;
                        if (idx < 0 || idx >= existing.Count)
                        {
                            errorCode = "INVALID_PARAMS";
                            error = "reemplazar_bucles[" + i.ToString(CultureInfo.InvariantCulture)
                                + "]: indice " + idx.ToString(CultureInfo.InvariantCulture)
                                + " fuera de rango (0.." + (existing.Count - 1).ToString(CultureInfo.InvariantCulture) + ")";
                            return null;
                        }
                    }
                    else
                    {
                        idx = ResolveByOriginHandle(
                            op.OldOriginHandle!, existing,
                            "reemplazar_bucles[" + i.ToString(CultureInfo.InvariantCulture) + "].handle_origen_viejo",
                            out error, out errorCode);
                        if (idx < 0)
                        {
                            return null;
                        }
                    }

                    if (removedSet.Contains(idx))
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "el bucle " + idx.ToString(CultureInfo.InvariantCulture)
                            + " no se puede quitar y reemplazar en la misma llamada";
                        return null;
                    }

                    if (replacedByIndex.ContainsKey(idx))
                    {
                        errorCode = "INVALID_PARAMS";
                        error = "reemplazar_bucles: índice repetido " + idx.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }

                    bool isExt = op.IsExternal ?? existing[idx].IsExternal;
                    replacedByIndex[idx] = (op.NewHandle.ToUpperInvariant(), isExt);
                    replacedList.Add(idx);
                }
            }

            var finalLoops = new List<HatchEditLoop>();
            for (int i = 0; i < existing.Count; i++)
            {
                if (removedSet.Contains(i))
                {
                    continue;
                }

                if (replacedByIndex.TryGetValue(i, out var repl))
                {
                    finalLoops.Add(new HatchEditLoop(
                        i,
                        repl.IsExternal,
                        new[] { repl.NewHandle },
                        PreservedGeometry: false,
                        AssocBroken: false,
                        Action: "reemplazado"));
                    continue;
                }

                ExistingHatchLoop cur = existing[i];
                bool hasLiveHandles = !cur.AssocBroken && cur.OriginHandles.Count > 0;
                bool broken = cur.AssocBroken || (targetAssociative && cur.OriginHandles.Count == 0);
                finalLoops.Add(new HatchEditLoop(
                    i,
                    cur.IsExternal,
                    hasLiveHandles ? cur.OriginHandles : null,
                    PreservedGeometry: true,
                    AssocBroken: broken,
                    Action: "conservado"));
            }

            int addedCount = 0;
            if (additions != null)
            {
                foreach (AddLoopOp add in additions)
                {
                    finalLoops.Add(new HatchEditLoop(
                        null,
                        add.IsExternal,
                        new[] { add.Handle.ToUpperInvariant() },
                        PreservedGeometry: false,
                        AssocBroken: false,
                        Action: "anadido"));
                    addedCount++;
                }
            }

            if (finalLoops.Count == 0)
            {
                errorCode = "INVALID_PARAMS";
                error = "el HATCH debe conservar al menos un bucle";
                return null;
            }

            if (!finalLoops.Any(l => l.IsExternal))
            {
                errorCode = "INVALID_PARAMS";
                error = "el HATCH debe conservar al menos un bucle exterior";
                return null;
            }

            if (!CheckNoDuplicateHandles(finalLoops, out string? dupHandle))
            {
                errorCode = "INVALID_PARAMS";
                error = "handle duplicado entre los bucles finales del HATCH: '" + dupHandle + "'";
                return null;
            }

            var brokenIndices = new List<int>();
            foreach (HatchEditLoop loop in finalLoops)
            {
                if (loop.AssocBroken && loop.SourceIndex.HasValue)
                {
                    brokenIndices.Add(loop.SourceIndex.Value);
                }
            }

            bool hasBroken = brokenIndices.Count > 0;
            if (reasociar == true && hasBroken)
            {
                errorCode = "INVALID_PARAMS";
                error = "reasociar: los bucles [" + string.Join(", ", brokenIndices)
                    + "] no tienen entidad de contorno viva; reemplácelos o quítelos primero";
                return null;
            }

            bool canFullRebuild = !hasBroken
                && finalLoops.All(l => l.NewHandles != null && l.NewHandles.Count > 0);

            removedList.Sort();
            replacedList.Sort();
            return new HatchEditSummary(
                finalLoops,
                removedList,
                replacedList,
                addedCount,
                hasBroken,
                canFullRebuild,
                targetAssociative);
        }

        private static HatchEditSummary? PlanFullContour(
            IReadOnlyList<ExistingHatchLoop> existing,
            bool? reasociar,
            IReadOnlyList<string> contourHandles,
            IReadOnlyList<string>? contourHoleHandles,
            out string? error,
            out string? errorCode)
        {
            error = null;
            errorCode = null;

            if (contourHandles.Count == 0)
            {
                errorCode = "INVALID_PARAMS";
                error = "contorno.handles: debe tener al menos un handle exterior";
                return null;
            }

            var finalLoops = new List<HatchEditLoop>();
            foreach (string h in contourHandles)
            {
                finalLoops.Add(new HatchEditLoop(
                    null,
                    IsExternal: true,
                    new[] { h.ToUpperInvariant() },
                    PreservedGeometry: false,
                    AssocBroken: false,
                    Action: "anadido"));
            }

            if (contourHoleHandles != null)
            {
                foreach (string h in contourHoleHandles)
                {
                    finalLoops.Add(new HatchEditLoop(
                        null,
                        IsExternal: false,
                        new[] { h.ToUpperInvariant() },
                        PreservedGeometry: false,
                        AssocBroken: false,
                        Action: "anadido"));
                }
            }

            if (!CheckNoDuplicateHandles(finalLoops, out string? dupHandle))
            {
                errorCode = "INVALID_PARAMS";
                error = "contorno: handle duplicado '" + dupHandle + "'";
                return null;
            }

            var removed = new List<int>(existing.Count);
            for (int i = 0; i < existing.Count; i++)
            {
                removed.Add(i);
            }

            return new HatchEditSummary(
                finalLoops,
                removed,
                Array.Empty<int>(),
                finalLoops.Count,
                HasRemainingBrokenAssoc: false,
                CanFullAssociativeRebuild: true,
                TargetAssociative: reasociar ?? true);
        }

        private static int ResolveByOriginHandle(
            string rawHandle,
            IReadOnlyList<ExistingHatchLoop> existing,
            string paramLabel,
            out string? error,
            out string? errorCode)
        {
            string upper = rawHandle.Trim().ToUpperInvariant();
            var matches = new List<int>();
            foreach (ExistingHatchLoop loop in existing)
            {
                foreach (string h in loop.OriginHandles)
                {
                    if (string.Equals(h, upper, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(loop.Index);
                        break;
                    }
                }
            }

            if (matches.Count == 0)
            {
                errorCode = "NOT_FOUND";
                error = paramLabel + ": no existe ningún bucle en el HATCH asociado al handle '" + upper + "'";
                return -1;
            }

            if (matches.Count > 1)
            {
                errorCode = "INVALID_PARAMS";
                error = paramLabel + ": el handle '" + upper + "' aparece en varios bucles ("
                    + string.Join(", ", matches) + "); indique el índice del bucle";
                return -1;
            }

            error = null;
            errorCode = null;
            return matches[0];
        }

        private static bool CheckNoDuplicateHandles(IReadOnlyList<HatchEditLoop> loops, out string? duplicate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HatchEditLoop loop in loops)
            {
                if (loop.NewHandles == null)
                {
                    continue;
                }

                // Dentro de un mismo bucle multi-arista podría haber handles únicos; aquí comprobamos entre distintos bucles.
                var loopSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string h in loop.NewHandles)
                {
                    if (loopSeen.Add(h) && !seen.Add(h))
                    {
                        duplicate = h.ToUpperInvariant();
                        return false;
                    }
                }
            }

            duplicate = null;
            return true;
        }
    }
}
