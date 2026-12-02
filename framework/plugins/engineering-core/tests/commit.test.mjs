import test from 'node:test';
import assert from 'node:assert/strict';
import { commitSubject, commitViolation } from '../lib/commit.mjs';

const bash = (command) => commitViolation('Bash', { command });
const heredoc = (body) => `git commit -q -F - <<'EOF'\n${body}\nEOF`;

test('blocks Claude attribution in a commit and a PR', () => {
  assert.match(bash(heredoc('fix: x\n\nCo-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>')), /author is the user only/);
  assert.match(bash('git commit -m "feat: x" -m "Co-authored-by: Claude <noreply@anthropic.com>"'), /author is the user only/);
  assert.match(bash('gh pr create --title "feat: x" --body "ok\n\n🤖 Generated with [Claude Code](https://claude.com/claude-code)"'), /author is the user only/);
  assert.match(commitViolation('PowerShell', { command: "git commit -m @'\nfix: x\n\nClaude-Session: abc\n'@" }), /author is the user only/);
});

test('accepts a commit that follows the standard, short and with no attribution', () => {
  for (const command of [
    'git commit -m "feat: x"',
    'git commit -am "fix(guard): block AI trailer"',
    heredoc('refactor: split commit policy\n\nBody with the why.'),
    'git commit -m "$(cat <<\'EOF\'\ndocs: atualiza leia-me\nEOF\n)"',
    "git commit -m @'\nchore: bump version\n'@",
    'git commit --amend --no-edit',
    'git commit -m "$MSG"',
    'git commit',
    'gh pr create --title "feat: x" --body "resumo"',
    'git status',
  ]) {
    assert.equal(commitViolation(command.startsWith('git commit -m @') ? 'PowerShell' : 'Bash', { command }), null, command);
  }
});

test('blocks a subject that does not follow the standard, or a long one', () => {
  assert.match(bash('git commit -m "Bootstrap turns on message suggestion"'), /does not follow the standard/);
  assert.match(bash(heredoc('Update stuff')), /does not follow the standard/);
  assert.match(bash('git commit -m "$(cat <<\'EOF\'\nassorted changes\nEOF\n)"'), /does not follow the standard/);
  assert.match(bash(`git commit -m "feat: ${'a'.repeat(80)}"`), /limit is 72/);
});

test('only looks at Bash and PowerShell', () => {
  assert.equal(commitViolation('Write', { command: 'git commit -m "x"' }), null);
});

test('extracts the subject from each message form', () => {
  assert.equal(commitSubject('git commit -m "feat: a" -m "body"'), 'feat: a');
  assert.equal(commitSubject("git commit --message='fix: b'"), 'fix: b');
  assert.equal(commitSubject(heredoc('test: c\n\nx')), 'test: c');
  assert.equal(commitSubject('git commit -F msg.txt'), null);
});
