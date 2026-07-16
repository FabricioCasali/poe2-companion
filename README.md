# PoE2 Companion — overlay HUD + engine PoB

Um **hub full-screen** que abre no **F6** sobre o Path of Exile 2, com uma barra de módulos:

- **Lore** — perguntas de história **sem spoiler**, travadas no seu ponto de progresso.
- **Assistente** — **coaching da sua build**: importa o personagem (ou um share code/link
  pobb.in), roda o engine do Path of Building e diz o que melhorar, com os números por trás.
- **Codex** — dossiê sem spoiler dos NPCs que você encontrou.
- **Agora** (faixa do topo) — onde você está, mortes recentes, quem apareceu.
- **Item Check** — Ctrl-C num item no jogo e leia o texto.
- **Story** / **Trade** — em breve.

Este repo é **self-contained**: traz o overlay **e** uma cópia do engine PoB, então roda
**sem Docker** (LuaJIT nativo bundlado). O servidor MCP "puro" do PoB2 vive noutro repo.

## Arquitetura

```
Electron (overlay full-screen + hotkey F6)              app/
  hub: faixa Agora (topo) · dock (rodapé) · painel que sobe
    │  WebSocket (localhost:8848)
    ▼
C#/.NET service                                         service/
  ├─ LogWatcher        → segue o Client.txt do PoE2
  ├─ LoreGate          → fronteira de progresso + beats + prompt gated (Lore)
  ├─ Chronicle         → timeline da jornada + contexto "Agora"
  ├─ CharacterTracker  → detecta o personagem logado (level-up/morte no log)
  ├─ ILlmProvider      → ClaudeCliProvider: `claude -p` na ASSINATURA (Lore, sem MCP)
  └─ IAssistProvider   → CliAssistProvider: `claude -p --mcp-config` (Assist, agêntico)
                              │
                              ▼
       pob_mcp (Python) ──► engine PoB headless                  server/ · engine/ · fork/
         `luajit mcp_entry.lua`  (nativo, sem Docker)
```

O Lore fala **direto** com o LLM (assinatura, sem MCP). O **Assistente** roda o `claude`
como agente sobre o MCP `path-of-building-2`: o modelo chama sozinho
`import_character`/`import_build`/`calc_stats`/`get_defenses`/`optimize_supports`/
`optimize_runes` e fundamenta o conselho. Cada tool aparece como status ao vivo no painel.

> **Dev vs. produto final:** hoje o LLM é o `claude` CLI (assinatura, sem custo de API).
> As costuras `ILlmProvider` (Lore) e `IAssistProvider` (Assist) permitem trocar por um
> provider via **Claude API** depois — o C# roda o loop de tools sobre o **mesmo** pob_mcp,
> sem tocar na UI nem no engine. Veja `service/Assist/IAssistProvider.cs`.

## Pré-requisitos

- **.NET 10 SDK** (`dotnet --version`)
- **Node 20+** e **npm** (para o Electron)
- **Python 3.11+** e **git** (o engine PoB roda via `python -m pob_mcp.server` + LuaJIT)
- **Claude Code** logado na assinatura (`claude auth status` — sem `ANTHROPIC_API_KEY`)
- **PoE2** em **janela sem borda** (borderless/windowed) — overlays não aparecem sobre
  fullscreen exclusivo.
- Para importar o **personagem ao vivo** no Assist: login na conta GGG (feito uma vez pelo
  MCP; o token fica em cache). Sem login, cole um **share code / link pobb.in** da build.
- **Docker NÃO é necessário** (modo `native` é o padrão). Um `luajit.exe` já vem em
  `vendor/luajit/`; em Linux/macOS instale `luajit` no PATH ou use `POB2_ENGINE_MODE=docker`.

## Configuração

Edite `app/config.json`:

```json
{
  "clientTxtPath": "H:/SteamLibrary/steamapps/common/Path of Exile 2/logs/Client.txt",
  "model": "sonnet",
  "hotkey": "F6",
  "serviceUrl": "http://127.0.0.1:8848",
  "spawnService": true
}
```

- `clientTxtPath` — caminho do seu `Client.txt`.
- `model` — modelo do **Lore** (`sonnet` padrão). O **Assist** usa `opus` por padrão
  (`Companion:AssistModel` em `service/appsettings.json`).
- `spawnService: true` — o app sobe o serviço C# sozinho.

## Rodando

1. **Engine PoB** (uma vez): clona o fork do Path of Building e prepara o LuaJIT/venv.
   ```bash
   ./setup.sh      # ou ./setup.ps1 no Windows
   ```
2. **Build do serviço** (uma vez): `cd service && dotnet build -c Debug`
3. **Instalar o Electron** (uma vez): `cd app && npm install`
4. **Iniciar o overlay**: `cd app && npm start` (sobe o serviço junto; o hub nasce escondido)
5. **No jogo**, aperte **`F6`**. No dock: `Lore · Story · Trade · Assist · Codex · Item`.
   - **Lore/Assist:** `Enter` envia. `Esc` fecha o painel/hub; clicar na área vazia fecha.
   - **Assist:** o chip mostra o personagem detectado. "trocar / colar código" abre um campo
     para digitar outro personagem ou colar um share code. O primeiro run sobe o engine
     (leva alguns segundos).

### Rodar o serviço separado (opcional)

```bash
cd service/bin/Debug/net10.0
Companion__ClientTxtPath="H:/.../Path of Exile 2/logs/Client.txt" dotnet PoeCompanion.Service.dll
# health:  curl http://127.0.0.1:8848/health
```

## Testes

```bash
cd tests/PoeCompanion.Tests && dotnet test   # port do log/lore + CharacterTracker
```

O engine PoB tem testes de fidelidade em `server` (rodam contra o modo `native` ou `docker`).

## Protocolo WebSocket (`/ws`)

Cliente → serviço:
- `{"type":"state"}` · `{"type":"context"}` · `{"type":"timeline"}`
- `{"type":"ask","question":"...","model":"..."}` → Lore (gated)
- `{"type":"assist","question":"...","code":"...","character":"...","model":"..."}` → coaching
  (`code`, `character` e `model` opcionais)
- `{"type":"assist-status"}` → preflight (engine/login prontos? qual personagem detectado?)

Serviço → cliente:
- `{"type":"state",...}` · `{"type":"context",...}` · `{"type":"timeline",...}`
- `{"type":"assist-status","ready":bool,"mcp":bool,"login":bool,"character":{"name","cls"}|null}`
- `{"type":"start","frontier":"..."}` · `{"type":"chunk","text":"..."}`× · `{"type":"done"}`
- `{"type":"status","text":"..."}` → atividade de ferramenta ao vivo (Assist)
- `{"type":"error","message":"..."}`

## Notas

- **Anti-spoiler (Lore):** a fronteira é monotônica e as respostas são ancoradas nos beats
  que o jogo comprovadamente te mostrou.
- **Detecção de personagem:** vem dos eventos de level-up/morte no `Client.txt`. Um char no
  nível máximo que não sobe nem morre pode ficar defasado — por isso dá pra sobrescrever
  (nome ou share code) e o coach cruza com a lista real da conta.
- **ToS:** só lemos o `Client.txt` (arquivo que o próprio cliente escreve) — nada de leitura
  de memória. Sancionado pela GGG.
- **Engine sem Docker:** `POB2_ENGINE_MODE=native` (padrão) roda `luajit mcp_entry.lua`
  direto; `docker` é fallback. `POB2_LUAJIT=<caminho>` aponta um luajit específico.
