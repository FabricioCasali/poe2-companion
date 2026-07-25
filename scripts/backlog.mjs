#!/usr/bin/env node
// Gerador do backlog do PoE2 Companion. Sem dependências.
//   node scripts/backlog.mjs new <bug|feature|chore> "<título>"   → cria item com id monotônico
//   node scripts/backlog.mjs index                                 → (re)gera backlog/_index.md
// A fonte de verdade são os arquivos em backlog/ (e backlog/inbox/). O _index.md é derivado.

import { readFileSync, writeFileSync, readdirSync, existsSync, mkdirSync } from 'node:fs';
import { join, dirname, basename } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const BACKLOG = join(ROOT, 'backlog');
const INBOX = join(BACKLOG, 'inbox');

const PREFIX = { bug: 'BUG', feature: 'FEAT', chore: 'CHORE' };
const STATUS_ORDER = ['inbox', 'groomed', 'in-progress', 'done', 'wontfix'];

function ensureDirs() {
  if (!existsSync(BACKLOG)) mkdirSync(BACKLOG, { recursive: true });
  if (!existsSync(INBOX)) mkdirSync(INBOX, { recursive: true });
}

// Lê o frontmatter YAML simples (key: value) do topo de um .md.
function parseFrontmatter(text) {
  const m = text.match(/^---\r?\n([\s\S]*?)\r?\n---/);
  if (!m) return null;
  const fm = {};
  for (const line of m[1].split(/\r?\n/)) {
    const kv = line.match(/^([A-Za-z_][\w-]*):\s*(.*)$/);
    if (kv) fm[kv[1]] = kv[2].trim();
  }
  return fm;
}

// Coleta todos os itens (backlog/*.md exceto _*.md, e inbox/*.md).
function collect() {
  ensureDirs();
  const files = [];
  for (const f of readdirSync(BACKLOG)) {
    if (f.endsWith('.md') && !f.startsWith('_')) files.push(join(BACKLOG, f));
  }
  if (existsSync(INBOX)) {
    for (const f of readdirSync(INBOX)) {
      if (f.endsWith('.md')) files.push(join(INBOX, f));
    }
  }
  const items = [];
  for (const path of files) {
    const fm = parseFrontmatter(readFileSync(path, 'utf8'));
    if (!fm || !fm.id) continue;
    items.push({ ...fm, _file: basename(path), _inInbox: path.includes(join('backlog', 'inbox')) });
  }
  return items;
}

function nextId(type) {
  const prefix = PREFIX[type];
  if (!prefix) throw new Error(`tipo inválido: ${type} (use bug|feature|chore)`);
  let max = 0;
  for (const it of collect()) {
    const m = (it.id || '').match(new RegExp(`^${prefix}-(\\d+)$`));
    if (m) max = Math.max(max, parseInt(m[1], 10));
  }
  return `${prefix}-${String(max + 1).padStart(4, '0')}`;
}

function slugify(s) {
  return s.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '')
    .replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);
}

function today() {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

function cmdNew(type, title) {
  if (!title) throw new Error('faltou o título: node scripts/backlog.mjs new <tipo> "<título>"');
  ensureDirs();
  const id = nextId(type);
  const file = `${id}-${slugify(title)}.md`;
  const path = join(BACKLOG, file);
  const body = `---
id: ${id}
type: ${type}
status: inbox
area:
pillar:
severity: med
created: ${today()}
closed: null
source: ideia
---

# ${title}

## Contexto / repro


## Critério de aceite
- [ ]
`;
  writeFileSync(path, body, 'utf8');
  console.log(`criado: backlog/${file}`);
  cmdIndex();
}

function cmdIndex() {
  const items = collect();
  const byStatus = Object.fromEntries(STATUS_ORDER.map((s) => [s, []]));
  for (const it of items) (byStatus[it.status] || (byStatus[it.status] = [])).push(it);

  const openCount = items.filter((i) => !['done', 'wontfix'].includes(i.status)).length;
  const lines = [
    '<!-- GERADO por scripts/backlog.mjs — não edite à mão. Rode: node scripts/backlog.mjs index -->',
    '# Backlog — índice',
    '',
    `Fonte de verdade = os arquivos em \`backlog/\`. **${openCount} item(ns) em aberto** de ${items.length} total.`,
    '',
  ];
  for (const status of STATUS_ORDER) {
    const rows = byStatus[status] || [];
    if (!rows.length) continue;
    lines.push(`## ${status} (${rows.length})`, '');
    lines.push('| id | tipo | sev | área | pilar | título |');
    lines.push('|---|---|---|---|---|---|');
    for (const it of rows.sort((a, b) => (a.id > b.id ? 1 : -1))) {
      const title = it._file.replace(/^[A-Z]+-\d+-/, '').replace(/\.md$/, '').replace(/-/g, ' ');
      lines.push(`| ${it.id} | ${it.type || ''} | ${it.severity || ''} | ${it.area || ''} | ${it.pillar || ''} | ${title} |`);
    }
    lines.push('');
  }
  writeFileSync(join(BACKLOG, '_index.md'), lines.join('\n'), 'utf8');
  console.log(`índice atualizado: backlog/_index.md (${openCount} aberto / ${items.length} total)`);
}

const [, , cmd, ...rest] = process.argv;
try {
  if (cmd === 'new') cmdNew(rest[0], rest.slice(1).join(' '));
  else if (cmd === 'index') cmdIndex();
  else {
    console.log('uso: node scripts/backlog.mjs new <bug|feature|chore> "<título>"  |  index');
    process.exit(1);
  }
} catch (e) {
  console.error('erro:', e.message);
  process.exit(1);
}
