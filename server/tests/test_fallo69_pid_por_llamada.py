"""Fallo 69 (0.10.10 / servidor 0.8.8): parámetro 'pid' por llamada, etiqueta 'autocad' y avisos multi-instancia."""

from __future__ import annotations

import json
from typing import Any

import pytest
from mcp import Client
from test_server import World, run, text_of

from mcp_autocad.errors import NO_INSTANCE_PID_TEXT, PluginError
from mcp_autocad.server import PID_SCHEMA, etiqueta_autocad


@pytest.mark.parametrize(
    ("raw", "expected"),
    [
        ("25.1.60.0", "AutoCAD 2026 (R25.1)"),
        ("25.1s (LMS Tech)", "AutoCAD 2026 (R25.1)"),
        ("R25.1", "AutoCAD 2026 (R25.1)"),
        ("26.0.12.0", "AutoCAD 2027 (R26.0)"),
        ("25.0.0.0", "AutoCAD 2025 (R25.0)"),
        ("27.0.1.0", "AutoCAD (R27.0)"),
        (None, None),
        ("  ", None),
        ("custom", "custom"),
    ],
)
def test_etiqueta_autocad(raw: Any, expected: str | None) -> None:
    assert etiqueta_autocad(raw) == expected


def _forzar_version(server: Any, pid: int, version: str) -> None:
    """Fuerza el campo version_autocad en la respuesta 'estado' del cliente fake para ese PID."""
    inst = next(i for i in server.bridge.selector.instances() if i.pid == pid)
    orig_client = server.bridge.client_for(inst)
    orig_call = orig_client.call

    def wrapped(method: str, params: dict[str, Any] | None = None, **kw: Any) -> dict[str, Any]:
        res = orig_call(method, params, **kw)
        if method == "estado":
            res = dict(res)
            res["version_autocad"] = version
        return res

    orig_client.call = wrapped  # type: ignore[method-assign]


def test_instancias_y_estado_incluyen_etiqueta_autocad() -> None:
    world = World(58912, 60688)
    srv = world.server()
    _forzar_version(srv, 58912, "25.1.60.0")
    _forzar_version(srv, 60688, "26.0.12.0")

    async def body(c: Client) -> None:
        inst_res = json.loads(text_of(await c.call_tool("instancias", {})))
        por_pid = {row["pid"]: row for row in inst_res["instancias"]}
        assert por_pid[58912]["autocad"] == "AutoCAD 2026 (R25.1)"
        assert por_pid[60688]["autocad"] == "AutoCAD 2027 (R26.0)"

        est_2027 = json.loads(text_of(await c.call_tool("estado", {"pid": 60688})))
        assert est_2027["pid"] == 60688
        assert est_2027["autocad"] == "AutoCAD 2027 (R26.0)"

    run(srv, body)


def test_pid_por_llamada_enruta_en_paralelo_sin_pisar_seleccion_global() -> None:
    world = World(58912, 60688)
    srv = world.server()

    async def body(c: Client) -> None:
        # Sin seleccionar_instancia, llamadas simultáneas con pid explícito van a cada instancia sin error.
        est_a = json.loads(text_of(await c.call_tool("estado", {"pid": 58912})))
        est_b = json.loads(text_of(await c.call_tool("estado", {"pid": 60688})))
        assert est_a["pid"] == 58912
        assert est_b["pid"] == 60688

        # seleccionar_instancia fija 60688 como defecto; tools/list publica 'pid' en las herramientas del plugin.
        await c.call_tool("seleccionar_instancia", {"pid": 60688})
        assert srv.bridge.selector.manual_pid == 60688
        tools = {t.name: t for t in (await c.list_tools()).tools}
        assert tools["ping"].input_schema["properties"]["pid"] == PID_SCHEMA
        assert tools["mover"].input_schema["properties"]["pid"] == PID_SCHEMA

        # Una llamada con pid=58912 no altera _manual_pid.
        res_58912 = await c.call_tool("linea", {"inicio": [0, 0], "fin": [1, 0], "pid": 58912})
        assert not res_58912.is_error
        assert json.loads(text_of(res_58912))["pid"] == 58912
        assert srv.bridge.selector.manual_pid == 60688

        # Una llamada posterior sin 'pid' sigue usando la selección global (60688).
        res_60688 = await c.call_tool("linea", {"inicio": [0, 0], "fin": [2, 0]})
        assert not res_60688.is_error
        assert json.loads(text_of(res_60688))["pid"] == 60688

    run(srv, body)

    # 'pid' nunca se reenvía al plugin (cada schema del plugin sigue con additionalProperties=False).
    for pid in (58912, 60688):
        reqs = [r for r in world.states[pid].requests if r["method"] in ("estado", "linea")]
        assert reqs
        assert all("pid" not in r["params"] for r in reqs)


def test_pid_inexistente_o_invalido() -> None:
    world = World(58912, 60688)

    async def body(c: Client) -> None:
        missing = await c.call_tool("ping", {"pid": 99999})
        assert missing.is_error
        assert NO_INSTANCE_PID_TEXT.format(pid=99999) in text_of(missing)
        assert "58912" in text_of(missing) and "60688" in text_of(missing)

        for malo in (0, -5, True, "58912"):
            bad = await c.call_tool("ping", {"pid": malo})
            assert bad.is_error
            assert text_of(bad).startswith("[INVALID_PARAMS] ")

    run(world.server(), body)


def test_error_del_plugin_con_varias_instancias_incluye_pid_y_aviso_cruce() -> None:
    world = World(58912, 60688)
    srv = world.server()
    _forzar_version(srv, 58912, "25.1.60.0")
    _forzar_version(srv, 60688, "26.0.12.0")

    async def body(c: Client) -> None:
        # Cargar cache de etiquetas vía instancias.
        await c.call_tool("instancias", {})
        # Sesión 1 usa 58912 sin 'pid'.
        await c.call_tool("seleccionar_instancia", {"pid": 58912})
        ok = await c.call_tool("ping", {})
        assert not ok.is_error

        # Sesión 2 cambia la selección global a 60688; luego una llamada sin 'pid' falla en 60688.
        await c.call_tool("seleccionar_instancia", {"pid": 60688})
        inst_60688 = next(i for i in srv.bridge.selector.instances() if i.pid == 60688)
        client_60688 = srv.bridge.client_for(inst_60688)
        orig_call = client_60688.call

        def fail_not_found(method: str, params: dict[str, Any] | None = None, **kw: Any) -> dict[str, Any]:
            if method == "mover":
                raise PluginError("NOT_FOUND", "No existe ninguna entidad con handle 'FFFF'.")
            return orig_call(method, params, **kw)

        client_60688.call = fail_not_found  # type: ignore[method-assign]

        err = await c.call_tool("mover", {"handles": ["FFFF"], "desplazamiento": [1, 0]})
        assert err.is_error
        msg = text_of(err)
        assert "[instancia PID 60688, AutoCAD 2027 (R26.0)]" in msg
        assert "cambió desde PID 58912" in msg
        assert "pase 'pid' en cada llamada" in msg

    run(srv, body)
