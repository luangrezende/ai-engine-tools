import path from 'node:path';
import crypto from 'node:crypto';
import { readJson, stateRoot, withLock, writeJsonAtomic, shortHash } from './state.mjs';

export const WORD = 'APPROVE';
// Alias kept for users of the Portuguese edition.
export const WORD_ALIAS = 'AUTORIZO';
export const REQUEST_TTL_MS = 30 * 60 * 1000;
// Past REQUEST_TTL_MS a bare APPROVE no longer reaches a request, but the user can still name its id.
export const NAMED_REQUEST_TTL_MS = 24 * 60 * 60 * 1000;
export const GRANT_TTL_MS = 15 * 60 * 1000;

const ledgerPath = (sessionId) => path.join(stateRoot(), 'authorizations', `${shortHash(sessionId || 'no-session')}.json`);

// Text that reaches UserPromptSubmit but was not typed by the user: relayed agent output, notifications, paste.
const PASTED = /<pasted_content\b[^>]*>[\s\S]*?(?:<\/pasted_content\b[^>]*>|$)/giu;
const RELAYED = /<(?:agent-message|cross-session-message|teammate-message|task-notification|fetched-web-content|channel|webhook-payload|tool_result|function_results)\b|\[SYSTEM NOTIFICATION\b|^\s*This session is being continued from a previous conversation/iu;
const FENCED = /```[\s\S]*?(?:```|$)|`[^`\n]*`/g;
const QUOTED = /"[^"\n]*"|“[^”\n]*”|«[^»\n]*»|^\s*>.*$/gmu;

export const ownText = (prompt) => String(prompt ?? '').replace(PASTED, '');

export const isRelayed = (prompt) => RELAYED.test(ownText(prompt));

// APPROVE (or AUTORIZO) must open a line in the user's own words; ids on that line narrow it to those requests.
const GRANT_LINE = /^\s*(?:APPROVE|AUTORIZO)\b(.*)$/gmu;
const REQUEST_ID = /\bA-[0-9A-F]{6}\b/gu;
const NEGATION = /\bN[ÃA]O\s+AUTORIZO\b|\bDO\s+NOT\s+APPROVE\b|\bDON'?T\s+APPROVE\b/iu;
const REVOKE = /^\s*(?:REVOKE|STOP|DENY|REVOGAR|NEGO|PARAR)\b/mu;

export const parseGrant = (prompt) => {
  if (isRelayed(prompt)) return { kind: 'none', reason: 'relayed' };
  const text = ownText(prompt).replace(FENCED, '').replace(QUOTED, '');
  if (NEGATION.test(text) || REVOKE.test(text)) return { kind: 'revoke' };
  const lines = [...text.matchAll(GRANT_LINE)];
  if (lines.length === 0) return { kind: 'none' };
  const requestIds = [...new Set(lines.flatMap(([, rest]) => rest.match(REQUEST_ID) ?? []))];
  return { kind: 'grant', requestIds };
};

const covers = (parsed, id) => parsed.requestIds.length === 0 || parsed.requestIds.includes(id);

// cwd null = the action does not depend on the folder; resolving it would bind the grant to the hook process's cwd.
export const fingerprint = (tool, finding, subject, cwd) =>
  shortHash([tool, finding.id, String(subject).replace(/\s+/g, ' ').trim(), cwd === null ? '' : path.resolve(cwd || '.').toLowerCase()].join('\u0000'));

const load = (sessionId) => readJson(ledgerPath(sessionId), { requests: [], grants: [] });

const prune = (ledger, now) => ({
  requests: ledger.requests.filter((r) => now - r.createdAt < NAMED_REQUEST_TTL_MS && !r.granted),
  grants: ledger.grants.filter((g) => now - g.grantedAt < GRANT_TTL_MS && !g.used),
});

export const recordRequest = ({ sessionId, fp, summary, category, cwd, now = Date.now() }) =>
  withLock(ledgerPath(sessionId), () => {
    const ledger = prune(load(sessionId), now);
    const existing = ledger.requests.find((r) => r.fp === fp);
    if (existing) {
      if (now - existing.createdAt >= REQUEST_TTL_MS) {
        existing.createdAt = now;
        writeJsonAtomic(ledgerPath(sessionId), ledger);
      }
      return existing;
    }
    const request = { id: `A-${crypto.randomBytes(3).toString('hex').toUpperCase()}`, fp, summary, category, cwd, createdAt: now };
    ledger.requests.push(request);
    writeJsonAtomic(ledgerPath(sessionId), ledger);
    return request;
  });

// APPROVE without ids answers every recent open request of the session; with ids, exactly those.
export const applyPrompt = ({ sessionId, prompt, now = Date.now() }) =>
  withLock(ledgerPath(sessionId), () => {
    const parsed = parseGrant(prompt);
    let ledger = prune(load(sessionId), now);
    if (parsed.kind === 'revoke') {
      ledger = { requests: [], grants: [] };
      writeJsonAtomic(ledgerPath(sessionId), ledger);
      return { kind: 'revoke' };
    }
    if (parsed.kind !== 'grant') return parsed;
    const named = parsed.requestIds.length > 0;
    const requests = ledger.requests
      .filter((r) => covers(parsed, r.id) && (named || now - r.createdAt < REQUEST_TTL_MS))
      .sort((a, b) => a.createdAt - b.createdAt);
    if (requests.length === 0) {
      return !named && ledger.requests.length ? { kind: 'grant-expired', expired: ledger.requests } : { kind: 'grant-without-request' };
    }
    for (const request of requests) {
      ledger.grants.push({ fp: request.fp, id: request.id, summary: request.summary, grantedAt: now });
    }
    ledger.requests = ledger.requests.filter((r) => !requests.includes(r));
    writeJsonAtomic(ledgerPath(sessionId), ledger);
    return { kind: 'grant', requests };
  });

// The ledger is a file an agent could reach; a grant only counts if the transcript holds the user's own APPROVE for it.
export const grantBackedByTranscript = (grant, prompts) =>
  prompts.some(({ at, text }) => {
    if (Math.abs(at - grant.grantedAt) > GRANT_TTL_MS) return false;
    const parsed = parseGrant(text);
    return parsed.kind === 'grant' && covers(parsed, grant.id);
  });

export const consumeGrant = ({ sessionId, fp, verify, now = Date.now() }) =>
  withLock(ledgerPath(sessionId), () => {
    const ledger = prune(load(sessionId), now);
    const grant = ledger.grants.find((g) => g.fp === fp);
    if (!grant) return null;
    if (verify && !verify(grant)) {
      ledger.grants = ledger.grants.filter((g) => g !== grant);
      writeJsonAtomic(ledgerPath(sessionId), ledger);
      return { rejected: true, id: grant.id };
    }
    grant.used = true;
    grant.usedAt = now;
    writeJsonAtomic(ledgerPath(sessionId), ledger);
    return grant;
  });

export const authorizationBlock = ({ title, action, risk, id, cwd }) =>
  [
    `**🔒 Approval needed: ${title}**`,
    '',
    ...(cwd ? [`- **Folder:** \`${cwd}\``] : []),
    `- **Next:** \`${action.replaceAll('`', "'")}\``,
    `- **Risk:** ${risk}`,
    '',
    `Reply **APPROVE** (request ${id})`,
  ].join('\n');
