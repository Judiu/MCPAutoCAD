using System;
using System.Collections.Generic;

namespace MCPAutoCAD.GeometryCore.Draw
{
    /// <summary>
    /// Reglas puras de la herramienta <c>atributo_def</c> (ATTDEF, Fallo 82). Sin AutoCAD.
    /// </summary>
    public static class AttributeDefRules
    {
        public const int MaxBatch = 100;

        public static readonly string[] Justifications =
        {
            "izquierda", "centro", "derecha", "medio",
            "superior_izquierda", "superior_centro", "superior_derecha",
            "medio_izquierda", "medio_centro", "medio_derecha",
            "inferior_izquierda", "inferior_centro", "inferior_derecha",
        };

        /// <summary>Valida la etiqueta (Tag) de un ATTDEF: 1–255 caracteres, sin espacios ni caracteres de control.</summary>
        public static string? ValidateTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                return "etiqueta: obligatoria (1 a 255 caracteres sin espacios)";
            }

            string t = tag.Trim();
            if (t.Length > 255)
            {
                return "etiqueta: debe tener entre 1 y 255 caracteres";
            }

            foreach (char c in t)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    return "etiqueta: '" + t + "' no puede contener espacios ni caracteres de control";
                }
            }

            return null;
        }

        /// <summary>Comprueba que la justificación sea una de las 13 admitidas.</summary>
        public static bool IsValidJustification(string? justificacion)
        {
            if (justificacion == null)
            {
                return false;
            }

            foreach (string j in Justifications)
            {
                if (string.Equals(j, justificacion, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Valida la exclusividad entre los modos editar (<paramref name="hasHandle"/>), lote (<paramref name="hasBatch"/>)
        /// y crear singular (<paramref name="hasSingle"/>), y la exclusividad entre <paramref name="hasEspacio"/> y <paramref name="hasBloque"/>.
        /// </summary>
        public static string? ValidateMode(bool hasHandle, bool hasBatch, bool hasSingle, bool hasEspacio, bool hasBloque)
        {
            if (hasHandle && hasBatch)
            {
                return "handle y atributos son excluyentes: use 'handle' para editar un ATTDEF o 'atributos' para crear un lote";
            }

            if (hasHandle && (hasEspacio || hasBloque))
            {
                return "espacio/bloque: solo aplican al crear ATTDEF, no al editar por 'handle'";
            }

            if (hasBatch && hasSingle)
            {
                return "atributos: no se puede combinar con los campos de creación singular (etiqueta, posicion, altura, ...)";
            }

            if (!hasHandle && !hasBatch && !hasSingle)
            {
                return "indique 'handle' (editar), 'atributos' (lote de creación) o 'etiqueta'+'posicion'+'altura' (crear uno)";
            }

            if (hasEspacio && hasBloque)
            {
                return "espacio y bloque son excluyentes: indique uno u otro";
            }

            return null;
        }
    }
}
