---
description: Registra um bug no backlog (backlog/) já no schema, a partir de uma frase.
argument-hint: <descrição do bug>
---

Crie um item de **bug** no backlog do projeto a partir desta descrição do usuário:

$ARGUMENTS

Passos:
1. Derive um título curto (≤ 8 palavras) da descrição e rode:
   `node scripts/backlog.mjs new bug "<título>"`
   Isso cria `backlog/<ID>-<slug>.md` com o schema e já regenera o índice.
2. Edite o arquivo criado para preencher o frontmatter com o que der pra inferir da descrição:
   - `area`: renderer | service | ws-contract | assist | ocr | narration (o mais provável).
   - `pillar`: um dos 6 pilares (lore | self-story | assistente | trade | codex | statistics), se aplicável.
   - `severity`: low | med | high.
   - `source`: `regressao` se soar como algo que já funcionava e quebrou; senão `ideia`.
   No corpo, escreva **Contexto / repro** com o que o usuário relatou (passos, o que esperava × o que aconteceu)
   e um **Critério de aceite** verificável. Não invente detalhes que o usuário não deu — deixe lacunas explícitas
   para o `po` completar no grooming.
3. Rode `node scripts/backlog.mjs index` de novo se editou o frontmatter.
4. Responda com o ID criado e o caminho do arquivo, em uma linha. Não comece a corrigir o bug agora —
   isso é só a captura; o `po` grooma e a esteira executa depois.
