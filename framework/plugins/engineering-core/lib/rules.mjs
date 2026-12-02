import path from 'node:path';
import os from 'node:os';

const SEP = String.raw`(?:^|[;&|(\n]|&&|\|\||\$\()\s*`;
const cmd = (body, flags = 'i') => new RegExp(`${SEP}(?:sudo\\s+)?${body}`, flags);

// The subcommand is the first word after git's global options, so "push" inside `stash push` or a commit message is
// not a push.
const GIT = String.raw`git(?:\s+(?:-[Cc]\s+(?:"[^"]*"|'[^']*'|\S+)|--?[\w.-]+(?:=\S+)?))*\s+`;

// A download only runs when the downloader is a command with an argument and its output is piped into an interpreter;
// the same words inside a regex alternation or a sentence are text.
const DOWNLOADER = String.raw`(?:^|[;&|(\n"'\x60]|&&|\|\||\$\()\s*(?:(?:sudo|time|nohup|command|exec)\s+)*(?:curl|wget|iwr|irm|invoke-webrequest|invoke-restmethod)\s`;
// Python/Node given inline code (-c, -e, -p) read the download as data; they still count when that code evals it.
const INLINE_DATA = String.raw`(?:python3?|node)\b(?=[^|;&\n]*\s(?:-[A-Za-z]*c|-[ep]|--eval|--print)\s)(?![^\n]*\b(?:exec|eval|compile|Function|runIn\w*Context)\s*\()`;
const INTERPRETER = String.raw`\|\s*(?:sudo\s+)?(?!${INLINE_DATA})(?:(?:ba|z|da)?sh|iex|invoke-expression|pwsh|powershell|python3?|node)\b`;

export const SHELL_RULES = [
  { id: 'git-force-push', label: 'forced git push', re: cmd(String.raw`${GIT}push\b[^;&|\n]*(?:--force\b|--force-with-lease|--mirror|\s-[a-z]*f\b|\s\+[\w./-]+)`) },
  { id: 'git-push-protected', label: 'git push to a protected branch', re: cmd(String.raw`${GIT}push\b[^;&|\n]*\s(?:\S+\s+)?(?:\S+:)?(?:main|master|production|prod|release(?:\/\S*)?|develop)\b`) },
  { id: 'git-push', label: 'git push (sends code to the remote)', re: cmd(String.raw`${GIT}push\b`) },
  { id: 'git-history-destroy', label: 'git history or change discard', re: cmd(String.raw`${GIT}(?:reset\s+[^;&|\n]*--hard|clean\s+[^;&|\n]*-[a-z]*f|checkout\s+(?:[^;&|\n]*\s)?--\s+\.(?=\s|$|[;&|])|restore\s+(?:--\S+\s+)*\.(?:\s|$)|stash\s+(?:drop|clear)|push\s+[^;&|\n]*--delete|filter-(?:branch|repo)|update-ref\s+-d|reflog\s+expire)`) },
  // Case matters here: `branch -d` only deletes merged branches; `-D` and `--delete --force` lose unmerged commits.
  { id: 'git-history-destroy', label: 'git history or change discard', re: cmd(String.raw`${GIT}branch\b[^;&|\n]*(?:\s-[a-zA-Z]*D[a-zA-Z]*\b|--delete\s+--force|--force\s+--delete)`, '') },
  { id: 'remote-exec', label: 'running a script downloaded from the internet', re: new RegExp(String.raw`${DOWNLOADER}[^\n]*${INTERPRETER}|\b(?:iex|invoke-expression)\s*\(?\s*\(?\s*(?:new-object\s+net\.webclient|iwr|irm|invoke-webrequest|invoke-restmethod)`, 'i') },
  { id: 'data-upload', label: 'local file or data sent to an external service', re: /\bcurl\b[^\n]*(?:\s-T\s|\s--upload-file\s|\s(?:-d|--data(?:-binary|-raw|-urlencode)?|-F|--form)\s+['"]?@)|\b(?:invoke-webrequest|invoke-restmethod|iwr|irm)\b[^\n]*-InFile\b|\b(?:scp|rsync|sftp)\b[^\n]*\S+@\S+:/i },
  { id: 'sql-destructive', label: 'destructive SQL', re: /\b(?:drop\s+(?:table|database|schema|index|view|user|role)|truncate\s+(?:table\s+)?\w|delete\s+from\s+[\w."[\]]+\s*(?:;|$|"|')|alter\s+table\s+[\w."[\]]+\s+drop\s)/i },
  { id: 'db-reset', label: 'database reset or drop by tool', re: cmd(String.raw`(?:dotnet\s+ef\s+database\s+drop|prisma\s+(?:migrate\s+reset|db\s+push\s+[^;&|\n]*--force-reset)|rails\s+db:(?:drop|reset)|rake\s+db:(?:drop|reset)|django-admin\s+flush|python\s+manage\.py\s+flush|redis-cli\b[^;&|\n]*\bflush(?:all|db)|mongo(?:sh)?\b[^;&|\n]*dropDatabase)`) },
  { id: 'deploy', label: 'deploy or infrastructure change', re: cmd(String.raw`(?:vercel\b[^;&|\n]*(?:--prod|\bdeploy\b|\bpromote\b)|netlify\s+deploy\b[^;&|\n]*--prod|railway\s+(?:up|deploy|down|redeploy)|fly(?:ctl)?\s+(?:deploy|destroy|scale)|heroku\s+(?:releases:rollback|apps:destroy|ps:scale)|kubectl\b[^;&|\n]*\b(?:apply|delete|replace|scale|rollout\s+(?:restart|undo)|drain|cordon|patch|edit)\b|helm\s+(?:install|upgrade|uninstall|delete|rollback)|terraform\s+(?:apply|destroy|import|taint|state\s+(?:rm|mv|push))|tofu\s+(?:apply|destroy)|pulumi\s+(?:up|destroy|refresh)|cdk\s+(?:deploy|destroy)|serverless\s+(?:deploy|remove)|sls\s+(?:deploy|remove)|eb\s+(?:deploy|terminate)|gcloud\b[^;&|\n]*\b(?:deploy|delete)\b|az\b[^;&|\n]*\b(?:delete|create|deploy|purge|update|set)\b|aws\b[^;&|\n]*\s(?:delete-\S+|terminate-\S+|put-\S+|create-\S+|update-\S+|rb|rm|deploy)\b|docker\s+push|docker\s+(?:system|volume|image)\s+prune|npm\s+(?:publish|unpublish|deprecate)|pnpm\s+publish|yarn\s+(?:npm\s+)?publish|dotnet\s+nuget\s+(?:push|delete)|cargo\s+publish|twine\s+upload|gh\s+(?:release\s+(?:create|delete)|pr\s+merge|repo\s+(?:delete|archive|edit)|secret\s+(?:set|delete)|workflow\s+run|api\b[^;&|\n]*-X\s*(?:DELETE|PUT|PATCH|POST)))`) },
  { id: 'security-disable', label: 'security control or check turned off', re: /--no-verify\b|\bgit\b[^;&|\n]*\bcommit\b[^;&|\n]*\s-[a-z]*n\b|--dangerously-skip-permissions|bypassPermissions|\bSet-MpPreference\b[^\n]*-Disable|\bnetsh\s+advfirewall\b[^\n]*\boff\b|\bSet-ExecutionPolicy\s+(?:Unrestricted|Bypass)\b[^\n]*-Scope\s+(?:LocalMachine|CurrentUser)|\bchmod\s+(?:-R\s+)?0?777\b|\bicacls\b[^\n]*\/grant\s+(?:\*S-1-1-0|Everyone)/i },
  { id: 'privileged-install', label: 'privileged or global install', re: cmd(String.raw`(?:sudo\s+\S|runas\b|winget\s+(?:install|upgrade|uninstall)|choco\s+(?:install|upgrade|uninstall)|scoop\s+install|msiexec\b|apt(?:-get)?\s+(?:install|remove|purge)|dnf\s+install|yum\s+install|pacman\s+-S|brew\s+(?:install|uninstall)|npm\s+(?:i|install|add)\s+[^;&|\n]*(?:-g\b|--global)|pnpm\s+add\s+[^;&|\n]*-g\b|yarn\s+global\s+add|pip3?\s+install\s+[^;&|\n]*--(?:user|break-system-packages)|dotnet\s+tool\s+install\s+[^;&|\n]*(?:-g\b|--global)|Start-Process\b[^;&|\n]*-Verb\s+RunAs|setx\b|reg\s+(?:add|delete)\s+HKLM|claude\s+(?:plugin|mcp)\s+(?:install|add|remove|uninstall))`) },
  { id: 'secret-read', label: 'credential read through the shell', re: /(?:\b(?:cat|type|more|less|head|tail|gc|get-content|bat|xxd|base64|strings)\b|<)\s+[^\n|;&]*(?:\.ssh[\\/](?:id_\w+|[\w.-]+\.pem)\b|\.aws[\\/]credentials|\.docker[\\/]config\.json|\.netrc\b|\.pgpass\b|\.npmrc\b|\.git-credentials|(?<=[\\/\s])\.env(?:\.(?!example|sample|template|dist)\w+)?(?=\s|$|['"])|\.claude[\\/]\.credentials\.json)/i },
  { id: 'settings-write', label: 'change to Claude Code permissions/configuration', re: /(?:>>?\s*["']?[^\s;|&"']*|(?:\btee\b|Set-Content|Add-Content|Out-File|Copy-Item|Move-Item|\bcp\b|\bmv\b|\bsed\s+-i)[^;|&\n]*)(?:\.claude[\\/](?:settings(?:\.local)?\.json|ai-engine\.json)|managed-settings\.json)/i },
];

const SAFE_DELETE = /(?:^|[\\/])(?:node_modules|dist|build|out|bin|obj|target|coverage|\.next|\.nuxt|\.turbo|\.cache|\.pytest_cache|__pycache__|\.parcel-cache|tmp|temp|\.tmp|TestResults|playwright-report|test-results|\.playwright-mcp)(?:[\\/]|$)/i;

const RECURSIVE_DELETE = [
  /(?:^|[;&|(\n]|&&)\s*(?:sudo\s+)?rm\s+(?:-[a-z]*r[a-z]*\b|--recursive\b)[^;&|\n]*/gi,
  /(?:^|[;&|(\n]|&&)\s*(?:Remove-Item|ri|rmdir|rd|del|erase)\b[^;&|\n]*(?:-Recurse\b|\/s\b)[^;&|\n]*/gi,
  /(?:^|[;&|(\n]|&&)\s*(?:find\b[^;&|\n]*-delete\b|shred\b|wipe\b|format\s+[a-z]:|mkfs\b|dd\s+if=)[^;&|\n]*/gi,
];

const tempRoots = () => [os.tmpdir(), process.env.TEMP, process.env.TMP, '/tmp', '/var/tmp'].filter(Boolean).map((p) => path.resolve(p).toLowerCase());

const targetsOf = (segment) =>
  segment
    .split(/[\s,]+/)
    .slice(1)
    .filter((t) => t && !t.startsWith('-') && !/^\/[a-z]$/i.test(t))
    .map((t) => t.replace(/^['"]|['"]$/g, ''));

const isSafeTarget = (target) => {
  if (!target || /^[*.]+$/.test(target) || target === '/' || target === '~' || /^[a-z]:\\?$/i.test(target)) return false;
  if (SAFE_DELETE.test(target)) return true;
  if (/\$env:TEMP|\$TMPDIR|%TEMP%/i.test(target)) return true;
  const abs = path.resolve(target).toLowerCase();
  return tempRoots().some((root) => abs.startsWith(root + path.sep) || abs.startsWith(root + '/'));
};

export const recursiveDeleteFinding = (command) => {
  for (const re of RECURSIVE_DELETE) {
    for (const match of command.matchAll(re)) {
      const segment = match[0].replace(/^[;&|(\n\s]+/, '');
      if (/^(?:find|shred|wipe|format|mkfs|dd)\b/i.test(segment)) return { id: 'destructive-delete', label: 'destructive delete/overwrite', detail: segment.trim() };
      const targets = targetsOf(segment).filter((t) => !/^(?:-Force|-Recurse|-Path|-LiteralPath|-ErrorAction|SilentlyContinue|Stop)$/i.test(t));
      if (targets.length === 0 || !targets.every(isSafeTarget)) return { id: 'recursive-delete', label: 'recursive delete outside a disposable folder', detail: segment.trim() };
    }
  }
  return null;
};

export const SECRET_PATTERNS = [
  { id: 'private-key', re: /-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY-----/ },
  { id: 'aws-access-key', re: /\b(?:AKIA|ASIA)[0-9A-Z]{16}\b/ },
  { id: 'github-token', re: /\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{60,}\b/ },
  { id: 'anthropic-key', re: /\bsk-ant-[A-Za-z0-9_-]{30,}\b/ },
  { id: 'openai-key', re: /\bsk-(?:proj-)?[A-Za-z0-9_-]{32,}\b/ },
  { id: 'slack-token', re: /\bxox[abpors]-[A-Za-z0-9-]{10,}\b/ },
  { id: 'google-api-key', re: /\bAIza[0-9A-Za-z_-]{35}\b/ },
  { id: 'stripe-key', re: /\b(?:sk|rk)_live_[0-9A-Za-z]{20,}\b/ },
  { id: 'jwt', re: /\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b/ },
  { id: 'connection-string-password', re: /\b(?:postgres(?:ql)?|mysql|mongodb(?:\+srv)?|redis|amqps?):\/\/[^:\s/]+:(?!\$\{|\{\{|<|password\b|senha\b|changeme\b|\*+@)[^@\s]{4,}@/i },
  { id: 'password-assignment', re: /\b(?:password|passwd|pwd|secret|api[_-]?key|token)\s*[:=]\s*["'](?!\$\{|\{\{|<|changeme|example|dummy|test|xxx|\*+)[^"'\s]{12,}["']/i },
];

export const findSecret = (text) => {
  if (!text) return null;
  for (const p of SECRET_PATTERNS) if (p.re.test(text)) return p.id;
  return null;
};

const SECRET_FILE = /(?:^|[\\/])(?:\.env(?:\.(?!example$|sample$|template$|dist$|defaults$)[\w.-]+)?|[\w.-]*\.(?:pem|key|p12|pfx|jks|keystore)|id_(?:rsa|ed25519|ecdsa|dsa)|credentials(?:\.json)?|\.netrc|\.pgpass|\.git-credentials|secrets?\.(?:json|ya?ml|toml))$/i;
const CLAUDE_CONFIG_FILE = /(?:^|[\\/])\.claude[\\/](?:settings(?:\.local)?\.json|ai-engine\.json)$|(?:^|[\\/])managed-settings\.json$/i;

export const fileFindings = (filePath) => {
  const findings = [];
  if (SECRET_FILE.test(filePath)) findings.push({ id: 'secret-file', label: 'write to a credential file', detail: filePath });
  if (CLAUDE_CONFIG_FILE.test(filePath)) findings.push({ id: 'settings-write', label: 'change to Claude Code permissions/configuration', detail: filePath });
  return findings;
};

const MCP_DESTRUCTIVE = /(?:^|_)(?:delete|drop|destroy|remove|purge|truncate|deploy|publish|merge|transfer|pay|payment|refund|charge|send|post_message|send_email|force_push|push_files|revoke|rotate|terminate)(?:_|$)/i;
const MCP_SQL = /(?:^|_)(?:execute|query|run|sql)(?:_|$)/i;

export const mcpFindings = (toolName, input) => {
  const name = toolName.replace(/^mcp__/, '');
  const findings = [];
  const tool = name.split('__').slice(1).join('__') || name;
  if (MCP_DESTRUCTIVE.test(tool)) findings.push({ id: 'mcp-destructive', label: `MCP with destructive external effect (${tool})`, detail: toolName });
  if (MCP_SQL.test(tool)) {
    const text = JSON.stringify(input ?? {});
    const sql = SHELL_RULES.find((r) => r.id === 'sql-destructive');
    if (sql.re.test(text) || /\b(?:update\s+[\w."]+\s+set\s+(?:(?!where).)*$|insert\s+into|grant\s|revoke\s|create\s+(?:user|role))/i.test(text)) {
      findings.push({ id: 'mcp-sql-write', label: 'SQL write via MCP', detail: toolName });
    }
  }
  const secret = findSecret(JSON.stringify(input ?? {}));
  if (secret) findings.push({ id: 'secret-egress', label: `secret sent to an MCP tool (${secret})`, detail: toolName });
  return findings;
};

const SEGMENTS = /\s*(?:&&|\|\||;|\n)\s*/;

// The authorization block must show the dangerous part of a compound command, not its harmless prefix.
const matchedSegment = (rule, text) => text.split(SEGMENTS).find((segment) => rule.re.test(segment)) ?? text;

const clip = (text, max = 160) => (text.length > max ? `${text.slice(0, max - 1)}…` : text);

const CONTEXT = /^(?:(?:cd|chdir|pushd|popd|set-location|push-location|pop-location|sl|export|unset|set)(?:\s|$)|\$env:\w+\s*=|[A-Za-z_]\w*=)/i;

const tester = (re) => {
  const once = new RegExp(re.source, re.flags.replace('g', ''));
  return (segment) => once.test(segment);
};

// A grant covers every dangerous segment plus whatever earlier segment changes where or how it runs, so the harmless
// rest of a compound command can change without voiding it, but a second push or the same push in another folder
// cannot reuse it.
const scopeOf = (text, isCritical) => {
  const segments = text.split(SEGMENTS).map((s) => s.replace(/^[(\s]+/, '').trim());
  const last = segments.findLastIndex(isCritical);
  if (last < 0) return text;
  return segments.slice(0, last + 1).filter((s) => isCritical(s) || CONTEXT.test(s)).join('; ');
};

const HELP_ONLY = new Set(['privileged-install', 'deploy', 'db-reset']);
const isHelp = (segment) => /\s--help(?:\s|$)/.test(segment) && !/[>]|\|\s*(?:sh|bash|iex)\b/.test(segment);

// `tool subcommand --help` prints usage and changes nothing; only rules about running a tool are relaxed.
const onlyHelp = (rule, text) => HELP_ONLY.has(rule.id) && text.split(SEGMENTS).filter((s) => rule.re.test(s)).every(isHelp) && text.split(SEGMENTS).some((s) => rule.re.test(s));

// These rules match a bare word, so a search pattern or the text of a pending item that names the word is data, not
// the act. Only a segment that cannot run anything else (no substitution, no preprocessor, piped only into filters)
// is set aside.
const TEXT_RULES = new Set(['security-disable', 'sql-destructive']);
const INERT_HEAD = /^(?:grep|egrep|fgrep|rg|ag|ack|findstr|select-string|sls|git\s+(?:grep|log)|(?:\S*[\\/])?aet(?:\.exe)?\s+pending\s+add|dotnet\s+run\b[^|]*\bAIEngineTools\.Cli\b[^|]*\s--\s+pending\s+add)\b/i;
const FILTER = /^(?:head|tail|wc|sort|uniq|cut|less|more|cat|grep|rg|findstr|select-string|select-object|measure-object|out-string)\b/i;
const RUNS_CODE = /\$\(|`|<\(|\s--pre\b|\s-O\b|--open-files-in-pager/i;

const pipeParts = (segment) => {
  const parts = [''];
  let quote = null;
  for (const ch of segment) {
    if (quote) quote = ch === quote ? null : quote;
    else if (ch === '"' || ch === "'") quote = ch;
    else if (ch === '|') {
      parts.push('');
      continue;
    }
    parts[parts.length - 1] += ch;
  }
  return parts.map((part) => part.trim());
};

const isInert = (segment) => {
  if (RUNS_CODE.test(segment)) return false;
  const [head, ...piped] = pipeParts(segment);
  return INERT_HEAD.test(head) && piped.every((part) => FILTER.test(part));
};

export const shellFindings = (command) => {
  const text = String(command ?? '');
  const active = text.split(SEGMENTS).filter((segment) => !isInert(segment.trim())).join('\n');
  const findings = [];
  for (const rule of SHELL_RULES) {
    const subject = TEXT_RULES.has(rule.id) ? active : text;
    if (rule.re.test(subject) && !onlyHelp(rule, subject)) {
      if (rule.id === 'git-push' && findings.some((f) => f.id.startsWith('git-'))) continue;
      findings.push({ id: rule.id, label: rule.label, detail: clip(matchedSegment(rule, subject).trim()), scope: scopeOf(text, tester(rule.re)) });
    }
  }
  const del = recursiveDeleteFinding(text);
  if (del) {
    const deletes = RECURSIVE_DELETE.map(tester);
    findings.push({ ...del, scope: scopeOf(text, (s) => deletes.some((t) => t(s))) });
  }
  const secret = findSecret(text);
  if (secret) findings.push({ id: 'secret-in-command', label: `secret in the command text (${secret})`, detail: '[omitido]' });
  return findings;
};
