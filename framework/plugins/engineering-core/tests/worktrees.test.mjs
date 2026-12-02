import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { gitCreations } from '../lib/worktrees.mjs';

const hooks = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'hooks');
const sandbox = fs.mkdtempSync(path.join(os.tmpdir(), 'aiet-worktrees-'));
const state = path.join(sandbox, 'state');
const repo = path.join(sandbox, 'repo');

const git = (...args) => {
  const result = spawnSync('git', ['-C', repo, '-c', 'user.name=t', '-c', 'user.email=t@t', ...args], { encoding: 'utf8' });
  assert.equal(result.status, 0, result.stderr);
  return result.stdout;
};

fs.mkdirSync(repo, { recursive: true });
git('init', '-q', '-b', 'main');
fs.writeFileSync(path.join(repo, 'a.txt'), 'a');
git('add', 'a.txt');
git('commit', '-q', '-m', 'init');

const run = (event, input, session = 'W') =>
  spawnSync(process.execPath, [path.join(hooks, 'events.mjs'), event], {
    input: JSON.stringify({ session_id: session, cwd: repo, ...input }),
    encoding: 'utf8',
    env: { ...process.env, CLAUDE_PROJECT_DIR: repo, AI_ENGINE_STATE_DIR: state, AIET_DISABLE_SESSION_SYNC: '1' },
  });

const shell = (command, session) => run('post-tool', { tool_name: 'Bash', tool_input: { command } }, session);

test('recognizes what each git command creates, following cd and -C', () => {
  const cwd = path.resolve('/r');
  const names = (cmd) => gitCreations(cmd, cwd).map((r) => [r.branch ?? null, r.worktree ? path.relative(cwd, r.worktree) : null, path.relative(cwd, r.repo)]);
  assert.deepEqual(names('git worktree add -b feat/x ../wt-x'), [['feat/x', path.join('..', 'wt-x'), '']]);
  assert.deepEqual(names('git worktree add .claude/worktrees/fix'), [['fix', path.join('.claude', 'worktrees', 'fix'), '']]);
  assert.deepEqual(names('git worktree add ../wt main'), [[null, path.join('..', 'wt'), '']]);
  assert.deepEqual(names('cd sub && git checkout -b topic'), [['topic', null, 'sub']]);
  assert.deepEqual(names('git -C "outro repo" switch -c ajuste'), [['ajuste', null, 'outro repo']]);
  assert.deepEqual(names('git branch spike; git status'), [['spike', null, '']]);
  for (const cmd of ['git branch -d spike', 'git branch --list', 'git branch', 'git checkout main', 'git switch develop', 'git checkout -b develop', 'git worktree remove ../wt', 'git commit -m "git branch x"'])
    assert.deepEqual(gitCreations(cmd, cwd), [], cmd);
});

test('stop holds once while the branch and worktree created by the session exist', () => {
  run('session-start', { source: 'startup' }, 'S1');
  const wt = path.join(sandbox, 'wt-feat');
  git('worktree', 'add', '-q', '-b', 'feat', wt);
  shell(`git worktree add -b feat ${JSON.stringify(wt)}`, 'S1');

  const first = JSON.parse(run('stop', {}, 'S1').stdout);
  assert.equal(first.decision, 'block');
  assert.match(first.reason, /branch feat/);
  assert.match(first.reason, /worktree .*wt-feat/);
  assert.equal(run('stop', {}, 'S1').stdout, '', 'does not repeat for the same state (no loop)');

  git('worktree', 'remove', wt);
  git('branch', '-d', 'feat');
  assert.equal(run('stop', {}, 'S1').stdout, '', 'clean: lets go');
});

test('another session\'s branch is not charged without an isolated agent', () => {
  run('session-start', { source: 'startup' }, 'S2');
  git('branch', 'alheia');
  assert.equal(run('stop', {}, 'S2').stdout, '');
  git('branch', '-d', 'alheia');
});

test('agent with isolation worktree: charges what appeared since the session started', () => {
  run('session-start', { source: 'startup' }, 'S3');
  run('post-tool', { tool_name: 'Agent', tool_input: { isolation: 'worktree', prompt: 'x' } }, 'S3');
  const wt = path.join(sandbox, 'agent-1');
  git('worktree', 'add', '-q', '-b', 'worktree-agent-1', wt);
  const out = JSON.parse(run('stop', {}, 'S3').stdout);
  assert.match(out.reason, /branch worktree-agent-1/);
  git('worktree', 'remove', wt);
  git('branch', '-d', 'worktree-agent-1');
});

test('main and develop are never charged', () => {
  run('session-start', { source: 'startup' }, 'S4');
  shell('git checkout -b develop', 'S4');
  git('branch', 'develop');
  run('post-tool', { tool_name: 'EnterWorktree', tool_input: {} }, 'S4');
  assert.equal(run('stop', {}, 'S4').stdout, '');
  git('branch', '-d', 'develop');
});
