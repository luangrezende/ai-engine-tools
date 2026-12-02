import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { stateRoot } from './state.mjs';

const STATE_VARS = /\b(?:CLAUDE_PLUGIN_DATA|AI_ENGINE_STATE_DIR)\b/i;
const WRITES = /(?:^|[^<>=!])>>?|\btee\b|\bset-content\b|\badd-content\b|\bout-file\b|\bcopy-item\b|\bmove-item\b|\bnew-item\b|\bremove-item\b|\bcp\b|\bmv\b|\brm\b|\bdel\b|\bsed\s+-i|\bwritefile|\bappendfile|\[io\.file\]::write|\bcreatewritestream\b/i;

const envValue = (name) => {
  const upper = name.toUpperCase();
  if (upper === 'HOME' || upper === 'USERPROFILE') return process.env[name] ?? os.homedir();
  return process.env[name];
};

// Shells resolve ~, variables and MSYS drive paths before the OS sees the path, so the guard must too.
export const expandShell = (text) =>
  String(text ?? '')
    .replace(/(^|[\s'"=(:;|&>,])~(?=[\\/]|$|[\s'";|&)])/g, (_, pre) => pre + os.homedir())
    .replace(/\$\{(\w+)\}|\$env:(\w+)|%(\w+)%|\$(\w+)/gi, (match, a, b, c, d) => envValue(a ?? b ?? c ?? d) ?? match)
    .replace(/(^|[\s'"=(:;|&>,])\/([a-z])(?=\/)/gi, (_, pre, drive) => `${pre}${drive}:`);

// realpath expands 8.3 short names; walk up to the nearest existing ancestor for paths not created yet.
export const longPath = (target) => {
  let current = path.resolve(target);
  const rest = [];
  for (;;) {
    try {
      return path.join(fs.realpathSync.native(current), ...rest);
    } catch {
      const parent = path.dirname(current);
      if (parent === current) return path.resolve(target);
      rest.unshift(path.basename(current));
      current = parent;
    }
  }
};

const norm = (p) => longPath(p).toLowerCase().replace(/\\/g, '/').replace(/\/+$/, '');

const within = (file, root) => file === root || file.startsWith(`${root}/`);

const PATH_TOKEN = /[a-z]:[\\/][^\s'"`|;&<>()]*|(?:\.{1,2}[\\/]|[\\/])[^\s'"`|;&<>()]+|[\w.-]+[\\/][^\s'"`|;&<>()]*/gi;

const pathTokens = (text, cwd) => [...text.matchAll(PATH_TOKEN)].map((m) => norm(path.resolve(cwd, m[0])));

const transcriptRoot = () => norm(path.join(os.homedir(), '.claude', 'projects'));

const words = (text) => new Set(text.toLowerCase().replace(/\\/g, '/').split(/[\s/'"`|;&<>()=,]+/).filter(Boolean));

export const protectedFindings = (tool, toolInput, cwd, kind) => {
  const state = norm(stateRoot());
  const [parentName, stateName] = state.split('/').slice(-2);
  const findings = [];
  const registry = { id: 'guard-state', label: 'access to the approval ledger', detail: 'guard ledger' };
  const transcript = { id: 'transcript-write', label: 'change to the session transcript', detail: 'Claude Code transcript' };

  if (kind === 'file') {
    const file = norm(String(toolInput.file_path ?? toolInput.notebook_path ?? ''));
    if (within(file, state)) findings.push(registry);
    if (within(file, transcriptRoot()) && file.endsWith('.jsonl')) findings.push(transcript);
    return findings;
  }

  const raw = kind === 'shell' ? String(toolInput.command ?? '') : JSON.stringify(toolInput ?? {}).replace(/\\\\/g, '/');
  const text = expandShell(raw);
  const tokens = pathTokens(text, cwd);
  const seen = words(text);
  if (STATE_VARS.test(raw) || tokens.some((t) => within(t, state)) || (seen.has(parentName) && seen.has(stateName))) findings.push(registry);
  if (kind === 'shell' && WRITES.test(text) && /\.jsonl\b/i.test(text)) {
    const root = transcriptRoot();
    const isDir = (t) => { try { return fs.statSync(t).isDirectory(); } catch { return false; } };
    const isTranscript = (t) => within(t, root) && (/(?:\.jsonl|\*)$/i.test(t) || isDir(t));
    // Inline code can write through any API to any computed path, so it keeps the broad check.
    const inlineWrite = CODE_WRITES.test(text) && (within(norm(cwd), root) || tokens.some((t) => within(t, root)) || /\.claude[\\/]projects\b/i.test(text));
    if (inlineWrite || writeTargets(text).some((t) => isTranscript(norm(path.resolve(cwd, t))))) findings.push(transcript);
  }
  return findings;
};

const CODE_WRITES = /\bwritefile|\bappendfile|\bcreatewritestream\b|\[io\.file\]::(?:write|append)|\bopen\([^)]*['"][wa]\+?['"]/i;

const ARG = String.raw`(?:"([^"]*)"|'([^']*)'|([^\s;|&<>()"']+))`;
const argsOf = (segment) => [...segment.matchAll(new RegExp(ARG, 'g'))].map((m) => m[1] ?? m[2] ?? m[3]).filter((a) => a && !/^-/.test(a));

// Paths a shell command writes, moves or deletes; reading never counts, so comparison operators and `2>/dev/null`
// next to a transcript path are not writes to it.
export const writeTargets = (text) => {
  const targets = [];
  for (const m of text.matchAll(new RegExp(String.raw`(?:^|[^<>=!\-])(?:\d|&)?>>?\|?\s*(?!&)${ARG}`, 'g'))) targets.push(m[1] ?? m[2] ?? m[3]);
  for (const segment of text.split(/\s*(?:&&|\|\||;|\n|\|)\s*/)) {
    const [head = '', ...rest] = segment.trim().split(/\s+/);
    const verb = head.toLowerCase();
    const args = argsOf(rest.join(' '));
    if (['tee', 'tee-object', 'rm', 'del', 'erase', 'unlink', 'remove-item', 'ri', 'mv', 'move', 'move-item', 'mi', 'truncate', 'set-content', 'sc', 'add-content', 'ac', 'out-file', 'new-item', 'ni', 'clear-content'].includes(verb)) targets.push(...args);
    else if (['cp', 'copy', 'copy-item', 'cpi', 'xcopy', 'robocopy'].includes(verb) && args.length) targets.push(args.at(-1));
    else if (verb === 'sed' && /\s-[a-z]*i/.test(segment)) targets.push(...args.slice(1));
    else if (verb === 'dd') targets.push(...[...segment.matchAll(/\bof=(\S+)/g)].map((m) => m[1]));
    const destination = /-Destination\s+(?:"([^"]+)"|'([^']+)'|(\S+))/i.exec(segment);
    if (destination) targets.push(destination[1] ?? destination[2] ?? destination[3]);
  }
  return targets.filter(Boolean);
};

const TRANSCRIPT_TAIL_BYTES = 4 * 1024 * 1024;

const readTail = (file) => {
  const fd = fs.openSync(file, 'r');
  try {
    const size = fs.fstatSync(fd).size;
    const length = Math.min(size, TRANSCRIPT_TAIL_BYTES);
    const buffer = Buffer.alloc(length);
    fs.readSync(fd, buffer, 0, length, size - length);
    return buffer.toString('utf8');
  } finally {
    fs.closeSync(fd);
  }
};

const promptText = (entry) => {
  const content = entry?.message?.content;
  if (typeof content === 'string') return content;
  if (!Array.isArray(content) || content.some((part) => part?.type === 'tool_result')) return null;
  return content.filter((part) => part?.type === 'text').map((part) => part.text).join('\n');
};

const isHumanPrompt = (entry) =>
  entry?.type === 'user' && !entry.isMeta && !entry.isSidechain && !entry.isCompactSummary && (!entry.origin || entry.origin.kind === 'human');

// Prompts written by Claude Code itself, which the ledger alone cannot prove.
export const humanPrompts = (transcriptPath, sinceMs) => {
  const prompts = [];
  for (const line of readTail(transcriptPath).split('\n')) {
    if (!line.includes('"user"')) continue;
    let entry;
    try {
      entry = JSON.parse(line);
    } catch {
      continue;
    }
    if (!isHumanPrompt(entry)) continue;
    const at = Date.parse(entry.timestamp ?? '');
    const text = promptText(entry);
    if (text != null && Number.isFinite(at) && at >= sinceMs) prompts.push({ at, text });
  }
  return prompts;
};
