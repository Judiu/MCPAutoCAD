using MCPAutoCAD.GeometryCore.Draw;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests.Draw
{
    public class AttributeDefRulesTests
    {
        [Theory]
        [InlineData("CONTIENE_9")]
        [InlineData("DISENADOR_NE")]
        [InlineData("A")]
        public void ValidateTag_Valida(string tag)
        {
            Assert.Null(AttributeDefRules.ValidateTag(tag));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("CON ESPACIO")]
        [InlineData("CON\tTAB")]
        public void ValidateTag_Invalida(string? tag)
        {
            Assert.NotNull(AttributeDefRules.ValidateTag(tag));
        }

        [Fact]
        public void ValidateMode_CasosValidos()
        {
            Assert.Null(AttributeDefRules.ValidateMode(hasHandle: true, hasBatch: false, hasSingle: false, hasEspacio: false, hasBloque: false));
            Assert.Null(AttributeDefRules.ValidateMode(hasHandle: false, hasBatch: true, hasSingle: false, hasEspacio: true, hasBloque: false));
            Assert.Null(AttributeDefRules.ValidateMode(hasHandle: false, hasBatch: false, hasSingle: true, hasEspacio: false, hasBloque: true));
        }

        [Fact]
        public void ValidateMode_CasosInvalidos()
        {
            Assert.NotNull(AttributeDefRules.ValidateMode(true, true, false, false, false));
            Assert.NotNull(AttributeDefRules.ValidateMode(true, false, false, true, false));
            Assert.NotNull(AttributeDefRules.ValidateMode(false, true, true, false, false));
            Assert.NotNull(AttributeDefRules.ValidateMode(false, false, false, false, false));
            Assert.NotNull(AttributeDefRules.ValidateMode(false, false, true, true, true));
        }

        [Fact]
        public void IsValidJustification_ValidaEInvalida()
        {
            Assert.True(AttributeDefRules.IsValidJustification("izquierda"));
            Assert.True(AttributeDefRules.IsValidJustification("superior_centro"));
            Assert.False(AttributeDefRules.IsValidJustification("arriba"));
            Assert.False(AttributeDefRules.IsValidJustification(null));
        }
    }
}
