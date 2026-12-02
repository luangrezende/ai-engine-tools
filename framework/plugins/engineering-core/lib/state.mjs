import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';

export const FRAMEWORK = 'ai-engine-tools';

// Grants live outside the project so an agent editing project files cannot forge one.
export const stateRoot = () => {
  const base = process.env.AI_ENGINE_STATE_DIR || process.env.CLAUDE_PLUGIN_DATA || path.join(os.homedir(), '.ai-engine-tools', 'state');
  fs.mkdirSync(base, { recursive: true });
  return base;
};

export const hash = (text) => crypto.createHash('sha256').update(String(text)).digest('hex');
export const shortHash = (text) => hash(text).slice(0, 12);

export const readJson = (file, fallback) => {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch {
    return fallback;
  }
};

export const writeJsonAtomic = (file, data) => {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const tmp = `${file}.${process.pid}.${Date.now()}.tmp`;
  fs.writeFileSync(tmp, JSON.stringify(data, null, 2));
  fs.renameSync(tmp, file);
};

const sleep = (ms) => Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);

// mkdir is atomic on every platform; a lock older than staleMs is from a crashed writer.
export const withLock = (target, fn, { timeoutMs = 8000, staleMs = 30000 } = {}) => {
  const lock = `${target}.lock`;
  fs.mkdirSync(path.dirname(lock), { recursive: true });
  const started = Date.now();
  for (;;) {
    try {
      fs.mkdirSync(lock);
      break;
    } catch (error) {
      if (error.code !== 'EEXIST') throw error;
      try {
        if (Date.now() - fs.statSync(lock).mtimeMs > staleMs) fs.rmSync(lock, { recursive: true, force: true });
      } catch {}
      if (Date.now() - started > timeoutMs) throw new Error(`lock ocupado: ${lock}`);
      sleep(25 + Math.floor(Math.random() * 50));
    }
  }
  try {
    return fn();
  } finally {
    fs.rmSync(lock, { recursive: true, force: true });
  }
};

export const projectDir = (input = {}) => path.resolve(process.env.CLAUDE_PROJECT_DIR || input.cwd || process.cwd());

export const manifestPath = (project) => path.join(project, '.claude', 'ai-engine.json');

export const isInitialized = (project) => fs.existsSync(manifestPath(project));

// Projects not initialized by the framework keep session data outside the repo, so git status stays clean.
export const sessionDir = (project) =>
  isInitialized(project) ? path.join(project, '.claude', 'session') : path.join(stateRoot(), 'projects', shortHash(project.toLowerCase()));

export const projectConfig = (project) => readJson(manifestPath(project), {});

export const appendJsonl = (file, record) => {
  try {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.appendFileSync(file, `${JSON.stringify(record)}\n`);
  } catch {}
};

export const metric = (project, record) => appendJsonl(path.join(sessionDir(project), 'metrics.jsonl'), { ts: new Date().toISOString(), ...record });

export const readStdin = () => {
  let raw = '';
  try {
    raw = fs.readFileSync(0, 'utf8');
    return { raw, input: raw.trim() ? JSON.parse(raw) : {} };
  } catch (error) {
    return { raw, input: {}, error };
  }
};

export const emit = (payload) => {
  if (payload) process.stdout.write(JSON.stringify(payload));
};
