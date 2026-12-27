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
context.identity = async () => {};
context.api = async (path, options) => {
  if (path === '/auth/me') return {};
  if (path === '/entry-formats') return { registry_revision: 0 };
  if (path === '/usage') { reads++; return readUsage(); }
  if (path === '/tasks') {
    keys.push(options.headers['Idempotency-Key']);
    if (rejectTask) throw Object.assign(new Error('quota'), { details: exhausted });
    return { task_id: 'task' };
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
console.log('Quota UI checks passed');
