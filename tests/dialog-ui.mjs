import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const source = readFileSync(new URL('../web/app.js', import.meta.url), 'utf8');
function dialogs() {
  const content = { replaceChildren(next) {
    if (this.child) this.child.isConnected = false;
    this.child = next;
    next.isConnected = true;
  } };
  const footer = { replaceChildren(...actions) { this.actions = actions; } };
  const elements = { '#modal': { showModal() {}, close() {} }, '#modal-title': {}, '#modal-content': content, '#modal-footer': footer };
  const app = vm.createContext({ document: { querySelector: selector => elements[selector] } });
  vm.runInContext(source.replace('export async function bootNewPhoto', 'async function bootNewPhoto'), app);
  app.node = (tag, attributes, ...children) => ({
    ...attributes, children: children.flat(), matches: selector => tag === selector, querySelectorAll: () => [],
    addEventListener(name, listener) { this[name] = listener; },
    append(child) { this.children.push(child); },
    replaceChildren(...nodes) { this.children = nodes; },
    scrollIntoView({ block, container }) { this.scrolled = [block, container]; },
  });
  app.empty = (_, title, message) => assert.fail(message);
  return { app, content, footer };
}

test('a late task response cannot replace the new form footer', async () => {
  const { app, footer } = dialogs();
  const delayed = Promise.withResolvers();
  app.api = path => path.endsWith('/upstream-requests') ? { items: [] } : delayed.promise;
  const detail = app.taskDetail('draft');
  app.formDialog('新增用户', [], async () => {}, '创建用户');
  const submit = footer.actions.at(-1);
  delayed.resolve({ task: { request: { prompt: '' }, assets: [] } });
  await detail;
  assert.equal(footer.actions.at(-1), submit);

  await app.taskDetail('draft');
  assert.equal(footer.actions[0].children[0], '刷新详情');
});

test('failed form submissions reveal the error and keep the draft ready to retry', async () => {
  const { app, content, footer } = dialogs();
  const field = app.input('display_name', '示例');
  const errors = ['用户名已存在', '网络连接失败'];
  app.formDialog('新增用户', [field], async () => {
    if (errors.length) throw new Error(errors.shift());
  }, '创建用户');
  const form = content.child;
  const submit = footer.actions.at(-1);
  const alert = form.children.at(-1);
  for (const message of [...errors, '']) {
    alert.scrolled = null;
    form.submit({ preventDefault() {} });
    assert.equal(submit.disabled, true);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(content.child, form);
    assert.equal(footer.actions.at(-1), submit);
    assert.equal(submit.disabled, false);
    assert.equal(form.children[0], field);
    assert.equal(field.value, '示例');
    assert.equal(alert.textContent, message);
    assert.equal(alert.hidden, !message);
    assert.deepEqual(alert.scrolled, message ? ['center', 'nearest'] : null);
  }
});
