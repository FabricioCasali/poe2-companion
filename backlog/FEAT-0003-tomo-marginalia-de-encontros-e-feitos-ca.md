---
id: FEAT-0003
type: feature
status: groomed
area: ws-contract
pillar: self-story
severity: med
created: 2026-07-25
closed: null
source: ideia
---

# Tomo: marginalia de encontros e feitos + capitulos por ato (WS delta)

## Contexto / repro
Segunda fatia do porte do Tomo. Depende da casca visual entregue por FEAT-0002.
Aqui entram os elementos do Tomo que **exigem que o dado chegue à UI** — o serviço já tem o dado
(beats/`NpcLore`, feats/`BossLore`, atos via `SagaArc.Build`), mas ele **não viaja** no payload atual
`story-history` (`entries:[{ts, location, text}]`, ver `CompanionSocket.cs:414`). Logo, **há delta de
contrato WS** (enriquecer a entry / mensagem nos dois lados — invariante crítico #1 do CLAUDE.md).

### Escopo — ENTRA
- **Marginália por página:** "Encontros ✦" (NPCs/beats) e "Feitos de Armas ☠" (chefes/feats),
  ancorados na(s) passagem(ns) da página. Exige o dado de beats/feats viajar associado à passagem.
- **Capítulos por ato** (se decisão (b) escolher ato): ato viaja por entry; capítulo corrente marcado,
  atos futuros renderizados "bloqueados" com placeholder "Névoa".

### Escopo — FICA DE FORA
- Casca do livro, paginação, nav, virada, faixa-título, pena — tudo em FEAT-0002.
- Afinar a **granularidade da prosa** (motor de narração) — ver decisão (c); recomendação é **manter**
  o grão atual (por excursão/interlúdio) por ora. Mexer no motor é caro/arriscado — fora desta rodada.

### Preserva (não regride)
Streaming ao vivo, ChronicleStore/`.md` fonte de verdade, gates (replay não narra, Uncertain pulado),
export. O enriquecimento é **aditivo** ao payload — clientes antigos ignoram campos novos.

## Critério de aceite
- [ ] Delta de contrato WS documentado e aplicado **nos dois lados** (`CompanionSocket.cs` emite; `renderer.js`
      consome no `switch(m.type)`), campos novos aditivos (não renomeia/quebra `story-history`).
- [ ] Cada página do Tomo mostra a marginália das passagens daquela página: "Encontros ✦" e "Feitos ☠",
      só quando há dado; página sem encontros/feitos não mostra seção vazia.
- [ ] Encontros derivam de beats/`NpcLore`; feitos de `BossLore`/feats — associados à passagem correta.
- [ ] Se (b)=por ato: capítulos agrupam por ato, corrente marcado, atos futuros "Névoa" bloqueados.
- [ ] Testes xUnit cobrem o enriquecimento (associação beat/feat→passagem/ato); suíte verde.
- [ ] Replay de boot não dispara narração; passagens Uncertain seguem puladas.
- [ ] `dotnet build` 0 erros, `dotnet test` verde, app sobe, health 200 (gate verify-regression).

## Design de referência (Open Design, projeto 9ddbb642-...)
- `overlay-poe-redesign.html` / `story-livro.html` (marginália ✦/☠ e capítulos com atos bloqueados).
- `backend-spec.md` (contratos) para o desenho do delta.
- **Pendente:** ux-designer especifica o layout da marginália por página e do capítulo bloqueado "Névoa".

## Etapas da esteira
ux-designer (layout marginália + capítulo Névoa) → **CRIVO DO FABRICIO** → solution-architect (delta WS
nos dois lados + plano de testes) → service-dev → tester → renderer-dev → reviewer → verify-regression.
