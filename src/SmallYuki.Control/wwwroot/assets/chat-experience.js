/** Conversation presentation: bounded composer, useful first input, stable context and explicit copy actions. */
(() => {
  'use strict';
  const input = document.getElementById('chat-input');
  const send = document.getElementById('send-message');
  let resizePending = false;

  /** Fits short messages and caps long drafts at 160px; it never modifies the draft or submits it. */
  function resizeComposer() {
    if (resizePending) return;
    resizePending = true;
    requestAnimationFrame(() => {
      resizePending = false;
      input.style.height = '0px';
      input.style.height = `${Math.min(160, Math.max(52, input.scrollHeight))}px`;
    });
  }

  /** Uses only the ready/offline state produced by the existing health boundary. */
  function syncModelState() {
    const source = document.getElementById('runtime-state');
    const status = document.getElementById('chat-model-state');
    if (!source || !status) return;
    status.textContent = source.classList.contains('is-offline') ? 'Модель недоступна · можно писать черновик'
      : source.classList.contains('is-ready') ? 'Локальная модель готова' : 'Проверяю модель…';
    status.title = source.textContent;
    status.classList.toggle('is-offline', source.classList.contains('is-offline'));
  }

  /** Keeps the actual active title even when the sidebar search hides that row. */
  function syncChatContext() {
    const title = document.getElementById('chat-view-title');
    const value = document.getElementById('chat-form').dataset.chatTitle ?? 'Новый чат';
    if (title) { title.textContent = value; title.title = value; }
    resizeComposer();
  }

  /** Preserves the existing text-state contract while adding a reviewed, decorative send icon. */
  function syncSendIcon() {
    const label = send.textContent.trim();
    send.setAttribute('aria-label', label === 'Отправить' ? 'Отправить сообщение' : label);
    send.title = label === 'Отправить' ? 'Отправить · ⌘↵ или Ctrl+Enter' : label;
    if (!send.querySelector('svg')) {
      const icon = window.AGDesign?.createButtonIcon(document, 'arrow-up');
      if (icon) send.append(icon);
    }
  }

  /** Copies the complete original answer only after a user click; Markdown and long text stay intact. */
  function addMessageCopy(item, text) {
    if (!item.classList.contains('is-assistant')) return;
    const button = document.createElement('button'); button.type = 'button'; button.className = 'message-copy';
    button.textContent = 'Копировать'; button.setAttribute('aria-label', 'Копировать ответ');
    const status = document.createElement('span'); status.className = 'message-copy-status'; status.setAttribute('role', 'status');
    button.addEventListener('click', async () => {
      button.disabled = true;
      try {
        if (!navigator.clipboard?.writeText) throw new Error('Clipboard unavailable');
        await navigator.clipboard.writeText(String(text)); status.textContent = 'Скопировано';
      } catch { status.textContent = 'Выделите ответ и нажмите ⌘C или Ctrl+C.'; }
      finally { button.disabled = false; }
    });
    const actions = document.createElement('div'); actions.className = 'message-actions'; actions.append(button, status); item.append(actions);
  }

  window.SmallYukiChatExperience = Object.freeze({ addMessageCopy });
  document.addEventListener('DOMContentLoaded', () => {
    const prompts = { code: 'Объясни этот фрагмент кода:\n', summary: 'Кратко подведи итог этого текста:\n', api: 'Опиши назначение, входные параметры и ответ этого API-метода:\n' };
    for (const button of document.querySelectorAll('[data-starter]')) button.addEventListener('click', () => {
      // Starter buttons prepare input; they never send a request or replace existing text.
      if (input.value.trim()) { input.focus(); return; }
      input.value = prompts[button.dataset.starter] ?? ''; input.dispatchEvent(new Event('input', { bubbles: true })); input.focus();
    });
    input.addEventListener('input', resizeComposer);
    window.addEventListener('small-yuki:chat-context', syncChatContext);
    window.addEventListener('small-yuki:presentation', resizeComposer);
    new MutationObserver(syncModelState).observe(document.getElementById('runtime-state'), { attributes: true, childList: true, characterData: true, subtree: true });
    new MutationObserver(syncSendIcon).observe(send, { childList: true });
    syncModelState(); syncChatContext(); syncSendIcon(); resizeComposer();
  });
})();
