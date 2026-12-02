import fs from 'node:fs';
import path from 'node:path';

// Read-only view for hooks; writes go through `aet pending` (C#), which owns the file lock and the format.
export const PRIORITIES = ['P1', 'P2', 'P3', 'P4'];

// A project's pending file: the first existing name wins. PENDENCIAS.md is the legacy Portuguese name.
export const PENDING_FILES = ['PENDING.md', 'docs/PENDING.md', 'PENDENCIAS.md', 'docs/PENDENCIAS.md'];

export const findPendingFile = (project) => PENDING_FILES.find((file) => fs.existsSync(path.join(project, file))) ?? null;

const OPEN = new Set(['Open', 'Abertas']);
const RESOLVED = new Set(['Resolved', 'Resolvidas']);

export const parse = (markdown) => {
  const items = [];
  let section = null;
  let current = null;
  for (const line of String(markdown ?? '').split(/\r?\n/)) {
    const heading = line.match(/^##\s+(\S+)/);
    if (heading) {
      section = OPEN.has(heading[1]) ? 'Open' : RESOLVED.has(heading[1]) ? 'Resolved' : null;
      current = null;
      continue;
    }
    if (!section) continue;
    const head = line.match(/^###\s+(PEND-\d+)\s+[—-]\s+(.+?)\s*$/);
    if (head) {
      current = { id: head[1], title: head[2], section, priority: 'P4' };
      items.push(current);
      continue;
    }
    const priority = current && line.match(/^-\s+(?:Priority|Prioridade):\s*(P[1-4])/);
    if (priority) current.priority = priority[1];
  }
  return items;
};

// `file` overrides the lookup (project setting pendingFile).
export const summary = (project, file = null) => {
  const empty = { total: 0, P1: 0, P2: 0, P3: 0, P4: 0 };
  const name = file ?? findPendingFile(project);
  if (!name) return empty;
  let text = '';
  try {
    text = fs.readFileSync(path.join(project, name), 'utf8');
  } catch {
    return empty;
  }
  const open = parse(text).filter((i) => i.section === 'Open');
  return { total: open.length, ...Object.fromEntries(PRIORITIES.map((p) => [p, open.filter((i) => i.priority === p).length])) };
};
