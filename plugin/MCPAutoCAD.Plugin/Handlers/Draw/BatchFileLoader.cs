using System;
using System.IO;
using System.Text.Json;
using MCPAutoCAD.GeometryCore.Draw;
using MCPAutoCAD.Plugin.Bridge;

namespace MCPAutoCAD.Plugin.Handlers.Draw
{
    /// <summary>Cargador seguro de arreglos JSON desde archivo para lotes grandes (<c>desde_archivo</c>).</summary>
    internal static class BatchFileLoader
    {
        public const long MaxBytes = 5 * 1024 * 1024;

        public static JsonElement LoadArray(string path, string arrayKey, string paramName = "desde_archivo")
        {
            string? pathErr = DimStyleRules.BatchJsonPathError(path, paramName);
            if (pathErr != null)
            {
                throw ToolException.InvalidParams(pathErr);
            }

            string trimmed = path.Trim();
            if (!File.Exists(trimmed))
            {
                throw new ToolException(
                    ErrorCodes.NotFound,
                    paramName + ": no existe el archivo '" + trimmed + "'.");
            }

            var info = new FileInfo(trimmed);
            if (info.Length > MaxBytes)
            {
                throw ToolException.InvalidParams(
                    paramName + ": el archivo supera el tamaño máximo permitido (5 MB)");
            }

            try
            {
                using FileStream fs = File.OpenRead(trimmed);
                using JsonDocument doc = JsonDocument.Parse(fs);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    return root.Clone();
                }

                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty(arrayKey, out JsonElement nested)
                    && nested.ValueKind == JsonValueKind.Array)
                {
                    return nested.Clone();
                }

                throw ToolException.InvalidParams(
                    paramName + ": debe contener un array JSON o un objeto con la propiedad '" + arrayKey + "'");
            }
            catch (JsonException ex)
            {
                throw ToolException.InvalidParams(paramName + ": JSON inválido (" + ex.Message + ")");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw ToolException.InvalidParams(paramName + ": no se pudo leer el archivo (" + ex.Message + ")");
            }
        }
    }
}
