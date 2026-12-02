import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { PENDING_FILES, findPendingFile, parse, summary } from '../lib/pending.mjs';

const sandbox = fs.mkdtempSync(path.join(os.tmpdir(), 'aiet-pending-'));
const projectWith = (name, files) => {
  const dir = path.join(sandbox, name);
  fs.mkdirSync(dir, { recursive: true });
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(dir, file)), { recursive: true });
    fs.writeFileSync(path.join(dir, file), text);
  }
  return dir;
};

const english = '# Pending\n\n## Open\n\n### PEND-001 — First\n- Priority: P1\n\n### PEND-002 — Second\n- Priority: P3\n\n## Resolved\n\n### PEND-003 — Done\n- Priority: P2\n- Resolved: 2026-12-02\n';
const legacy = '# Pendências\n\n## Abertas\n\n### PEND-001 — Primeira\n- Prioridade: P2\n\n## Resolvidas\n\n### PEND-002 — Feita\n- Prioridade: P1\n- Resolvido: 2026-12-02\n';

test('parses the English labels and keeps only Open items in the summary', () => {
  const items = parse(english);
  assert.deepEqual(items.map((i) => [i.id, i.section, i.priority]), [['PEND-001', 'Open', 'P1'], ['PEND-002', 'Open', 'P3'], ['PEND-003', 'Resolved', 'P2']]);
  const dir = projectWith('english', { 'PENDING.md': english });
  assert.deepEqual(summary(dir), { total: 2, P1: 1, P2: 0, P3: 1, P4: 0 });
});

test('parses the legacy Portuguese labels', () => {
  const items = parse(legacy);
  assert.deepEqual(items.map((i) => [i.id, i.section, i.priority]), [['PEND-001', 'Open', 'P2'], ['PEND-002', 'Resolved', 'P1']]);
  const dir = projectWith('legacy', { 'PENDENCIAS.md': legacy });
  assert.deepEqual(summary(dir), { total: 1, P1: 0, P2: 1, P3: 0, P4: 0 });
});

test('lookup order is PENDING.md, docs/PENDING.md, PENDENCIAS.md, docs/PENDENCIAS.md', () => {
  assert.deepEqual(PENDING_FILES, ['PENDING.md', 'docs/PENDING.md', 'PENDENCIAS.md', 'docs/PENDENCIAS.md']);
  const all = projectWith('all', { 'PENDING.md': english, 'docs/PENDING.md': english, 'PENDENCIAS.md': legacy, 'docs/PENDENCIAS.md': legacy });
  assert.equal(findPendingFile(all), 'PENDING.md');
  assert.equal(findPendingFile(projectWith('no-root-english', { 'docs/PENDING.md': english, 'PENDENCIAS.md': legacy })), 'docs/PENDING.md');
  assert.equal(findPendingFile(projectWith('legacy-root', { 'PENDENCIAS.md': legacy, 'docs/PENDENCIAS.md': legacy })), 'PENDENCIAS.md');
  assert.equal(findPendingFile(projectWith('legacy-docs', { 'docs/PENDENCIAS.md': legacy })), 'docs/PENDENCIAS.md');
  assert.equal(findPendingFile(projectWith('none', {})), null);
});

test('PENDING.md wins over a legacy file in the same project', () => {
  const dir = projectWith('both', { 'PENDING.md': english, 'PENDENCIAS.md': legacy });
  assert.equal(summary(dir).total, 2);
});

test('a project without any pending file reports zero; an explicit file overrides the lookup', () => {
  assert.deepEqual(summary(projectWith('empty', {})), { total: 0, P1: 0, P2: 0, P3: 0, P4: 0 });
  const dir = projectWith('explicit', { 'PENDING.md': english, 'custom.md': legacy });
  assert.equal(summary(dir, 'custom.md').total, 1);
});

test.after(() => fs.rmSync(sandbox, { recursive: true, force: true }));
