(() => {
  'use strict';
  const mode = document.getElementById('chat-mode');
  const kind = document.getElementById('mini-assistant-kind');
  const controls = document.getElementById('mini-assistant-controls');
  const readControls = document.getElementById('mini-assistant-read');
  const cancel = document.getElementById('mini-assistant-cancel');
  const input = document.getElementById('chat-input');
  const send = document.getElementById('send-message');
  let pending = null;

  /** Keeps ordinary chat unchanged and exposes fast limits before the user submits. */
  function syncMode() {
    pending?.abort();
    const fast = mode.value === 'fast';
    controls.hidden = !fast;
    readControls.hidden = !fast || kind.value !== 'approved_read';
    document.getElementById('chat-form').classList.toggle('is-fast', fast);
    input.maxLength = fast ? 2000 : 4000;
  }

  /** Creates only an explicit user-selected read; neither model prose nor natural-language intent selects a tool. */
  function requestFor(message) {
    if (message.length > 2000) throw new Error('Быстрый запрос: максимум 2000 символов.');
    const request = { kind: kind.value, input: message };
    if (kind.value === 'approved_read') {
      const rawArguments = document.getElementById('mini-assistant-arguments').value;
      if (rawArguments.length > 4000) throw new Error('Параметры read: максимум 4000 символов.');
      if (!document.getElementById('mini-assistant-approved').checked) throw new Error('Подтвердите этот read-вызов отдельно.');
      const args = JSON.parse(rawArguments);
      if (!args || typeof args !== 'object' || Array.isArray(args)) throw new Error('Параметры read должны быть JSON-объектом.');
      request.approvedRead = {
        serverId: document.getElementById('mini-assistant-server').value.trim(),
        toolName: document.getElementById('mini-assistant-tool').value.trim(),
        arguments: args,
        approved: true
      };
    }
    return request;
  }

  /** Displays only host-owned execution metadata; generated prose is never parsed as an action receipt. */
  function receiptText(result) {
    const labels = {
      completed: 'Краткий ответ получен', rejected: 'Запрос отклонён', invalid_output: 'Ответ не прошёл проверку',
      tool_failed: 'Данные инструмента не получены', timed_out: 'Истёк лимит времени', cancelled: 'Запрос отменён', failed: 'Ошибка выполнения'
    };
    const provenance = result.provenance;
    const dispatch = provenance.actualCall === true ? 'read подтверждён'
      : provenance.actualCall === false ? 'read не выполнялся' : 'выполнение read неизвестно';
    const target = provenance.toolAttempted ? ` · ${provenance.serverId}/${provenance.toolName}` : '';
    const error = provenance.error ? ` · ${provenance.error}` : '';
    return `${labels[result.status]} · ${dispatch}${target} · вызовов модели: ${result.modelCalls}${provenance.truncated ? ' · усечено' : ''}${error}`;
  }

  /** Checks a bounded host result before accessing it; a successful HTTP response alone is not execution success. */
  function validResult(result) {
    return result && ['completed', 'rejected', 'invalid_output', 'tool_failed', 'timed_out', 'cancelled', 'failed'].includes(result.status)
      && result.provenance && [true, false, null].includes(result.provenance.actualCall)
      && Number.isInteger(result.modelCalls) && result.modelCalls >= 0 && result.modelCalls <= 1;
  }

  /** Runs one stateless request; stale or cancelled responses never append to a different chat. No automatic retries. */
  async function submit(message, view) {
    if (pending) return;
    let request;
    try { request = requestFor(message); }
    catch (error) { view.appendMessage('error', error.message); return; }
    const controller = new AbortController();
    pending = controller;
    view.appendMessage('user', message);
    const statusItem = view.appendMessage('assistant', 'Быстрый режим · только это сообщение, без истории. Ожидание…');
    const status = statusItem.querySelector?.('.message-body') ?? statusItem;
    view.followLatest();
    view.setState('thinking');
    input.value = '';
    send.disabled = true;
    cancel.hidden = false;
    mode.disabled = true;
    kind.disabled = true;
    document.getElementById('mini-assistant-approved').checked = false;
    try {
      const response = await fetch('/api/mini-assistant', {
        method: 'POST', headers: { 'content-type': 'application/json' },
        body: JSON.stringify(request), signal: controller.signal
      });
      if (!response.ok) throw new Error(`Быстрый запрос: HTTP ${response.status}.`);
      const result = await response.json();
      if (controller.signal.aborted || !view.isCurrent()) return;
      if (!validResult(result)) throw new Error('API вернул неподтверждённый формат результата.');
      status.replaceChildren();
      const receipt = document.createElement('small');
      receipt.className = 'mini-assistant-receipt';
      receipt.textContent = receiptText(result);
      status.append(receipt);
      if (result.status === 'completed' && typeof result.content === 'string') view.appendMessage('assistant', result.content);
      view.setState(result.status === 'completed' ? 'completed' : 'failed');
      view.followLatest();
    } catch (error) {
      if (view.isCurrent()) {
        status.textContent = controller.signal.aborted
          ? 'Запрос отменён в браузере. Финальная квитанция не получена; read мог уже выполняться.'
          : error.message;
        view.setState('failed');
      }
    } finally {
      if (pending === controller) {
        pending = null;
        send.disabled = false;
        cancel.hidden = true;
        mode.disabled = false;
        kind.disabled = false;
      }
    }
  }

  mode.addEventListener('change', syncMode);
  kind.addEventListener('change', () => { readControls.hidden = kind.value !== 'approved_read'; });
  cancel.addEventListener('click', () => pending?.abort());
  window.addEventListener('pagehide', () => pending?.abort());
  window.SmallYukiMiniAssistant = Object.freeze({ submit });
  syncMode();
})();
