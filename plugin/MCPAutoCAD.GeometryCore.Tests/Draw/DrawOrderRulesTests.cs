using System.Collections.Generic;
using MCPAutoCAD.GeometryCore.Draw;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests.Draw
{
    public class DrawOrderRulesTests
    {
        [Theory]
        [InlineData("al_fondo", null)]
        [InlineData("al_frente", null)]
        [InlineData("bajo_de", "AA")]
        [InlineData("sobre_de", "BB")]
        public void Validate_CasosValidos(string accion, string? referencia)
        {
            Assert.Null(DrawOrderRules.Validate(accion, referencia, new List<string> { "1A", "2B" }));
        }

        [Fact]
        public void Validate_AccionInvalida()
        {
            Assert.NotNull(DrawOrderRules.Validate("mover", null, new[] { "1A" }));
            Assert.NotNull(DrawOrderRules.Validate(null, null, new[] { "1A" }));
        }

        [Theory]
        [InlineData("bajo_de")]
        [InlineData("sobre_de")]
        public void Validate_RelativaExigeReferenciaNoIncluida(string accion)
        {
            Assert.NotNull(DrawOrderRules.Validate(accion, null, new[] { "1A" }));
            Assert.NotNull(DrawOrderRules.Validate(accion, "1a", new[] { "1A", "2B" }));
        }

        [Theory]
        [InlineData("al_fondo")]
        [InlineData("al_frente")]
        public void Validate_AbsolutaRechazaReferencia(string accion)
        {
            Assert.NotNull(DrawOrderRules.Validate(accion, "AA", new[] { "1A" }));
        }

        [Fact]
        public void Validate_HandlesVacio()
        {
            Assert.NotNull(DrawOrderRules.Validate("al_fondo", null, new string[0]));
        }
    }
}
