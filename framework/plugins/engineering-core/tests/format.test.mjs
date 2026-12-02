import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { formatEdited } from '../hooks/format.mjs';

const sandbox = fs.mkdtempSync(path.join(os.tmpdir(), 'aiet-format-'));
const project = path.join(sandbox, 'project');
const outside = path.join(sandbox, 'outside');
const write = (rel, text = 'x', base = project) => {
  const file = path.join(base, rel);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, text);
  return file;
};
const configure = (config) => write(path.join('.claude', 'ai-engine.json'), JSON.stringify(config));

const recorder = () => {
  const calls = [];
  return { calls, exec: (cmd, args) => calls.push({ cmd, args }) };
};
const edit = (file) => ({ cwd: project, tool_name: 'Edit', tool_input: { file_path: file } });
const withProject = (fn) => {
  const previous = process.env.CLAUDE_PROJECT_DIR;
  process.env.CLAUDE_PROJECT_DIR = project;
  try {
    return fn();
  } finally {
    if (previous === undefined) delete process.env.CLAUDE_PROJECT_DIR;
    else process.env.CLAUDE_PROJECT_DIR = previous;
  }
};

test('off by default runs nothing', () => {
  fs.rmSync(path.join(project, '.claude'), { recursive: true, force: true });
  const file = write('src/a.go');
  const { calls, exec } = recorder();
  assert.equal(withProject(() => formatEdited(edit(file), exec)).ran, false);
  configure({ format: { enabled: false } });
  assert.equal(withProject(() => formatEdited(edit(file), exec)).ran, false);
  assert.equal(calls.length, 0);
});

test('when on, picks the formatter by extension', () => {
  configure({ format: { enabled: true } });
  write('App/App.csproj', '<Project/>');
  const cs = write('App/Sub/A.cs');
  write('web/node_modules/.bin/prettier');
  write('web/node_modules/prettier/bin/prettier.cjs');
  const cases = [
    [cs, 'dotnet'],
    [write('web/a.ts'), process.execPath],
    [write('web/a.scss'), process.execPath],
    [write('web/a.md'), process.execPath],
    [write('svc/main.go'), 'gofmt'],
    [write('py/app.py'), 'ruff'],
  ];
  for (const [file, expected] of cases) {
    const { calls, exec } = recorder();
    const result = withProject(() => formatEdited(edit(file), exec));
    assert.equal(result.ran, true, file);
    assert.equal(calls[0].cmd, expected, file);
  }
  const { calls, exec } = recorder();
  withProject(() => formatEdited(edit(cs), exec));
  assert.deepEqual(calls[0].args, ['format', 'whitespace', path.join(project, 'App', 'App.csproj'), '--include', cs]);
});

test('an extension with no formatter and a missing prettier run nothing', () => {
  configure({ format: { enabled: true } });
  const { calls, exec } = recorder();
  assert.equal(withProject(() => formatEdited(edit(write('notes.txt')), exec)).reason, 'no-formatter');
  assert.equal(withProject(() => formatEdited(edit(write('nopretty/a.ts')), exec)).reason, 'no-formatter');
  assert.equal(withProject(() => formatEdited(edit(write('lonely/B.cs')), exec)).reason, 'no-formatter');
  assert.equal(calls.length, 0);
});

test('a missing tool does not fail', () => {
  configure({ format: { enabled: true } });
  const file = write('svc/other.go');
  const enoent = () => {
    throw Object.assign(new Error('spawn gofmt ENOENT'), { code: 'ENOENT' });
  };
  assert.doesNotThrow(() => withProject(() => formatEdited(edit(file), enoent)));
  assert.equal(withProject(() => formatEdited(edit(file), enoent)).ran, false);
  assert.doesNotThrow(() => withProject(() => formatEdited(edit(file), () => ({ error: { code: 'ENOENT' } }))));
});

test('a file outside the project or a missing one is ignored', () => {
  configure({ format: { enabled: true } });
  const { calls, exec } = recorder();
  const foreign = write('x.go', 'x', outside);
  assert.equal(withProject(() => formatEdited(edit(foreign), exec)).reason, 'outside');
  assert.equal(withProject(() => formatEdited(edit(path.join(project, 'ghost.go')), exec)).reason, 'missing');
  assert.equal(withProject(() => formatEdited(edit(write('node_modules/pkg/i.js')), exec)).reason, 'outside');
  assert.equal(calls.length, 0);
});

test('the hook as a process exits clean and silent when off', async () => {
  const { spawnSync } = await import('node:child_process');
  const hook = path.resolve(import.meta.dirname, '..', 'hooks', 'format.mjs');
  fs.rmSync(path.join(project, '.claude'), { recursive: true, force: true });
  const r = spawnSync(process.execPath, [hook], {
    input: JSON.stringify(edit(write('svc/z.go'))),
    encoding: 'utf8',
    env: { ...process.env, CLAUDE_PROJECT_DIR: project },
  });
  assert.equal(r.status, 0);
  assert.equal(r.stdout, '');
});

test.after(() => fs.rmSync(sandbox, { recursive: true, force: true }));
