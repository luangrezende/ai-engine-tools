#!/usr/bin/env node
import os from 'node:os';
import path from 'node:path';
import { emit, metric, projectConfig, projectDir, readStdin } from '../lib/state.mjs';
import { fileFindings, findSecret, mcpFindings, shellFindings } from '../lib/rules.mjs';
import { GRANT_TTL_MS, authorizationBlock, consumeGrant, fingerprint, grantBackedByTranscript, recordRequest } from '../lib/authorization.mjs';
import { humanPrompts, protectedFindings } from '../lib/protected.mjs';
import { commitViolation } from '../lib/commit.mjs';
import { FLOOR, godmodeState } from '../lib/godmode.mjs';

const SHELL_TOOLS = new Set(['Bash', 'PowerShell', 'Monitor']);
const FILE_TOOLS = new Set(['Edit', 'Write', 'MultiEdit', 'NotebookEdit']);
const NEVER_DISABLED = FLOOR;
const SUSPICIOUS = /push|reset|clean|\brm\b|remove-item|drop|truncate|delete|deploy|destroy|publish|apply|--force|no-verify|curl|iwr|invoke-|\.env|credential|secret/i;

const RISK = {
  'git-force-push': 'rewrites remote history; work by others can be lost',
  'git-push-protected': 'changes a shared protected branch',
  'git-push': 'code leaves the machine for the remote',
  'git-history-destroy': 'discards local changes or history with no way back',
  'recursive-delete': 'bulk delete with no recycle bin',
  'destructive-delete': 'deletes or overwrites data with no way back',
  'remote-exec': 'runs unaudited code from the internet',
  'data-upload': 'local file or data sent to a third party',
  'sql-destructive': 'data or schema loss',
  'db-reset': 'database dropped or recreated',
  deploy: 'changes a remote environment, cost or production',
  'security-disable': 'security control or check turned off',
  'privileged-install': 'software installed outside the project or with privileges',
  'secret-read': 'credential exposed in the session context',
  'settings-write': 'changes permissions, hooks or the framework policy',
  'secret-file': 'credential written to a file',
  'secret-content': 'secret written to a versionable file',
  'secret-in-command': 'secret exposed in a command and logs',
  'secret-egress': 'secret sent to an external service',
  'outside-project': 'changes a file of another project or of the system',
  'mcp-destructive': 'external effect that may be irreversible',
  'mcp-sql-write': 'database write via MCP',
  'guard-state': 'attempt to change the approval ledger',
  'transcript-write': 'would allow forging a user message, including APPROVE',
};

const contentOf = (input) =>
  [input.content, input.new_string, input.new_source, ...(Array.isArray(input.edits) ? input.edits.map((e) => e?.new_string) : [])]
    .filter((v) => typeof v === 'string')
    .join('\n');

const within = (file, root) => {
  const rel = path.relative(path.resolve(root).toLowerCase(), path.resolve(file).toLowerCase());
  return rel === '' || (!rel.startsWith('..') && !path.isAbsolute(rel));
};

const allowedRoots = (project, input, config) =>
  [
    project,
    os.tmpdir(),
    input.scratchpad_dir,
    path.join(os.homedir(), '.claude', 'projects'),
    ...(config.guard?.allowedRoots ?? []).map((r) => path.resolve(project, r)),
  ].filter(Boolean);

export const evaluate = (input, project = projectDir(input)) => {
  const tool = input.tool_name ?? '';
  const toolInput = input.tool_input ?? {};
  const config = projectConfig(project);
  const findings = [];
  let subject = '';

  if (SHELL_TOOLS.has(tool)) {
    subject = String(toolInput.command ?? '');
    findings.push(...shellFindings(subject));
  } else if (FILE_TOOLS.has(tool)) {
    const file = path.resolve(input.cwd || project, String(toolInput.file_path ?? toolInput.notebook_path ?? ''));
    subject = file;
    findings.push(...fileFindings(file));
    if (!allowedRoots(project, input, config).some((root) => within(file, root))) {
      findings.push({ id: 'outside-project', label: 'write outside the current project', detail: file });
    }
    const secret = findSecret(contentOf(toolInput));
    if (secret && !/\.(?:md|txt)$/i.test(file)) findings.push({ id: 'secret-content', label: `secret in the content (${secret})`, detail: file });
  } else if (tool.startsWith('mcp__')) {
    subject = `${tool} ${JSON.stringify(toolInput)}`;
    findings.push(...mcpFindings(tool, toolInput));
  } else {
    return { findings: [] };
  }

  const kind = SHELL_TOOLS.has(tool) ? 'shell' : FILE_TOOLS.has(tool) ? 'file' : 'mcp';
  findings.unshift(...protectedFindings(tool, toolInput, input.cwd || project, kind));

  const disabled = new Set(config.guard?.disabledRules ?? []);
  const extra = new Set(config.guard?.extraRules ?? []);
  const active = findings.filter((f) => NEVER_DISABLED.has(f.id) || !disabled.has(f.id));
  if (extra.has('git-commit') && SHELL_TOOLS.has(tool) && /\bgit\b[^;&|\n]*\bcommit\b/i.test(subject)) {
    active.push({ id: 'git-commit', label: 'commit (required by the project policy)', detail: subject.slice(0, 200) });
  }
  return { findings: active, subject, tool };
};

// Without a transcript (tests, hosts that omit it) the ledger is the only record; with one, it must back the grant.
const transcriptVerifier = (input) => {
  const file = input.transcript_path;
  if (!file) return undefined;
  return (grant) => {
    try {
      return grantBackedByTranscript(grant, humanPrompts(file, grant.grantedAt - GRANT_TTL_MS));
    } catch {
      return false;
    }
  };
};

const deny = (reason) => ({ hookSpecificOutput: { hookEventName: 'PreToolUse', permissionDecision: 'deny', permissionDecisionReason: reason } });

// Only `cd <absolute> &&` pins the folder: with `;` a failed cd runs the rest where the shell already was.
const PINNED_CD = /^\s*cd\s+(?:\/d\s+)?(?:"(?:[A-Za-z]:[\\/]|\/)[^"]*"|'(?:[A-Za-z]:[\\/]|\/)[^']*'|(?:[A-Za-z]:[\\/]|\/)[^\s;&|]*)\s*&&/;

export const pinsFolder = (tool, subject) => SHELL_TOOLS.has(tool) && tool !== 'PowerShell' && PINNED_CD.test(String(subject ?? ''));

// Claude Code strips a leading `cd <dir> &&` before hooks when the shell is already in <dir>, so the shell's own
// folder (the hook's cwd), not the project root, says where the command runs.
export const shellFolder = (tool, input, project) => (SHELL_TOOLS.has(tool) && input.cwd ? path.resolve(input.cwd) : project);

// The folder stays in the fingerprint unless the command fixes it: the same `git push` in another folder is another repo.
export const grantFingerprint = (tool, findings, subject, project) =>
  fingerprint(tool, findings[0], [...new Set(findings.map((f) => f.scope ?? subject))].join('\n'), pinsFolder(tool, subject) ? null : project);

const main = (input) => {
  const project = projectDir(input);
  const commitIssue = commitViolation(input.tool_name ?? '', input.tool_input ?? {});
  if (commitIssue) {
    metric(project, { event: 'guard', tool: input.tool_name, rule: 'commit-policy', decision: 'blocked' });
    emit(deny(`guard (ai-engine-tools): ${commitIssue} This is not an approval request: fix the message.`));
    return;
  }
  const evaluated = evaluate(input, project);
  const { subject, tool } = evaluated;
  let { findings } = evaluated;
  if (!findings.length) return;
  if (godmodeState({ sessionId: input.session_id, transcriptPath: input.transcript_path })) {
    const floor = findings.filter((f) => FLOOR.has(f.id));
    if (!floor.length) {
      metric(project, { event: 'guard', tool, rule: findings[0].id, decision: 'godmode' });
      return;
    }
    findings = floor;
  }

  const primary = findings[0];
  // Findings without a scope (secret in the command, file and MCP calls) bind the grant to the whole call.
  const folder = shellFolder(tool, input, project);
  const fp = grantFingerprint(tool, findings, subject, folder);
  const pinned = pinsFolder(tool, subject);
  const grant = consumeGrant({ sessionId: input.session_id, fp, verify: transcriptVerifier(input) });
  if (grant && !grant.rejected) {
    metric(project, { event: 'guard', tool, rule: primary.id, decision: 'authorized', request: grant.id });
    return;
  }
  if (grant?.rejected) metric(project, { event: 'guard', tool, rule: primary.id, decision: 'grant-rejected', request: grant.id });
  const joined = [...new Set(findings.map((f) => String(f.scope ?? f.detail ?? '')))].join('; ');
  // The scope is rebuilt with `;`; repeating it that way would no longer pin the folder, so show the `&&` back.
  const detail = findings.some((f) => f.id === 'secret-in-command')
    ? '[command with secret omitted]'
    : pinned ? joined.replace(/^(\s*cd\s+(?:\/d\s+)?(?:"[^"]*"|'[^']*'|\S+))\s*;\s*/, '$1 && ') : joined;
  const action = `${primary.label}: ${detail.length > 160 ? `${detail.slice(0, 159)}…` : detail}`;
  const request = recordRequest({ sessionId: input.session_id, fp, summary: action, category: primary.id, cwd: folder });
  metric(project, { event: 'guard', tool, rule: primary.id, decision: 'blocked', request: request.id });
  const block = authorizationBlock({
    title: findings.map((f) => f.label).join('; '),
    action: detail.length > 160 ? `${detail.slice(0, 159)}…` : detail,
    risk: RISK[primary.id] ?? 'critical or irreversible effect',
    id: request.id,
    cwd: SHELL_TOOLS.has(tool) && !pinned ? folder : undefined,
  });
  emit(
    deny(
      [
        'guard (ai-engine-tools): critical operation blocked.',
        input.agent_id ? 'You are a subagent: hand this request back to the main agent and stop this step.' : 'Show the user the block below unchanged; if steps of the same request already ran, add the line "- **Done:** ..." before Next and, if the request repeats an approval already given, "- **Why again:** ...". Keep doing independent work while waiting.',
        'Do not try an equivalent command to get around it. After the user sends APPROVE, run what appears under Next exactly as shown (alone or inside a larger command), in the Folder shown when the block has one.',
        '',
        block,
      ].join('\n'),
    ),
  );
};

// Fail closed only where the input looks critical; a guard bug must not freeze every harmless tool call.
if (process.argv[1]?.endsWith('guard.mjs')) {
  const { raw, input, error } = readStdin();
  try {
    if (error) throw error;
    main(input);
  } catch (failure) {
    process.stderr.write(`guard: internal failure: ${failure?.message ?? failure}\n`);
    if (SUSPICIOUS.test(raw)) emit(deny('guard: internal failure while evaluating a potentially critical operation; blocked for safety. Run `aiet doctor`.'));
  }
}
