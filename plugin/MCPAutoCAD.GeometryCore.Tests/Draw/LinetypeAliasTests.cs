using System.Collections.Generic;
using MCPAutoCAD.GeometryCore.Draw;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests.Draw
{
    public class LinetypeAliasTests
    {
        private const string SampleEspLin =
            ";; Comentario\r\n"
            + "*TRAZOS,trazos medios __ __ __\r\n"
            + "A, 12.7, -6.35\r\n"
            + "*TRAZOS2,trazos cortos (.5x)\r\n"
            + "A, 6.35, -3.175\r\n"
            + "*LÍNEAS_OCULTAS,trazos medios\r\n"
            + "A, 6.35, -3.175\r\n"
            + "*LÍNEAS_OCULTAS2,trazos cortos (.5x)\r\n"
            + "A, 3.175, -1.5875\r\n"
            + "*ACAD_ISO02W100, ISO trazo\r\n"
            + "A,12,-3\r\n";

        [Fact]
        public void ParseLinFile_ExtraeEntradasIgnorandoComentarios()
        {
            List<EntityPropertyRules.LinEntry> entries = EntityPropertyRules.ParseLinFile(SampleEspLin);
            Assert.Equal(5, entries.Count);
            Assert.Equal("TRAZOS", entries[0].Name);
            Assert.Equal("A, 12.7, -6.35", entries[0].PatternLine);
            Assert.Equal("LÍNEAS_OCULTAS2", entries[3].Name);
        }

        [Theory]
        [InlineData("DASHED", "TRAZOS", true)]
        [InlineData("DASHED2", "TRAZOS2", true)]
        [InlineData("HIDDEN", "LÍNEAS_OCULTAS", true)]
        [InlineData("HIDDEN2", "LÍNEAS_OCULTAS2", true)]
        [InlineData("LINEAS_OCULTAS", "LÍNEAS_OCULTAS", true)]
        [InlineData("ACAD_ISO02W100", "ACAD_ISO02W100", false)]
        public void FindInLinEntries_ResuelveDirectoYPorAlias(string pedido, string esperado, bool esperadoAlias)
        {
            List<EntityPropertyRules.LinEntry> entries = EntityPropertyRules.ParseLinFile(SampleEspLin);
            EntityPropertyRules.LinEntry? found = EntityPropertyRules.FindInLinEntries(entries, pedido, out bool viaAlias);
            Assert.NotNull(found);
            Assert.Equal(esperado, found!.Name);
            Assert.Equal(esperadoAlias, viaAlias);
        }

        [Fact]
        public void LinetypeAliases_EsBidireccional()
        {
            Assert.Contains("TRAZOS", EntityPropertyRules.LinetypeAliases("DASHED"));
            Assert.Contains("DASHED", EntityPropertyRules.LinetypeAliases("TRAZOS"));
            Assert.Contains("HIDDEN", EntityPropertyRules.LinetypeAliases("LINEAS_OCULTAS"));
            Assert.Empty(EntityPropertyRules.LinetypeAliases("INEXISTENTE"));
        }

        [Fact]
        public void BuildAliasedLinContent_UsaNombreDestino()
        {
            var src = new EntityPropertyRules.LinEntry("TRAZOS", "trazos medios", "A, 12.7, -6.35");
            string content = EntityPropertyRules.BuildAliasedLinContent("DASHED", src);
            Assert.Equal("*DASHED,trazos medios\r\nA, 12.7, -6.35\r\n", content);
        }
    }
}
