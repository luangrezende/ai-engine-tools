#!/usr/bin/env node
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { emit, isInitialized, metric, projectConfig, projectDir, readJson, readStdin, sessionDir, shortHash, writeJsonAtomic } from '../lib/state.mjs';
import { applyPrompt } from '../lib/authorization.mjs';
import { summary } from '../lib/pending.mjs';
import { routeHint } from '../lib/router.mjs';
import { gitCreations, leftovers, snapshot } from '../lib/worktrees.mjs';
import { GODMODE_CONTEXT, activate, deactivate, godmodeState, markStopChecked, parseGodmode } from '../lib/godmode.mjs';

const PLUGIN_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const version = () => readJson(path.join(PLUGIN_ROOT, '.claude-plugin', 'plugin.json'), {}).version ?? '?';

const VALIDATION = /\b(?:dotnet\s+(?:build|test)|npm\s+(?:run\s+)?(?:test|build|lint|typecheck|check|e2e)|pnpm\s+(?:run\s+)?(?:test|build|lint|typecheck)|yarn\s+(?:test|build|lint|typecheck)|npx\s+(?:vitest|jest|playwright\s+test|tsc|eslint|biome)|vitest|jest|pytest|go\s+(?:test|build|vet)|cargo\s+(?:test|build|check|clippy)|mvn\s+(?:test|verify|package)|gradlew?\s+(?:test|build|check)|tsc\b|eslint\b|ruff\b|mypy\b|node\s+--test|make\s+(?:test|check|build)|fast-suite|cli\.mjs\s+validate|aiet\s+validate|\baet\s+validate|AIEngineTools\.Cli\s+--\s+validate|node\s+(?:\S*[\\/])?(?:selftest|[\w.-]+\.test)\.m?js\b|uv\s+run\s+pytest)/i;
const NON_CODE = /\.(?:md|mdx|txt|rst|png|jpe?g|gif|webp|svg|ico|csv|log)$/i;
const CHECKPOINT_LIMIT = 2500;

const statePath = (project, sessionId) => path.join(sessionDir(project), `state-${shortHash(sessionId || 'none')}.json`);
const loadState = (project, sessionId) => readJson(statePath(project, sessionId), { edits: [], lastEditTs: 0, lastValidationTs: 0, stopBlockedFor: 0 });
const saveState = (project, sessionId, state) => {
  try {
    writeJsonAtomic(statePath(project, sessionId), state);
  } catch {}
};

const context = (event, text) => ({ hookSpecificOutput: { hookEventName: event, additionalContext: text } });

const pendingTotal = (project) => summary(project, projectConfig(project).pendingFile ?? null).total ?? 0;

const godmodePrompt = (input, project) => {
  const mode = parseGodmode(input.prompt);
  if (mode === 'on') {
    activate({ sessionId: input.session_id, transcriptPath: input.transcript_path, pendingTotal: pendingTotal(project) });
    metric(project, { event: 'godmode', decision: 'on' });
    return `GODMODE on until the end of this session (turn it off with GODMODE OFF, REVOKE or STOP).\n${GODMODE_CONTEXT}`;
  }
  if (mode === 'off') {
    if (deactivate(input.session_id)) metric(project, { event: 'godmode', decision: 'off' });
    return 'GODMODE off: critical approval is back to one request at a time.';
  }
  return godmodeState({ sessionId: input.session_id, transcriptPath: input.transcript_path }) ? GODMODE_CONTEXT : null;
};

const prompt = (input) => {
  const project = projectDir(input);
  const god = godmodePrompt(input, project);
  const result = applyPrompt({ sessionId: input.session_id, prompt: input.prompt });
  if (result.kind === 'grant') {
    for (const request of result.requests) metric(project, { event: 'authorization', decision: 'granted', request: request.id });
    const list = result.requests.map((r) => `${r.id} (${r.summary})`).join('; ');
    return context('UserPromptSubmit', [`guard: APPROVE recorded for ${list}. Each one is valid once, only for the exact action, for 15 min. Repeat the same commands; another critical action needs a new approval.`, god].filter(Boolean).join('\n'));
  }
  if (result.kind === 'grant-expired' && !god) {
    const ids = result.expired.map((r) => r.id);
    const list = result.expired.map((r) => `${r.id} (${r.summary})`).join('; ');
    return context('UserPromptSubmit', `guard: APPROVE without an id does not release a request that expired (over 30 min): ${list}. Nothing was released. Tell the user that to release it they reply APPROVE ${ids.join(' ')}.`);
  }
  if (result.kind === 'grant-without-request' && !god) return context('UserPromptSubmit', 'guard: APPROVE received with no open request in this session; nothing was released.');
  if (result.kind === 'revoke') return context('UserPromptSubmit', ['guard: requests and approvals of this session revoked.', god].filter(Boolean).join('\n'));
  const text = [god, routeHint(input.prompt)].filter(Boolean).join('\n');
  return text ? context('UserPromptSubmit', text) : undefined;
};

const SYNC_TTL_MS = 30 * 60 * 1000;

// Quick local check: only an initialized project, at most every 30 min, with a hard timeout; the hub CLI decides
// whether anything changes and never touches files another session is editing.
const quickSync = (project, input) => {
  if (!isInitialized(project) || process.env.AIET_DISABLE_SESSION_SYNC === '1') return null;
  const pointer = readJson(path.join(os.homedir(), '.ai-engine-tools', 'hub.json'), null);
  if (!pointer?.aet || !fs.existsSync(pointer.aet)) return null;
  const marker = path.join(sessionDir(project), 'hub-check.json');
  const last = readJson(marker, { at: 0 }).at;
  if (Date.now() - last < SYNC_TTL_MS) return null;
  writeJsonAtomic(marker, { at: Date.now() });
  const result = spawnSync(pointer.aet, ['sync', '--path', project, '--auto', '--quiet', '--session', input.session_id ?? ''], { encoding: 'utf8', timeout: 8000, windowsHide: true });
  return result.status === 0 && result.stdout.trim() ? result.stdout.trim().split('\n')[0] : null;
};

const sessionStart = (input) => {
  const project = projectDir(input);
  const config = projectConfig(project);
  metric(project, { event: 'session', source: input.source ?? 'startup' });
  const state = loadState(project, input.session_id);
  if (state.gitBaseline === undefined) {
    state.gitBaseline = snapshot(project);
    saveState(project, input.session_id, state);
  }
  if (input.source === 'resume' && deactivate(input.session_id)) metric(project, { event: 'godmode', decision: 'off', source: 'resume' });
  const synced = input.source === 'startup' || !input.source ? quickSync(project, input) : null;
  const pending = summary(project, config.pendingFile ?? null);
  const lines = [
    `ai-engine-tools ${version()} active${config.profiles?.length ? ` | profiles: ${config.profiles.join(', ')}` : isInitialized(project) ? '' : ' | project not initialized'}${pending.total ? ` | open pending items: ${pending.total} (P1 ${pending.P1}, P2 ${pending.P2})` : ''}`,
  ];
  if (synced) lines.push(synced);
  if (input.source === 'compact' && godmodeState({ sessionId: input.session_id, transcriptPath: input.transcript_path })) lines.push(GODMODE_CONTEXT);
  if (['compact', 'resume'].includes(input.source)) {
    const dir = sessionDir(project);
    const checkpoint = [path.join(project, '.claude', 'session', 'checkpoint.md'), path.join(dir, 'checkpoint.md')].find((f) => fs.existsSync(f));
    if (checkpoint) lines.push(`Task checkpoint (resume from here, check the real state before acting):\n${fs.readFileSync(checkpoint, 'utf8').slice(0, CHECKPOINT_LIMIT)}`);
    const auto = readJson(path.join(dir, 'checkpoint.auto.json'), null);
    if (auto?.files?.length) lines.push(`Files edited before compaction: ${auto.files.slice(-20).join(', ')}`);
  }
  return context('SessionStart', lines.join('\n'));
};

const git = (project, args) => {
  const result = spawnSync('git', ['-C', project, ...args], { encoding: 'utf8', timeout: 3000 });
  return result.status === 0 ? result.stdout : '';
};

const preCompact = (input) => {
  const project = projectDir(input);
  const state = loadState(project, input.session_id);
  const files = [...new Set(state.edits.map((e) => path.relative(project, e.file) || e.file))];
  writeJsonAtomic(path.join(sessionDir(project), 'checkpoint.auto.json'), {
    ts: new Date().toISOString(),
    trigger: input.trigger ?? 'auto',
    files,
    gitStatus: git(project, ['status', '--porcelain']).split('\n').filter(Boolean).slice(0, 40),
    lastEditTs: state.lastEditTs,
    lastValidationTs: state.lastValidationTs,
  });
  metric(project, { event: 'compact', trigger: input.trigger ?? 'auto' });
  return undefined;
};

const postTool = (input, ok) => {
  const project = projectDir(input);
  const tool = input.tool_name ?? '';
  const ti = input.tool_input ?? {};
  const record = { event: 'tool', tool, ok };
  if (tool === 'Agent' || tool === 'Task') record.agent = ti.subagent_type ?? 'general-purpose';
  if (tool === 'Skill') record.skill = ti.skill;
  if (input.agent_type) record.by = input.agent_type;
  metric(project, record);

  const state = loadState(project, input.session_id);
  const now = Date.now();
  if (ok && ['Edit', 'Write', 'MultiEdit', 'NotebookEdit'].includes(tool)) {
    const file = path.resolve(input.cwd || project, String(ti.file_path ?? ti.notebook_path ?? ''));
    state.edits = [...state.edits.filter((e) => e.file !== file), { file, ts: now }].slice(-200);
    if (!NON_CODE.test(file)) state.lastEditTs = now;
  }
  if (['Bash', 'PowerShell'].includes(tool) && VALIDATION.test(String(ti.command ?? ''))) {
    state.lastValidationTs = now;
    metric(project, { event: 'validation', ok });
  }
  if (['Bash', 'PowerShell'].includes(tool)) {
    const made = gitCreations(ti.command, input.cwd || project);
    if (made.length) state.git = [...(state.git ?? []), ...made].slice(-50);
  }
  if (tool === 'EnterWorktree' || ((tool === 'Agent' || tool === 'Task') && ti.isolation === 'worktree')) state.isolatedWorktree = true;
  saveState(project, input.session_id, state);
  return undefined;
};

const leftoverReason = (items) =>
  `ai-engine-tools: a branch/worktree created in this session still exists: ${items.map((i) => `${i.kind} ${i.name} (${i.repo})`).join('; ')}. `
  + 'Only main and develop stay. Merge into develop (or main) and delete: `git worktree remove <path>` and `git branch -d <branch>` (remote: push --delete, needs APPROVE). '
  + 'Without merging, the work is not done: bring it to the owner with options. If it belongs to another session, leave it alone and say so.';

// Each check blocks at most once for the same state, so a stubborn turn can never loop on this hook.
const stop = (input) => {
  const project = projectDir(input);
  const config = projectConfig(project);
  metric(project, { event: 'stop' });
  if (config.stopCheck === false || input.stop_hook_active) return undefined;
  const state = loadState(project, input.session_id);
  const reasons = [];
  if (state.lastEditTs && state.lastValidationTs < state.lastEditTs && state.stopBlockedFor !== state.lastEditTs) {
    state.stopBlockedFor = state.lastEditTs;
    reasons.push('ai-engine-tools: code was edited with no build/test/lint afterwards. Run the applicable validation, or state "NOT RUN (reason)" in the final answer. Do not say it passed without running it.');
  }
  if (config.branchCheck !== false && (state.git?.length || state.isolatedWorktree)) {
    const items = leftovers(state.git ?? [], state.isolatedWorktree ? state.gitBaseline : null);
    const signature = items.map((i) => `${i.kind}:${i.name}`).sort().join('|');
    if (items.length && state.branchBlockedFor !== signature) {
      state.branchBlockedFor = signature;
      reasons.push(leftoverReason(items));
    }
  }
  const god = godmodeState({ sessionId: input.session_id, transcriptPath: input.transcript_path });
  if (god) {
    const total = pendingTotal(project);
    if (total > (god.pendingAtStart ?? 0) && god.stopCheckedAt !== total) {
      markStopChecked(input.session_id, total);
      reasons.push(`ai-engine-tools GODMODE: open pending items rose from ${god.pendingAtStart ?? 0} to ${total} in this session. Resolve now the ones you can do here and remove them from the file; keep only what is impossible in this session, with the reason in the summary.`);
    }
  }
  if (!reasons.length) return undefined;
  saveState(project, input.session_id, state);
  metric(project, { event: 'stop-check', decision: 'blocked', checks: reasons.length });
  return { decision: 'block', reason: reasons.join('\n') };
};

const HANDLERS = {
  prompt,
  'session-start': sessionStart,
  'pre-compact': preCompact,
  'post-tool': (input) => postTool(input, true),
  'post-tool-failure': (input) => postTool(input, false),
  stop,
};

if (process.argv[1]?.endsWith('events.mjs')) {
  const handler = HANDLERS[process.argv[2]];
  const { input, error } = readStdin();
  if (handler && !error) {
    try {
      emit(handler(input));
    } catch (failure) {
      process.stderr.write(`ai-engine-tools ${process.argv[2]}: ${failure?.message ?? failure}\n`);
    }
  }
}

export { HANDLERS, VALIDATION };
