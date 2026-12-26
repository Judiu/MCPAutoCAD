using System;
using System.Collections.Generic;

namespace MCPAutoCAD.GeometryCore.Draw
{
    /// <summary>
    /// Reglas puras de la herramienta <c>orden_dibujo</c> (DRAWORDER, Fallo 72). Sin AutoCAD.
    /// </summary>
    public static class DrawOrderRules
    {
        public const string AlFondo = "al_fondo";
        public const string AlFrente = "al_frente";
        public const string BajoDe = "bajo_de";
        public const string SobreDe = "sobre_de";

        public static readonly string[] Actions = { AlFondo, AlFrente, BajoDe, SobreDe };

        public static bool IsRelative(string accion) =>
            string.Equals(accion, BajoDe, StringComparison.Ordinal)
            || string.Equals(accion, SobreDe, StringComparison.Ordinal);

        /// <summary>
        /// Valida la combinación de <paramref name="accion"/>, <paramref name="referencia"/> y <paramref name="handles"/>.
        /// Devuelve el mensaje de error (INVALID_PARAMS) o null si es válida.
        /// </summary>
        public static string? Validate(string? accion, string? referencia, IReadOnlyList<string> handles)
        {
            if (string.IsNullOrWhiteSpace(accion))
            {
                return "accion: obligatorio (al_fondo, al_frente, bajo_de o sobre_de)";
            }

            bool known = false;
            foreach (string a in Actions)
            {
                if (string.Equals(a, accion, StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                return "accion: debe ser al_fondo, al_frente, bajo_de o sobre_de";
            }

            if (handles == null || handles.Count == 0)
            {
                return "handles: debe indicar al menos un handle";
            }

            bool relative = IsRelative(accion);
            if (relative && string.IsNullOrWhiteSpace(referencia))
            {
                return "referencia: obligatoria para accion '" + accion + "'";
            }

            if (!relative && referencia != null)
            {
                return "referencia: solo aplica a bajo_de o sobre_de";
            }

            if (relative && referencia != null)
            {
                foreach (string h in handles)
                {
                    if (string.Equals(h, referencia, StringComparison.OrdinalIgnoreCase))
                    {
                        return "referencia: el handle de referencia '" + referencia + "' no puede estar incluido en handles";
                    }
                }
            }

            return null;
        }
    }
}
