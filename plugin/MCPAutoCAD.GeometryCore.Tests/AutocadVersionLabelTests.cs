using MCPAutoCAD.GeometryCore;
using Xunit;

namespace MCPAutoCAD.GeometryCore.Tests
{
    public sealed class AutocadVersionLabelTests
    {
        [Theory]
        [InlineData("25.1.60.0", "AutoCAD 2026 (R25.1)")]
        [InlineData("R25.1", "AutoCAD 2026 (R25.1)")]
        [InlineData("26.0.12.0", "AutoCAD 2027 (R26.0)")]
        [InlineData("25.0.0.0", "AutoCAD 2025 (R25.0)")]
        [InlineData("24.3.1.0", "AutoCAD 2024 (R24.3)")]
        [InlineData("27.0.1.0", "AutoCAD (R27.0)")]
        [InlineData("custom-version", "custom-version")]
        public void Format_TraduceSeriesYDesconocidas(string raw, string expected)
        {
            Assert.Equal(expected, AutocadVersionLabel.Format(raw));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Format_NuloOVacio_DevuelveNull(string? raw)
        {
            Assert.Null(AutocadVersionLabel.Format(raw));
        }
    }
}
