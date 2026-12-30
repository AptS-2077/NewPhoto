// Run with `node tests/preview-ui.mjs`. Exercise the actual generation poller without a browser.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../web/app.js', import.meta.url), 'utf8');
const canvas = { dataset: {}, replaceChildren(image) { this.image = image; } };
const footer = { replaceChildren() {} };
const document = { querySelector: selector => ({ '#result-canvas': canvas, '#generation-progress': footer })[selector] };
const context = vm.createContext({ document, performance });
vm.runInContext(source.replace('export async function bootNewPhoto', 'async function bootNewPhoto'), context);
Object.assign(vm.runInContext('state', context), {
  route: '/generate', activeTask: 'task-1', user: { permissions: ['task.read_own', 'asset.download_own'] },
});
const task = { id: 'task-1', status: 'succeeded', request: { prompt: 'test' }, assets: [{ id: 'first' }] };
context.api = async path => {
  assert.equal(path, '/tasks/task-1');
  return { task };
};
context.refreshUsage = async () => {};
const sources = [];
const downloads = [];
context.node = (tag, attrs) => {
  if (attrs.src) sources.push(attrs.src);
  if (tag === 'a' && 'download' in attrs) downloads.push(attrs.href);
  return { tag, ...attrs };
};

await context.pollActiveTask();
assert.equal(canvas.image.tag, 'img');
assert.equal(canvas.image.class, 'result-image');
assert.equal(canvas.image.src, '/api/v1/assets/first/preview?result=true');
assert.deepEqual(downloads, ['/api/v1/assets/first/download']);
// Polling the same task must not schedule another load or preload the full-size original.
await context.pollActiveTask();
assert.deepEqual(sources, ['/api/v1/assets/first/preview?result=true']);
task.assets = [{ id: 'second' }];
await context.pollActiveTask();
assert.equal(canvas.image.src, '/api/v1/assets/second/preview?result=true');
assert.equal(downloads.at(-1), '/api/v1/assets/second/download');
console.log('Result preview UI checks passed');
