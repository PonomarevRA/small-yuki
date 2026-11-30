const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { JSDOM, VirtualConsole } = require('jsdom');
const root = require('node:path').join(__dirname, '../src/SmallYuki.Control/wwwroot');
const html = fs.readFileSync(root + '/index.html', 'utf8');
const script = fs.readFileSync(root + '/assets/model-selection.js', 'utf8');
const tick = () => new Promise(resolve => setTimeout(resolve, 20));
const ready = () => ({ activeId: 'small', busy: false, canSwitch: true, message: 'Готово', models: [
  { id: 'small', name: 'Qwen 4B', installed: true, memoryHint: 'Компактная' },
  { id: 'large', name: 'Qwen 27B', installed: true, memoryHint: '15–18 ГБ' }
] });

/** Uses the authored form and script without contacting the real model or touching user preferences. */
function fixture() {
  const errors = [];
  const virtualConsole = new VirtualConsole();
  virtualConsole.on('jsdomError', error => errors.push(error.message));
  const dom = new JSDOM(html, { url: 'http://localhost:8090', runScripts: 'outside-only', virtualConsole });
  const w = dom.window;
  const calls = [];
  let status = ready();
  let reject = false;
  w.fetch = async (url, options) => {
    calls.push({ url, options });
    if (options?.method === 'POST') return { ok: !reject, json: async () => ({ message: reject ? 'Модель занята' : 'Принято' }) };
    return { ok: true, json: async () => status };
  };
  w.eval(fs.readFileSync(root + '/assets/chat-disclosure.js', 'utf8'));
  w.eval(fs.readFileSync(root + '/assets/chat-model-picker.js', 'utf8'));
  w.eval(script);
  w.SmallYukiModels.update(status);
  return { dom, w, doc: w.document, calls, close() {
    w.dispatchEvent(new w.Event('pagehide'));
    dom.window.close();
    assert.deepEqual(errors, [], 'No swallowed UI runtime errors');
  }, setStatus(value) { status = value; }, reject() { reject = true; } };
}

test('selection stays a draft until explicit submit and survives status refresh', async () => {
  const f = fixture();
  try {
    const select = f.doc.getElementById('local-model-select');
    select.value = 'large'; select.dispatchEvent(new f.w.Event('change'));
    f.w.SmallYukiModels.update(ready());
    assert.equal(select.value, 'large');
    assert.equal(f.calls.length, 0);
    assert.match(f.doc.getElementById('model-selection-memory').textContent, /15–18/);
    f.setStatus({ ...ready(), busy: true, canSwitch: false, message: 'Проверяю модель' });
    f.doc.getElementById('model-selection-form').dispatchEvent(new f.w.Event('submit', { cancelable: true }));
    await tick();
    const post = f.calls.find(call => call.options?.method === 'POST');
    assert.deepEqual(JSON.parse(post.options.body), { modelId: 'large' });
    assert.equal(select.disabled, true);
    assert.match(f.doc.getElementById('model-selection-feedback').textContent, /Проверяю/);
    f.w.SmallYukiModels.update({ ...ready(), activeId: 'large' });
    assert.equal(select.value, 'large');
    assert.equal(select.disabled, false);
    assert.equal(f.doc.getElementById('apply-local-model').disabled, true);
  } finally { f.close(); }
});

test('rejected switch preserves draft, error text and a usable retry', async () => {
  const f = fixture();
  try {
    f.reject();
    const select = f.doc.getElementById('local-model-select');
    select.value = 'large'; select.dispatchEvent(new f.w.Event('change'));
    f.doc.getElementById('model-selection-form').dispatchEvent(new f.w.Event('submit', { cancelable: true }));
    await tick();
    assert.equal(select.value, 'large');
    assert.match(f.doc.getElementById('model-selection-feedback').textContent, /занята/);
    assert.equal(f.doc.getElementById('apply-local-model').disabled, false);
  } finally { f.close(); }
});

test('unavailable weights and external configuration cannot be submitted', () => {
  const f = fixture();
  try {
    const status = ready(); status.models[1].installed = false;
    f.w.SmallYukiModels.update(status);
    assert.equal(f.doc.querySelector('option[value="large"]').disabled, true);
    f.w.SmallYukiModels.update({ ...ready(), canSwitch: false, message: 'Внешняя конфигурация' });
    assert.equal(f.doc.getElementById('local-model-select').disabled, true);
    assert.equal(f.doc.getElementById('apply-local-model').disabled, true);
  } finally { f.close(); }
});

test('stale fetch and page disposal cannot replace current state', async () => {
  const f = fixture();
  try {
    let resolve;
    f.w.fetch = () => new Promise(done => { resolve = done; });
    const pending = f.w.SmallYukiModels.refresh();
    f.w.dispatchEvent(new f.w.Event('pagehide'));
    resolve({ ok: true, json: async () => ({ ...ready(), activeId: 'large', message: 'Stale' }) });
    await pending;
    assert.equal(f.doc.getElementById('local-model-select').value, 'small');
    assert.notEqual(f.doc.getElementById('model-selection-feedback').textContent, 'Stale');
  } finally { f.close(); }
});

test('chat and settings share a commit and show observed window rather than draft-model capacity', async () => {
  const f=fixture();
  try {
    const value={...ready(),runtime:{status:'ready',name:'active.gguf',model:'alias',contextWindowTokens:4096}};
    f.w.SmallYukiModels.update(value);
    const chat=f.doc.getElementById('chat-local-model-select');
    chat.value='large';chat.dispatchEvent(new f.w.Event('change'));
    assert.match(f.doc.getElementById('chat-model-context').textContent,/active.gguf/);
    assert.match(f.doc.getElementById('chat-model-context').textContent,/4\s?096/);
    f.setStatus({...value,activeId:'large'});
    f.doc.getElementById('chat-model-selection-form').dispatchEvent(new f.w.Event('submit',{cancelable:true}));
    await tick();
    assert.equal(f.calls.filter(c=>c.options?.method==='POST').length,1);
    assert.equal(f.doc.getElementById('local-model-select').value,'large');
    assert.equal(chat.value,'large');
    f.w.SmallYukiModels.update({...ready(),runtime:{status:'unavailable',contextWindowTokens:null}});
    assert.match(f.doc.getElementById('chat-model-context').textContent,/неизвестен/);
  }finally{f.close();}
});


test('compact picker is adjacent to composer, keeps forms separate and marks actual active model', () => {
  const f = fixture();
  try {
    const picker = f.doc.getElementById('chat-model-picker');
    assert.equal(picker.parentElement, f.doc.getElementById('chat-form').parentElement);
    assert.ok(picker.closest('.chat-composer-surface'));
    assert.equal(f.doc.getElementById('chat-model-selection-form').closest('#chat-form'), null);
    assert.equal(f.doc.getElementById('chat-model-pill-name').textContent, 'Qwen 4B');
    assert.equal(picker.querySelector('[aria-current="true"]').dataset.modelId, 'small');
    assert.equal(picker.querySelector('[data-model-id="small"]').disabled, true);
    f.doc.getElementById('chat-model-trigger').click();
    assert.equal(picker.open, true);
    assert.equal(f.calls.length, 0);
  } finally { f.close(); }
});

test('clicking a model sends one command, keeps active pill until confirmation and syncs both views', async () => {
  const f = fixture();
  try {
    f.doc.getElementById('chat-model-trigger').click();
    let resolve;
    const realFetch = f.w.fetch;
    f.w.fetch = (url, options) => options?.method === 'POST' ? new Promise(done => {
      f.calls.push({url, options}); resolve = done;
    }) : realFetch(url, options);
    const row = f.doc.querySelector('[data-model-id="large"]');
    row.click(); row.click();
    assert.equal(f.calls.filter(c => c.options?.method === 'POST').length, 1);
    assert.deepEqual(JSON.parse(f.calls[0].options.body), {modelId:'large'});
    assert.equal(f.doc.getElementById('chat-model-pill-name').textContent, 'Qwen 4B');
    assert.equal(row.disabled, true);
    assert.equal(f.doc.activeElement.id, 'chat-model-trigger');
    f.setStatus({...ready(), activeId:'large'});
    resolve({ok:true,json:async()=>({message:'Принято'})});
    await tick();
    assert.equal(f.doc.getElementById('chat-model-pill-name').textContent, 'Qwen 27B');
    assert.equal(f.doc.getElementById('local-model-select').value, 'large');
    assert.equal(f.doc.querySelector('[aria-current="true"]').dataset.modelId, 'large');
  } finally { f.close(); }
});

test('rejected row action leaves menu readable, actual selection unchanged and retry enabled', async () => {
  const f = fixture();
  try {
    f.reject();
    f.doc.getElementById('chat-model-trigger').click();
    f.doc.querySelector('[data-model-id="large"]').click();
    await tick();
    assert.equal(f.doc.getElementById('chat-model-picker').open, true);
    assert.equal(f.doc.getElementById('chat-model-pill-name').textContent, 'Qwen 4B');
    assert.match(f.doc.getElementById('chat-model-selection-feedback').textContent, /занята/);
    assert.equal(f.doc.querySelector('[data-model-id="large"]').disabled, false);
  } finally { f.close(); }
});

test('Escape returns focus; outside pointer and focus close without changing models', () => {
  const f = fixture();
  try {
    const picker = f.doc.getElementById('chat-model-picker');
    const trigger = f.doc.getElementById('chat-model-trigger');
    trigger.click();
    const row = f.doc.querySelector('[data-model-id="large"]'); row.focus();
    row.dispatchEvent(new f.w.KeyboardEvent('keydown', {key:'Escape',bubbles:true,cancelable:true}));
    assert.equal(picker.open, false); assert.equal(f.doc.activeElement, trigger);
    trigger.click();
    f.doc.getElementById('chat-input').dispatchEvent(new f.w.Event('pointerdown', {bubbles:true}));
    assert.equal(picker.open, false);
    trigger.click(); f.doc.getElementById('chat-input').focus();
    assert.equal(picker.open, false);
    assert.equal(f.calls.length, 0);
  } finally { f.close(); }
});

test('status refresh preserves focused rows; disabled and uninstalled rows never dispatch', () => {
  const f = fixture();
  try {
    const trigger = f.doc.getElementById('chat-model-trigger'); trigger.click();
    const row = f.doc.querySelector('[data-model-id="large"]'); row.focus();
    f.w.SmallYukiModels.update(ready());
    assert.equal(f.doc.activeElement, row);
    const missing = ready(); missing.models[1].installed = false;
    f.w.SmallYukiModels.update(missing); row.click();
    assert.equal(row.disabled, true); assert.match(row.textContent, /Не скачана/);
    f.w.SmallYukiModels.update({...ready(), canSwitch:false, busy:true}); row.click();
    assert.equal(row.disabled, true);
    assert.match(trigger.title, /подождите/);
    assert.equal(f.calls.length, 0);
  } finally { f.close(); }
});

test('catalog text is literal, long names stay intact and pagehide releases picker listeners', () => {
  const f = fixture();
  try {
    const value = ready(); value.models[1].name = '<img src=x onerror=alert(1)>' + 'long '.repeat(50);
    f.w.SmallYukiModels.update(value);
    const row = f.doc.querySelector('[data-model-id="large"]');
    assert.equal(row.querySelector('img'), null);
    assert.equal(row.querySelector('strong').textContent, value.models[1].name);
    const trigger = f.doc.getElementById('chat-model-trigger'); trigger.click();
    f.w.dispatchEvent(new f.w.Event('pagehide'));
    row.click();
    assert.equal(f.calls.length, 0);
    assert.equal(f.doc.getElementById('chat-model-picker').open, false);
  } finally { f.close(); }
});


test('popup chooses available side and caps height on open, resize and scroll; disposal releases geometry', () => {
  const f = fixture();
  try {
    const picker = f.doc.getElementById('chat-model-picker');
    const panel = f.doc.getElementById('chat-model-panel');
    f.doc.documentElement.style.fontSize = '32px';
    Object.defineProperty(f.w, 'innerHeight', {value:844, configurable:true});
    picker.getBoundingClientRect = () => ({top:300,bottom:640});
    picker.open = true; picker.dispatchEvent(new f.w.Event('toggle'));
    assert.equal(picker.dataset.placement, 'above');
    assert.equal(panel.style.getPropertyValue('--chat-model-available-height'), '271px');
    picker.getBoundingClientRect = () => ({top:20,bottom:64});
    f.w.dispatchEvent(new f.w.Event('resize'));
    assert.equal(picker.dataset.placement, 'below');
    assert.equal(panel.style.getPropertyValue('--chat-model-available-height'), '751px');
    picker.getBoundingClientRect = () => ({top:400,bottom:444});
    f.w.dispatchEvent(new f.w.Event('scroll'));
    assert.equal(picker.dataset.placement, 'above');
    f.w.dispatchEvent(new f.w.Event('pagehide'));
    const height = panel.style.getPropertyValue('--chat-model-available-height');
    picker.open = true;
    picker.getBoundingClientRect = () => ({top:200,bottom:244});
    f.w.dispatchEvent(new f.w.Event('resize'));
    assert.equal(panel.style.getPropertyValue('--chat-model-available-height'), height);
  } finally { f.close(); }
});


test('compact runtime disclosure names only observed capacity and keeps the explanatory source', () => {
  const f=fixture();
  try {
    f.w.SmallYukiModels.update({...ready(),runtime:{status:'ready',contextWindowTokens:8192,name:'loaded.gguf'}});
    assert.match(f.doc.getElementById('chat-model-runtime-summary').textContent,/8\s?192 токенов/);
    assert.match(f.doc.getElementById('chat-model-context').textContent,/loaded.gguf/);
    const info=f.doc.querySelector('.chat-model-information');
    assert.equal(info.open,false);
    assert.equal(info.contains(f.doc.getElementById('chat-model-context')),true);
    f.w.SmallYukiModels.update({...ready(),runtime:{status:'unavailable',contextWindowTokens:null}});
    assert.match(f.doc.getElementById('chat-model-runtime-summary').textContent,/неизвестно/);
  } finally { f.close(); }
});


test('parameters share Escape/dismissal without dispatch or resetting nested choices', () => {
  const f=fixture();
  try {
    const root=f.doc.getElementById('chat-composer-options');
    const trigger=root.querySelector('summary');
    const mode=f.doc.getElementById('chat-mode');
    trigger.click(); mode.value='fast'; mode.focus();
    mode.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));
    assert.equal(root.open,false);assert.equal(f.doc.activeElement,trigger);assert.equal(mode.value,'fast');
    assert.equal(f.calls.length,0);
    trigger.click();f.doc.getElementById('chat-input').focus();assert.equal(root.open,false);
  } finally {f.close();}
});

test('panel fitting accounts for the scrolling view and logical horizontal edges', () => {
  const f=fixture();
  try {
    const root=f.doc.getElementById('chat-model-picker');const panel=f.doc.getElementById('chat-model-panel');
    f.doc.documentElement.style.fontSize='16px';
    Object.defineProperty(f.w,'innerHeight',{value:844,configurable:true});
    Object.defineProperty(f.w,'innerWidth',{value:390,configurable:true});
    root.closest('.view').getBoundingClientRect=()=>({top:200,bottom:844,left:12,right:378,width:366,height:644});
    root.getBoundingClientRect=()=>({top:760,bottom:804,left:70,right:230,width:160,height:44});
    panel.getBoundingClientRect=()=>({width:342});
    root.open=true;root.dispatchEvent(new f.w.Event('toggle'));
    assert.equal(panel.style.getPropertyValue('--chat-model-available-height'),'541px');
    assert.equal(panel.style.getPropertyValue('--chat-panel-max-width'),'350px');
    assert.equal(panel.style.getPropertyValue('--chat-panel-offset'),'-42px');
    root.style.direction='rtl';root.dispatchEvent(new f.w.Event('toggle'));
    assert.equal(panel.style.getPropertyValue('--chat-panel-offset'),'-132px');
  } finally {f.close();}
});


test('context disclosure closes on Escape and returns focus without touching model state', () => {
 const f=fixture();
 try {
   const root=f.doc.getElementById('chat-context-budget');const trigger=root.querySelector('summary');
   root.hidden=false;root.open=true;trigger.focus();
   trigger.dispatchEvent(new f.w.KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));
   assert.equal(root.open,false);assert.equal(f.doc.activeElement,trigger);assert.equal(f.calls.length,0);
 } finally {f.close();}
});
