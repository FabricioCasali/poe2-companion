---
description: Registra uma tarefa/feature no backlog (backlog/) já no schema, a partir de uma frase.
argument-hint: <descrição da tarefa ou feature>
---

Crie um item de **feature** (ou `chore`, se for manutenção interna sem valor de produto direto) no backlog a partir
desta descrição do usuário:

$ARGUMENTS

Passos:
1. Escolha o tipo (`feature` para valor ao jogador; `chore` para refactor/infra/tooling). Derive um título curto
   (≤ 8 palavras) e rode:
   `node scripts/backlog.mjs new <feature|chore> "<título>"`
   Isso cria `backlog/<ID>-<slug>.md` e regenera o índice.
2. Edite o frontmatter com o que der pra inferir: `area`, `pillar` (um dos 6 de `direcao.md`), `severity`,
   `source: ideia`. No corpo, escreva **Contexto** (o problema/valor), um **Escopo** enxuto (o que entra), e um
   **Critério de aceite** verificável. Não infle escopo — corte é trabalho do `po` no grooming.
3. Rode `node scripts/backlog.mjs index` se editou o frontmatter.
4. Responda com o ID e o caminho, em uma linha. Não comece a implementar — o `po` grooma e a esteira executa depois.
