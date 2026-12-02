#!/usr/bin/env node
// Usage: node check-readme.mjs [README.md ...] [--json]
// Exit code 1 when any README has an error; warnings alone exit 0.
import path from 'node:path';
import { checkReadmeFile } from '../../../lib/readme.mjs';

const args = process.argv.slice(2);
const json = args.includes('--json');
const files = args.filter((a) => a !== '--json');
if (files.length === 0) files.push('README.md');

const report = files.map((file) => {
  try {
    return { file, issues: checkReadmeFile(file) };
  } catch (error) {
    return { file, issues: [{ level: 'error', rule: 'read', message: error.message }] };
  }
});

if (json) {
  console.log(JSON.stringify(report, null, 2));
} else {
  for (const { file, issues } of report) {
    const errors = issues.filter((i) => i.level === 'error').length;
    const warnings = issues.length - errors;
    const count = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;
    console.log(`${errors ? 'FAIL' : 'PASS'} ${file} (${count(errors, 'error')}, ${count(warnings, 'warning')})`);
    for (const i of issues) console.log(`  ${i.level === 'error' ? 'error  ' : 'warning'} [${i.rule}] ${i.message}`);
  }
}
process.exitCode = report.some((r) => r.issues.some((i) => i.level === 'error')) ? 1 : 0;
