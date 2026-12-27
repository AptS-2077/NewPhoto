import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { randomUUID } from 'node:crypto';

const source = readFileSync(new URL('../web/app.js', import.meta.url), 'utf8');
const controls = new Map();
function find(selector) {
  if (!controls.has(selector)) controls.set(selector, {
    value: 'draft', dataset: { generationMode: 't2i' }, classList: { toggle() {} },
    matches: () => false, querySelectorAll: () => [find('#generate-submit')],
  });
  return controls.get(selector);
}
let tick;
const context = vm.createContext({
  document: { hidden: false, querySelector: find }, crypto: { randomUUID },
  clearTimeout() {}, setTimeout(callback, ms) { if (ms === 15000) tick = callback; },
});
vm.runInContext(source.replace('export async function bootNewPhoto', 'async function bootNewPhoto'), context);
const state = vm.runInContext('state', context);
const exhausted = { metering_mode: 'count', field: 'count', used: 1, limit: 1, resets_at: '2099-01-01T00:00:00Z' };
Object.assign(state, {
  user: { permissions: ['image.generate'] }, route: '/generate', usage: exhausted,
  formats: [{ id: 'draft' }], models: [{ id: 'draft' }],
});
const submit = find('#generate-submit');
const available = { ...exhausted, limit: 2 };
let reads = 0;
let readUsage = () => available;
const keys = [];
let rejectTask = false;
let loseResponse = false;
const tasks = new Map();
context.pollActiveTask = async () => {};
context.schedulePolling = () => {};
context.identity = async () => {};
context.api = async (path, options) => {
  if (path === '/auth/me') return {};
  if (path === '/entry-formats') return { registry_revision: 0 };
  if (path === '/usage') { reads++; return readUsage(); }
  if (path === '/tasks') {
    keys.push(options.headers['Idempotency-Key']);
    if (rejectTask) throw Object.assign(new Error('quota'), { status: 429, details: exhausted });
    const key = keys.at(-1);
    if (tasks.has(key)) assert.equal(options.body, tasks.get(key).body);
    else tasks.set(key, { task_id: `task-${tasks.size + 1}`, body: options.body });
    if (loseResponse) throw new Error('response lost');
    return tasks.get(key);
  }
  throw new Error(path);
};

context.updateGenerateButton();
assert.equal(submit.disabled, true);
context.registryWatch();
context.document.hidden = true;
await tick();
assert.equal(reads, 0);
context.document.hidden = false;
await tick();
assert.equal(reads, 1);
assert.equal(submit.disabled, false);
assert.equal(find('#prompt').value, 'draft');

// An earlier poll must not undo an authoritative quota rejection.
const delayed = Promise.withResolvers();
readUsage = () => delayed.promise;
const poll = context.refreshUsage();
const generate = () => context.submitGeneration({ preventDefault() {} });
rejectTask = true;
await generate();
delayed.resolve(available);
await poll;
assert.equal(submit.disabled, true);
assert.match(find('#generation-hint').textContent, /额度已用完/);
readUsage = () => ({ ...available, limit: 5 });
await tick();
assert.equal(submit.disabled, false);
assert.equal(find('#generate-error').hidden, true);

// Each confirmed submission gets a new key even if the prompt did not change.
rejectTask = false;
await generate();
await generate();
assert.equal(keys.length, 3);
assert.notEqual(keys[1], keys[2]);
// The last credit was spent, but the browser never received the task ID.
state.activeTask = null;
readUsage = () => available;
await tick();
loseResponse = true;
await generate();
const key = keys.at(-1);
const original = tasks.get(key);
assert.equal(state.activeTask, null);
readUsage = () => exhausted;
await tick();
assert.equal(submit.disabled, false);
assert.match(submit.textContent, /重试/);
state.user.permissions = [];
context.updateGenerateButton();
assert.equal(submit.disabled, true);
state.user.permissions = ['image.generate'];

// A different request must be blocked even if submitted directly.
loseResponse = false;
for (const selector of ['#prompt', '#size-select']) {
  find(selector).value = 'changed';
  context.updateGenerateButton();
  assert.equal(submit.disabled, true);
  await generate();
  assert.equal(keys.length, 4);
  find(selector).value = 'draft';
}
context.updateGenerateButton();
assert.equal(submit.disabled, false);
await generate();
assert.equal(keys.length, 5);
assert.equal(keys.at(-1), key);
assert.equal(state.activeTask, original.task_id);
assert.equal(state.generationKey, '');
assert.equal(submit.disabled, true);
await generate();
assert.equal(keys.length, 5);
console.log('Quota UI checks passed');
