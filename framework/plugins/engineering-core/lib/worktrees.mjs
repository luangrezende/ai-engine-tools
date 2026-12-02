import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

export const PERMANENT = new Set(['main', 'develop']);

const SEGMENTS = /\s*(?:&&|\|\||;|\||\r?\n)\s*/;

const tokenize = (segment) => [...segment.matchAll(/"([^"]*)"|'([^']*)'|(\S+)/g)].map((m) => m[1] ?? m[2] ?? m[3]);

const CD = /^(?:cd|chdir|pushd|set-location|sl)$/i;

const optionValue = (args, names) => {
  const i = args.findIndex((a) => names.includes(a));
  return i >= 0 ? args[i + 1] : undefined;
};

const BRANCH_LIST_FLAGS = /^-(?:-?(?:d|D|m|M|c|C|l|a|r|v|vv|delete|move|copy|list|all|remotes|show-current|contains|merged|no-merged|edit-description|unset-upstream|set-upstream-to=?.*|u)|-format=.*)$/;

const created = (args, repo) => {
  const [sub, ...rest] = args;
  if (sub === 'worktree' && rest[0] === 'add') {
    const opts = rest.slice(1);
    const branch = optionValue(opts, ['-b', '-B']);
    const positional = opts.filter((a, i) => !a.startsWith('-') && !['-b', '-B', '--reason'].includes(opts[i - 1]));
    if (!positional[0]) return [];
    const worktree = path.resolve(repo, positional[0]);
    const implicit = !branch && !opts.includes('--detach') && positional.length === 1 ? path.basename(worktree) : undefined;
    return [{ repo, worktree, branch: branch ?? implicit }];
  }
  if (sub === 'checkout' || sub === 'switch') {
    const branch = optionValue(rest, sub === 'checkout' ? ['-b', '-B'] : ['-c', '-C', '--create', '--force-create']);
    return branch ? [{ repo, branch }] : [];
  }
  if (sub === 'branch') {
    if (rest.some((a) => BRANCH_LIST_FLAGS.test(a))) return [];
    const name = rest.find((a) => !a.startsWith('-'));
    return name ? [{ repo, branch: name }] : [];
  }
  return [];
};

// Parses the branches and worktrees a shell command creates, following `cd` and `git -C` inside the same command.
export const gitCreations = (command, cwd) => {
  let dir = path.resolve(cwd);
  const found = [];
  for (const segment of String(command ?? '').split(SEGMENTS)) {
    const tokens = tokenize(segment);
    if (!tokens.length) continue;
    if (CD.test(tokens[0])) {
      const target = tokens.slice(1).find((t) => !t.startsWith('-') && t !== '/d');
      if (target) dir = path.resolve(dir, target);
      continue;
    }
    if (!/^git(?:\.exe)?$/i.test(tokens[0])) continue;
    let repo = dir;
    let i = 1;
    while (i < tokens.length && tokens[i].startsWith('-')) {
      if (tokens[i] === '-C') repo = path.resolve(repo, tokens[++i] ?? '.');
      else if (tokens[i] === '-c') i++;
      i++;
    }
    found.push(...created(tokens.slice(i), repo));
  }
  return found.filter((r) => !r.branch || !PERMANENT.has(r.branch));
};

const git = (repo, args) => {
  const result = spawnSync('git', ['-C', repo, ...args], { encoding: 'utf8', timeout: 3000, windowsHide: true });
  return result.status === 0 ? result.stdout : null;
};

// realpath expands Windows 8.3 short names (ADMINI~1), which git never prints.
const real = (p) => {
  try {
    return fs.realpathSync.native(p);
  } catch {
    return path.resolve(p);
  }
};

const samePath = (a, b) => {
  const norm = (p) => real(p).replace(/\\/g, '/').replace(/\/$/, '');
  return process.platform === 'win32' ? norm(a).toLowerCase() === norm(b).toLowerCase() : norm(a) === norm(b);
};

export const snapshot = (repo) => {
  const branches = git(repo, ['for-each-ref', '--format=%(refname:short)', 'refs/heads']);
  const worktrees = git(repo, ['worktree', 'list', '--porcelain']);
  if (branches === null || worktrees === null) return null;
  return {
    repo,
    branches: branches.split('\n').map((b) => b.trim()).filter(Boolean),
    worktrees: worktrees.split('\n').filter((l) => l.startsWith('worktree ')).map((l) => l.slice(9).trim()).slice(1),
  };
};

// Only what still exists is reported, so anything already cleaned up (by command, tool or agent) is never flagged.
export const leftovers = (records, baseline) => {
  const repos = new Map();
  const current = (repo) => {
    const key = path.resolve(repo).toLowerCase();
    if (!repos.has(key)) repos.set(key, snapshot(repo));
    return repos.get(key);
  };
  const out = [];
  const add = (item) => {
    if (!out.some((o) => o.kind === item.kind && o.name === item.name && samePath(o.repo, item.repo))) out.push(item);
  };
  for (const r of records) {
    const now = current(r.repo);
    if (!now) continue;
    if (r.worktree && now.worktrees.some((w) => samePath(w, r.worktree))) add({ kind: 'worktree', name: r.worktree, repo: now.repo });
    if (r.branch && !PERMANENT.has(r.branch) && now.branches.includes(r.branch)) add({ kind: 'branch', name: r.branch, repo: now.repo });
  }
  if (baseline) {
    const now = current(baseline.repo);
    if (now) {
      for (const w of now.worktrees) if (!baseline.worktrees.some((b) => samePath(b, w))) add({ kind: 'worktree', name: w, repo: now.repo });
      for (const b of now.branches) if (!PERMANENT.has(b) && !baseline.branches.includes(b)) add({ kind: 'branch', name: b, repo: now.repo });
    }
  }
  return out;
};
