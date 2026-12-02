import test from 'node:test';
import assert from 'node:assert/strict';
import { matchRoutes, routeHint } from '../lib/router.mjs';

const routes = [
  { id: 'trivial', match: ['typo'], skills: [], agents: [], mode: 'quick' },
  { id: 'bug', match: ['bug', 'error', 'failing test'], skills: ['engineering-practices'], agents: ['debugger'], mode: 'auto' },
  { id: 'database', match: ['migration', 'slow query'], skills: ['migration-safety'], agents: ['data-migration-reviewer'], mode: 'auto' },
  { id: 'ui', match: ['screen', 'layout'], skills: ['ui-design'], agents: [], mode: 'auto' },
];

test('a request with a route term suggests a skill and a specialist', () => {
  const hint = routeHint('the failing test after the new migration', routes);
  assert.match(hint, /bug: skills engineering-practices; specialist debugger/);
  assert.match(hint, /database: skills migration-safety/);
  assert.match(hint, /do not wait for the owner to type "\/"/);
});

test('a route with no skill or agent does not become a suggestion', () => {
  assert.equal(routeHint('fix this typo in the readme please', routes), null);
});

test('a term only matches as a whole word', () => {
  assert.deepEqual(matchRoutes('the errant object vanished', routes), []);
  assert.deepEqual(matchRoutes('the login screen broke', routes).map((r) => r.id), ['ui']);
});

test('a slash command, a short message and no route inject nothing', () => {
  assert.equal(routeHint('/qa run everything right now', routes), null);
  assert.equal(routeHint('APPROVE', routes), null);
  assert.equal(routeHint('tell me a curiosity about the sky', routes), null);
});

test('at most two routes, the one with more terms first', () => {
  const hint = routeHint('bug with an error on the screen and a slow query in the migration', routes);
  const ids = [...hint.matchAll(/^- (\w+):/gm)].map((m) => m[1]);
  assert.deepEqual(ids, ['bug', 'database']);
});

test('the real framework routing.json loads and routes', () => {
  const hint = routeHint('the slow query on postgres is blocking the api');
  assert.match(hint ?? '', /database: skills [^\n]*migration-safety/);
});

test('Portuguese and English keywords both route to the same route', () => {
  assert.match(routeHint('a consulta lenta no postgres está travando a api') ?? '', /database: skills [^\n]*migration-safety/);
  assert.match(routeHint('the slow query on postgres is blocking the api') ?? '', /database: skills [^\n]*migration-safety/);
  assert.match(routeHint('please resolve the pending items in the backlog') ?? '', /pending: skills resolve-pending/);
  assert.match(routeHint('resolva as pendências do backlog agora') ?? '', /pending: skills resolve-pending/);
});

test('a real route does not fire on a lookalike word', () => {
  assert.doesNotMatch(routeHint('the pendulum clock needs a new spring today') ?? '', /pending:/);
  assert.doesNotMatch(routeHint('retome (resume) a tarefa de refatoração do módulo') ?? '', /pending:/);
});
