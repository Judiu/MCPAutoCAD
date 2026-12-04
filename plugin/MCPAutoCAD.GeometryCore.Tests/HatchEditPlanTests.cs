using System;
using System.Collections.Generic;
using MCPAutoCAD.GeometryCore.Draw;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests
{
    public sealed class HatchEditPlanTests
    {
        private static List<ExistingHatchLoop> SampleLoops() => new()
        {
            new ExistingHatchLoop(0, IsExternal: true, new[] { "A1" }, AssocBroken: false),
            new ExistingHatchLoop(1, IsExternal: false, new[] { "B1" }, AssocBroken: false),
            new ExistingHatchLoop(2, IsExternal: false, Array.Empty<string>(), AssocBroken: true),
        };

        [Fact]
        public void Plan_ReemplazaHuerfanoPorIndice_ReconstruyeAsociativo()
        {
            var plan = HatchEditPlan.Plan(
                SampleLoops(),
                currentAssociative: true,
                reasociar: true,
                contourHandles: null,
                contourHoleHandles: null,
                replacements: new[] { new ReplaceLoopOp(2, null, "C9", null) },
                additions: null,
                removeIndices: null,
                removeHandles: null,
                out string? error,
                out string? code);

            Assert.Null(error);
            Assert.Null(code);
            Assert.NotNull(plan);
            Assert.True(plan!.CanFullAssociativeRebuild);
            Assert.False(plan.HasRemainingBrokenAssoc);
            Assert.True(plan.TargetAssociative);
            Assert.Equal(3, plan.Loops.Count);
            Assert.Equal("reemplazado", plan.Loops[2].Action);
            Assert.False(plan.Loops[2].IsExternal);
            Assert.Equal(new[] { "C9" }, plan.Loops[2].NewHandles);
        }

        [Fact]
        public void Plan_ReemplazaPorHandleOrigenYAnadeYQuita()
        {
            var existing = new List<ExistingHatchLoop>
            {
                new(0, true, new[] { "A1" }, false),
                new(1, false, new[] { "B1" }, false),
                new(2, false, new[] { "B2" }, false),
            };

            var plan = HatchEditPlan.Plan(
                existing,
                currentAssociative: true,
                reasociar: null,
                contourHandles: null,
                contourHoleHandles: null,
                replacements: new[] { new ReplaceLoopOp(null, "b1", "b9", null) },
                additions: new[] { new AddLoopOp("d1", false) },
                removeIndices: null,
                removeHandles: new[] { "b2" },
                out string? error,
                out string? code);

            Assert.Null(error);
            Assert.Null(code);
            Assert.NotNull(plan);
            Assert.Equal(new[] { 2 }, plan!.RemovedIndices);
            Assert.Equal(new[] { 1 }, plan.ReplacedIndices);
            Assert.Equal(1, plan.AddedCount);
            Assert.True(plan.CanFullAssociativeRebuild);
            Assert.Equal(3, plan.Loops.Count);
            Assert.Equal(new[] { "B9" }, plan.Loops[1].NewHandles);
            Assert.Equal("anadido", plan.Loops[2].Action);
            Assert.Equal(new[] { "D1" }, plan.Loops[2].NewHandles);
        }

        [Fact]
        public void Plan_ModoContornoCompleto_ReemplazaTodo()
        {
            var plan = HatchEditPlan.Plan(
                SampleLoops(),
                currentAssociative: false,
                reasociar: null,
                contourHandles: new[] { "e1" },
                contourHoleHandles: new[] { "h1", "h2" },
                replacements: null,
                additions: null,
                removeIndices: null,
                removeHandles: null,
                out string? error,
                out string? code);

            Assert.Null(error);
            Assert.Null(code);
            Assert.NotNull(plan);
            Assert.Equal(new[] { 0, 1, 2 }, plan!.RemovedIndices);
            Assert.Equal(3, plan.AddedCount);
            Assert.True(plan.TargetAssociative);
            Assert.True(plan.CanFullAssociativeRebuild);
            Assert.True(plan.Loops[0].IsExternal);
            Assert.False(plan.Loops[1].IsExternal);
            Assert.False(plan.Loops[2].IsExternal);
        }

        [Fact]
        public void Plan_QuitarTodosOBuclesSinExterior_Rechaza()
        {
            var existing = new List<ExistingHatchLoop>
            {
                new(0, true, new[] { "A1" }, false),
                new(1, false, new[] { "B1" }, false),
            };

            var vacio = HatchEditPlan.Plan(
                existing, true, null, null, null, null, null,
                new[] { 0, 1 }, null, out string? errVacio, out string? codeVacio);
            Assert.Null(vacio);
            Assert.Equal("INVALID_PARAMS", codeVacio);
            Assert.Contains("al menos un bucle", errVacio);

            var sinExt = HatchEditPlan.Plan(
                existing, true, null, null, null, null, null,
                new[] { 0 }, null, out string? errExt, out string? codeExt);
            Assert.Null(sinExt);
            Assert.Equal("INVALID_PARAMS", codeExt);
            Assert.Contains("exterior", errExt);
        }

        [Fact]
        public void Plan_ReasociarConHuerfanoRestante_Rechaza_PeroParcialSinReasociarPermiteRutaB()
        {
            var conReasociar = HatchEditPlan.Plan(
                SampleLoops(), true, reasociar: true, null, null,
                replacements: null,
                additions: new[] { new AddLoopOp("D1", false) },
                removeIndices: null, removeHandles: null,
                out string? err, out string? code);

            Assert.Null(conReasociar);
            Assert.Equal("INVALID_PARAMS", code);
            Assert.Contains("[2]", err);

            var parcial = HatchEditPlan.Plan(
                SampleLoops(), true, reasociar: null, null, null,
                replacements: null,
                additions: new[] { new AddLoopOp("D1", false) },
                removeIndices: null, removeHandles: null,
                out string? errParcial, out string? codeParcial);

            Assert.Null(errParcial);
            Assert.Null(codeParcial);
            Assert.NotNull(parcial);
            Assert.True(parcial!.HasRemainingBrokenAssoc);
            Assert.False(parcial.CanFullAssociativeRebuild);
        }

        [Fact]
        public void Plan_ConflictoQuitarYReemplazarMismoIndice_Rechaza()
        {
            var res = HatchEditPlan.Plan(
                SampleLoops(), true, null, null, null,
                replacements: new[] { new ReplaceLoopOp(1, null, "C1", null) },
                additions: null,
                removeIndices: new[] { 1 },
                removeHandles: null,
                out string? err, out string? code);

            Assert.Null(res);
            Assert.Equal("INVALID_PARAMS", code);
            Assert.Contains("quitar y reemplazar", err);
        }

        [Fact]
        public void Plan_HandleOrigenInexistente_DevuelveNotFound()
        {
            var res = HatchEditPlan.Plan(
                SampleLoops(), true, null, null, null,
                replacements: new[] { new ReplaceLoopOp(null, "FFFF", "C1", null) },
                additions: null, removeIndices: null, removeHandles: null,
                out string? err, out string? code);

            Assert.Null(res);
            Assert.Equal("NOT_FOUND", code);
            Assert.Contains("FFFF", err);
        }
    }
}
