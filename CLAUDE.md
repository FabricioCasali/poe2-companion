# PoE2 Companion — guia do repositório

Overlay/companion utilitário pra **Path of Exile 2**. Dois processos:
- **App Electron** (`app/`) — janela transparente, topmost, click-through. Faz *spawn* do serviço C#.
- **Serviço C# .NET 10** (`service/`) — ASP.NET minimal API. Conversa com o app por **WebSocket `ws://127.0.0.1:8848/ws`**.

Fonte de estado do jogo = `Client.txt` (parser multilíngue pt-BR/en) + API oficial GGG + OCR do painel do mapa.
Persistência em JSON sob `%LOCALAPPDATA%/poe2-companion/`. Sem SQLite. **Engine Lua do PoB nunca é reescrita.**

Visão e pilares: ver `direcao.md`. Backlog: ver `backlog/_index.md`. Convenções detalhadas: ver `CONVENTIONS.md`.

---

## As 3 regras críticas (é o que impede regressão)

1. **Contrato WS sincronizado nos dois lados.** O serviço emite `new { type = "..." }`
   (`service/Api/CompanionSocket.cs`, camelCase/`JsonSerializerDefaults.Web`); o renderer consome num
   `switch (m.type)` em `app/renderer/renderer.js:294` (~42 casos). Mudar/renomear um `type` ou o shape de uma
   mensagem **num lado quebra o outro sem erro de compilação**. Toda mudança de WS toca **os dois arquivos**.
2. **Nunca reescrever `renderer.js` (~112 KB) nem `index.html` (~87 KB) inteiros.** São scripts planos gigantes.
   Sempre **Grep → Edit cirúrgico**. Reescrita em massa é a causa nº1 de "implementa e quebra outra coisa".
3. **Nada é "pronto" sem build + testes verdes.**
   `dotnet build "service/PoeCompanion.Service.csproj"` (0 erros) **e**
   `dotnet test "tests/PoeCompanion.Tests/PoeCompanion.Tests.csproj"` (tudo verde) antes de entregar.

TFM do C#: `net10.0-windows10.0.19041.0` (a DLL sai em `service/bin/Debug/net10.0-windows.../`).
Subir tudo: `cd app && npm start` (compila/spawna o serviço; health em `http://127.0.0.1:8848/health`).
Derrubar órfãos: `powershell -NoProfile -Command "Stop-Process -Name electron,dotnet -Force -ErrorAction SilentlyContinue"`.

---

## Esteira de subagentes (`.claude/agents/`)

Trabalho não-trivial passa por uma esteira de papéis, cada um em contexto isolado, devolvendo um **handoff curto**
(não diffs gigantes) pro próximo. Ordem base:

`PO → (ux-designer) → solution-architect → service-dev → renderer-dev → tester → reviewer → [verify-regression]`

| Papel | Agente | O que faz |
|---|---|---|
| PO | `po` | Mantém a rota (`direcao.md`/`BACKLOG.md`/planos), consulta o **Open Design** na definição, enquadra a feature e diz **quais etapas rodar** |
| UX | `ux-designer` | Desenha/itera no Open Design, entrega spec pro Web Dev (só quando há impacto de UX) |
| Arquiteto | `solution-architect` | Desenha a solução, o **delta de contrato WS**, as invariantes e o **plano de testes**. Não implementa |
| C# Dev | `service-dev` | Implementa o backend conforme o Arquiteto; build+`dotnet test` verde |
| Web Dev | `renderer-dev` | Implementa a view conforme o ux-designer; edições cirúrgicas |
| Tester | `tester` | Escreve/garante os testes xUnit conforme o plano; aciona o gate |
| Revisor | `reviewer` | Revisa contra as convenções, checa drift de contrato WS, **atualiza este arquivo e `CONVENTIONS.md`** |
| Gate | `verify-regression` | Barreira mecânica: build → test → sobe app → health 200 → drift de contrato |

### Regra de pulo (o loop principal escolhe o subconjunto)
- **Backend puro** (parser, narração, char, gemas): PO → Arquiteto → service-dev → tester → reviewer. *(pula ux + renderer-dev)*
- **Só view** (layout, painel, sem novo dado): PO → ux-designer → renderer-dev → reviewer. *(pula Arquiteto se não muda contrato; sem tester — o front não tem teste, valida rodando o app)*
- **Feature completa** (toca contrato WS): todos, incluindo ux-designer se tiver tela nova.
- **Ajuste trivial** (typo, string): direto ao dev de domínio + reviewer.

### Gate de UX (aprovação do usuário antes de codar)
Sempre que a esteira incluir o `ux-designer`, o design é feito **no Open Design** (MCP `open-design`) e o
loop principal **PARA depois do spec**: apresenta o design ao usuário e só aciona `renderer-dev`/`service-dev`
depois da aprovação explícita dele. Sem crivo do usuário, não se escreve código de view.

---

## Backlog de tasks/bugs (`backlog/`)

Fila **arquivo-por-item**; a fonte de verdade são os arquivos, o `backlog/_index.md` é **gerado** (não edite à mão).
Ciclo: `inbox` → (PO grooma) `groomed` → (esteira) `in-progress` → (**gate verde + SHA** → reviewer fecha) `done`.
Fechar é parte do Definition of Done — item não fica "aberto" depois de feito nem vira "done" sem prova.
- Novo item: `node scripts/backlog.mjs new <bug|feature|chore> "<título>"` · regenerar índice: `... index`.
- Captura rápida: `/bug` e `/task` no Claude Code; e (quando pronto) hotkey no overlay grava em `backlog/inbox/`.
- Schema e ciclo completos: `backlog/README.md` e `CONVENTIONS.md` §6.

## Invariantes que não se quebra (o Arquiteto guarda)

- **Identidade do char é server-side, e é auto-only.** Não reinvestigar via filesystem (já descartado —
  `BACKLOG.md`). Caminho é a API da conta. **A UI nunca oferece troca manual** (sem combo/pin/"novo
  personagem" — decisão de produto, BUG-0001): trocar de char é logar nele no jogo; a barra "Agora"
  mostra o char detectado como **texto só-leitura**. O servidor resolve o char em cada handler via
  `state.CurrentCharacter()` como fallback quando o payload não traz `character` (detalhe por handler
  em `CONVENTIONS.md` §4).
- `GameState` serializa acesso por um `_lock` único; **observers disparam fora do lock** e são "enqueue-only, nunca async/LLM".
- Replay de boot (~41k eventos) **não dispara** detecção de troca de char (só o caminho ao vivo).
- **Quarentena de troca de char tem gate de frescor (BUG-0002).** Durante a janela de relog suspeito
  (`GameState.MarkSwitchSuspected`), uma reconfirmação por `NoteApiCurrent` só vale se o timestamp da
  observação for **mais novo** que o início da quarentena — `ApiCurrent`/`ApiCurrentAt` da API são
  *sticky* (podem apontar o char anterior por minutos), então reconfirmar com dado stale drenaria a
  crônica/stats/cicatrizes pro char errado.
- OCR descarta captura sobreposta (não enfileira); envio WS por socket é serializado por `SemaphoreSlim(1,1)`.
- **Salvaguarda de quarentena drena um palpite, não uma confirmação (BUG-0003).** Ao estourar o cap/tempo,
  o evento drena marcado `ChronicleEntry.Uncertain = true` (aditivo, default `false`) — pula cicatriz e
  narração, mas ainda credita playtime. Detalhe completo (incl. os dois domínios de relógio que nunca se
  comparam, CHORE-0002) em `CONVENTIONS.md` §1.
