import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { projectDir, projectConfig, readStdin } from '../lib/state.mjs';

const TIMEOUT_MS = 6000;
const PRETTIER_EXT = new Set(['.ts', '.tsx', '.js', '.jsx', '.css', '.scss', '.json', '.md']);

const inside = (root, file) => {
  const rel = path.relative(root, file);
  return rel !== '' && !rel.startsWith('..') && !path.isAbsolute(rel);
};

const ancestors = function* (from, root) {
  let dir = from;
  while (inside(root, path.join(dir, 'x'))) {
    yield dir;
    const parent = path.dirname(dir);
    if (parent === dir) return;
    dir = parent;
  }
};

const nearestDotnetProject = (file, root) => {
  for (const dir of ancestors(path.dirname(file), root)) {
    let names = [];
    try {
      names = fs.readdirSync(dir);
    } catch {}
    const hit = names.find((n) => /\.csproj$/i.test(n)) ?? names.find((n) => /\.(sln|slnx)$/i.test(n));
    if (hit) return path.join(dir, hit);
  }
  return undefined;
};

// Only a prettier installed in the project is used; never npx, so nothing is downloaded.
const localPrettier = (file, root) => {
  for (const dir of ancestors(path.dirname(file), root)) {
    const bin = path.join(dir, 'node_modules', '.bin');
    const script = path.join(dir, 'node_modules', 'prettier', 'bin', 'prettier.cjs');
    if ((fs.existsSync(path.join(bin, 'prettier')) || fs.existsSync(path.join(bin, 'prettier.cmd'))) && fs.existsSync(script)) return script;
  }
  return undefined;
};

export const planFormat = (file, root) => {
  const ext = path.extname(file).toLowerCase();
  if (ext === '.cs') {
    const project = nearestDotnetProject(file, root);
    return project ? { cmd: 'dotnet', args: ['format', 'whitespace', project, '--include', file] } : undefined;
  }
  if (PRETTIER_EXT.has(ext)) {
    const script = localPrettier(file, root);
    return script ? { cmd: process.execPath, args: [script, '--write', file] } : undefined;
  }
  if (ext === '.go') return { cmd: 'gofmt', args: ['-w', file] };
  if (ext === '.py') return { cmd: 'ruff', args: ['format', file] };
  return undefined;
};

const defaultExec = (cmd, args, options) => spawnSync(cmd, args, { ...options, timeout: TIMEOUT_MS, windowsHide: true, stdio: 'ignore' });

export const formatEdited = (input, exec = defaultExec) => {
  const project = projectDir(input);
  if (projectConfig(project).format?.enabled !== true) return { ran: false, reason: 'disabled' };
  const raw = input.tool_input?.file_path;
  if (!raw) return { ran: false, reason: 'no-file' };
  const file = path.resolve(input.cwd || project, String(raw));
  if (!inside(project, file) || file.split(path.sep).includes('node_modules')) return { ran: false, reason: 'outside' };
  if (!fs.existsSync(file)) return { ran: false, reason: 'missing' };
  const plan = planFormat(file, project);
  if (!plan) return { ran: false, reason: 'no-formatter' };
  try {
    exec(plan.cmd, plan.args, { cwd: project });
  } catch {
    return { ran: false, reason: 'tool-error', cmd: plan.cmd };
  }
  return { ran: true, cmd: plan.cmd, args: plan.args };
};

if (process.argv[1]?.endsWith('format.mjs')) {
  const { input, error } = readStdin();
  if (!error) {
    try {
      formatEdited(input);
    } catch {}
  }
}
