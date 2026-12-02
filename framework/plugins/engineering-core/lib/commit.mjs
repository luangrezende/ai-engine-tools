const COMMIT = /\bgit\b[^;&|\n]*\bcommit\b/i;
const PR = /\bgh\s+pr\s+(?:create|edit)\b/i;
const ATTRIBUTION = /co-authored-by:[^\n]*(?:claude|anthropic)|noreply@anthropic\.com|generated with \[?claude code|claude-session:/i;
const SUBJECT = /^(?:feat|fix|refactor|perf|test|docs|chore|build|ci|style|revert)(?:\([\w./-]+\))?!?: \S/;
const MAX_SUBJECT = 72;

// First line of the message when it is a literal; null when it comes from a variable, file or editor.
export const commitSubject = (command) => {
  const heredoc = command.match(/<<-?\s*['"]?\w+['"]?[^\n]*\n([^\r\n]*)/);
  const viaHeredoc = heredoc && (/\s(?:-F\s*-|--file[= ]-)(?=\s|$)/.test(command) || /(?:-[a-z]*m|--message)[\s=]+"\$\(cat\s+<</i.test(command));
  const here = command.match(/(?:-[a-z]*m|--message)\s+@['"]\r?\n([^\r\n]*)/i);
  const quoted = command.match(/(?:^|\s)(?:-[a-z]*m|--message)(?:\s+|=)(["'])([\s\S]*?)\1/i);
  const subject = here?.[1] ?? (viaHeredoc ? heredoc[1] : quoted ? quoted[2].split(/\r?\n|\\n/)[0] : null);
  if (subject == null || /\$[\w({]/.test(subject)) return null;
  return subject.trim();
};

export const commitViolation = (tool, input) => {
  if (tool !== 'Bash' && tool !== 'PowerShell') return null;
  const command = String(input?.command ?? '');
  const isCommit = COMMIT.test(command);
  if (!isCommit && !PR.test(command)) return null;
  if (ATTRIBUTION.test(command)) {
    return 'the author is the user only: remove the Claude attribution line (Co-Authored-By, "Generated with Claude Code", Claude-Session) from the commit/PR and run it again.';
  }
  if (!isCommit || /--no-edit|\bcommit-tree\b/.test(command)) return null;
  const subject = commitSubject(command);
  if (subject == null) return null;
  if (!SUBJECT.test(subject)) {
    return `subject does not follow the standard: use "type: description" (types feat, fix, refactor, perf, test, docs, chore, build, ci, style, revert), short and direct. Received: "${subject.slice(0, 80)}"`;
  }
  if (subject.length > MAX_SUBJECT) {
    return `subject has ${subject.length} characters; the limit is ${MAX_SUBJECT}. Shorten it to the essentials and put a non-obvious why in the body.`;
  }
  return null;
};
