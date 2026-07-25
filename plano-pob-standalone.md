# Plano — PoB self-contained para o overlay open-source

## Objetivo
Distribuir o overlay como software aberto onde **o usuário instala só o app** — sem
dependências que ele não teria (Docker, Python, CLI `claude`). Hoje a cadeia do Assist é:

```
Overlay C# → CLI `claude` (headless, 1/req) → MCP server (Python, stdio)
           → PobEngine (Python) → docker run luajit → mcp_entry.lua (PoB Lua)
```

Três dependências de usuário final a eliminar: **Docker**, **Python**, **CLI `claude`**.
Diagramas de referência (flowforge): `mcp-pob-arquitetura` (as-is), `mcp-sem-docker`,
`mcp-o-que-reescreve`.

Regra de ouro que atravessa tudo: **o motor PoB (~590k linhas Lua: `mcp_entry.lua` +
`HeadlessWrapper.lua` + fork) NUNCA é reescrito.** Ele continua sendo dirigido via um
binário Lua + protocolo JSON linha-a-linha por stdin/stdout, exatamente como hoje.
Reescrever isso = reimplementar PoE2. Só a **casca fina** (~2.4k linhas Python) muda.

---

## Parte A — Tirar o Docker (FEITO)

Status: **implementado e validado** (34 testes verdes em host mode; Docker fora do caminho).

Docker nunca foi arquitetural — foi conveniência de dev ("não brigar com deps no Windows",
`VIABILIDADE-MCP-PoB2.md`). O `HeadlessWrapper.lua` roda com um interpretador Lua padrão;
no headless a GUI, a rede e `Inflate`/`Deflate` estão stubados, então o motor só precisa de
**LuaJIT + `dkjson` (lua puro, já vendorizado)**.

Mudança (no repo `poe2 - path of building MCP`, `server/pob_mcp/engine.py`):
- `PobEngine` ganhou modo **host** (default via `auto`) além do `docker`.
- `_find_luajit()`: `POB_LUAJIT` → binário empacotado `fork/runtime/bin/<os>/luajit(.exe)`
  → `luajit` no PATH.
- `_effective_mode()`: `auto` prefere host (se achar luajit), senão docker.
- `_host_spec()`: roda `luajit mcp_entry.lua` com `cwd=fork/src`, `LUA_PATH`/`LUA_CPATH`
  relativos a `runtime/` e `CI=true`. Mesmo processo persistente, mesmo protocolo JSON.
- `POB_ENGINE_MODE=host|docker` e `POB_LUAJIT` como overrides. README atualizado.

Para empacotar de fato: colocar um `luajit` por SO em `fork/runtime/bin/<win|mac|linux>/`
(binário MIT, ~1 MB, redistribuível) — o `_find_luajit()` já procura ali primeiro.
Alternativa mais limpa: `luastatic`/`luajit -b` num único executável por SO.

**A remove Docker, mas Python e o CLI `claude` continuam.** Isso é o B.

---

## Parte B — Absorver a ponte no serviço C# (DOCUMENTADO — a decidir/implementar)

### O que move vs. o que fica
| | Linhas | Destino |
|---|---|---|
| Ponte Python (`server.py`, `engine.py`, `optimizer.py`, `trade.py`, `poe_oauth.py`, `share_code.py`, `fetch.py`, `poe_api.py`) | ~2.400 | **reescreve em C#** |
| Motor PoB (`mcp_entry.lua` + `HeadlessWrapper` + fork) | ~590.730 | **fica em Lua, intocado** |
| `luajit` | binário | empacotado (da Parte A) |

É 0,4% de casca contra 99,6% de motor. "Reescrever em C#" = mover só o glue.

### O que a ponte faz (e vira código C#)
- **Processo do engine** (`engine.py`): spawn do `luajit`, laço de leitura, protocolo JSON
  linha-a-linha, drenagem de stderr, espera do sentinel `MCP_ENTRY_READY`, lock serializando
  chamadas. → um `PobEngineClient` em C# (o serviço já faz `Process` + stdio + JSON).
- **Catálogo de operações** (`server.py`): import_build/calc_stats/get_defenses/list_skills/
  list_items/get_equipped/set_config/simulate_item/optimize_supports/optimize_runes/…
  → métodos do `PobEngineClient` que só montam o `{cmd,...}` e devolvem o `result`.
- **Otimizadores** (`optimizer.py`): a lógica de varrer suportes/runas usando as primitivas
  `swap_gem`/`remove_gem`/`list_compatible_supports` do engine. → porta direta em C#.
- **GGG/rede** (`poe_oauth.py`, `poe_api.py`, `fetch.py`, `share_code.py`, `trade.py`):
  OAuth (refresh single-use do token), listar personagens, baixar share code (pobb.in),
  decodar o code base64→XML, trade/price-check. → o serviço C# **já tem** `PoeAccount`
  (OAuth + token.json compartilhado com o pob_mcp) e `TradeService`; boa parte é
  consolidação, não código novo.

### As tools de mutação (destravar o "trocar gema no PoB")
Ao portar `server.py`, **expor os handlers que já existem no `mcp_entry.lua`** e hoje não
têm porta: `set_main_skill`, `add_support`, `swap_gem`, `remove_gem`, `set_gem`,
`equip_item`. Com eles o Assist monta a variante de fato (ex.: versão de veneno) e roda
`calc_stats` — número real, não estimado. Semântica what-if vs. persistir (default restaura,
espelhando `simulate_item`). Ver também o ajuste no `prompts/assist-system.txt` (ensinar o
fluxo de variante + distinção exato/aproximado).

### O agente LLM — decisão à parte (não resolvida por mover a ponte)
Portar a ponte **não** elimina o CLI `claude`. Duas rotas:
- **B1** — o serviço C# vira um **servidor MCP** (stdio/HTTP) que o CLI `claude` consome.
  Mantém o loop de agente no CLI; o usuário ainda precisa do CLI + login. Menos mudança.
- **B2** — o serviço C# chama a **API da Anthropic direto** (tool-use) e ele mesmo executa
  as tools batendo no `luajit`. Remove o CLI também → **o mais self-contained**. Exige
  implementar o loop de tool-use em C# e **decidir o modelo de billing** (BYO-key do
  usuário? provider embutido? key própria com cota?).

Matriz de dependências:

| Dep no usuário | A (host) | B1 | B2 |
|---|---|---|---|
| Docker | ✅ eliminado | ✅ | ✅ |
| Python | ❌ ainda | ✅ eliminado | ✅ eliminado |
| CLI `claude` | ❌ ainda | ❌ ainda | ✅ eliminado |

**Destino recomendado: B2** — o único "instala o overlay e pronto". A trava real de B2 não é
técnica, é a **decisão de billing do LLM**.

### Estratégia de migração (risco baixo)
1. **Golden tests do contrato JSON**: gravar N pares (request → response) do engine hoje
   (via Python) e reproduzir 1:1 no `PobEngineClient` C#. O protocolo é estável e determinístico
   (mesma build → mesmos números), então dá pra validar a ponte C# contra a Python.
2. **Portar por fatias**, começando pelo núcleo (spawn + protocolo + import/calc), depois
   otimizadores, depois GGG/trade (reusando `PoeAccount`/`TradeService`).
3. **Rodar as duas pontes em paralelo** atrás de uma flag até o C# bater com o Python em todos
   os goldens; então aposentar o Python.
4. Escolher B1 ou B2 **antes** de mexer no `CliAssistProvider` — se for B2, é a hora de dobrar
   o servidor MCP inteiro pra dentro do serviço e já resolver o loop de tool-use.

### Riscos / pontos de atenção
- **token.json compartilhado** com o pob_mcp (refresh single-use do OAuth) — o C# `PoeAccount`
  já lida com o gate; ao consolidar, garantir um só dono do refresh pra não gastar o
  refresh_token em corrida (já é um cuidado existente no `PoeAccount`).
- **Estabilidade do protocolo Lua**: manter o contrato `{id,cmd,...}`→`{ok,result}` como a
  fronteira; não acoplar o C# a internals do PoB.
- **Empacotamento do luajit** por SO (Parte A) é pré-requisito de qualquer rota.
- **POESESSID** (trade) e rate limit da API de char — já tratados no serviço C# atual.

---

## Sequência recomendada
1. **A — empacotar o luajit** por SO em `fork/runtime/bin/<os>/` (o código já procura lá). [A lógica está FEITA]
2. **Decidir B1 vs B2** — depende só da política de LLM/billing do produto.
3. **B — golden tests + portar a ponte por fatias**, aposentando o Python ao bater tudo.
4. Ao portar, **expor as tools de mutação** + atualizar o `assist-system.txt`.
