import fs from 'node:fs';
import path from 'node:path';

// Canonical names; the synonyms only warn so older READMEs keep passing while they converge.
// README.pt-BR.md uses the Portuguese names; everything else uses the English ones.
const LANGUAGES = {
  en: {
    quickStart: { name: 'Quick start', match: /^quick start$/i },
    synonyms: /^(getting started|get started|run it( locally)?|running it|install(ation)?|setup|how to run|download|how to play)$/i,
    license: { name: 'License', match: /^license\b/i },
  },
  pt: {
    quickStart: { name: 'Início rápido', match: /^início rápido$/i },
    synonyms: /^(começar|comece aqui|como rodar|como usar|instala(ção|r)|download|como jogar)$/i,
    license: { name: 'Licença', match: /^licença\b/i },
  },
};
const DISCOURAGED = /^(overview|introduction|key characteristics|key features|acknowledg(e)?ments|table of contents)$/i;
const SMALL_WORDS = new Set(['a', 'an', 'and', 'as', 'at', 'by', 'for', 'in', 'of', 'on', 'or', 'the', 'to', 'vs', 'with']);
const MAX_BADGES = 4;

const stripCode = (markdown) => markdown.replace(/^(```|~~~)[\s\S]*?^\1[^\n]*$/gm, (block) => block.replace(/[^\n]/g, ' '));

const isBadge = (src) => /img\.shields\.io|badge\.svg|badgen\.net|\/badges?\//i.test(src);

const images = (text) => [
  ...[...text.matchAll(/!\[[^\]]*\]\(\s*<?([^)\s>]+)>?[^)]*\)/g)].map((m) => m[1]),
  ...[...text.matchAll(/<img\b[^>]*\bsrc=["']([^"']+)["']/gi)].map((m) => m[1]),
];

const links = (text) => [
  ...[...text.matchAll(/(?<!!)\[[^\]]*\]\(\s*<?([^)\s>]+)>?[^)]*\)/g)].map((m) => m[1]),
  ...[...text.matchAll(/<a\b[^>]*\bhref=["']([^"']+)["']/gi)].map((m) => m[1]),
];

// "Getting Started" style: every plain word after the first is capitalized. Acronyms and code-like words are ignored,
// so a heading made only of proper nouns can still warn; that is why this rule is a warning.
// A label after a separator ("Chapter 1 · Search") starts a new segment, and text in parentheses is skipped.
export const isTitleCase = (heading) => {
  const segments = heading.replace(/`[^`]*`/g, ' ').replace(/\([^)]*\)/g, ' ').split(/\s[·:—–|-]\s|:\s/);
  const plain = segments.flatMap((segment) => segment.replace(/[*_?!.,]/g, ' ').split(/\s+/).filter(Boolean).slice(1))
    .filter((w) => /^[A-Za-z]+$/.test(w) && !SMALL_WORDS.has(w.toLowerCase()) && w !== w.toUpperCase());
  return plain.length > 0 && plain.every((w) => /^[A-Z]/.test(w));
};

const isLocal = (target) => !/^([a-z][a-z0-9+.-]*:|#|\/\/|\.\.\/\.\.\/)/i.test(target);

/**
 * Checks a README against the standard in skills/readme/SKILL.md.
 * @param {string} markdown README contents.
 * @param {{ dir?: string, fileName?: string }} [options] dir enables local link and translation checks.
 * @returns {{ level: 'error' | 'warning', rule: string, message: string }[]}
 */
export const checkReadme = (markdown, options = {}) => {
  const issues = [];
  const add = (level, rule, message) => issues.push({ level, rule, message });
  const source = String(markdown ?? '').replace(/\r\n/g, '\n');
  const text = stripCode(source);
  const lines = text.split('\n');
  const headings = lines.map((l) => l.match(/^(#{1,6})\s+(.+?)\s*#*\s*$/)).filter(Boolean).map((m) => ({ level: m[1].length, title: m[2].trim() }));
  const sections = headings.filter((h) => h.level === 2).map((h) => h.title);

  const h1Index = lines.findIndex((l) => /^#\s+\S/.test(l) || /^<h1\b/i.test(l.trim()));
  if (h1Index < 0 || h1Index > 5) add('error', 'title', 'missing title (# Name) at the top');

  const firstSection = lines.findIndex((l, i) => i > h1Index && /^##\s/.test(l));
  const intro = lines.slice(Math.max(h1Index + 1, 0), firstSection < 0 ? lines.length : firstSection);
  const prose = intro.filter((l) => {
    const t = l.trim();
    if (!t || /^</.test(t) || /^!\[/.test(t) || /^\[!\[/.test(t) || /^[|>-]/.test(t)) return false;
    const withoutLinks = t.replace(/\[[^\]]*\]\([^)]*\)/g, '').replace(/[·|\s]/g, '');
    return withoutLinks.length >= 20;
  });
  if (prose.length === 0) add('error', 'summary', 'missing sentence saying what the project does, before the first section');

  const visuals = images(text).filter((src) => !isBadge(src));
  const sourceIntro = source.split('\n').slice(0, firstSection < 0 ? undefined : firstSection).join('\n');
  const sampleOutput = /^```(console|text|output)\s*$/m.test(sourceIntro);
  if (visuals.length === 0 && !/^```mermaid/m.test(source) && !sampleOutput) {
    add('error', 'visual', 'missing screenshot, GIF, diagram (```mermaid) or real output (```console before the first section); a badge does not count');
  }

  const lang = LANGUAGES[/\.pt-BR\.md$/i.test(options.fileName ?? '') ? 'pt' : 'en'];
  const { quickStart, license } = lang;
  if (!sections.some((s) => quickStart.match.test(s))) {
    const synonym = sections.find((s) => lang.synonyms.test(s));
    if (synonym) add('warning', 'quick-start', `section "${synonym}" should be named "${quickStart.name}"`);
    else add('error', 'quick-start', `missing section "## ${quickStart.name}" with the shortest path to run or use it`);
  }

  if (!sections.some((s) => license.match.test(s))) {
    if (/\blicen[cs]e\b|licença|\bMIT\b|\(LICENSE[^)]*\)/i.test(text)) add('warning', 'license', `the license should be in a "## ${license.name}" section, at the end`);
    else add('error', 'license', `missing section "## ${license.name}"`);
  } else if (sections.at(-1) && !license.match.test(sections.at(-1))) {
    add('warning', 'license', `"## ${license.name}" should be the last section`);
  }

  for (const h of headings.filter((x) => x.level >= 2)) {
    if (isTitleCase(h.title)) add('warning', 'sentence-case', `heading "${h.title}" is in Title Case; capitalize only the first letter`);
    if (DISCOURAGED.test(h.title)) add('warning', 'section', `section "${h.title}" adds nothing; cut it or merge it into the summary/What it does`);
  }

  const badges = images(text).filter(isBadge).length;
  if (badges > MAX_BADGES) add('warning', 'badges', `${badges} badges; keep at most ${MAX_BADGES} (CI, license, release, demo)`);

  if (options.dir) {
    for (const target of [...images(text), ...links(text)].filter(isLocal)) {
      const clean = decodeURIComponent(target.split('#')[0].split('?')[0]);
      if (clean && !fs.existsSync(path.resolve(options.dir, clean))) add('error', 'link', `broken local link: ${target}`);
    }
    const fileName = options.fileName ?? 'README.md';
    const pair = fileName === 'README.md' ? 'README.pt-BR.md' : fileName === 'README.pt-BR.md' ? 'README.md' : null;
    if (pair && fs.existsSync(path.join(options.dir, pair)) && !links(text).some((l) => l.split('#')[0] === pair)) {
      add('error', 'translation', `${pair} exists; link the versions to each other at the top`);
    }
  }
  return issues;
};

export const checkReadmeFile = (file) => {
  const full = path.resolve(file);
  return checkReadme(fs.readFileSync(full, 'utf8'), { dir: path.dirname(full), fileName: path.basename(full) });
};
