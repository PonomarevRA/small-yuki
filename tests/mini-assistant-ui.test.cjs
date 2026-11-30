const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../src/SmallYuki.Control/wwwroot/assets/mini-assistant.js'), 'utf8');

/** Minimal event/DOM fixture for the isolated composer module; this is not browser layout evidence. */
class Element extends EventTarget {
  constructor() {
    super();
    this.value = '';
    this.hidden = false;
    this.disabled = false;
    this.checked = false;
    this.textContent = '';
    this.children = [];
    this.classList = { toggle() {} };
  }
  append(child) { this.children.push(child); }
  replaceChildren() { this.children = []; }
}

/** Loads the real isolated JS against fake nodes and a caller-controlled fetch boundary. */
function fixture(fetchReply) {
  const elements = new Map();
  const get = id => {
    if (!elements.has(id)) elements.set(id, new Element());
    return elements.get(id);
  };
  get('chat-mode').value = 'normal';
  get('mini-assistant-kind').value = 'answer';
  get('mini-assistant-arguments').value = '{}';
  const window = new EventTarget();
  const calls = [];
  const messages = [];
  let current = true;
  const view = {
    appendMessage(role, text) {
      const node = new Element();
      node.textContent = text;
      messages.push({ role, text, node });
      return node;
    },
    followLatest() {}, setState() {}, isCurrent: () => current
  };
  const fetch = async (url, options) => {
    calls.push({ url, options });
    return fetchReply(url, options);
  };
  vm.runInNewContext(source, {
    window, document: { getElementById: get, createElement: () => new Element() },
    fetch, AbortController, Error, JSON, Object, Number
  });
  return { get, window, calls, messages, view, stale: () => { current = false; } };
}

/** Trusted host shape; tests vary status independently of HTTP success. */
function response(status = 'completed') {
  return { ok: true, json: async () => ({
    status, content: 'short answer', modelCalls: 1,
    provenance: { toolAttempted: false, actualCall: false, confirmedToolCalls: 0, error: null, truncated: false }
  }) };
}

test('normal mode is default; fast controls are explicit and input budget is visible', () => {
  const f = fixture(() => response());
  assert.equal(f.get('mini-assistant-controls').hidden, true);
  assert.equal(f.get('chat-input').maxLength, 4000);
  assert.equal(f.calls.length, 0);
  f.get('chat-mode').value = 'fast';
  f.get('chat-mode').dispatchEvent(new Event('change'));
  assert.equal(f.get('mini-assistant-controls').hidden, false);
  assert.equal(f.get('chat-input').maxLength, 2000);
});

test('fast request sends only current input and renders separate host provenance', async () => {
  const f = fixture(() => response());
  await f.window.SmallYukiMiniAssistant.submit('current message', f.view);
  assert.equal(f.calls.length, 1);
  assert.equal(f.calls[0].url, '/api/mini-assistant');
  assert.deepEqual(JSON.parse(f.calls[0].options.body), { kind: 'answer', input: 'current message' });
  assert.equal(f.messages.length, 3);
  assert.match(f.messages[1].node.children[0].textContent, /read не выполнялся/);
  assert.equal(f.messages[2].text, 'short answer');
});

test('HTTP 200 rejected result is not displayed as a successful answer', async () => {
  const f = fixture(() => response('rejected'));
  await f.window.SmallYukiMiniAssistant.submit('question', f.view);
  assert.equal(f.messages.length, 2);
  assert.match(f.messages[1].node.children[0].textContent, /Запрос отклонён/);
});

test('read requires separate approval and only structured parameters are sent', async () => {
  const f = fixture(() => response());
  f.get('mini-assistant-kind').value = 'approved_read';
  f.get('mini-assistant-server').value = 'fixture';
  f.get('mini-assistant-tool').value = 'read';
  await f.window.SmallYukiMiniAssistant.submit('question', f.view);
  assert.equal(f.calls.length, 0);
  f.get('mini-assistant-approved').checked = true;
  await f.window.SmallYukiMiniAssistant.submit('question', f.view);
  const body = JSON.parse(f.calls[0].options.body);
  assert.deepEqual(body.approvedRead, { serverId: 'fixture', toolName: 'read', arguments: {}, approved: true });
  assert.equal(f.get('mini-assistant-approved').checked, false);
});

test('cancel aborts one request without retry or a false non-dispatch claim', async () => {
  const f = fixture((_, options) => new Promise((resolve, reject) => {
    options.signal.addEventListener('abort', () => reject(new Error('aborted')));
  }));
  const pending = f.window.SmallYukiMiniAssistant.submit('question', f.view);
  assert.equal(f.get('mini-assistant-cancel').hidden, false);
  f.get('mini-assistant-cancel').dispatchEvent(new Event('click'));
  await pending;
  assert.equal(f.calls.length, 1);
  assert.match(f.messages[1].node.textContent, /read мог уже выполняться/);
  assert.equal(f.get('send-message').disabled, false);
});

test('a response for a stale chat is discarded', async () => {
  let finish;
  const f = fixture(() => new Promise(resolve => { finish = resolve; }));
  const pending = f.window.SmallYukiMiniAssistant.submit('question', f.view);
  f.stale();
  finish(response());
  await pending;
  assert.equal(f.messages.length, 2);
  assert.equal(f.messages[1].node.children.length, 0);
});

test('invalid host format and network failure do not retry or render content', async () => {
  for (const reply of [() => ({ ok: true, json: async () => ({ content: 'fake success' }) }), () => { throw new Error('offline'); }]) {
    const f = fixture(reply);
    await f.window.SmallYukiMiniAssistant.submit('question', f.view);
    assert.equal(f.calls.length, 1);
    assert.equal(f.messages.length, 2);
    assert.equal(f.messages[1].node.children.length, 0);
  }
});
