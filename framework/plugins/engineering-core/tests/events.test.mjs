import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const hooks = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'hooks');
const sandbox = fs.mkdtempSync(path.join(os.tmpdir(), 'aiet-events-'));
const state = path.join(sandbox, 'state');
const project = path.join(sandbox, 'project');
fs.mkdirSync(path.join(project, '.claude'), { recursive: true });
fs.writeFileSync(path.join(project, '.claude', 'ai-engine.json'), JSON.stringify({ profiles: ['dotnet'] }));
fs.writeFileSync(path.join(project, 'PENDING.md'), '# Pending\n\n## Open\n\n### PEND-001 — Test\n- Priority: P1\n\n## Resolved\n');

const run = (event, input, extraEnv = {}) =>
  spawnSync(process.execPath, [path.join(hooks, 'events.mjs'), event], {
    input: JSON.stringify({ session_id: 'E', cwd: project, ...input }),
    encoding: 'utf8',
    env: { ...process.env, CLAUDE_PROJECT_DIR: project, AI_ENGINE_STATE_DIR: state, AIET_DISABLE_SESSION_SYNC: '1', ...extraEnv },
  });

test('stop blocks once after a code edit with no validation', () => {
  run('post-tool', { tool_name: 'Edit', tool_input: { file_path: path.join(project, 'src', 'A.cs') } });
  const first = run('stop', {});
  assert.equal(JSON.parse(first.stdout).decision, 'block');
  assert.equal(run('stop', {}).stdout, '', 'does not repeat the block for the same edit (no loop)');
});

test('stop lets go when validation ran after the edit', () => {
  run('post-tool', { tool_name: 'Edit', tool_input: { file_path: path.join(project, 'src', 'B.cs') } });
  run('post-tool', { tool_name: 'Bash', tool_input: { command: 'dotnet test' } });
  assert.equal(run('stop', {}).stdout, '');
});

test('the project selftest and aet validate count as validation; an ordinary script does not', async () => {
  const { VALIDATION } = await import(new URL('../hooks/events.mjs', import.meta.url));
  for (const c of ['node selftest.mjs', 'cd .claude/hooks && node selftest.mjs', 'node tests/guard.test.mjs', 'aet validate', 'dotnet run --project src/AIEngineTools.Cli -- validate']) assert.ok(VALIDATION.test(c), c);
  for (const c of ['node script.mjs', 'node build-index.js', 'git status']) assert.ok(!VALIDATION.test(c), c);
});

test('a markdown-only edit does not require validation', () => {
  run('post-tool', { tool_name: 'Bash', tool_input: { command: 'npm test' } });
  run('post-tool', { tool_name: 'Write', tool_input: { file_path: path.join(project, 'README.md') } });
  assert.equal(run('stop', {}).stdout, '');
});

test('compaction: snapshot and resume with checkpoint', () => {
  fs.mkdirSync(path.join(project, '.claude', 'session'), { recursive: true });
  fs.writeFileSync(path.join(project, '.claude', 'session', 'checkpoint.md'), '# Goal\nMigrate X\n# Next\nrun tests');
  run('pre-compact', { trigger: 'auto' });
  assert.ok(fs.existsSync(path.join(project, '.claude', 'session', 'checkpoint.auto.json')));
  const out = JSON.parse(run('session-start', { source: 'compact' }).stdout);
  const context = out.hookSpecificOutput.additionalContext;
  assert.match(context, /Task checkpoint/);
  assert.match(context, /Migrate X/);
  assert.match(context, /open pending items: 1 \(P1 1/);
});

test('metrics do not keep the command content', () => {
  run('post-tool', { tool_name: 'Bash', tool_input: { command: 'echo unique-secret-value-123' } });
  const metrics = fs.readFileSync(path.join(project, '.claude', 'session', 'metrics.jsonl'), 'utf8');
  assert.doesNotMatch(metrics, /unique-secret-value-123/);
});

test('a project without init gets no session folder (state lives outside the repository)', () => {
  const plain = path.join(sandbox, 'plain');
  fs.mkdirSync(plain);
  spawnSync(process.execPath, [path.join(hooks, 'events.mjs'), 'post-tool'], {
    input: JSON.stringify({ session_id: 'Z', cwd: plain, tool_name: 'Bash', tool_input: { command: 'ls' } }),
    env: { ...process.env, CLAUDE_PROJECT_DIR: plain, AI_ENGINE_STATE_DIR: state },
  });
  assert.equal(fs.existsSync(path.join(plain, '.claude')), false);
});

test('guard latency per call', () => {
  const samples = [];
  for (let i = 0; i < 10; i++) {
    const start = process.hrtime.bigint();
    spawnSync(process.execPath, [path.join(hooks, 'guard.mjs')], {
      input: JSON.stringify({ session_id: 'L', cwd: project, tool_name: 'Bash', tool_input: { command: 'git status' } }),
      env: { ...process.env, CLAUDE_PROJECT_DIR: project, AI_ENGINE_STATE_DIR: state },
    });
    samples.push(Number(process.hrtime.bigint() - start) / 1e6);
  }
  samples.sort((a, b) => a - b);
  const median = samples[5];
  console.log(`guard: median ${median.toFixed(0)} ms, max ${samples.at(-1).toFixed(0)} ms (includes node start)`);
  assert.ok(median < 1000, `median ${median} ms`);
});

const startWith = (name, files) => {
  const dir = path.join(sandbox, name);
  fs.mkdirSync(path.join(dir, '.claude'), { recursive: true });
  fs.writeFileSync(path.join(dir, '.claude', 'ai-engine.json'), JSON.stringify({ profiles: ['dotnet'] }));
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(dir, file)), { recursive: true });
    fs.writeFileSync(path.join(dir, file), text);
  }
  const out = spawnSync(process.execPath, [path.join(hooks, 'events.mjs'), 'session-start'], {
    input: JSON.stringify({ session_id: `P-${name}`, cwd: dir, source: 'startup' }),
    encoding: 'utf8',
    env: { ...process.env, CLAUDE_PROJECT_DIR: dir, AI_ENGINE_STATE_DIR: state, AIET_DISABLE_SESSION_SYNC: '1' },
  });
  return JSON.parse(out.stdout).hookSpecificOutput.additionalContext;
};
const english = (n) => `# Pending\n\n## Open\n\n${Array.from({ length: n }, (_, i) => `### PEND-00${i + 1} — Item\n- Priority: P2\n`).join('\n')}\n## Resolved\n`;
const legacy = (n) => `# Pendências\n\n## Abertas\n\n${Array.from({ length: n }, (_, i) => `### PEND-00${i + 1} — Item\n- Prioridade: P2\n`).join('\n')}\n## Resolvidas\n`;

test('session start reads a legacy PENDENCIAS.md with Portuguese labels', () => {
  assert.match(startWith('legacy-only', { 'PENDENCIAS.md': legacy(2) }), /open pending items: 2 \(P1 0, P2 2\)/);
});

test('session start reads PENDING.md with English labels', () => {
  assert.match(startWith('english-only', { 'PENDING.md': english(3) }), /open pending items: 3 \(P1 0, P2 3\)/);
});

test('pending lookup order: PENDING.md, docs/PENDING.md, PENDENCIAS.md, docs/PENDENCIAS.md', () => {
  assert.match(startWith('order-1', { 'PENDING.md': english(1), 'docs/PENDING.md': english(2), 'PENDENCIAS.md': legacy(3), 'docs/PENDENCIAS.md': legacy(4) }), /open pending items: 1 /);
  assert.match(startWith('order-2', { 'docs/PENDING.md': english(2), 'PENDENCIAS.md': legacy(3), 'docs/PENDENCIAS.md': legacy(4) }), /open pending items: 2 /);
  assert.match(startWith('order-3', { 'PENDENCIAS.md': legacy(3), 'docs/PENDENCIAS.md': legacy(4) }), /open pending items: 3 /);
  assert.match(startWith('order-4', { 'docs/PENDENCIAS.md': legacy(4) }), /open pending items: 4 /);
});

test.after(() => fs.rmSync(sandbox, { recursive: true, force: true }));
