/** Compact chat-only presentation; the existing model controller owns commands and runtime state. */
(() => {
  /** Mounts native disclosure/buttons; no settings, model catalog or transport is owned here. */
  function mount({ onChoose }) {
    const root = document.getElementById('chat-model-picker');
    if (!root) return null;
    const trigger = document.getElementById('chat-model-trigger');
    const label = document.getElementById('chat-model-pill-name');
    const options = document.getElementById('chat-model-options');
    const panel = document.getElementById('chat-model-panel');
    const activity = document.getElementById('chat-model-pill-status');
    const capacity = document.getElementById('chat-model-runtime-summary');
    const records = new Map();
    let catalog = '';
    let disposed = false;

    const disclosure = window.SmallYukiChatDisclosure.mount(root, trigger, panel);
    const optionsRoot = document.getElementById('chat-composer-options');
    const optionsDisclosure = window.SmallYukiChatDisclosure.mount(optionsRoot,
      optionsRoot?.querySelector('summary'), document.getElementById('chat-composer-options-panel'));
    const contextRoot = document.getElementById('chat-context-budget');
    const contextDisclosure = window.SmallYukiChatDisclosure.mount(contextRoot,
      contextRoot?.querySelector('summary'), contextRoot?.querySelector('.context-budget-popover'));

    /** Creates literal model labels once per catalog change; polling preserves focused buttons. */
    function build(models) {
      if (options.contains(document.activeElement)) trigger.focus();
      records.clear();
      options.replaceChildren();
      for (const model of models) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'chat-model-option';
        button.dataset.modelId = model.id;
        const mark = document.createElement('span');
        mark.className = 'chat-model-option-mark';
        mark.setAttribute('aria-hidden', 'true');
        const copy = document.createElement('span');
        copy.className = 'chat-model-option-copy';
        const name = document.createElement('strong');
        name.textContent = model.name;
        const hint = document.createElement('small');
        copy.append(name, hint);
        button.append(mark, copy);
        options.append(button);
        records.set(model.id, { button, mark, hint });
      }
    }

    /** The pill always names the active model, including during a pending or rejected switch. */
    function render(state, submitting = false) {
      if (disposed) return;
      const models = state?.models || [];
      const signature = JSON.stringify(models.map(model => [model.id, model.name]));
      if (signature !== catalog) { build(models); catalog = signature; }
      const active = models.find(model => model.id === state?.activeId);
      label.textContent = active?.name || state?.runtime?.name || 'Выбрать модель';
      activity.hidden = !(state?.busy || submitting);
      if (capacity) {
        const tokens = state?.runtime?.contextWindowTokens;
        const known = state?.runtime?.status === 'ready' && Number.isSafeInteger(tokens);
        capacity.textContent = known
          ? `${new Intl.NumberFormat('ru-RU').format(tokens)} токенов · чаты и MCP`
          : 'Окно неизвестно · подробнее';
      }
      trigger.title = state?.busy || submitting ? 'Модель подготавливается, подождите' : `Выбрать модель: ${label.textContent}`;
      for (const model of models) {
        const item = records.get(model.id);
        const current = model.id === state?.activeId;
        item.button.disabled = submitting || !state?.canSwitch || !model.installed || current;
        item.button.setAttribute('aria-current', String(current));
        item.mark.textContent = current ? '✓' : '';
        item.hint.textContent = !model.installed ? 'Не скачана' : current ? 'Активная модель' : model.memoryHint || 'Переключить на эту модель';
      }
      disclosure?.place();
      optionsDisclosure?.place();
      contextDisclosure?.place();
    }

    /** Choosing a row is one explicit command; the controller still checks busy and availability. */
    function choose(event) {
      const button = event.target.closest?.('button[data-model-id]');
      if (!button || button.disabled || !options.contains(button)) return;
      onChoose(button.dataset.modelId);
      trigger.focus();
    }
    /** Releases document listeners when the page leaves, including bfcache navigation. */
    function dispose() {
      if (disposed) return;
      disposed = true;
      options.removeEventListener('click', choose);
      window.removeEventListener('pagehide', dispose);
      disclosure?.dispose();
      optionsDisclosure?.dispose();
      contextDisclosure?.dispose();
    }
    options.addEventListener('click', choose);
    window.addEventListener('pagehide', dispose);
    return { render, dispose };
  }
  window.SmallYukiChatModelPicker = { mount };
})();
