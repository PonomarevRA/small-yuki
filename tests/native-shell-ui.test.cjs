const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { JSDOM } = require('jsdom');
const root = require('node:path').join(__dirname, '../src/SmallYuki.Control/wwwroot');
const html = fs.readFileSync(root + '/index.html', 'utf8');
const script = fs.readFileSync(root + '/assets/native-shell.js', 'utf8');
const tick = () => new Promise(resolve => setTimeout(resolve, 35));
/** Uses real authored markup while isolating presentation state from model/network work. */
async function fixture(native) {
  const dom = new JSDOM(html, { url: 'http://127.0.0.1:32123/', runScripts: 'outside-only', pretendToBeVisual: true });
  const messages = [];
  if (native) dom.window.webkit = { messageHandlers: { yukiState: { postMessage: value => messages.push(value) } } };
  dom.window.eval(fs.readFileSync(root + '/assets/vendor/ag-design/sidebar.js', 'utf8'));
  dom.window.eval(script); await tick();
  return { dom, w: dom.window, d: dom.window.document, messages };
}
test('browser keeps fallback until a native capability acknowledgment', async () => {
  const f = await fixture(false);
  try { f.w.SmallYukiNative.setMode('compact'); assert.equal(f.d.body.classList.contains('native-ready'), false); }
  finally { f.dom.window.close(); }
});
test('native state stays bounded and notifications carry only null', async () => {
  const f = await fixture(true);
  try {
    assert.ok(f.messages.length > 0); assert.ok(f.messages.every(value => value === null));
    f.w.SmallYukiNative.setMode('compact'); assert.equal(f.d.body.dataset.nativeMode, 'compact');
    f.d.getElementById('chat-input').value = 'Оставить черновик';
    f.w.SmallYukiNative.setMode('dot'); f.w.SmallYukiNative.setMode('full');
    assert.equal(f.d.getElementById('chat-input').value, 'Оставить черновик');
    f.w.SmallYukiNative.setMode('arbitrary'); assert.equal(f.d.body.dataset.nativeMode, 'full');
    assert.deepEqual(Object.keys(f.w.SmallYukiNative.state()).sort(), ['back','forward','sidebarCollapsed','sidebarWidth','version']);
  } finally { f.dom.window.close(); }
});
test('SPA branches clear forward history and keyboard resize remains bounded', async () => {
  const f = await fixture(true);
  try {
    const api = f.w.SmallYukiNative; api.setMode('full');
    api.routeChanged('chat', false); api.routeChanged('settings', true);
    assert.equal(api.state().back, true); assert.equal(api.state().forward, false);
    f.w.history.replaceState({ nativeIndex: 0 }, '', '/'); api.routeChanged('chat', false);
    assert.equal(api.state().back, false); assert.equal(api.state().forward, true);
    api.routeChanged('projects', true); assert.equal(api.state().forward, false);
    const resize = f.d.querySelector('.native-sidebar-resize');
    for (let i = 0; i < 40; ++i) resize.dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'ArrowRight' }));
    assert.equal(api.state().sidebarWidth, 400);
    api.command('sidebar'); assert.equal(api.state().sidebarCollapsed, true);
    api.command('javascript:alert(1)'); assert.equal(api.state().sidebarCollapsed, true);
  } finally { f.dom.window.close(); }
});
test('runtime failure keeps the draft and exposes a visible recovery message', async () => {
  const f = await fixture(true);
  try { f.w.SmallYukiNative.setMode('compact'); f.d.getElementById('chat-input').value='Скопировать'; f.w.SmallYukiNative.runtimeStopped(); assert.equal(f.d.getElementById('model-setup-banner').hidden, false); assert.equal(f.d.getElementById('chat-input').value, 'Скопировать'); }
  finally { f.dom.window.close(); }
});

test('mini context reflects the actual selected chat button and project', async () => {
  const f = await fixture(true);
  try {
    const button = f.d.createElement('button'); button.className = 'chat-session-select'; button.setAttribute('aria-pressed', 'true'); button.textContent = 'Описание API';
    f.d.getElementById('chat-session-list').append(button);
    const picker = f.d.getElementById('workspace-project-picker'); picker.options[0].textContent = 'Расчёты';
    f.w.SmallYukiNative.setMode('compact'); await tick();
    assert.equal(f.d.getElementById('native-chat-context').textContent, 'Расчёты · Описание API');
    assert.equal(f.d.activeElement.id, 'chat-input');
  } finally { f.dom.window.close(); }
});

test('shipped AG sidebar controller owns collapse and keyboard navigation without a service', async () => {
  const f = await fixture(true);
  try {
    f.w.SmallYukiNative.setMode('full');
    f.d.getElementById('sidebar-toggle').click();
    assert.equal(f.d.getElementById('workspace-sidebar').dataset.collapsed, 'true');
    assert.equal(f.w.localStorage.getItem('small-yuki.sidebar.v1'), 'true');
    const links = f.d.querySelectorAll('.navigation [data-route]'); links[0].focus();
    links[0].dispatchEvent(new f.w.KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    assert.equal(f.d.activeElement, links[1]);
    f.w.SmallYukiNative.command('sidebar');
    assert.equal(f.d.getElementById('workspace-sidebar').dataset.collapsed, 'false');
  } finally { f.dom.window.close(); }
});
