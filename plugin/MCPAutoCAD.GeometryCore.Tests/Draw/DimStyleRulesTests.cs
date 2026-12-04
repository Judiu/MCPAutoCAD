using MCPAutoCAD.GeometryCore;
using MCPAutoCAD.GeometryCore.Draw;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests.Draw
{
    public class DimStyleRulesTests
    {
        [Theory]
        [InlineData("mover_linea", 0)]
        [InlineData(" Con_Directriz ", 1)]
        [InlineData("TEXTO_LIBRE", 2)]
        public void Dimtmove_ParseAndDescribe(string word, int expected)
        {
            Assert.True(DimStyleRules.TryParseDimtmove(word, out int mode));
            Assert.Equal(expected, mode);
            Assert.Equal(word.Trim().ToLowerInvariant(), DimStyleRules.DescribeDimtmove(mode));
            Assert.True(DimStyleRules.IsValidDimtmove(mode));
        }

        [Theory]
        [InlineData("centrado", 0)]
        [InlineData("arriba", 1)]
        [InlineData("exterior", 2)]
        [InlineData("jis", 3)]
        [InlineData("abajo", 4)]
        public void Dimtad_ParseAndDescribe(string word, int expected)
        {
            Assert.True(DimStyleRules.TryParseDimtad(word, out int mode));
            Assert.Equal(expected, mode);
            Assert.Equal(word, DimStyleRules.DescribeDimtad(mode));
            Assert.True(DimStyleRules.IsValidDimtad(mode));
        }

        [Fact]
        public void DimColor_WordsAndAci()
        {
            Assert.True(DimStyleRules.TryParseDimColorWord("porcapa", out int byLayer));
            Assert.Equal(256, byLayer);
            Assert.Equal("porcapa", DimStyleRules.DescribeDimColor(256));

            Assert.True(DimStyleRules.TryParseDimColorWord("PorBloque", out int byBlock));
            Assert.Equal(0, byBlock);
            Assert.Equal("porbloque", DimStyleRules.DescribeDimColor(0));

            Assert.Equal("ACI 3", DimStyleRules.DescribeDimColor(3));
        }

        [Fact]
        public void NearAxisRotation_SnapsVerticalAndHorizontalWithinTolerance()
        {
            // Caso real Fallo 65d: dx = 0.00009 m en 25.63 m (~0.0002 grados de verticalidad).
            var p1 = new Point3(10.0, 0.0, 0.0);
            var p2 = new Point3(10.00009, 25.63, 0.0);
            Assert.True(DimStyleRules.TryResolveNearAxisRotation(p1, p2, 0.1, out double rotV));
            Assert.Equal(90.0, rotV);

            // Casi horizontal (dy = -0.005 en 10 m -> ~0.0286°)
            var h1 = new Point3(0.0, 5.0, 0.0);
            var h2 = new Point3(10.0, 4.995, 0.0);
            Assert.True(DimStyleRules.TryResolveNearAxisRotation(h1, h2, 0.1, out double rotH));
            Assert.Equal(0.0, rotH);

            // Diagonal 45° no se ajusta
            Assert.False(DimStyleRules.TryResolveNearAxisRotation(new Point3(0, 0, 0), new Point3(5, 5, 0), 0.5, out _));

            // Tolerancia 0 desactivada
            Assert.False(DimStyleRules.TryResolveNearAxisRotation(p1, p2, 0.0, out _));
        }

        [Theory]
        [InlineData("informes/cotas.json", true)]
        [InlineData(@"C:\temp\lote.JSON", true)]
        [InlineData("../secreto.json", false)]
        [InlineData("a\\..\\b.json", false)]
        [InlineData("lote*.json", false)]
        [InlineData("lote.txt", false)]
        [InlineData("   ", false)]
        public void BatchJsonPathError_ValidatesSafety(string path, bool valid)
        {
            string? err = DimStyleRules.BatchJsonPathError(path);
            if (valid)
            {
                Assert.Null(err);
            }
            else
            {
                Assert.NotNull(err);
            }
        }
    }
}
