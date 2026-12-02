import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const PLUGIN_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const MAX_ROUTES = 2;

const readJson = (file) => {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^﻿/, ''));
  } catch {
    return null;
  }
};

// The plugin cache holds only the plugin folder, so the published channel is the fallback for policies/.
const routingFile = () => {
  const local = path.join(PLUGIN_ROOT, '..', '..', 'policies', 'routing.json');
  if (fs.existsSync(local)) return local;
  const hub = readJson(path.join(os.homedir(), '.ai-engine-tools', 'hub.json'));
  if (!hub?.dataDir) return null;
  const published = path.join(hub.dataDir, 'channels', hub.channel ?? 'stable', 'policies', 'routing.json');
  return fs.existsSync(published) ? published : null;
};

const escape = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const termMatcher = (term) => new RegExp(`(^|[^\\p{L}\\p{N}])${escape(term.toLowerCase())}($|[^\\p{L}\\p{N}])`, 'u');

export const matchRoutes = (prompt, routes) => {
  const text = String(prompt ?? '').toLowerCase();
  return routes
    .map((route) => ({ route, hits: (route.match ?? []).filter((t) => termMatcher(t).test(text)).length }))
    .filter((r) => r.hits > 0 && ((r.route.skills ?? []).length > 0 || (r.route.agents ?? []).length > 0))
    .sort((a, b) => b.hits - a.hits)
    .slice(0, MAX_ROUTES)
    .map((r) => r.route);
};

export const routeHint = (prompt, routes = readJson(routingFile() ?? '')?.routes ?? []) => {
  const text = String(prompt ?? '').trim();
  if (text.length < 12 || text.startsWith('/')) return null;
  const matched = matchRoutes(text, routes);
  if (matched.length === 0) return null;
  const lines = matched.map((r) => {
    const parts = [];
    if (r.skills?.length) parts.push(`skills ${r.skills.join(', ')}`);
    if (r.agents?.length) parts.push(`specialist ${r.agents.join(', ')} (only if it adds value)`);
    if (r.mode && r.mode !== 'auto') parts.push(`mode ${r.mode}`);
    return `- ${r.id}: ${parts.join('; ')}`;
  });
  return ['Suggested route for this request (routing.json):', ...lines,
    'Invoke the skill with the Skill tool when it covers the work; do not wait for the owner to type "/".'].join('\n');
};
