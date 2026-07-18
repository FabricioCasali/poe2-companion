"""MCP server 'poe2-lore' — ferramentas de consulta de lore para a NARRAÇÃO agentic.

O cronista (Story) roda com este servidor e PODE consultar estas tools quando o contexto que
recebeu vier raso sobre uma pessoa, um chefe, um lugar, uma facção, um tipo de monstro, ou sobre
a própria saga até aqui. Tudo é leitura de dados CURADOS (lore/*.json) + a crônica já escrita do
personagem (%LOCALAPPDATA%/poe2-companion/chronicles/<char>.md) — portanto spoiler-safe por
construção: só devolve o que já é conhecido/aconteceu. Nada de mutação, nada de rede.
"""

from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Any

from mcp.server.fastmcp import FastMCP

mcp = FastMCP("poe2-lore")


def _lore_dir() -> Path:
    env = os.environ.get("POE2_LORE_DIR")
    if env and Path(env).is_dir():
        return Path(env)
    # repo/lore relativo a este arquivo: server/pob_mcp/lore_tools.py -> repo/lore
    return Path(__file__).resolve().parent.parent.parent / "lore"


def _load(name: str) -> dict:
    try:
        return json.loads((_lore_dir() / name).read_text(encoding="utf-8"))
    except OSError:
        return {}


def _match(data: dict, key: str) -> Any:
    """Casa por chave exata (case-insensitive) e pelo prefixo antes da vírgula ('Nome, o título')."""
    if not key:
        return None
    k = key.strip().lower()
    for name, val in data.items():
        if name.startswith("_"):
            continue
        if name.lower() == k or name.lower() == k.split(",")[0].strip():
            return {"nome": name, **val} if isinstance(val, dict) else val
    return None


@mcp.tool()
def lore_person(name: str) -> dict[str, Any]:
    """Detalhe curado de uma PESSOA/NPC (papel, gênero, detalhe, facção). Vazio se desconhecida."""
    return {"result": _match(_load("npcs.json"), name)}


@mcp.tool()
def lore_boss(name: str) -> dict[str, Any]:
    """Detalhe curado de um CHEFE/adversário temível (papel, poderes/mecânicas). Vazio se desconhecido."""
    return {"result": _match(_load("bosses.json"), name)}


@mcp.tool()
def lore_faction(name: str) -> dict[str, Any]:
    """Detalhe curado de uma FACÇÃO/povo (tema, traços). Vazio se desconhecida."""
    return {"result": _match(_load("factions.json"), name)}


@mcp.tool()
def lore_monster(kind: str) -> dict[str, Any]:
    """Detalhe curado de um TIPO DE MONSTRO (descrição, facção). Vazio se desconhecido."""
    return {"result": _match(_load("monsters.json"), kind)}


@mcp.tool()
def lore_place(code_or_name: str) -> dict[str, Any]:
    """Lugar por CÓDIGO de área (ex.: MapVaalFactory) do areas.json; senão tenta o world.json."""
    return {"result": _match(_load("areas.json"), code_or_name) or _match(_load("world.json"), code_or_name)}


@mcp.tool()
def lore_world(act_or_key: str) -> dict[str, Any]:
    """Lore da REGIÃO/ATO do mundo (região, situação, figuras, monstros). Chaves: '1','2','3','endgame'."""
    return {"result": _match(_load("world.json"), act_or_key)}


@mcp.tool()
def saga_recall(character: str, last: int = 6) -> dict[str, Any]:
    """As últimas passagens já escritas da crônica do personagem (memória durável da saga).

    Use para lembrar detalhes do que já aconteceu e manter continuidade/voz sem se contradizer.
    Só devolve o passado (spoiler-safe). Args: character (nome), last (quantas passagens, padrão 6).
    """
    base = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    safe = "".join(c if c not in '<>:"/\\|?*' else "_" for c in (character or "")).strip() or "personagem"
    path = Path(base) / "poe2-companion" / "chronicles" / f"{safe}.md"
    try:
        text = path.read_text(encoding="utf-8")
    except OSError:
        return {"character": character, "passages": []}
    # cada passagem começa com um comentário de metadado '<!-- ts · loc -->'; pega a prosa de cada bloco
    parts = [p for p in text.split("<!-- ") if "-->" in p]
    passages = []
    for part in parts[-max(1, last):]:
        body = part.split("-->", 1)[1]
        # remove headings de capítulo/markdown decorativos
        body = "\n".join(l for l in body.splitlines() if not l.lstrip().startswith(("#", "<!--chapter"))).strip()
        if body:
            passages.append(body)
    return {"character": character, "passages": passages}


def main() -> None:
    mcp.run()


if __name__ == "__main__":
    main()
