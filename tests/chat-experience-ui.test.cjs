const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { JSDOM } = require('jsdom');
const root = require('node:path').join(__dirname, '../src/SmallYuki.Control/wwwroot');
const tick = () => new Promise(resolve => setTimeout(resolve, 30));
/** Loads the shipped presentation module without contacting models or the user clipboard. */
async function fixture() {
  const dom = new JSDOM(fs.readFileSync(root + '/index.html','utf8'), { url:'http://127.0.0.1:32123', runScripts:'outside-only', pretendToBeVisual:true });
  dom.window.eval(fs.readFileSync(root + '/assets/vendor/ag-design/sidebar.js','utf8'));
  dom.window.eval(fs.readFileSync(root + '/assets/chat-experience.js','utf8'));
  await tick(); return {dom,w:dom.window,d:dom.window.document};
}
test('starter prepares a draft without submission or overwriting an existing draft', async () => {
  const f=await fixture();
  try {
    let sends=0; f.d.getElementById('chat-form').addEventListener('submit',()=>++sends);
    f.d.querySelector('[data-starter=code]').click(); assert.match(f.d.getElementById('chat-input').value,/Объясни/);
    f.d.getElementById('chat-input').value='Мой черновик'; f.d.querySelector('[data-starter=api]').click();
    assert.equal(f.d.getElementById('chat-input').value,'Мой черновик'); assert.equal(sends,0);
  } finally {f.dom.window.close();}
});
test('send icon preserves the health/busy text contract and accessible name', async () => {
  const f=await fixture();
  try {
    const send=f.d.getElementById('send-message'); assert.equal(send.textContent,'Отправить'); assert.ok(send.querySelector('svg'));
    send.textContent='Думаю…'; await tick(); assert.equal(send.getAttribute('aria-label'),'Думаю…'); assert.equal(send.querySelectorAll('svg').length,1);
    send.textContent='Отправить'; await tick(); assert.equal(send.getAttribute('aria-label'),'Отправить сообщение');
  } finally {f.dom.window.close();}
});
test('copy transfers the entire original long Markdown response only after a user action', async () => {
  const f=await fixture();
  try {
    const copied=[]; f.w.navigator.clipboard={writeText:async value=>copied.push(value)};
    const item=f.d.createElement('li'); item.className='message is-assistant'; f.d.getElementById('chat-messages').append(item);
    const content='## Ответ\n'+ 'Полный текст. '.repeat(5000);
    f.w.SmallYukiChatExperience.addMessageCopy(item,content); assert.equal(copied.length,0);
    item.querySelector('button').click(); await tick(); assert.equal(copied[0],content); assert.equal(item.querySelector('[role=status]').textContent,'Скопировано');
  } finally {f.dom.window.close();}
});
test('unavailable model stays explicit while chat context changes keep the draft intact', async () => {
  const f=await fixture();
  try {
    f.d.getElementById('runtime-state').classList.add('is-offline'); await tick(); assert.match(f.d.getElementById('chat-model-state').textContent,/можно писать черновик/);
    const input=f.d.getElementById('chat-input'); input.value='Следующий запрос';
    f.d.getElementById('chat-form').dataset.chatTitle='Описание API'; f.w.dispatchEvent(new f.w.Event('small-yuki:chat-context')); await tick();
    assert.equal(f.d.getElementById('chat-view-title').textContent,'Описание API'); assert.equal(input.value,'Следующий запрос');
  } finally {f.dom.window.close();}
});
