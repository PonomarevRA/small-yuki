const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { JSDOM } = require('jsdom');
const root = require('node:path').join(__dirname, '../src/SmallYuki.Control/wwwroot');
const source = fs.readFileSync(root + '/assets/app.js', 'utf8');
const html = fs.readFileSync(root + '/index.html', 'utf8');
const tick = () => new Promise(resolve => setTimeout(resolve, 20));

/** Loads actual authored DOM and script with a bounded, network-free HTTP boundary. */
function fixture(options = {}) {
  const dom = new JSDOM(html, { url: 'http://fixture.invalid/?view=chat', runScripts: 'outside-only', pretendToBeVisual: true });
  const w = dom.window;
  const media = { matches: options.narrow === true, addEventListener(type, listener) { this.listener = listener; } };
  w.matchMedia = () => media;
  w.CSS = { escape: value => value };
  const calls = [];
  const pending = {};
  if (options.corrupt) w.localStorage.setItem('small-yuki.ui-visits.v1', '{bad');
  if (options.denyStorage) Object.defineProperty(w, 'localStorage', { get() { throw new Error('Denied'); } });
  w.fetch = async (url, config = {}) => {
    calls.push(url);
    let body = {};
    if (url === '/api/health') body = { llamaServerReachable: false, modelQueue: { active: 0, waiting: 0, limit: 1 } };
    else if (url === '/api/runtime-status') body = {
      llamaServerReachable: false, modelQueue: { active: 0, waiting: 0, limit: 1 },
      modelSetup: options.modelSetup ?? { canChat: options.offline !== true, message: 'Fixture only' }
    };
    else if (url === '/api/chats') {
      if (options.deferList && calls.filter(x=>x==='/api/chats').length > 1)
        body = await new Promise(resolve=>{pending.list=resolve;});
      else body = [{ id: 'A', title: 'A' }, { id: 'B', title: 'B' }];
    }
    else if (url.endsWith('/context-mode')) {
      const id = url.split('/')[3];
      if (options.deferMode) await new Promise(resolve => { pending.mode = resolve; });
      if (options.failMode) return {ok:false,status:503,headers:{get:()=> 'application/json'},json:async()=>({detail:'Mode unavailable'})};
      body = {id, title:id, contextMode:JSON.parse(config.body).mode};
    }
    else if (url.endsWith('/context')) body = options.context ?? {};
    else if (url === '/api/task-runs/run-a/progress') body = {formatId:'task-run-progress/v1',status:'complete',stages:[],artifacts:[]};
    else if (url.startsWith('/api/task-runs/run-a/progress/events')) body=[];
    else if (url === '/api/task-runs/run-a/result') {
      if (options.resultUnavailable) return {ok:false,status:503,headers:{get:()=> 'application/json'},json:async()=>({detail:'Synthetic artifact unavailable'})};
      body={message:options.restoreRun?'Сохранённый ответ':'Отложенный ответ',subchats:[]};
    }
    else if (url === '/api/history') body = [];
    else if (url === '/api/chats/A' || url === '/api/chats/B') {
      const id = url.slice(-1);
      if (options.delayDetail) body = await new Promise(resolve => { pending[id] = resolve; });
      else body = { id, messages: options.restoreRun && id==='A' ? [{role:'user',content:'Вопрос'},{role:'assistant',content:'Сохранённый ответ'}] : [] };
    } else if (url === '/api/chat') {
      if (options.deferChat) await new Promise(resolve => { pending.chat = resolve; });
      if (options.failChat) return { ok: false, status: 503, headers: { get: () => 'application/json' }, json: async () => ({ detail: 'Synthetic unavailable' }) };
      body = options.chatResponse || { message: 'Synthetic reply', chatId: 'A' };
    }
    return { ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => body };
  };
  if (options.restoreRun) {
    w.sessionStorage.setItem('small-yuki.task-run-pending.A','run-a');
    w.sessionStorage.setItem('small-yuki.task-run-key.run-a','synthetic-key');
  }
  w.eval(source);
  return { dom, w, doc: w.document, calls, pending, media };
}

test('direct answers remove the empty process row while real stages and partial results stay visible', async () => {
  const cases = [
    { response: { message: 'Советую фильм.', chatId: 'A', subchats: [], selfLearningSkillId: 'movie' }, hidden: true },
    { response: { message: 'Частичный ответ', chatId: 'A', subchats: [], isTruncated: true }, hidden: false },
    { response: { message: 'Готово', chatId: 'A', subchats: [{ role: 'Проверка', purpose: 'Проверить результат' }] }, hidden: false }
  ];
  for (const item of cases) {
    const f = fixture({ chatResponse: item.response });
    try {
      await tick();
      f.doc.getElementById('chat-input').value = 'какой фильм можешь посоветовать';
      f.doc.getElementById('chat-form').dispatchEvent(new f.w.Event('submit', { bubbles: true, cancelable: true }));
      await tick();
      assert.equal(f.doc.querySelector('.message.is-progress').hidden, item.hidden);
      assert.ok(f.doc.querySelector('.message.is-assistant').textContent.includes(item.response.message));
      if (item.response.subchats.length) assert.match(f.doc.querySelector('.chat-run-details-content').textContent, /Проверка/);
    } finally { f.dom.window.close(); }
  }
});

test('graph mode is explicit and a late save cannot change another selected chat', async () => {
  const f = fixture({deferMode:true});
  try {
    await tick();
    const select=f.doc.getElementById('chat-context-mode');
    assert.equal(select.value,'recent');
    select.value='laboratory-graph'; select.dispatchEvent(new f.w.Event('change'));
    await tick(); assert.equal(select.disabled,true);
    f.doc.querySelectorAll('.chat-session-select')[1].click(); await tick();
    assert.equal(select.value,'recent');
    f.doc.querySelectorAll('.chat-session-select')[0].click(); await tick();
    assert.equal(select.disabled,true);
    // Even a programmatic change during a refresh/reselection cannot issue a second concurrent write.
    select.value='recent'; select.dispatchEvent(new f.w.Event('change')); await tick();
    assert.equal(f.calls.filter(x=>x.endsWith('/context-mode')).length,1);
    f.doc.querySelectorAll('.chat-session-select')[1].click(); await tick();
    f.pending.mode(); await tick();
    assert.equal(select.value,'recent');
    assert.doesNotMatch(f.doc.getElementById('chat-context-mode-feedback').textContent,/Сохраняю/);
    f.doc.querySelectorAll('.chat-session-select')[0].click(); await tick();
    assert.equal(select.value,'laboratory-graph');
    assert.equal(f.calls.filter(x=>x==='/api/chat').length,0);
  } finally { f.dom.window.close(); }
});

test('a failed graph-mode save restores the prior choice and shows the failure', async () => {
  const f=fixture({failMode:true});
  try {
    await tick(); const select=f.doc.getElementById('chat-context-mode');
    select.value='laboratory-graph'; select.dispatchEvent(new f.w.Event('change')); await tick();
    assert.equal(select.value,'recent'); assert.equal(select.disabled,false);
    assert.match(f.doc.getElementById('chat-context-mode-feedback').textContent,/Режим не изменён/);
  } finally { f.dom.window.close(); }
});

test('a list refresh started before a mode save cannot undo the saved mode', async () => {
  const f=fixture({deferList:true});
  try {
    await tick();
    f.doc.getElementById('refresh-chat').click(); await tick();
    const select=f.doc.getElementById('chat-context-mode');
    select.value='laboratory-graph'; select.dispatchEvent(new f.w.Event('change')); await tick();
    assert.equal(select.value,'laboratory-graph');
    f.pending.list([{id:'A',title:'A',contextMode:'recent'},{id:'B',title:'B'}]); await tick();
    assert.equal(select.value,'laboratory-graph');
    assert.equal(f.calls.filter(x=>x.endsWith('/context-mode')).length,1);
  } finally {f.dom.window.close();}
});

test('route identity, title, main focus and native modified link gesture', async () => {
  const f = fixture();
  try {
    await tick();
    const link = f.doc.querySelector('a[data-route="builder"]');
    link.click(); await tick();
    assert.equal(link.getAttribute('aria-current'), 'page');
    assert.equal(f.doc.title, 'Приложения · small-yuki');
    assert.equal(f.doc.activeElement.id, 'main');
    const e = new f.w.MouseEvent('click', { bubbles: true, cancelable: true, ctrlKey: true });
    f.doc.querySelector('a[data-route="settings"]').dispatchEvent(e);
    assert.equal(e.defaultPrevented, false);
  } finally { f.dom.window.close(); }
});

for (const mode of ['corrupt', 'denyStorage']) test(`optional visit history cannot stop chat initialization: ${mode}`, async () => {
  const f = fixture({ [mode]: true });
  try { await tick(); assert.ok(f.calls.includes('/api/chats')); assert.equal(f.doc.querySelector('a[data-route="chat"]').getAttribute('aria-current'), 'page'); }
  finally { f.dom.window.close(); }
});

test('a slow previous session cannot replace the selected session transcript', async () => {
  const f = fixture({ delayDetail: true });
  try {
    await tick();
    f.doc.querySelectorAll('.chat-session-select')[1].click(); await tick();
    f.pending.B({ id: 'B', messages: [{ role: 'assistant', content: 'B current' }] }); await tick();
    f.pending.A({ id: 'A', messages: [{ role: 'assistant', content: 'A stale' }] }); await tick();
    assert.ok(f.doc.querySelector('#chat-messages').textContent.includes('B current'));
    assert.ok(!f.doc.querySelector('#chat-messages').textContent.includes('A stale'));
    assert.equal(f.doc.querySelector('.chat-session-select[aria-pressed="true"]').textContent, 'B');
  } finally { f.dom.window.close(); }
});

test('failed submit restores the draft and builder validation identifies its own field', async () => {
  const f = fixture({ failChat: true });
  try {
    await tick();
    const input = f.doc.getElementById('chat-input'); input.value = 'Synthetic question';
    f.doc.getElementById('chat-form').dispatchEvent(new f.w.Event('submit', { bubbles: true, cancelable: true })); await tick();
    assert.equal(input.value, 'Synthetic question');
    f.doc.querySelector('[data-route="builder"]').click(); await tick();
    f.doc.getElementById('simple-app-name').value = 'INVALID';
    f.doc.getElementById('simple-app-form').dispatchEvent(new f.w.Event('submit', { bubbles: true, cancelable: true }));
    assert.equal(f.doc.getElementById('simple-app-name').getAttribute('aria-invalid'), 'true');
    assert.equal(f.doc.activeElement.id, 'simple-app-name');
    assert.ok(f.doc.getElementById('simple-app-name-error').textContent.includes('48'));
  } finally { f.dom.window.close(); }
});


test('a failed request never overwrites a newer draft typed while waiting', async () => {
  const f = fixture({ failChat: true, deferChat: true });
  try {
    await tick();
    const input = f.doc.getElementById('chat-input'); input.value = 'Old request';
    f.doc.getElementById('chat-form').dispatchEvent(new f.w.Event('submit', { bubbles: true, cancelable: true }));
    input.value = 'New unsent draft'; input.dispatchEvent(new f.w.Event('input'));
    f.pending.chat(); await tick();
    assert.equal(input.value, 'New unsent draft');
  } finally { f.dom.window.close(); }
});

test('a delayed send for session A cannot append its reply inside selected session B', async () => {
  const f = fixture({ deferChat: true });
  try {
    await tick();
    f.doc.getElementById('chat-input').value = 'For session A';
    f.doc.getElementById('chat-form').dispatchEvent(new f.w.Event('submit', { bubbles: true, cancelable: true }));
    f.doc.querySelectorAll('.chat-session-select')[1].click(); await tick();
    f.pending.chat(); await tick();
    assert.ok(!f.doc.getElementById('chat-messages').textContent.includes('Synthetic reply'));
    assert.equal(f.doc.querySelector('.chat-session-select[aria-pressed="true"]').textContent, 'B');
  } finally { f.dom.window.close(); }
});

test('mobile sessions use one native disclosure and remain reachable after a desktop resize', async () => {
  const f = fixture({ narrow: true });
  try {
    await tick();
    const details = f.doc.getElementById('chat-session-disclosure');
    assert.equal(details.open, false); details.open = true;
    f.doc.getElementById('new-chat-session').dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(details.open, false); assert.equal(f.doc.activeElement.tagName, 'SUMMARY');
    f.media.matches = false; f.media.listener();
    assert.equal(details.open, true);
    assert.equal(f.doc.querySelectorAll('#new-chat-session').length, 1);
  } finally { f.dom.window.close(); }
});


test('advanced chat help is collapsed by default and relevant icon options reveal without resetting controls', async () => {
  const f = fixture();
  try {
    await tick();
    const examples = f.doc.getElementById('chat-examples');
    const advanced = f.doc.getElementById('chat-icon-options');
    assert.equal(examples.open, false); assert.equal(advanced.open, false);
    assert.ok(f.doc.querySelector('[data-view="chat"] .view-heading p:not(.eyebrow)').textContent.includes('Подключённые инструменты работают по вашим разрешениям'));
    const input = f.doc.getElementById('chat-input'); input.value = '/icon coffee';
    input.dispatchEvent(new f.w.Event('input')); assert.equal(advanced.open, true);
    assert.equal(f.doc.getElementById('chat-composer-options').open, true);
    const profile = f.doc.getElementById('chat-icon-profile');
    profile.append(new f.w.Option('Custom', 'custom')); profile.value = 'custom';
    advanced.open = false; profile.dispatchEvent(new f.w.Event('change')); assert.equal(advanced.open, true);
    advanced.open = false;
    assert.equal(profile.value, 'custom'); assert.equal(f.doc.getElementById('chat-icon-strict').checked, true);
    f.doc.getElementById('chat-icon-strict').checked = false;
    f.doc.getElementById('chat-icon-strict').dispatchEvent(new f.w.Event('change'));
    assert.equal(advanced.open, true); assert.equal(profile.value, 'custom');
    assert.equal(f.doc.querySelectorAll('#chat-icon-profile').length, 1);
  } finally { f.dom.window.close(); }
});


test('author display layouts never reveal a controller-hidden setup banner', async () => {
  const f = fixture();
  try {
    const style = f.doc.createElement('style');
    // Follow the actual entrypoint import order, including its final responsive/hidden layer.
    const kit = fs.readFileSync(root + '/assets/ui-kit.css', 'utf8');
    style.textContent = [...kit.matchAll(/@import url\("([^"]+)"\);/g)].map(match => fs.readFileSync(require('node:path').join(root, 'assets', match[1]), 'utf8')).join('\n');
    f.doc.head.append(style); await tick();
    const banner = f.doc.getElementById('model-setup-banner');
    assert.equal(banner.hidden, true);
    assert.equal(f.w.getComputedStyle(banner).display, 'none');
    banner.hidden = false;
    assert.equal(f.w.getComputedStyle(banner).display, 'grid');
  } finally { f.dom.window.close(); }
});


test('keyboard and native submit cannot bypass the shared composer busy state across sessions', async () => {
  const f = fixture({ deferChat: true });
  try {
    await tick();
    const input = f.doc.getElementById('chat-input');
    const form = f.doc.getElementById('chat-form');
    const send = f.doc.getElementById('send-message');
    input.value = 'Pending A'; form.requestSubmit(); await tick();
    const finishA = f.pending.chat;
    f.doc.querySelectorAll('.chat-session-select')[1].click(); await tick();
    input.value = 'Unsent B';
    input.dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true }));
    form.requestSubmit(); await tick();
    assert.equal(f.calls.filter(path => path === '/api/chat').length, 1);
    assert.equal(send.disabled, true); assert.equal(input.value, 'Unsent B');
    finishA(); await tick();
    assert.equal(send.disabled, false); assert.equal(input.value, 'Unsent B');
    form.requestSubmit(); await tick();
    assert.equal(f.calls.filter(path => path === '/api/chat').length, 2);
    assert.equal(send.disabled, true);
    f.pending.chat(); await tick();
    assert.equal(send.disabled, false);
  } finally { f.dom.window.close(); }
});

test('chat search filters rows without changing the selected conversation', async () => {
  const f = fixture();
  try {
    await tick();
    const chooseB = [...f.doc.querySelectorAll('.chat-session-select')].find(button => button.textContent === 'B');
    chooseB.click(); await tick();
    const search = f.doc.getElementById('chat-session-search'); search.value = 'A'; search.dispatchEvent(new f.w.Event('input', { bubbles: true }));
    assert.equal(f.doc.querySelectorAll('.chat-session-select').length, 1);
    assert.equal(f.doc.querySelector('.chat-session-select').textContent, 'A');
    assert.equal(f.doc.getElementById('chat-form').dataset.chatTitle, 'B');
    search.value = ''; search.dispatchEvent(new f.w.Event('input', { bubbles: true }));
    assert.equal(f.doc.querySelector('.chat-session-select[aria-pressed="true"]').textContent, 'B');
  } finally { f.dom.window.close(); }
});

test('offline model disables send while keeping a writable draft', async () => {
  const f = fixture({ offline: true });
  try { await tick(); assert.equal(f.doc.getElementById('send-message').disabled, true); assert.equal(f.doc.getElementById('chat-input').disabled, false); }
  finally { f.dom.window.close(); }
});

test('runtime status uses a single request and resumes when the window becomes visible', async () => {
  const f = fixture();
  try {
    await tick();
    assert.equal(f.calls.filter(url => url === '/api/runtime-status').length, 1);
    assert.equal(f.calls.includes('/api/model-setup'), false);
    Object.defineProperty(f.doc, 'hidden', { configurable: true, value: true });
    f.doc.dispatchEvent(new f.w.Event('visibilitychange'));
    await tick();
    assert.equal(f.calls.filter(url => url === '/api/runtime-status').length, 1);
    Object.defineProperty(f.doc, 'hidden', { configurable: true, value: false });
    f.doc.dispatchEvent(new f.w.Event('visibilitychange'));
    await tick();
    assert.equal(f.calls.filter(url => url === '/api/runtime-status').length, 2);
  } finally { f.dom.window.close(); }
});

test('model download progress renders the first determinate zero', async () => {
  const f = fixture({ modelSetup: {
    canChat: false, phase: 'Downloading', fileName: 'fixture.gguf', message: 'Загрузка', percentComplete: 0
  } });
  try {
    await tick();
    const progress = f.doc.getElementById('model-setup-progress');
    assert.equal(progress.hidden, false);
    assert.equal(progress.getAttribute('value'), '0');
  } finally { f.dom.window.close(); }
});


test('compact context summary retains exact estimate and uncertainty in its disclosure', async () => {
  const f = fixture({context:{estimatedInputTokens:1348,availableInputTokens:6144,usagePercent:22,historyIsAutomaticallySentToModel:true}});
  try {
    await tick(); await tick();
    const summary = f.doc.getElementById('chat-context-budget-summary');
    assert.equal(summary.textContent, '22%');
    assert.match(f.doc.getElementById('chat-context-budget-detail').textContent, /1\s?348 \/ 6\s?144/);
    assert.match(f.doc.querySelector('.context-budget-meter').getAttribute('aria-valuetext'), /оценочного входа/);
    assert.match(f.doc.getElementById('chat-context-budget-recommendation').textContent, /оценка/);
    assert.equal(f.doc.getElementById('chat-form').contains(f.doc.getElementById('chat-context-budget')), false);
  } finally { f.dom.window.close(); }
});

test('unknown and critical input estimates remain explicit after the compact presentation change', async () => {
  for (const context of [{}, {estimatedInputTokens:6000,availableInputTokens:6144,usagePercent:98}]) {
    const f = fixture({context});
    try {
      await tick(); await tick();
      const text = f.doc.getElementById('chat-context-budget-summary').textContent;
      if (!context.usagePercent) {
        assert.equal(text,'Нет оценки');
        assert.match(f.doc.getElementById('chat-context-budget-detail').textContent,/не предоставил/);
      } else {
        assert.equal(text,'98%');
        assert.ok(f.doc.querySelector('.context-budget-meter').classList.contains('is-critical'));
        assert.match(f.doc.getElementById('chat-context-budget-recommendation').textContent,/сократить/);
      }
    } finally { f.dom.window.close(); }
  }
});


test('external Send button submits the existing chat form exactly once', async () => {
  const f=fixture();
  try {
    await tick();
    const send=f.doc.getElementById('send-message');
    assert.equal(send.form.id,'chat-form');
    assert.equal(f.doc.getElementById('chat-mode').form.id,'chat-form');
    assert.equal(f.doc.querySelectorAll('form form').length,0);
    f.doc.getElementById('chat-input').value='Объясни конфигурацию';
    send.click(); await tick();
    assert.equal(f.calls.filter(url=>url==='/api/chat').length,1);
    assert.match(f.doc.getElementById('chat-messages').textContent,/Synthetic reply/);
  } finally {f.dom.window.close();}
});


test('pending model work stays a compact disclosure and does not conceal the user question', async () => {
  const f=fixture({deferChat:true});
  try {
    await tick();f.doc.getElementById('chat-input').value='Объясни настройки';
    f.doc.getElementById('send-message').click();await tick();
    const progress=f.doc.querySelector('.chat-run-status');
    assert.equal(progress.open,false);
    assert.match(progress.querySelector('summary').textContent,/Yuki/);
    assert.match(f.doc.getElementById('chat-messages').textContent,/Объясни настройки/);
    progress.open=true;
    f.pending.chat();await tick();
    assert.ok(f.doc.getElementById('chat-messages').textContent.includes('Synthetic reply'));
  } finally {f.dom.window.close();}
});


test('accepted asynchronous run delivers its final answer into the owning progress row once', async () => {
  const f=fixture({chatResponse:{chatId:'A',taskRun:{run:{id:'run-a',chatId:'A',status:'running',events:[]},capabilityKey:'synthetic-key'}}});
  try {
    await tick();f.doc.getElementById('chat-input').value='Вопрос';f.doc.getElementById('send-message').click();
    await tick();await tick();
    assert.equal(f.doc.querySelectorAll('.message.is-assistant').length,1);
    assert.match(f.doc.querySelector('.message.is-assistant').textContent,/Отложенный ответ/);
    assert.equal(f.doc.querySelector('.chat-run-status').classList.contains('is-failed'),false);
    assert.equal(f.calls.filter(url=>url==='/api/task-runs/run-a/result').length,1);
    assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'),null);
  } finally {f.dom.window.close();}
});

for (const transport of ['stream', 'poll']) {
  for (const stageStatus of ['complete', 'partial']) {
    test(`${transport}: a ${stageStatus} stage waits for the enclosing run before fetching its answer`, async () => {
      const f = fixture({ chatResponse: { chatId: 'A', taskRun: {
        run: { id: 'run-a', chatId: 'A', status: 'running', events: [] }, capabilityKey: 'synthetic-key'
      } } });
      let stream;
      try {
        await tick();
        const previousFetch = f.w.fetch;
        let terminal = false;
        let resultReads = 0;
        let nextPoll;
        const snapshot = () => ({ formatId: 'task-run-progress/v1', status: terminal ? 'complete' : 'running',
          stages: [{ id: 'scope', label: 'Задача', status: stageStatus }], artifacts: [] });
        // An older host can send a stage status at the top level of a delta.
        const stage = { formatId: 'task-run-progress/v1', kind: 'unit_completed', sequence: 3,
          status: stageStatus, stage: { id: 'scope', label: 'Задача', status: stageStatus } };
        const ok = body => ({ ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => body });
        f.w.fetch = async (url, config) => {
          if (url === '/api/task-runs/run-a/progress') return ok(snapshot());
          if (url.startsWith('/api/task-runs/run-a/progress/events')) return ok([stage]);
          if (url.startsWith('/api/task-runs/run-a/stream')) {
            return { ok: true, body: new ReadableStream({ start(controller) { stream = controller; } }) };
          }
          if (url === '/api/task-runs/run-a/result') resultReads += 1;
          return previousFetch(url, config);
        };
        if (transport === 'stream') {
          f.w.ReadableStream = ReadableStream;
          f.w.TextDecoder = TextDecoder;
        } else {
          const previousTimeout = f.w.setTimeout.bind(f.w);
          f.w.setTimeout = (callback, delay, ...args) => {
            if (delay === 700) { nextPoll = callback; return 0; }
            return previousTimeout(callback, delay, ...args);
          };
        }
        const send = update => stream.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(update)}\n\n`));
        f.doc.getElementById('chat-input').value = 'Объясни, как создать игру';
        f.doc.getElementById('send-message').click();
        await tick();
        if (transport === 'stream') { send(stage); await tick(); }

        assert.equal(resultReads, 0, 'A stage completion cannot authorize reading the unfinished answer');
        assert.equal(f.doc.querySelectorAll('.message.is-assistant').length, 0);
        assert.equal(f.doc.querySelector('.chat-run-status').classList.contains('is-failed'), false);
        assert.equal(f.doc.querySelector('.task-run-timeline').open, false, 'Progress stays a compact disclosure while work continues');
        assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'), 'run-a');

        terminal = true;
        if (transport === 'stream') send({ ...snapshot(), kind: 'complete', sequence: 4 });
        else { assert.equal(typeof nextPoll, 'function'); await nextPoll(); }
        await tick();
        assert.equal(resultReads, 1);
        assert.equal(f.doc.querySelectorAll('.message.is-assistant').length, 1);
        assert.match(f.doc.querySelector('.message.is-assistant').textContent, /Отложенный ответ/);
        assert.equal(f.doc.querySelector('.task-run-timeline').open, false, 'The terminal history remains available without expanding it');
        assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'), null);
      } finally { stream?.close(); f.dom.window.close(); }
    });
  }
}

test('restored completed run reloads persisted answer without duplication or retained pending key', async () => {
  const f=fixture({restoreRun:true});
  try {
    await tick();await tick();await tick();
    const answers=f.doc.querySelectorAll('.message.is-assistant');assert.equal(answers.length,1);
    assert.match(answers[0].textContent,/Сохранённый ответ/);
    assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'),null);
    assert.equal(f.calls.filter(url=>url==='/api/task-runs/run-a/result').length,1);
  } finally {f.dom.window.close();}
});


test('unavailable async artifact reports failure once without an invented answer', async () => {
  const f=fixture({resultUnavailable:true,chatResponse:{chatId:'A',taskRun:{run:{id:'run-a',chatId:'A',status:'running',events:[]},capabilityKey:'synthetic-key'}}});
  try {
    await tick();f.doc.getElementById('chat-input').value='Вопрос';f.doc.getElementById('send-message').click();
    await tick();await tick();
    assert.equal(f.doc.querySelectorAll('.message.is-assistant').length,0);
    assert.ok(f.doc.querySelector('.chat-run-status').classList.contains('is-failed'));
    assert.equal(f.calls.filter(url=>url==='/api/task-runs/run-a/result').length,1);
  } finally {f.dom.window.close();}
});


/** Holds real UI result requests across Refresh; no server or model participates. */
async function refreshRace(order, lateOriginal = false) {
  const f=fixture({chatResponse:{chatId:'A',taskRun:{run:{id:'run-a',chatId:'A',status:'running',events:[]},capabilityKey:'synthetic-key'}}});
  try {
    await tick();await tick();
    const previous=f.w.fetch;const progress=[];const results=[];let persisted=false;
    const ok=body=>({ok:true,status:200,headers:{get:()=> 'application/json'},json:async()=>body});
    f.w.fetch=async(url,config)=>{
      if(url==='/api/task-runs/run-a/progress')return new Promise(resolve=>progress.push(resolve));
      if(url==='/api/task-runs/run-a/result')return new Promise(resolve=>results.push(resolve));
      if(url==='/api/chats/A')return ok({id:'A',messages:[{role:'user',content:'Вопрос'},...(persisted?[{role:'assistant',content:'Отложенный ответ'}]:[])]});
      return previous(url,config);
    };
    const terminal=()=>ok({formatId:'task-run-progress/v1',status:'complete',stages:[],artifacts:[]});
    f.doc.getElementById('chat-input').value='Вопрос';f.doc.getElementById('send-message').click();await tick();
    assert.equal(progress.length,1);
    if(!lateOriginal){progress[0](terminal());await tick();assert.equal(results.length,1);}
    f.doc.getElementById('refresh-chat').click();await tick();await tick();
    assert.equal(progress.length,2);
    if(lateOriginal){
      progress[0](terminal());await tick();
      assert.equal(results.length,0,'Detached observer must not request or consume the final receipt');
      assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'),'run-a');
    }
    progress[1](terminal());await tick();
    assert.equal(results.length,lateOriginal?1:2);
    persisted=true;
    const counts=[];const receipts=[];
    for(const index of order){
      results[index](ok({message:'Отложенный ответ',subchats:[]}));await tick();await tick();
      counts.push(f.doc.querySelectorAll('.message.is-assistant').length);
      receipts.push(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'));
    }
    return {counts,receipts,answers:[...f.doc.querySelectorAll('.message.is-assistant .message-body')].map(e=>e.textContent)};
  } finally {f.dom.window.close();}
}

for(const order of [[0,1],[1,0]])test(`Refresh race preserves one answer and current receipt: ${order.join('-')}`,async()=>{
  const result=await refreshRace(order);
  assert.equal(result.answers.length,1);
  assert.match(result.answers[0],/Отложенный ответ/);
  assert.deepEqual(result.counts,order[0]===0?[0,1]:[1,1]);
  assert.deepEqual(result.receipts,order[0]===0?['run-a',null]:[null,null]);
});

test('Refresh race ignores late terminal progress from a detached observer without losing the key',async()=>{
  const result=await refreshRace([0],true);
  assert.deepEqual(result.counts,[1]);assert.deepEqual(result.receipts,[null]);
});

for(const switchAway of [false,true])test(`late async admission survives ${switchAway?'switch away and return':'Refresh before admission'}`,async()=>{
  const f=fixture({deferChat:true,chatResponse:{chatId:'A',taskRun:{run:{id:'run-a',chatId:'A',status:'running',events:[]},capabilityKey:'synthetic-key'}}});
  try {
    await tick();const original=f.w.fetch;let persisted=false;
    const ok=body=>({ok:true,status:200,headers:{get:()=> 'application/json'},json:async()=>body});
    f.w.fetch=async(url,config)=>{
      if(url==='/api/chats/A')return ok({id:'A',messages:persisted?[{role:'user',content:'Вопрос'},{role:'assistant',content:'Поздний ответ'}]:[]});
      if(url==='/api/task-runs/run-a/result'){persisted=true;return ok({message:'Поздний ответ',subchats:[]});}
      return original(url,config);
    };
    f.doc.getElementById('chat-input').value='Вопрос';f.doc.getElementById('send-message').click();await tick();
    f.doc.getElementById('chat-input').value='Следующий черновик';
    if(switchAway)f.doc.querySelectorAll('.chat-session-select')[1].click();
    else f.doc.getElementById('refresh-chat').click();
    await tick();await tick();f.pending.chat();await tick();await tick();
    if(switchAway){
      assert.equal(f.doc.querySelectorAll('.message.is-assistant').length,0,'A reply must not appear in B');
      assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'),'run-a');
      f.doc.querySelectorAll('.chat-session-select')[0].click();await tick();await tick();
    }
    assert.equal(f.doc.querySelectorAll('.message.is-assistant').length,1);
    assert.match(f.doc.querySelector('.message.is-assistant').textContent,/Поздний ответ/);
    assert.equal(f.w.sessionStorage.getItem('small-yuki.task-run-pending.A'),null);
    if(!switchAway)assert.equal(f.doc.getElementById('chat-input').value,'Следующий черновик');
  } finally {f.dom.window.close();}
});

for (const navigation of ['refresh', 'switch-away', 'switch-back']) test(`late direct answer reconciles only its current chat: ${navigation}`, async () => {
  const f = fixture({ deferChat: true, chatResponse: { chatId: 'A', message: 'Готовый прямой ответ', subchats: [] } });
  try {
    await tick();
    const previous = f.w.fetch;
    let persisted = false;
    f.w.fetch = async (url, config) => {
      if (url === '/api/chats/A') return { ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => ({
        id: 'A', messages: persisted ? [{ role: 'user', content: 'Вопрос' }, { role: 'assistant', content: 'Готовый прямой ответ' }] : []
      }) };
      return previous(url, config);
    };
    f.doc.getElementById('chat-input').value = 'Вопрос';
    f.doc.getElementById('send-message').click();
    await tick();
    if (navigation === 'refresh') f.doc.getElementById('refresh-chat').click();
    else f.doc.querySelectorAll('.chat-session-select')[1].click();
    await tick(); await tick();
    if (navigation === 'switch-back') {
      f.doc.querySelectorAll('.chat-session-select')[0].click();
      await tick(); await tick();
    }
    f.doc.getElementById('chat-input').value = 'Новый черновик';
    persisted = true;
    f.pending.chat();
    await tick(); await tick(); await tick();
    assert.equal(f.doc.querySelectorAll('.message.is-assistant').length, navigation === 'switch-away' ? 0 : 1);
    assert.equal(f.doc.getElementById('chat-input').value, 'Новый черновик');
    assert.equal(f.doc.querySelectorAll('.message.is-progress').length, 0);
    if (navigation === 'switch-away') {
      f.doc.querySelectorAll('.chat-session-select')[0].click();
      await tick(); await tick();
      assert.equal(f.doc.querySelectorAll('.message.is-assistant').length, 1);
    }
  } finally { f.dom.window.close(); }
});
