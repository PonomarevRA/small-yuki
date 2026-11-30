const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');
const root = path.join(__dirname, '../src/SmallYuki.Control/wwwroot');
const tick = () => new Promise(resolve => setTimeout(resolve, 25));
const A = 'a'.repeat(32), B = 'b'.repeat(32);

/** Uses authored HTML/modules and an isolated metadata API fixture. No live project, source file or model is accessed. */
function fixture(options = {}) {
  const dom = new JSDOM(fs.readFileSync(root + '/index.html', 'utf8'), { url: 'http://fixture.invalid/?view=chat', runScripts: 'outside-only', pretendToBeVisual: true });
  const w = dom.window;
  w.matchMedia = () => ({ matches: false, addEventListener() {} });
  w.CSS = { escape: value => value }; w.HTMLElement.prototype.scrollIntoView = function () {};
  if (options.selected) w.localStorage.setItem('small-yuki.selected-workspace-project.v1', options.selected);
  const projects = [{ id: A, name: 'Alpha', rootPath: '/fixture/alpha', instructions: '', archived: false, updatedAt: '2026-10-30T17:00:00Z' }, { id: B, name: 'Bravo', rootPath: '/fixture/bravo', instructions: '', archived: false }];
  const chats = [{ id: 'A1', title: 'Alpha chat', projectId: A }, { id: 'B1', title: 'Bravo chat', projectId: B }, { id: 'N1', title: 'General', projectId: null }];
  const calls = [], pending = {};
  let created = 0;
  w.fetch = async (url, config = {}) => {
    const method = config.method || 'GET'; const body = config.body ? JSON.parse(config.body) : null;
    calls.push({ url, method, body });
    let response = {};
    if (url === '/api/workspace-projects') {
      if (options.catalogFailure) throw new Error('Catalog unavailable');
      if (method === 'POST') { const project = { ...body, id: 'c'.repeat(32), archived: false }; projects.push(project); response = project; }
      else response = projects;
    } else if (url.startsWith('/api/workspace-projects/') && method === 'PUT') {
      const current = projects.find(project => url.endsWith(project.id)); Object.assign(current, body); response = current;
    } else if (url === '/api/chats' && method === 'POST') {
      response = { id: 'new' + ++created, title: 'Новый чат', projectId: body?.projectId ?? null }; chats.push(response);
    } else if (url === '/api/chats' || url.startsWith('/api/chats?')) {
      const projectId = new URL(url, 'http://fixture.invalid').searchParams.get('projectId');
      if (projectId && options.chatListFailure) throw new Error('Chat list unavailable');
      if (projectId === A && options.delayAlpha) await new Promise(resolve => { pending.alphaList = resolve; });
      response = chats.filter(chat => chat.projectId === projectId);
    } else if (/^\/api\/chats\/[^/]+$/.test(url)) {
      const chat = chats.find(item => url.endsWith('/' + item.id));
      response = { chat, messages: [{ role: 'assistant', content: chat.title + ' transcript', createdAt: new Date().toISOString() }] };
    } else if (url === '/api/chat') {
      if (options.delayReply) await new Promise(resolve => { pending.reply = resolve; });
      response = { message: options.reply || 'Current reply', chatId: body.chatId, workspaceProject: { name: projects.find(p => p.id === body.projectId)?.name, files: ['README.md'], rootPath: '/fixture/selected', characters: 100 } };
    } else if (url === '/api/history') response = [];
    else if (url === '/api/projects') response = [];
    else if (url === '/api/health') response = { llamaServerReachable: true, modelQueue: { active: 0, waiting: 0, limit: 1 } };
    else if (url === '/api/runtime-status') response = { llamaServerReachable: true, modelQueue: { active: 0, waiting: 0, limit: 1 }, modelSetup: { canChat: true } };
    return { ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => response };
  };
  w.eval(fs.readFileSync(root + '/assets/chat-drafts.js', 'utf8'));
  w.eval(fs.readFileSync(root + '/assets/workspace-projects.js', 'utf8'));
  w.eval(fs.readFileSync(root + '/assets/app.js', 'utf8'));
  const pick = id => { const picker = w.document.getElementById('workspace-project-picker'); picker.value = id; picker.dispatchEvent(new w.Event('change', { bubbles: true })); };
  return { dom, w, doc: w.document, calls, pending, projects, chats, pick, options };
}

test('restored project lists only its chats and new chat creation keeps project ownership', async () => {
  const f = fixture({ selected: A });
  try {
    await tick();
    assert.equal(f.doc.getElementById('workspace-project-picker').value, A);
    assert.match(f.doc.getElementById('chat-session-list').textContent, /Alpha chat/);
    assert.doesNotMatch(f.doc.getElementById('chat-session-list').textContent, /Bravo|General/);
    f.doc.getElementById('new-chat-session').click(); await tick();
    const create = f.calls.find(call => call.url === '/api/chats' && call.method === 'POST');
    assert.equal(create.body.projectId, A);
    assert.equal(f.doc.querySelector('#chat-mode option[value="fast"]').disabled, true);
  } finally { f.dom.window.close(); }
});

test('switching project invalidates a slow previous project chat list', async () => {
  const f = fixture({ selected: A, delayAlpha: true });
  try {
    await tick(); f.pick(B); await tick();
    assert.match(f.doc.getElementById('chat-session-list').textContent, /Bravo chat/);
    f.pending.alphaList(); await tick();
    assert.doesNotMatch(f.doc.getElementById('chat-session-list').textContent, /Alpha chat/);
    assert.match(f.doc.getElementById('chat-messages').textContent, /Bravo chat transcript/);
    assert.equal(f.w.localStorage.getItem('small-yuki.selected-workspace-project.v1'), B);
  } finally { f.dom.window.close(); }
});

test('a late project response cannot appear in another project and submit includes explicit project ID', async () => {
  const f = fixture({ selected: A, delayReply: true, reply: 'ALPHA_LATE_REPLY' });
  try {
    await tick(); f.doc.getElementById('chat-input').value = 'Question in Alpha'; f.doc.getElementById('send-message').click(); await tick();
    const submit = f.calls.find(call => call.url === '/api/chat');
    assert.equal(submit.body.projectId, A); assert.equal(submit.body.chatId, 'A1');
    f.pick(B); await tick(); f.pending.reply(); await tick();
    assert.doesNotMatch(f.doc.getElementById('chat-messages').textContent, /ALPHA_LATE_REPLY/);
    assert.match(f.doc.getElementById('chat-messages').textContent, /Bravo chat transcript/);
  } finally { f.dom.window.close(); }
});

test('a project list network failure never falls back to the global history', async () => {
  const f = fixture({ selected: A, chatListFailure: true });
  try {
    await tick(); assert.equal(f.calls.some(call => call.url === '/api/history'), false);
    assert.equal(f.doc.getElementById('workspace-project-picker').value, A);
  } finally { f.dom.window.close(); }
});

test('an unavailable stored project keeps its identity and blocks accidental general-chat submission', async () => {
  const f = fixture({ selected: A, catalogFailure: true });
  try {
    await tick(); f.doc.getElementById('chat-input').value = 'Must stay scoped'; f.doc.getElementById('send-message').click(); await tick();
    assert.equal(f.calls.some(call => call.url === '/api/chat'), false);
    assert.equal(f.calls.some(call => call.url === '/api/history'), false);
    assert.equal(f.doc.getElementById('workspace-project-picker').value, A);
  } finally { f.dom.window.close(); }
});

test('existing project preferences keep the root readonly and names remain inert text', async () => {
  const f = fixture();
  try {
    await tick(); f.projects[0].name = '<img src=x onerror=alert(1)>';
    f.doc.querySelector('[data-route="projects"]').click(); await tick();
    const first = f.doc.getElementById('workspace-project-list').firstElementChild;
    assert.equal(first.querySelector('img'), null);
    [...first.querySelectorAll('button')].find(button => button.textContent === 'Настройки').click();
    assert.equal(f.doc.getElementById('workspace-project-root').readOnly, true);
    f.doc.getElementById('workspace-project-instructions').value = 'Updated preferences';
    // A concurrent catalog refresh must not replace the version of the form that was opened.
    f.projects[0].updatedAt = '2026-10-30T18:00:00Z';
    f.doc.getElementById('workspace-project-refresh').click(); await tick();
    f.doc.getElementById('workspace-project-save').click(); await tick();
    const update = f.calls.find(call => call.method === 'PUT');
    assert.equal(update.body.instructions, 'Updated preferences'); assert.equal('rootPath' in update.body, false);
    assert.equal(update.body.expectedUpdatedAt, '2026-10-30T17:00:00Z');
  } finally { f.dom.window.close(); }
});


test('unsent drafts survive project switching and remain isolated between chats', async () => {
  const f = fixture({ selected: A });
  try {
    await tick(); const input = f.doc.getElementById('chat-input');
    input.value = 'Unsent Alpha'; input.dispatchEvent(new f.w.Event('input'));
    f.pick(B); await tick(); assert.equal(input.value, '');
    input.value = 'Unsent Bravo'; input.dispatchEvent(new f.w.Event('input'));
    f.pick(A); await tick(); assert.equal(input.value, 'Unsent Alpha');
    f.pick(B); await tick(); assert.equal(input.value, 'Unsent Bravo');
  } finally { f.dom.window.close(); }
});

test('project search and explicit settings reduce clutter while preserving unsaved edits', async () => {
  const f = fixture();
  try {
    await tick(); assert.equal(f.doc.getElementById('workspace-project-form').hidden, true);
    const search = f.doc.getElementById('workspace-project-search'); search.value = 'bravo'; search.dispatchEvent(new f.w.Event('input'));
    assert.match(f.doc.getElementById('workspace-project-list').textContent, /Bravo/);
    assert.doesNotMatch(f.doc.getElementById('workspace-project-list').textContent, /Alpha/);
    f.doc.getElementById('workspace-project-new').click(); assert.equal(f.doc.getElementById('workspace-project-form').hidden, false);
    f.doc.getElementById('workspace-project-name').value = 'Do not lose'; f.w.confirm = () => false;
    f.doc.getElementById('workspace-project-close').click(); assert.equal(f.doc.getElementById('workspace-project-form').hidden, false);
    assert.equal(f.doc.getElementById('workspace-project-name').value, 'Do not lose');
  } finally { f.dom.window.close(); }
});
