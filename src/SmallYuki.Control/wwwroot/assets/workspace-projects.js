(() => {
  'use strict';
  const storageKey = 'small-yuki.selected-workspace-project.v1';
  const validId = value => typeof value === 'string' && /^[a-f0-9]{32}$/i.test(value);

  /**

   * Owns project metadata UI and optional browser selection; source authority remains on the server.

   */
  function create({ requestJson, onSelect }) {
    const picker = document.getElementById('workspace-project-picker');
    const form = document.getElementById('workspace-project-form');
    if (!picker || !form) return null;
    let projects = [];
    let loaded = false;
    let sequence = 0;
    let selectedId = null;
    let editingUpdatedAt = null;
    let originalForm = '';
    let catalogSignature = null;
    let countMessage = '';
    const search = document.getElementById('workspace-project-search');
    const showArchived = document.getElementById('workspace-project-show-archived');
    const listStatus = document.getElementById('workspace-project-list-status');
    try { const saved = localStorage.getItem(storageKey); if (validId(saved)) selectedId = saved; } catch { /* Browser preferences are optional. */ }
    const fields = {
      id: document.getElementById('workspace-project-id'), name: document.getElementById('workspace-project-name'),
      root: document.getElementById('workspace-project-root'), instructions: document.getElementById('workspace-project-instructions'),
      atlas: document.getElementById('workspace-project-atlas'), tasks: document.getElementById('workspace-project-tasks')
    };
    const feedback = document.getElementById('workspace-project-feedback');
    const scope = document.getElementById('chat-workspace-context');
    const current = () => projects.find(project => project.id === selectedId) ?? null;
    const canListChats = () => !selectedId || (loaded && current() !== null);
    const canSubmit = () => canListChats() && current()?.archived !== true;

    /**

     * Uses native options and text nodes; names and filesystem paths never become HTML or executable URLs.

     */
    function renderPicker() {
      picker.replaceChildren(new Option('Без проекта', ''));
      for (const project of projects) picker.add(new Option(project.name + (project.archived ? ' · архив' : ''), project.id));
      if (selectedId && !current()) picker.add(new Option('Проект недоступен', selectedId));
      picker.value = selectedId ?? '';
      const project = current();
      document.querySelector('.chat-tree-label').textContent = selectedId ? 'Чаты проекта' : 'Общие чаты';
      scope.textContent = project
        ? `${project.name} · ${project.rootPath}${project.archived ? ' · В архиве: восстановите проект для новых запросов.' : ''}`
        : selectedId ? 'Проект временно недоступен. Обновите список или выберите другой проект.' : 'Общий чат без контекста папки.';
      const mode = document.getElementById('chat-mode');
      const fast = mode?.querySelector('option[value="fast"]');
      if (fast) fast.disabled = !!selectedId;
      if (mode && selectedId && mode.value === 'fast') { mode.value = 'normal'; mode.dispatchEvent(new Event('change')); }
    }

    /**

     * Commits project identity before the host loads chats, invalidating any previous chat view.

     */
    async function select(id, openChat = false) {
      if (id && !validId(id)) return;
      const changed = selectedId !== (id || null);
      selectedId = id || null;
      try { if (selectedId) localStorage.setItem(storageKey, selectedId); else localStorage.removeItem(storageKey); } catch { /* In-memory selection remains authoritative for this tab. */ }
      renderPicker(); renderCards();
      if (changed || openChat) await onSelect(selectedId, openChat);
    }

    /**

     * Compares user-editable fields without treating a metadata refresh as a user edit.

     */
    const formValue = () => JSON.stringify(Object.values(fields).map(field => field.value));
    const canDiscard = () => form.hidden || !originalForm || formValue() === originalForm || window.confirm('Есть несохранённые настройки. Отменить изменения?');

    /**

     * Displays one editable record; deliberate replacement of unsaved edits requires the user's choice.

     */
    function edit(project, confirmed = false) {
      if (!confirmed && !canDiscard()) return;
      editingUpdatedAt = project?.updatedAt ?? null;
      fields.id.value = project?.id ?? '';
      fields.name.value = project?.name ?? '';
      fields.root.value = project?.rootPath ?? '';
      fields.root.readOnly = !!project;
      fields.instructions.value = project?.instructions ?? '';
      fields.atlas.value = project?.atlasProjectId ?? '';
      fields.tasks.value = project?.tasksSpaceId ?? '';
      originalForm = formValue();
      form.hidden = false;
      document.getElementById('workspace-project-form-title').textContent = project ? `Настройки: ${project.name}` : 'Подключить папку';
      document.getElementById('workspace-project-save').textContent = project ? 'Сохранить настройки' : 'Подключить проект';
      document.getElementById('workspace-project-close').textContent = project ? 'Закрыть настройки' : 'Отмена';
      feedback.textContent = '';
      fields.name.focus();
    }

    /**

     * Builds project cards with explicit open/settings/archive actions; archiving never removes source files.

     */
    function renderCards() {
      const list = document.getElementById('workspace-project-list');
      list.replaceChildren();
      const query = (search?.value ?? '').trim().toLocaleLowerCase();
      const visible = projects.filter(project => (showArchived?.checked || !project.archived) &&
        (!query || `${project.name} ${project.rootPath}`.toLocaleLowerCase().includes(query)));
      countMessage = `Показано ${visible.length} из ${projects.length}`;
      if (listStatus) listStatus.textContent = countMessage;
      if (!visible.length) {
        const item = document.createElement('li'); item.className = 'project-card';
        item.textContent = projects.length ? 'Нет проектов с такими условиями. Измените поиск или включите архив.'
          : 'Подключите первую папку. Её чаты и инструкции будут храниться отдельно.'; list.append(item);
      }
      for (const project of visible) {
        const item = document.createElement('li'); item.className = 'project-card';
        item.classList.toggle('is-current-project', project.id === selectedId);
        item.setAttribute('aria-label', `Проект ${project.name}`);
        const title = document.createElement('strong'); title.textContent = project.name + (project.archived ? ' · архив' : '');
        if (project.id === selectedId) {
          const currentLabel = document.createElement('small'); currentLabel.textContent = 'Текущий проект';
          currentLabel.className = 'muted'; title.append(document.createTextNode(' · '), currentLabel);
        }
        const path = document.createElement('p'); path.className = 'workspace-root'; path.textContent = project.rootPath;
        const actions = document.createElement('div'); actions.className = 'workspace-project-actions';
        const open = document.createElement('button'); open.type = 'button'; open.className = 'button'; open.textContent = 'Открыть чаты';
        open.addEventListener('click', () => select(project.id, true));
        const settings = document.createElement('button'); settings.type = 'button'; settings.className = 'button button-secondary'; settings.textContent = 'Настройки';
        settings.setAttribute('aria-label', `Настройки проекта ${project.name}`);
        settings.addEventListener('click', () => edit(project));
        const archive = document.createElement('button'); archive.type = 'button'; archive.className = 'button button-secondary';
        archive.textContent = project.archived ? 'Восстановить' : 'В архив';
        archive.setAttribute('aria-label', `${archive.textContent}: ${project.name}`);
        archive.addEventListener('click', async () => {
          archive.disabled = true;
          try {
            await requestJson(`/api/workspace-projects/${encodeURIComponent(project.id)}`, { method: 'PUT', headers: { 'content-type': 'application/json' },
              body: JSON.stringify({ name: project.name, instructions: project.instructions, atlasProjectId: project.atlasProjectId,
                tasksSpaceId: project.tasksSpaceId, archived: !project.archived, expectedUpdatedAt: project.updatedAt }) });
            await refresh();
            feedback.textContent = project.archived ? 'Проект восстановлен.' : 'Проект в архиве. Папка и чаты сохранены.';
          } catch (error) { feedback.textContent = `Не удалось изменить архив: ${error.message}`; archive.disabled = false; }
        });
        actions.append(open, settings, archive); item.append(title, path, actions); list.append(item);
      }
    }

    /**

     * Keeps prior scope on a failed or stale refresh, so a network error cannot silently turn a project chat into a general chat.

     */
    async function refresh() {
      const revision = ++sequence;
      const list = document.getElementById('workspace-project-list');
      list.setAttribute('aria-busy', 'true');
      if (listStatus) listStatus.textContent = 'Загружаю проекты…';
      try {
        const response = await requestJson('/api/workspace-projects');
        if (!Array.isArray(response)) throw new Error('Сервер не вернул каталог рабочих проектов.');
        if (revision !== sequence) return false;
        const nextProjects = response.filter(project => validId(project?.id) && typeof project.name === 'string' && typeof project.rootPath === 'string');
        const signature = JSON.stringify(nextProjects);
        const needsRestore = !loaded;
        loaded = true;
        // Identical metadata needs no DOM replacement. Keep focused actions and typed filters stable on refresh.
        if (signature !== catalogSignature) {
          projects = nextProjects; catalogSignature = signature; renderPicker(); renderCards();
        } else {
          if (needsRestore) renderPicker();
          if (listStatus) listStatus.textContent = countMessage;
        }
        return true;
      } catch (error) {
        if (revision === sequence) { loaded = false; renderPicker(); feedback.textContent = `Не удалось загрузить рабочие проекты: ${error.message}`; }
        if (revision === sequence && listStatus) listStatus.textContent = 'Каталог временно недоступен. Проверьте связь и нажмите «Обновить папки».';
        return false;
      }
      finally { if (revision === sequence) list.removeAttribute('aria-busy'); }
    }

    /**

     * Persists a caller-typed folder or preferences, then selects newly attached projects without model work.

     */
    async function save(event) {
      event.preventDefault();
      if (!form.reportValidity()) return;
      const id = fields.id.value;
      const existing = projects.find(project => project.id === id);
      const body = { name: fields.name.value.trim(), instructions: fields.instructions.value, atlasProjectId: fields.atlas.value.trim() || null,
        tasksSpaceId: fields.tasks.value.trim() || null };
      if (id) { body.archived = existing?.archived === true; body.expectedUpdatedAt = editingUpdatedAt; }
      else body.rootPath = fields.root.value.trim();
      const button = document.getElementById('workspace-project-save'); button.disabled = true;
      try {
        const project = await requestJson(id ? `/api/workspace-projects/${encodeURIComponent(id)}` : '/api/workspace-projects', {
          method: id ? 'PUT' : 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body)
        });
        if (!validId(project?.id)) throw new Error('Сервер не вернул идентификатор проекта.');
        await refresh(); edit(project, true); feedback.textContent = id ? 'Настройки проекта сохранены.' : 'Папка подключена. Можно создать первый чат.';
        if (!id) await select(project.id, true);
      } catch (error) { feedback.textContent = `Проект не сохранён: ${error.message}`; }
      finally { button.disabled = false; }
    }

    /**

     * Adds a disclosure of the server-confirmed project context, without embedding source or claimed model actions.

     */
    function appendReceipt(message, receipt) {
      if (!receipt || typeof receipt.name !== 'string') return;
      const details = document.createElement('details'); details.className = 'chat-help-details';
      const summary = document.createElement('summary'); summary.textContent = `Контекст проекта: ${receipt.name}`;
      const text = document.createElement('p');
      const files = Array.isArray(receipt.files) ? receipt.files.filter(file => typeof file === 'string') : [];
      text.textContent = `${receipt.rootPath || ''} · прочитаны файлы: ${files.length ? files.join(', ') : 'не требовались'}` +
        (receipt.isTruncated ? ' · Передан ограниченный фрагмент контекста.' : '');
      details.append(summary, text); message.append(details);
    }

    picker.addEventListener('change', () => select(picker.value));
    form.addEventListener('submit', save);
    form.addEventListener('keydown', event => {
      if (event.key === 'Escape') { event.preventDefault(); document.getElementById('workspace-project-close').click(); }
    });
    document.getElementById('workspace-project-new').addEventListener('click', () => edit(null));
    document.getElementById('workspace-project-close')?.addEventListener('click', () => {
      if (!canDiscard()) return;
      form.hidden = true; document.getElementById('workspace-project-new').focus();
    });
    search?.addEventListener('input', renderCards);
    showArchived?.addEventListener('change', renderCards);
    document.getElementById('workspace-project-refresh').addEventListener('click', refresh);
    renderPicker();
    return { refresh, select, appendReceipt, canSubmit, canListChats, getSelectedId: () => selectedId };
  }
  window.SmallYukiWorkspaceProjects = { create };
})();
