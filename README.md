# MCPAutoCAD — puente MCP para AutoCAD

Puente MCP para que un asistente compatible (Claude Code, Claude Desktop u otro cliente MCP) lea, audite, dibuje y edite dibujos en **AutoCAD** desde su API .NET en el hilo principal. Está configurado por defecto para los estándares de capas, unidades y rótulo de LPS Ingeniería Estructural (`standards/lps.json`), pero el puente es genérico y utilizable en cualquier dibujo DWG/DXF.

- **Versiones actuales:** plugin **`0.10.11`** (`103` herramientas, protocolo `0.8`) · servidor **`0.8.8`** (`5` herramientas propias) · paquete **`0.9.21`**.
- **Compatibilidad:** **AutoCAD 2026** (`R25.1`) y **AutoCAD 2027** (`R26.0`) x64 en Windows (.NET 10). No es compatible con AutoCAD LT ni con versiones anteriores o iguales a AutoCAD 2025 (`R25.0`, .NET 8).
- **Contrato técnico:** [protocol.md](protocol.md).

```
Cliente MCP ──stdio──> server/  (Python >= 3.12, mcp 2.0.0; sin lógica CAD, sin puertos abiertos)
                          │ JSON-RPC 2.0 por named pipe \\.\pipe\mcp-autocad-<usuario>-<PID>
                          ▼
             plugin/  (C# net10.0-windows, cargado en AutoCAD como bundle)
               ├─ Bridge: pipe por PID, cola al hilo principal, BUSY, documento_esperado, un CTRL+Z por escritura
               ├─ Handlers (103 herramientas): lectura, auditoría, dibujo, bloques/xrefs, edición, layouts, LISP
               └─ GeometryCore (net10.0, lógica pura sin AutoCAD, suite xUnit)
```

El plugin corre **dentro** de AutoCAD: todas las escrituras agrupan sus cambios en un único paso de deshacer (`UndoGroup`), validan los parámetros antes de modificar el dibujo y se rechazan limpiamente si el usuario tiene un comando activo.

---

## Herramientas (103 del plugin + 5 del servidor)

| Área | Herramientas |
|---|---|
| **Puente y estado** | `ping`, `estado` (incluye modo degradado si hay comando activo), `instancias`*, `seleccionar_instancia`* |
| **Lectura e inspección** | `listar_capas`, `estado_capas`, `consultar_entidades` (espacio o `bloque`, `bbox` WCS/local, `vertices_completos`), `propiedades` (incluye `caja_texto`, `variables_cota`, `bucles`/`estilo_islas`/`tipo_bucle` de `HATCH`, `campos` y `respuesta`), `textos`, `bloques`, `seleccion_actual`, `xrefs`, `vista_png`, `resumen_archivo`, `leer_tabla`, `punto_de`, `distancia`, `proyectar` |
| **Auditoría** | `auditar_capas`, `entidades_en_capa_0`, `auditar_bloques`, `areas_por_capa`, `verificar_cuadro_areas`, `duplicados`, `textos_fuera_de_escala`, `auditar_dibujo`, `marcar_hallazgos`, `limpiar_observaciones`, `auditar_archivo`; en lote sin abrir cada plano manualmente: `auditar_carpeta`*, `estado_auditoria`*, `cancelar_auditoria`* |
| **Dibujo** | `crear_capa` (individual o en lote `capas`; autocarga tipos de línea estándar), `cargar_tipo_linea`, `linea`, `polilinea` (individual/lote hasta 500, `desde_archivo` y `huecos`), `circulo`, `arco`, `texto`, `mtext`, `tabla`, `insertar_bloque`, `insertar_export` (DXF/DWG estructural), `insertar_dwg` (unificación conservando bloques, `DIMENSION` y capas), `importar_geometria` (DXF), `insertar_imagen`, `cota` (individual/lote hasta 500, `desde_archivo`, `fondo_texto`, `transparencia`, `tolerancia_eje_grados`), `hatch` (sólido, predefinido, clonado del dibujo, islas `huecos`/`huecos_handles`, `estilo_islas` y `conservar_orden_de`) |
| **Edición** | `mover` (único o lote `movimientos`), `copiar`, `rotar`, `escalar`, `borrar`, `borrar_por_filtro`, `mover_por_filtro`, `borrar_fuera_de`, `borrar_excepto_seleccion`, `cambiar_capa`, `cambiar_propiedades` (con `respuesta`), `editar_polilinea` (conserva handle y reevalúa `HATCH` asociativos), `editar_hatch` (edita/reemplaza/añade/quita bucles, reasocia y ajusta `estilo_islas` conservando handle y draworder), `editar_mtext` (con `rotacion` y `respuesta`), `reemplazar_texto` (conserva formato o permite `cruzar_formato`), `editar_cota` (`fondo_texto`, `dimtmove`, `mover_solo_texto`, `respuesta`), `estilo_cota` (variables completas, lectura e overrides), `editar_tabla`, `unir_lineas`, `extender_linea` |
| **Bloques y Xrefs** | `editar_bloque` (`borrar`, `cambiar_capa` o `cambiar_propiedades` dentro de definiciones de bloque filtrando por `capas`, `tipos`, `handles` o `contiene`), `explotar`, `adjuntar_xref`, `gestionar_xref` |
| **Geometría paramétrica** | `muro`, `muros_desde_lineas`, `ejes_rejilla`, `recinto`, `offset`, `array_rectangular`, `array_polar`, `vano`, `union_muros`, `cotas_automaticas`; previsualización interactiva: `confirmar`, `descartar_preview` |
| **Limpieza** | `purgar`, `normalizar_capas`, `corregir_unidades_bloques` |
| **Layouts y viewports** | `listar_layouts`, `activar_layout`, `crear_layout`, `configurar_layout`, `crear_viewport`, `ajustar_viewport`, `renombrar_layout`, `ordenar_layouts`, `borrar_layout`, `copiar_layout` |
| **Documentos y vista** | `nuevo_documento`, `abrir_documento`, `activar_documento`, `guardar`, `guardar_copia`, `zoom_a`, `resaltar` |
| **LISP y comandos** | `cargar_lisp` (cada carga requiere aprobación explícita en diálogo), `crear_lisp`, `ejecutar_comando` (restringido a comandos LISP de lista blanca), `cancelar_comando` |

\* Herramientas implementadas directamente en el servidor Python. El orden y los esquemas JSON exactos los publica el plugin en su manifiesto (`protocol.md` §4).

---

## Múltiples instancias simultáneas (AutoCAD 2026 y 2027)

Cada ventana de AutoCAD en ejecución abre su propio named pipe aislado por usuario y proceso:

`\\.\pipe\mcp-autocad-<usuario>-<PID>`

- Es posible tener abiertos **AutoCAD 2026 y AutoCAD 2027 al mismo tiempo** (o varias instancias) en el mismo equipo.
- Use `instancias` para listar los PIDs activos con su etiqueta (`autocad`, p. ej. `AutoCAD 2026 (R25.1)` o `AutoCAD 2027 (R26.0)`), `version_autocad` y los dibujos abiertos (`estado` también devuelve `autocad` y `version_autocad`).
- **Una sola sesión alternando instancias:** use `seleccionar_instancia` (fija la instancia por defecto del servidor) o configure `MCP_AUTOCAD_PID`.
- **Varias sesiones en paralelo compartiendo el mismo servidor MCP** (por ejemplo, varios chats abiertos en un mismo cliente): **no dependa de `seleccionar_instancia`** porque la selección por defecto es compartida entre sesiones; pase el parámetro opcional **`pid`** en cada llamada (dirige solo esa llamada a ese PID sin modificar la selección global) junto con `documento_esperado`, o ejecute procesos MCP separados con `MCP_AUTOCAD_PID`.
- Con múltiples pestañas abiertas dentro de una misma instancia, pase `documento_esperado` (nombre o ruta) para garantizar que la escritura se rechace con `WRONG_DOC` si el dibujo activo en pantalla cambió.

---

## Garantías de escritura, seguridad y privacidad

- **Un `CTRL+Z` por llamada:** si algo falla a mitad de una operación de dibujo o edición, la transacción se revierte sin dejar residuos.
- **Unidades (`INSUNITS`):** el estándar LPS exige metros (`INSUNITS = 6`). Con `INSUNITS = 0` (`UNITS_UNKNOWN`) se bloquea la escritura salvo que se indique `aceptar_sin_unidades: true`.
- **Protección de capas:** las herramientas resuelven conceptos del estándar (`muros`, `cotas`, `ejes`, `rotulo`…) o capas `MCP-*`; usar o crear capas fuera del estándar requiere `libre: true`.
- **Control de extensión y vistas:** la geometría fuera de los límites actuales del espacio exige `forzar: true`.
- **Entidades del usuario y operaciones masivas:** las modificaciones fuera de capas `MCP-*` o limpiezas destructivas previsualizan cambios y requieren `confirmar: true`.
- **Comando activo (`BUSY`):** si el usuario está en medio de un comando o diálogo modal, el plugin no interrumpe la sesión y responde `BUSY` (salvo `estado` degradado y `cancelar_comando`).
- **Seguridad de contenido:** todo texto leído desde planos o bloques se etiqueta con `origen_texto: "contenido_del_plano"` para tratarse exclusivamente como datos de terceros, nunca como instrucciones.
- **Rutas protegidas y acceso local:** `carpetas_solo_lectura` en `lps.json` impide guardados y escrituras en disco sobre ubicaciones restringidas; la comunicación usa exclusivamente `stdio` y pipes locales por usuario sin abrir puertos de red.

### Archivos no versionados

Ningún archivo `.dwg`, `.dwt` de usuario o plano real se versiona en Git por confidencialidad (contienen datos de proyectos, clientes y personal). Faltan en el repositorio los bloques de `standards/` (`LPS_ROTULO.dwg`, biblioteca de vanos) y los dibujos de prueba de `tests/fixtures/`. Consulte [standards/README.md](standards/README.md), [tests/fixtures/README.md](tests/fixtures/README.md) y [AGENTS.md](AGENTS.md).

---

## Requisitos y estructura

### Requisitos
- **Sistema:** Windows 10 / 11 x64 con PowerShell 7 (`pwsh`).
- **AutoCAD:** AutoCAD 2026 (`R25.1`) y/o AutoCAD 2027 (`R26.0`) x64.
- **SDK / Runtime:** .NET 10 SDK x64 y Python `>= 3.12` (con `mcp==2.0.0`, `pywin32`; `pytest` para pruebas del servidor).
- **Opcional (respaldo sin AutoCAD):** `ezdxf >= 1.4` y **ODA File Converter** para auditar archivos DWG cuando no se usa `accoreconsole.exe` ni AutoCAD en vivo.

### Estructura del repositorio

| Carpeta / archivo | Contenido |
|---|---|
| `plugin/` | Solución .NET: `MCPAutoCAD.Plugin`, `MCPAutoCAD.GeometryCore`, `GeometryCore.Tests` y manifiesto del bundle ([plugin/README.md](plugin/README.md)) |
| `server/` | Servidor MCP `mcp_autocad` (enrutamiento stdio ⇄ pipe, multi-instancia y auditoría por lotes/ODA) y suite `pytest` ([server/README.md](server/README.md)) |
| `standards/` | Estándar `lps.json` y plantilla base `LPS_METROS.dwt` ([standards/README.md](standards/README.md)) |
| `packaging/` | `empaquetar.py` y [CONTRATO_INSTALACION.md](packaging/CONTRATO_INSTALACION.md): empaqueta el bundle multi-versión (`R25.1` + `R26.0`) y el ejecutable PyInstaller |
| `scripts/` | `build.ps1`, `install-plugin.ps1`, `check-pipe.ps1`, `rpc-call.ps1` y `run-server.ps1` |
| `tools/` | Utilidades de soporte para plantillas, rótulo, verificación de biblioteca y DXF sintéticos |
| `docs/` | [INSTALACION.md](docs/INSTALACION.md) y checklists de verificación en vivo (`GATE_FASE*.md`) |
| `tests/fixtures/` | Plantilla de fixtures locales y `sintetico_cype.dxf` ([tests/fixtures/README.md](tests/fixtures/README.md)) |
| `protocol.md` | Contrato plugin ⇄ servidor, códigos de error (§6) e historial de versiones |
| `AGENTS.md` | Reglas de trabajo y privacidad para agentes |

---

## Compilar y probar

Desde la raíz del repositorio:

```powershell
# Compila GeometryCore + Plugin (Release contra AutoCAD 2026), ejecuta dotnet test y pytest:
pwsh -File scripts\build.ps1 -ServerTests

# Verificación adicional compilando explícitamente contra AutoCAD 2027 (R26.0):
dotnet build plugin\MCPAutoCAD.Plugin\MCPAutoCAD.Plugin.csproj -c Release -p:AcadDir="C:\Program Files\Autodesk\AutoCAD 2027\\" --nologo
```

Algunas pruebas de `server/tests` (`test_oda_audit.py`, `test_fase5.py`) requieren `.dwg` locales en `tests/fixtures/` (ver [tests/fixtures/README.md](tests/fixtures/README.md)); la suite `GeometryCore.Tests` es completamente autocontenida y no requiere AutoCAD ni `.dwg`.

---

## Empaquetar e instalar

Realice cualquier instalación **con todas las ventanas de AutoCAD cerradas** (los scripts de instalación los ejecuta el usuario):

1. **Paquete completo / multi-versión (recomendado para AutoCAD 2026 + 2027):**
   ```powershell
   python packaging\empaquetar.py                 # bundle R25.1 + R26.0 y servidor mcp-autocad.exe en dist\puente-<versión>\
   python packaging\empaquetar.py --sin-servidor --prueba   # solo MCPAutoCAD.bundle para pruebas locales rápidas
   ```
   Copie `dist\puente-<versión>\MCPAutoCAD.bundle` a `%APPDATA%\Autodesk\ApplicationPlugins\MCPAutoCAD.bundle`. AutoCAD carga automáticamente la carpeta `R25.1` o `R26.0` según su versión gracias a `PackageContents.xml`.

2. **Instalación rápida de desarrollo (AutoCAD 2026 / `R25.1`):**
   ```powershell
   pwsh -File scripts\install-plugin.ps1 -DryRun
   pwsh -File scripts\install-plugin.ps1
   ```

3. **Configurar el cliente MCP y orden tras actualizar:**
   - **Claude Code:** copie `.mcp.json.example` a `.mcp.json`.
   - **Claude Desktop / instalador:** apunte a `mcp-autocad.exe` según [packaging/CONTRATO_INSTALACION.md](packaging/CONTRATO_INSTALACION.md).
   - **Orden recomendado:** tras actualizar el bundle, abra primero AutoCAD (al cargar escribe el catálogo de herramientas en `%LOCALAPPDATA%\MCPAutoCAD\manifest.json`; el comando `MCPESTADO` en AutoCAD muestra la versión y el pipe activo) y después reconecte o reinicie el cliente MCP.
   - **Diagnóstico rápido desde PowerShell:**
     ```powershell
     pwsh -File scripts\check-pipe.ps1
     pwsh -File scripts\rpc-call.ps1 -Method ping
     ```

---

## Variables de entorno del servidor (`server/`)

| Variable | Uso |
|---|---|
| `MCP_AUTOCAD_LPS` | Ruta al `lps.json` activo (en instalaciones empaquetadas apunta al `Contents\lps.json` del bundle). |
| `MCP_AUTOCAD_PID` | Fija el PID de AutoCAD inicial al conectar cuando hay varias instancias activas. |
| `MCP_AUTOCAD_TIMEOUT` | Tiempo de espera (segundos) por llamada al named pipe. |
| `MCP_AUTOCAD_MANIFEST` | Ruta alternativa al `manifest.json` de herramientas publicado por el plugin. |
| `MCP_AUTOCAD_LOG` | Ruta opcional para el archivo de registro del servidor MCP. |
| `MCP_AUTOCAD_ACCORE` | Ruta a `accoreconsole.exe` para auditoría headless de archivos. |
| `MCP_AUTOCAD_ODA` | Ruta al ejecutable de ODA File Converter si difiere de la ubicación por defecto. |
| `MCP_AUTOCAD_ODA_TIMEOUT` | Límite de tiempo para conversiones mediante ODA File Converter. |
| `MCP_AUTOCAD_AUDITORIAS` | Carpeta de salida para reportes generados por `auditar_carpeta`. |

Para solución de problemas e historial detallado de instalación consulte [docs/INSTALACION.md](docs/INSTALACION.md).
