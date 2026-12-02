import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { checkReadme, checkReadmeFile, isTitleCase } from '../lib/readme.mjs';

const good = `# Sample

[![CI](https://github.com/u/sample/actions/workflows/ci.yml/badge.svg)](https://github.com/u/sample/actions)

Sample turns a webcam feed into a list of who is in the room, locally and in real time.

![The app tagging two faces](docs/images/demo.png)

## What it does

- Tags known faces.

## Quick start

\`\`\`bash
python main.py
\`\`\`

## How it works

Short.

## License

[MIT](LICENSE)
`;

const rules = (issues, level) => issues.filter((i) => !level || i.level === level).map((i) => i.rule);

test('a README that follows the standard passes with no error or warning', () => {
  assert.deepEqual(checkReadme(good), []);
});

test('with no title, summary, visual, Quick start and License it reports the five errors', () => {
  assert.deepEqual(rules(checkReadme('## Notes\n\nx\n'), 'error').sort(), ['license', 'quick-start', 'summary', 'title', 'visual']);
});

test('a badge does not count as a visual, a mermaid diagram does', () => {
  const badgeOnly = good.replace('![The app tagging two faces](docs/images/demo.png)', '');
  assert.ok(rules(checkReadme(badgeOnly), 'error').includes('visual'));
  const mermaid = badgeOnly.replace('## How it works\n\nShort.', '## How it works\n\n```mermaid\nflowchart LR\n  A --> B\n```');
  assert.ok(!rules(checkReadme(mermaid)).includes('visual'));
});

test('real output in ```console before the first section counts as a visual; after it, it does not', () => {
  const badgeOnly = good.replace('![The app tagging two faces](docs/images/demo.png)', '');
  const sample = '```console\n$ sample run\n2 faces: Ana, Bia\n```';
  assert.ok(!rules(checkReadme(badgeOnly.replace('## What it does', `${sample}\n\n## What it does`))).includes('visual'));
  assert.ok(rules(checkReadme(badgeOnly.replace('Short.', sample)), 'error').includes('visual'));
});

test('a line of only badges or links does not count as a summary', () => {
  const noSummary = good.replace('Sample turns a webcam feed into a list of who is in the room, locally and in real time.\n', '[Docs](https://x.dev) · [Demo](https://y.dev)\n');
  assert.ok(rules(checkReadme(noSummary), 'error').includes('summary'));
});

test('a Quick start synonym is a warning, not an error', () => {
  const issues = checkReadme(good.replace('## Quick start', '## Getting started'));
  assert.deepEqual(rules(issues, 'error'), []);
  assert.ok(rules(issues, 'warning').includes('quick-start'));
});

test('a license mentioned outside the License section is a warning; License not at the end too', () => {
  const inline = good.replace('## License\n\n[MIT](LICENSE)\n', 'Released under [MIT](LICENSE).\n');
  assert.deepEqual(rules(checkReadme(inline)), ['license']);
  const notLast = `${good}\n## Extra\n\nx\n`;
  assert.deepEqual(rules(checkReadme(notLast)), ['license']);
});

test('README.pt-BR.md uses Início rápido and Licença; the English name in it becomes a warning', () => {
  const pt = good.replace('## Quick start', '## Início rápido').replace('## License', '## Licença');
  assert.deepEqual(checkReadme(pt, { fileName: 'README.pt-BR.md' }), []);
  assert.deepEqual(rules(checkReadme(pt.replace('## Início rápido', '## Começar'), { fileName: 'README.pt-BR.md' }), 'warning'), ['quick-start']);
  assert.ok(rules(checkReadme(pt), 'error').includes('quick-start'));
});

test('Title Case, a generic section and too many badges raise warnings', () => {
  const badge = '![b](https://img.shields.io/badge/x-y-blue)';
  const noisy = good.replace('## How it works', '## How It Works\n\n## Overview').replace('[![CI]', `${badge.repeat(5)}\n[![CI]`);
  assert.deepEqual(rules(checkReadme(noisy), 'warning').sort(), ['badges', 'section', 'sentence-case']);
});

test('Title Case ignores sentence case, acronyms and code', () => {
  assert.equal(isTitleCase('Getting Started'), true);
  assert.equal(isTitleCase('How it works'), false);
  assert.equal(isTitleCase('Why not NEAT-Python or ML-Agents?'), false);
  assert.equal(isTitleCase('Run `npm test` in CI'), false);
  assert.equal(isTitleCase('Chapter 1 · Search'), false);
  assert.equal(isTitleCase('Collector (Windows)'), false);
  assert.equal(isTitleCase('Project Structure'), true);
});

test('a heading inside a code block does not count as a section', () => {
  const fenced = good.replace('## License\n\n[MIT](LICENSE)\n', '```md\n## License\n```\n');
  assert.ok(rules(checkReadme(fenced), 'error').includes('license'));
});

test('file: a broken local link and a translation with no link are errors', (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'readme-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  fs.mkdirSync(path.join(dir, 'docs', 'images'), { recursive: true });
  fs.writeFileSync(path.join(dir, 'LICENSE'), 'MIT');
  fs.writeFileSync(path.join(dir, 'README.md'), good);
  assert.deepEqual(rules(checkReadmeFile(path.join(dir, 'README.md')), 'error'), ['link']);

  fs.writeFileSync(path.join(dir, 'docs', 'images', 'demo.png'), '');
  fs.writeFileSync(path.join(dir, 'README.pt-BR.md'), good);
  assert.deepEqual(rules(checkReadmeFile(path.join(dir, 'README.md')), 'error'), ['translation']);

  fs.writeFileSync(path.join(dir, 'README.md'), good.replace('# Sample\n', '# Sample\n\n[Português](README.pt-BR.md)\n'));
  assert.deepEqual(checkReadmeFile(path.join(dir, 'README.md')), []);
});
