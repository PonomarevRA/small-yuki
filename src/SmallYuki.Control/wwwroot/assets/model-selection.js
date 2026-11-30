/** Shares the existing explicit model command between chat and settings; the host owns runtime state. */
(() => {
  const views = [];
  for (const prefix of ['', 'chat-']) {
    const form = document.getElementById(prefix + 'model-selection-form');
    if (!form) continue;
    views.push({ form, select: document.getElementById(prefix + 'local-model-select'),
      button: document.getElementById(prefix + 'apply-local-model'),
      feedback: document.getElementById(prefix + 'model-selection-feedback'),
      memory: document.getElementById(prefix + 'model-selection-memory'),
      context: document.getElementById(prefix + 'model-context'), dirty: false });
  }
  if (!views.length) return;
  const chatView = views.find(view => view.form.id === 'chat-model-selection-form');
  const picker = window.SmallYukiChatModelPicker?.mount({
    onChoose(modelId) {
      if (!chatView) return;
      chatView.select.value = modelId;
      chatView.dirty = true;
      render(chatView);
      chatView.form.requestSubmit();
    }
  });
  let state;
  let submitting = false;
  let timer;
  let disposed = false;
  let generation = 0;

  /** Renders actual loaded capacity, never the training maximum or an unsaved selected model. */
  function runtimeLabel(runtime) {
    if (runtime?.status !== 'ready' || !Number.isSafeInteger(runtime.contextWindowTokens))
      return 'Размер активного окна неизвестен: сервер модели недоступен.';
    const size = new Intl.NumberFormat('ru-RU').format(runtime.contextWindowTokens);
    return `Активная модель: ${runtime.name || runtime.model}. Окно: ${size} токенов. Окно используется чатом и MCP. Инструкции, история и ответ делят этот объём.`;
  }

  /** Reconciles native controls without replacing their focus, draft or host-owned values. */
  function render(view) {
    const choice = state?.models?.find(model => model.id === view.select.value);
    view.memory.textContent = choice?.memoryHint || '';
    view.memory.hidden = !view.memory.textContent;
    if (view.context) view.context.textContent = runtimeLabel(state?.runtime);
    view.select.disabled = submitting || !state?.canSwitch;
    view.button.disabled = view.select.disabled || !choice?.installed || choice.id === state?.activeId;
    view.button.textContent = state?.busy || submitting ? 'Подготавливаю модель…' : 'Переключить модель';
    if (view === chatView) picker?.render(state, submitting);
  }

  /** Publishes one host snapshot to both forms; each unsaved draft stays local to its form. */
  function update(next) {
    if (!next || disposed || submitting) return;
    state = next;
    const signature = JSON.stringify(next.models?.map(model => [model.id, model.name, model.installed]));
    for (const view of views) {
      const draft = view.select.value;
      if (signature !== view.select.dataset.catalog) {
        view.select.replaceChildren();
        if (!next.activeId) view.select.add(new Option('Выберите модель', ''));
        for (const model of next.models || []) {
          const option = new Option(model.name + (model.installed ? '' : ' — не скачана'), model.id);
          option.disabled = !model.installed;
          view.select.add(option);
        }
        view.select.dataset.catalog = signature;
      }
      view.select.value = view.dirty ? draft : (next.activeId || '');
      if (view.feedback.textContent !== next.message) view.feedback.textContent = next.message;
      render(view);
    }
    clearTimeout(timer);
    if (next.busy) timer = setTimeout(refresh, 1500);
  }

  /** One status read refreshes both surfaces; late responses cannot undo a newer commit. */
  async function refresh() {
    const current = ++generation;
    try {
      const response = await fetch('/api/models');
      if (!response.ok) throw new Error('Не удалось прочитать состояние модели.');
      const next = await response.json();
      if (!disposed && current === generation) update(next);
    } catch (error) {
      if (!disposed && current === generation) {
        state = undefined;
        for (const view of views) { view.feedback.textContent = error.message; render(view); }
      }
    }
  }

  /** Commits once through the existing busy/verification/rollback boundary; polling never repeats this command. */
  async function commit(event, view) {
    event.preventDefault();
    if (view.button.disabled || submitting) return;
    submitting = true;
    ++generation;
    clearTimeout(timer);
    for (const item of views) { render(item); item.feedback.textContent = 'Проверяю возможность переключения…'; }
    try {
      const response = await fetch('/api/models/select', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ modelId: view.select.value })
      });
      const result = await response.json();
      if (disposed) return;
      if (!response.ok) throw new Error(result.message || 'Переключение не началось.');
      for (const item of views) item.dirty = false;
      submitting = false;
      await refresh();
    } catch (error) {
      if (!disposed) for (const item of views) item.feedback.textContent = error.message;
    } finally {
      submitting = false;
      if (!disposed) for (const item of views) render(item);
    }
  }

  for (const view of views) {
    view.select.addEventListener('change', () => { view.dirty = true; render(view); });
    view.form.addEventListener('submit', event => commit(event, view));
  }
  window.addEventListener('pagehide', () => { disposed = true; ++generation; clearTimeout(timer); });
  window.SmallYukiModels = { update, refresh };
})();
