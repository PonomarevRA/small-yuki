(() => {
  'use strict';

  const routeNames = { chat: 'Чат', builder: 'Приложения', projects: 'Проекты', history: 'История', connect: 'Подключение', settings: 'Настройки', about: 'О проекте' };
  const policyIds = ['summarizeEnabled', 'extractEnabled', 'searchEnabled', 'memoryWriteEnabled', 'fileReadEnabled', 'fileWriteEnabled', 'historyEnabled', 'mcpClientEnabled'];
  const visitsKey = 'small-yuki.ui-visits.v1';
  let currentRoute = 'chat';
  let mcpEditorSequence = 0;
  let currentSimpleAppProposal = null;
  let currentProject = null;
  let behaviorRuleEditorSequence = 0;
  let behaviorRulesConfiguration = { revision: null, limits: { maxRules: 8, maxRuleLength: 180, maxCompiledRuleCharacters: 960 } };
  let chatSessionsAvailable = null;
  let chatSessions = [];
  let selectedChatSessionId = null;
  let chatSessionPendingDeletionId = null;
  let chatContextPreviewTimer = 0;
  let chatContextRequestSequence = 0;

  // The decorative mascot reflects only UI-confirmed request outcomes. It never
  // represents model reasoning, streaming progress, or a status announcement.
  const chatMascotAnimations = Object.freeze({
    walk: { fps: 8, loop: true, frames: [[0, 0], [358, 0], [716, 0], [1074, 0]] },
    explore: { fps: 5, loop: true, frames: [[0, 358], [358, 358], [716, 358], [1074, 358]] },
    sniff: { fps: 6, loop: true, frames: [[0, 716], [358, 716], [716, 716], [1074, 716]] },
    tail_wag: { fps: 7, loop: true, frames: [[0, 1074], [358, 1074], [716, 1074], [1074, 1074]] },
    stand_to_sit: { fps: 7, loop: false, frames: [[0, 1432], [358, 1432], [716, 1432], [1074, 1432]] },
    sit_to_stand: { fps: 7, loop: false, frames: [[0, 1790], [358, 1790], [716, 1790], [1074, 1790]] },
    sit_idle_look: { fps: 4, loop: true, frames: [[0, 2148], [358, 2148], [716, 2148], [1074, 2148]] }
  });

  const createChatMascot = () => {
    const sprite = document.getElementById('chat-mascot-sprite');
    if (!sprite) return { setState: () => {} };

    const scale = 0.38;
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    let animation = chatMascotAnimations.sit_idle_look;
    let animationName = 'sit_idle_look';
    let frameIndex = 0;
    let lastFrameAt = 0;
    let animationFrameId = 0;
    let followUpAnimations = [];

    const renderFrame = () => {
      const [x, y] = animation.frames[frameIndex];
      sprite.style.backgroundSize = `${1432 * scale}px ${2506 * scale}px`;
      sprite.style.backgroundPosition = `${-x * scale}px ${-y * scale}px`;
    };

    const stop = () => {
      if (animationFrameId) window.cancelAnimationFrame(animationFrameId);
      animationFrameId = 0;
      lastFrameAt = 0;
    };

    const tick = (timestamp) => {
      if (reducedMotion.matches || document.hidden || currentRoute !== 'chat') {
        animationFrameId = 0;
        return;
      }
      const frameDuration = 1000 / animation.fps;
      if (!lastFrameAt || timestamp - lastFrameAt >= frameDuration) {
        frameIndex += 1;
        if (frameIndex >= animation.frames.length) {
          if (followUpAnimations.length) {
            const nextAnimation = followUpAnimations.shift();
            setState(nextAnimation, followUpAnimations);
            return;
          }
          frameIndex = animation.loop ? 0 : animation.frames.length - 1;
        }
        lastFrameAt = timestamp;
        renderFrame();
      }
      animationFrameId = window.requestAnimationFrame(tick);
    };

    const start = () => {
      stop();
      renderFrame();
      if (!reducedMotion.matches && !document.hidden && currentRoute === 'chat') animationFrameId = window.requestAnimationFrame(tick);
    };

    const setState = (nextAnimation, followUps = []) => {
      animationName = Object.hasOwn(chatMascotAnimations, nextAnimation) ? nextAnimation : 'sit_idle_look';
      animation = chatMascotAnimations[animationName];
      frameIndex = 0;
      followUpAnimations = Array.isArray(followUps) ? [...followUps] : [];
      sprite.dataset.animation = animationName;
      start();
    };

    const syncMotionPreference = () => start();
    const syncVisibility = () => document.hidden ? stop() : start();
    if (typeof reducedMotion.addEventListener === 'function') reducedMotion.addEventListener('change', syncMotionPreference);
    else reducedMotion.addListener(syncMotionPreference);
    document.addEventListener('visibilitychange', syncVisibility);

    setState('sit_idle_look');
    return { setState, syncRoute: start, get animationName() { return animationName; } };
  };

  const chatMascot = createChatMascot();
  const setChatMascotState = (state) => {
    const states = {
      idle: ['sit_idle_look'],
      awaiting: ['explore'],
      complex: ['explore'],
      completed: ['tail_wag', ['stand_to_sit', 'sit_idle_look']],
      unable: ['sit_idle_look'],
      failed: ['sit_idle_look']
    };
    const [animation, followUps = []] = states[state] || states.idle;
    chatMascot.setState(animation, followUps);
  };

  const getRoute = () => {
    const candidate = new URL(window.location.href).searchParams.get('view');
    return Object.hasOwn(routeNames, candidate) ? candidate : 'chat';
  };

  const requestJson = async (url, options) => {
    const response = await fetch(url, options);
    if (!response.ok) {
      let message = `Ошибка ${response.status}`;
      try { message = (await response.json()).detail || message; } catch { /* the server can return an empty response */ }
      throw new Error(message);
    }
    return response.status === 204 ? null : response.json();
  };

  const formatTime = (value) => new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

  const rememberVisit = (route) => {
    const visits = JSON.parse(localStorage.getItem(visitsKey) || '[]');
    visits.unshift({ route, at: new Date().toISOString() });
    localStorage.setItem(visitsKey, JSON.stringify(visits.slice(0, 100)));
    renderVisits();
  };

  const renderVisits = () => {
    const list = document.getElementById('visit-list');
    if (!list) return;
    const visits = JSON.parse(localStorage.getItem(visitsKey) || '[]');
    list.replaceChildren();
    if (!visits.length) {
      const empty = document.createElement('li');
      empty.textContent = 'Переходов пока нет.';
      list.append(empty);
      return;
    }
    visits.slice(0, 12).forEach((visit) => {
      const item = document.createElement('li');
      item.append(document.createTextNode(routeNames[visit.route] || visit.route));
      const time = document.createElement('time');
      time.textContent = formatTime(visit.at);
      item.append(time);
      list.append(item);
    });
  };

  const showRoute = async (route, shouldPush, shouldRemember) => {
    currentRoute = route;
    chatMascot.syncRoute();
    document.querySelectorAll('[data-view]').forEach((view) => { view.hidden = view.dataset.view !== route; });
    document.querySelectorAll('[data-route]').forEach((link) => {
      link.toggleAttribute('aria-current', link.dataset.route === route);
    });
    if (shouldPush) {
      const url = new URL(window.location.href);
      url.searchParams.set('view', route);
      history.pushState({ route }, '', url);
    }
    if (shouldRemember) rememberVisit(route);
    if (route === 'chat' && !(await loadChatSessions())) await loadHistory();
    if (route === 'history') await loadHistory();
    if (route === 'settings') {
      try {
        await loadPolicy();
      } catch (error) {
        document.getElementById('policy-feedback').textContent = `Не удалось прочитать настройки: ${error.message}`;
      }
      await loadBehaviorRules();
      renderVisits();
      await loadSafeConfiguration();
    }
    if (route === 'builder') await loadSimpleAppWritePolicy();
    if (route === 'projects') await loadProjects();
    if (route === 'connect') {
      await loadMcpClientStatus();
      await loadMcpConfiguration();
    }
  };

  const appendMessage = (role, text, createdAt = new Date().toISOString()) => {
    const empty = document.getElementById('chat-empty');
    const list = document.getElementById('chat-messages');
    empty.hidden = true;
    const item = document.createElement('li');
    item.className = `message is-${role}`;
    const meta = document.createElement('span');
    meta.className = 'message-meta';
    meta.textContent = `${role === 'user' ? 'Вы' : role === 'error' ? 'Ошибка' : 'small-yuki'} · ${formatTime(createdAt)}`;
    const body = document.createElement('div');
    body.className = 'message-body';
    body.textContent = text;
    item.append(meta, body);
    list.append(item);
    item.scrollIntoView({ block: 'end', behavior: 'smooth' });
    return item;
  };

  const createChatRunStatus = () => {
    setChatMascotState('awaiting');
    const list = document.getElementById('chat-messages');
    const item = document.createElement('li');
    item.className = 'message is-progress';
    const details = document.createElement('details');
    details.className = 'chat-run-status';
    details.setAttribute('aria-live', 'polite');
    const heading = document.createElement('summary');
    heading.className = 'chat-run-heading';
    const title = document.createElement('strong');
    title.textContent = 'Yuki обрабатывает запрос';
    const status = document.createElement('span');
    status.className = 'chat-run-indicator is-pending';
    status.setAttribute('aria-hidden', 'true');
    const description = document.createElement('span');
    description.className = 'chat-run-description';
    description.textContent = 'ожидание ответа локальной модели';
    heading.append(status, title, description);
    const content = document.createElement('div');
    content.className = 'chat-run-details-content';
    details.append(heading, content);
    item.append(details);
    list.append(item);
    item.scrollIntoView({ block: 'end', behavior: 'smooth' });
    return { item, details, title, status, description, content };
  };

  const hasOwnValue = (value, property) => value && Object.prototype.hasOwnProperty.call(value, property);

  // API contracts changed during the standalone app's evolution. This reader deliberately
  // accepts the documented decomposition envelope when present, while older servers still
  // render the existing role trace without a misleading locally-invented task plan.
  const getDecomposition = (response) => {
    if (!response || typeof response !== 'object') return null;
    const candidate = response.decomposition ?? response.taskDecomposition ?? response.decompositionPlan;
    if (candidate && typeof candidate === 'object') return candidate;
    const knownFields = ['scope', 'isComplex', 'complexity', 'questions', 'clarificationQuestions', 'scopeQuestions', 'roleAssignments', 'roles', 'sequential', 'isEscalated'];
    return knownFields.some((field) => hasOwnValue(response, field)) ? response : null;
  };

  const readFirst = (source, names) => {
    for (const name of names) {
      if (hasOwnValue(source, name) && source[name] !== null && source[name] !== undefined) return source[name];
    }
    return undefined;
  };

  const normalizeDecomposition = (response) => {
    const decomposition = getDecomposition(response);
    if (!decomposition) return null;
    const scope = decomposition.scope && typeof decomposition.scope === 'object' ? decomposition.scope : {};
    const complexity = readFirst(decomposition, ['isComplex', 'complex'])
      ?? readFirst(scope, ['isComplex', 'complex'])
      ?? readFirst(decomposition.complexity, ['isComplex', 'complex', 'value']);
    const questions = readFirst(decomposition, ['questions', 'scopeQuestions', 'clarificationQuestions', 'todo'])
      ?? readFirst(decomposition.analysis, ['questions', 'scopeQuestions']);
    const roles = readFirst(decomposition, ['roleAssignments', 'roles', 'assignments'])
      ?? readFirst(decomposition.execution, ['roles', 'assignments']);
    const sequential = readFirst(decomposition, ['sequential', 'sequentialExecution', 'isSequential'])
      ?? readFirst(decomposition.execution, ['sequential', 'isSequential']);
    const localCapability = readFirst(scope, ['isWithinLocalCapability', 'withinLocalCapability']);
    const capabilityUnable = readFirst(decomposition, ['cannotComplete', 'cannotSolve', 'isUnable', 'isEscalated'])
      ?? readFirst(decomposition.capability, ['cannotComplete', 'isUnable']);
    const unable = capabilityUnable === true || localCapability === false;
    const decision = readFirst(scope, ['decision']);
    const limitation = readFirst(decomposition, ['limitation', 'unableReason', 'escalationReason', 'capabilityNote'])
      ?? readFirst(scope, ['escalationReason', 'reason'])
      ?? readFirst(decomposition.capability, ['reason', 'message']);
    return {
      isComplex: typeof complexity === 'boolean' ? complexity : null,
      questions: Array.isArray(questions) ? questions : [],
      roles: Array.isArray(roles) ? roles : [],
      sequential: typeof sequential === 'boolean' ? sequential : null,
      unable: unable === true,
      decision: typeof decision === 'string' ? decision : '',
      limitation: typeof limitation === 'string' ? limitation : '',
      localCapability: typeof localCapability === 'boolean' ? localCapability : null
    };
  };

  const normalizeQuestion = (question, index) => {
    if (typeof question === 'string') return { label: question, answer: '' };
    if (!question || typeof question !== 'object') return { label: `Вопрос ${index + 1}`, answer: '' };
    return {
      label: readFirst(question, ['question', 'title', 'label', 'prompt', 'name']) || `Вопрос ${index + 1}`,
      answer: readFirst(question, ['answer', 'result', 'response', 'value', 'status']) || ''
    };
  };

  const normalizeRole = (role, index) => {
    if (typeof role === 'string') return { name: role, action: '' };
    if (!role || typeof role !== 'object') return { name: `Роль ${index + 1}`, action: '' };
    return {
      name: readFirst(role, ['role', 'name', 'title']) || `Роль ${index + 1}`,
      action: readFirst(role, ['task', 'duties', 'responsibility', 'action', 'purpose', 'assignment']) || ''
    };
  };

  const appendDecompositionStatus = (run, response) => {
    const decomposition = normalizeDecomposition(response);
    if (!decomposition) return;

    // A simple task needs no extra disclosure: its compact outcome is already present in the parent summary.
    if (decomposition.isComplex === false) return;

    const item = document.createElement('details');
    item.className = 'chat-run-decomposition';
    const heading = document.createElement('summary');
    const questionCount = decomposition.questions.length;
    const roleCount = decomposition.roles.length;
    heading.textContent = decomposition.unable || decomposition.localCapability === false
      ? 'Ограничение локальной модели'
      : `Декомпозиция · вопросов: ${questionCount}, ролей: ${roleCount}`;
    item.append(heading);
    const content = document.createElement('div');
    content.className = 'chat-run-decomposition-content';
    const note = document.createElement('p');

    if (decomposition.isComplex === true) {
      note.textContent = 'API оценил задачу как сложную. Ниже показан только возвращённый структурированный план, а не скрытые рассуждения модели.';
    } else {
      note.textContent = 'API вернул частичный структурированный план. Неуказанные пункты не считаются выполненными.';
    }
    content.append(note);

    if (decomposition.decision) {
      const decision = document.createElement('p');
      decision.className = 'muted';
      decision.textContent = decomposition.decision;
      content.append(decision);
    }

    if (decomposition.questions.length) {
      const questions = document.createElement('ol');
      questions.className = 'decomposition-list';
      decomposition.questions.forEach((source, index) => {
        const question = normalizeQuestion(source, index);
        const questionItem = document.createElement('li');
        const label = document.createElement('strong');
        label.textContent = question.label;
        questionItem.append(label);
        if (question.answer) {
          const answer = document.createElement('span');
          answer.textContent = question.answer;
          questionItem.append(answer);
        }
        questions.append(questionItem);
      });
      content.append(questions);
    } else if (decomposition.isComplex === true) {
      const unavailable = document.createElement('p');
      unavailable.className = 'muted';
      unavailable.textContent = 'Список шести вопросов не предоставлен API.';
      content.append(unavailable);
    }

    if (decomposition.roles.length) {
      const rolesTitle = document.createElement('h3');
      rolesTitle.textContent = 'Последовательные роли';
      const roles = document.createElement('ol');
      roles.className = 'decomposition-list';
      decomposition.roles.forEach((source, index) => {
        const role = normalizeRole(source, index);
        const roleItem = document.createElement('li');
        const name = document.createElement('strong');
        name.textContent = role.name;
        roleItem.append(name);
        if (role.action) {
          const action = document.createElement('span');
          action.textContent = role.action;
          roleItem.append(action);
        }
        roles.append(roleItem);
      });
      content.append(rolesTitle, roles);
    }

    const roleSequenceIsPresent = decomposition.roles.some((role) => role && typeof role === 'object' && Number.isFinite(role.sequence));
    if (decomposition.sequential !== null || roleSequenceIsPresent) {
      const execution = document.createElement('p');
      execution.className = 'muted';
      execution.textContent = decomposition.sequential === true || roleSequenceIsPresent
        ? 'Последовательное исполнение подтверждено API: следующая роль получает только результат предыдущей.'
        : 'API не подтвердил последовательное исполнение ролей.';
      content.append(execution);
    }

    if (decomposition.unable || decomposition.localCapability === false || decomposition.limitation) {
      const limitation = document.createElement('p');
      limitation.className = 'decomposition-limitation';
      limitation.textContent = decomposition.limitation || 'Модель явно сообщила, что не может надёжно решить эту задачу в своих ограничениях.';
      content.append(limitation);
    }

    item.append(content);
    run.content.append(item);
  };

  const updateChatRunStatus = (run, state, subchats = [], response = null) => {
    run.content.replaceChildren();
    if (state === 'failed') {
      setChatMascotState('failed');
      run.details.open = false;
      run.details.classList.add('is-failed');
      run.title.textContent = 'Ответ не получен';
      run.status.className = 'chat-run-indicator is-failed';
      run.description.textContent = 'локальный API не подтвердил выполнение этапов';
      return;
    }

    const decomposition = normalizeDecomposition(response);
    if (decomposition?.unable || decomposition?.localCapability === false) setChatMascotState('unable');
    else if (decomposition?.isComplex === true) setChatMascotState('complex');
    else setChatMascotState('completed');

    run.details.open = false;
    run.details.classList.remove('is-failed');
    run.title.textContent = 'Обработка завершена';
    run.status.className = 'chat-run-indicator is-complete';
    const decompositionLabel = decomposition?.isComplex === true ? 'сложная задача' : decomposition?.isComplex === false ? 'простая задача' : 'статус получен';
    run.description.textContent = `${decompositionLabel} · этапов: ${subchats?.length || 0}`;
    if (!subchats || !subchats.length) {
      appendDecompositionStatus(run, response);
      return;
    }

    const phases = document.createElement('ol');
    phases.className = 'chat-run-phase-list';
    subchats.forEach((phase) => {
      const item = document.createElement('li');
      const name = document.createElement('strong');
      name.textContent = phase.role || 'Неименованный этап';
      const purpose = document.createElement('span');
      purpose.textContent = phase.purpose || 'Назначение этапа не предоставлено API.';
      item.append(name, purpose);
      phases.append(item);
    });
    run.content.append(phases);
    appendDecompositionStatus(run, response);
  };

  const isExplicitlyTruncated = (response) => Boolean(
    response?.isTruncated || response?.truncated || response?.outputTruncated || response?.truncation || response?.outputTruncation || response?.metadata?.isTruncated || response?.metadata?.truncated
  );

  const getChatAttachments = (response) => {
    const candidates = Array.isArray(response?.attachments)
      ? response.attachments
      : Array.isArray(response?.artifacts) ? response.artifacts : [];
    return candidates.filter((attachment) => attachment
      && typeof attachment === 'object'
      && typeof attachment.token === 'string'
      && attachment.token.trim().length > 0);
  };

  const hasChatAttachments = (response) => getChatAttachments(response).length > 0;

  const getAttachmentKindLabel = (kind) => {
    const labels = { html: 'HTML', md: 'Markdown', markdown: 'Markdown', js: 'JavaScript', javascript: 'JavaScript' };
    const normalized = typeof kind === 'string' ? kind.trim().toLowerCase() : '';
    return labels[normalized] || 'Файл';
  };

  const supportsAttachmentPreview = (attachment) => ['html', 'md', 'markdown', 'js', 'javascript']
    .includes(typeof attachment?.kind === 'string' ? attachment.kind.trim().toLowerCase() : '');

  const createChatAttachmentUrl = (token, action) => `/api/chat-attachments/${encodeURIComponent(token)}/${action}`;

  const renderChatAttachmentPreview = async (details, attachment) => {
    if (details.dataset.previewState) return;
    details.dataset.previewState = 'loading';
    const container = document.createElement('div');
    container.className = 'message-attachment-preview';
    container.setAttribute('role', 'status');
    container.textContent = 'Загружаю безопасный текстовый предпросмотр…';
    details.append(container);
    try {
      const preview = await requestJson(createChatAttachmentUrl(attachment.token.trim(), 'preview'));
      const content = typeof preview?.content === 'string' ? preview.content : null;
      if (content === null) throw new Error('Сервер не предоставил текст предпросмотра.');
      container.removeAttribute('role');
      container.replaceChildren();
      if (preview.isTruncated === true) {
        const notice = document.createElement('p');
        notice.className = 'message-attachment-preview-note';
        notice.textContent = 'Показан фрагмент файла. Для полной версии используйте скачивание.';
        container.append(notice);
      }
      const pre = document.createElement('pre');
      const code = document.createElement('code');
      // Preview content is intentionally kept as text: it never executes HTML or JavaScript.
      code.textContent = content;
      pre.append(code);
      container.append(pre);
      details.dataset.previewState = 'loaded';
    } catch (error) {
      container.className = 'message-attachment-preview message-attachment-preview-error';
      container.textContent = `Не удалось открыть предпросмотр: ${error.message}`;
      details.dataset.previewState = 'failed';
    }
  };

  const appendChatAttachments = (messageItem, response) => {
    const attachments = getChatAttachments(response);
    if (!attachments.length) return;
    const section = document.createElement('section');
    section.className = 'message-attachments';
    section.setAttribute('aria-label', `Прикреплённые файлы: ${attachments.length}`);
    const heading = document.createElement('strong');
    heading.textContent = `Файлы · ${attachments.length}`;
    const list = document.createElement('ul');
    list.className = 'message-attachment-list';
    attachments.forEach((attachment) => {
      const token = attachment.token.trim();
      const name = typeof attachment.name === 'string' && attachment.name.trim() ? attachment.name.trim() : 'Файл без имени';
      const item = document.createElement('li');
      item.className = 'message-attachment';
      const header = document.createElement('div');
      header.className = 'message-attachment-header';
      const label = document.createElement('div');
      label.className = 'message-attachment-label';
      const title = document.createElement('span');
      title.className = 'message-attachment-title';
      title.textContent = name;
      const kind = document.createElement('span');
      kind.className = 'message-attachment-kind';
      kind.textContent = getAttachmentKindLabel(attachment.kind);
      label.append(title, kind);
      const actions = document.createElement('div');
      actions.className = 'message-attachment-actions';
      const download = document.createElement('a');
      download.className = 'text-link';
      download.href = createChatAttachmentUrl(token, 'download');
      download.download = name;
      download.textContent = 'Скачать';
      download.setAttribute('aria-label', `Скачать файл «${name}»`);
      actions.append(download);
      if (supportsAttachmentPreview(attachment)) {
        const details = document.createElement('details');
        details.className = 'message-attachment-details';
        const summary = document.createElement('summary');
        summary.textContent = 'Предпросмотр';
        details.append(summary);
        details.addEventListener('toggle', () => {
          if (details.open) renderChatAttachmentPreview(details, attachment);
        });
        actions.append(details);
      }
      header.append(label, actions);
      item.append(header);
      list.append(item);
    });
    section.append(heading, list);
    messageItem.append(section);
  };

  const appendResponseTruncation = (messageItem, response) => {
    if (!isExplicitlyTruncated(response)) return;
    const note = document.createElement('section');
    note.className = 'response-truncation';
    note.setAttribute('role', 'status');
    const title = document.createElement('strong');
    title.textContent = 'Ответ сокращён';
    const description = document.createElement('p');
    const truncation = response?.truncation && typeof response.truncation === 'object'
      ? response.truncation
      : response?.outputTruncation && typeof response.outputTruncation === 'object' ? response.outputTruncation : null;
    const serverMessage = typeof truncation?.message === 'string' ? truncation.message.trim() : '';
    const responseFinishReason = response?.finishReason ?? response?.metadata?.finishReason;
    const finishReason = typeof responseFinishReason === 'string' ? responseFinishReason.trim().toLowerCase() : '';
    if (serverMessage) {
      description.textContent = serverMessage;
    } else if (finishReason === 'length') {
      description.textContent = 'Генерация достигла лимита вывода. Полное продолжение этого ответа не сохранено.';
    } else if (response?.outputTruncated === true) {
      description.textContent = 'Сохранённый фрагмент ответа сокращён. Полный результат локально не хранится.';
    } else {
      description.textContent = 'Сервер вернул неполный текст. Задайте более узкий запрос, если нужен другой результат.';
    }
    if (hasChatAttachments(response)) description.append(' Прикреплённые файлы доступны отдельно, но не обязательно содержат полный ответ.');
    note.append(title, description);
    messageItem.append(note);
  };

  // Chat sessions are optional: older standalone installations continue to use the
  // history endpoint. This UI never derives a model context from browser history.
  const getChatSessionId = (session) => session?.id ?? session?.chatId ?? session?.sessionId ?? null;
  const getChatSessionTitle = (session) => session?.title ?? session?.name ?? session?.label ?? 'Новый чат';
  const getChatSessions = (response) => Array.isArray(response)
    ? response
    : Array.isArray(response?.chats) ? response.chats
      : Array.isArray(response?.items) ? response.items : [];

  const setChatSessionsFeedback = (message = '') => {
    const feedback = document.getElementById('chat-sessions-feedback');
    if (feedback) feedback.textContent = message;
  };

  const clearChatContextBudget = () => {
    document.getElementById('chat-context-budget').hidden = true;
  };

  const renderChatContextBudget = (context) => {
    const section = document.getElementById('chat-context-budget');
    const summary = document.getElementById('chat-context-budget-summary');
    const meter = section.querySelector('.context-budget-meter');
    const fill = document.getElementById('chat-context-budget-fill');
    const recommendation = document.getElementById('chat-context-budget-recommendation');
    if (!context || typeof context !== 'object') {
      section.hidden = true;
      return;
    }

    const used = Number(context.estimatedInputTokens);
    const budget = Number(context.availableInputTokens ?? context.contextWindowTokens);
    const suppliedPercent = Number(context.usagePercent);
    const percent = Number.isFinite(suppliedPercent)
      ? Math.min(100, Math.max(0, suppliedPercent))
      : Number.isFinite(used) && Number.isFinite(budget) && budget > 0 ? Math.min(100, Math.round((used / budget) * 100)) : 0;
    const format = new Intl.NumberFormat('ru-RU');
    const hasNumbers = Number.isFinite(used) && Number.isFinite(budget) && budget > 0;
    const remaining = Number(context.remainingInputTokensEstimate);

    section.hidden = false;
    summary.textContent = hasNumbers
      ? `${format.format(used)} / ${format.format(budget)} · ${percent}%`
      : 'Сервер не предоставил числовую оценку контекстного бюджета.';
    meter.setAttribute('aria-valuenow', String(percent));
    fill.style.width = `${percent}%`;
    meter.classList.toggle('is-warning', percent >= 70);
    meter.classList.toggle('is-critical', percent >= 90);

    const serverNotice = typeof context.notice === 'string' ? context.notice.trim() : '';
    const historyNotice = context.historyIsAutomaticallySentToModel === false
      ? 'История этой сессии не отправляется модели автоматически: в текущем запросе передаётся только новое сообщение.'
      : 'Это оценка, а не подтверждение состава model request.';
    let advice;
    if (context.requiresCompression === true || percent >= 90) {
      advice = serverNotice || 'Рекомендуется сократить текущий запрос: оценочный бюджет почти исчерпан. Для отдельной новой темы можно открыть новый чат.';
    } else if (percent >= 70) {
      advice = serverNotice || `Осталось оценочно ${Number.isFinite(remaining) ? format.format(remaining) : 'меньше'} токенов. Продолжайте более коротким и узким запросом.`;
    } else {
      advice = serverNotice || 'Бюджет пока достаточен для короткого запроса.';
    }
    // The full explanation lives in the compact popover, not in the chat workspace.
    recommendation.textContent = serverNotice || `${advice} ${historyNotice}`;
  };

  const renderChatSessionMessages = (chat) => {
    const list = document.getElementById('chat-messages');
    const empty = document.getElementById('chat-empty');
    const messages = Array.isArray(chat?.messages)
      ? chat.messages
      : Array.isArray(chat?.entries)
        ? chat.entries.flatMap((entry) => {
          const createdAt = entry?.createdAt ?? new Date().toISOString();
          const pair = [];
          if (typeof entry?.input === 'string') pair.push({ role: 'user', content: entry.input, createdAt });
          if (typeof entry?.output === 'string') pair.push({ role: 'assistant', content: entry.output, createdAt, outputTruncated: entry.outputTruncated, truncation: entry.outputTruncation, attachments: entry.attachments ?? entry.artifacts });
          return pair;
        })
        : [];
    list.replaceChildren();
    empty.hidden = messages.length > 0;
    messages.forEach((message) => {
      const role = message?.role === 'user' ? 'user' : 'assistant';
      const text = message?.content ?? message?.message ?? message?.text ?? '';
      const item = appendMessage(role, String(text), message?.createdAt ?? new Date().toISOString());
      if (role === 'assistant') appendChatAttachments(item, message);
      appendResponseTruncation(item, message);
    });
  };

  const renderChatSessions = () => {
    const list = document.getElementById('chat-session-list');
    list.replaceChildren();
    if (!chatSessions.length) {
      const empty = document.createElement('li');
      empty.className = 'chat-session-empty';
      empty.textContent = 'Сохранённых обычных чатов пока нет. Нажмите «Новый чат», чтобы начать отдельную сессию.';
      list.append(empty);
      return;
    }

    chatSessions.forEach((session) => {
      const id = getChatSessionId(session);
      if (!id) return;
      const item = document.createElement('li');
      item.className = 'chat-session-item';
      const select = document.createElement('button');
      select.type = 'button';
      select.className = 'chat-session-select';
      select.setAttribute('aria-pressed', String(id === selectedChatSessionId));
      select.textContent = getChatSessionTitle(session);
      select.addEventListener('click', () => selectChatSession(id));
      const remove = document.createElement('button');
      remove.type = 'button';
      remove.className = 'button button-secondary button-danger button-small';
      remove.textContent = '×';
      remove.setAttribute('aria-label', `Удалить чат «${getChatSessionTitle(session)}»`);
      remove.addEventListener('click', () => requestDeleteChatSession(id));
      item.append(select, remove);
      list.append(item);
    });
  };

  const loadChatContextBudget = async (chatId, pendingMessage = '') => {
    if (!chatId) return clearChatContextBudget();
    const requestSequence = ++chatContextRequestSequence;
    const suffix = pendingMessage ? `?message=${encodeURIComponent(pendingMessage)}` : '';
    try {
      const context = await requestJson(`/api/chats/${encodeURIComponent(chatId)}/context${suffix}`);
      if (requestSequence === chatContextRequestSequence && chatId === selectedChatSessionId) renderChatContextBudget(context);
    } catch {
      if (requestSequence === chatContextRequestSequence) clearChatContextBudget();
    }
  };

  const scheduleChatContextPreview = () => {
    window.clearTimeout(chatContextPreviewTimer);
    if (chatSessionsAvailable !== true || !selectedChatSessionId) return;
    const message = document.getElementById('chat-input').value.trim();
    if (!message) return loadChatContextBudget(selectedChatSessionId);
    chatContextPreviewTimer = window.setTimeout(() => {
      loadChatContextBudget(selectedChatSessionId, message);
    }, 350);
  };

  const selectChatSession = async (chatId, options = {}) => {
    if (!chatId || chatSessionsAvailable !== true) return;
    selectedChatSessionId = chatId;
    renderChatSessions();
    setChatSessionsFeedback('Открываю чат…');
    try {
      const chat = await requestJson(`/api/chats/${encodeURIComponent(chatId)}`);
      renderChatSessionMessages(chat);
      await loadChatContextBudget(chatId);
      setChatSessionsFeedback('');
    } catch (error) {
      if (!options.silent) setChatSessionsFeedback(`Не удалось открыть чат: ${error.message}`);
    }
  };

  const loadChatSessions = async () => {
    const container = document.getElementById('chat-sessions');
    try {
      const response = await requestJson('/api/chats');
      chatSessionsAvailable = true;
      chatSessions = getChatSessions(response).filter((session) => getChatSessionId(session));
      container.hidden = false;
      const responseSelected = getChatSessionId(response?.selectedChat ?? response?.activeChat);
      const nextSelected = chatSessions.some((session) => getChatSessionId(session) === selectedChatSessionId)
        ? selectedChatSessionId
        : responseSelected ?? getChatSessionId(chatSessions[0]);
      renderChatSessions();
      if (nextSelected && nextSelected !== selectedChatSessionId) await selectChatSession(nextSelected, { silent: true });
      else if (!nextSelected) {
        clearChatContextBudget();
        renderChatSessionMessages({ messages: [] });
      }
      return true;
    } catch {
      chatSessionsAvailable = false;
      container.hidden = true;
      clearChatContextBudget();
      return false;
    }
  };

  const createChatSession = async () => {
    if (chatSessionsAvailable !== true) return;
    const button = document.getElementById('new-chat-session');
    button.disabled = true;
    setChatSessionsFeedback('Создаю новый чат…');
    try {
      const created = await requestJson('/api/chats', { method: 'POST', headers: { 'content-type': 'application/json' }, body: '{}' });
      const chat = created?.chat ?? created;
      const id = getChatSessionId(chat);
      if (!id) throw new Error('API не вернул идентификатор нового чата.');
      selectedChatSessionId = id;
      await loadChatSessions();
      await selectChatSession(id, { silent: true });
      document.getElementById('chat-input').focus();
      setChatSessionsFeedback('Создан новый обычный чат.');
    } catch (error) {
      setChatSessionsFeedback(`Не удалось создать чат: ${error.message}`);
    } finally {
      button.disabled = false;
    }
  };

  const requestDeleteChatSession = (chatId) => {
    const dialog = document.getElementById('delete-chat-session-dialog');
    chatSessionPendingDeletionId = chatId;
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else setChatSessionsFeedback('Удаление этой версии браузера не поддерживает безопасное подтверждение.');
  };

  const deleteChatSession = async () => {
    const chatId = chatSessionPendingDeletionId;
    if (!chatId) return;
    const button = document.getElementById('confirm-delete-chat-session');
    button.disabled = true;
    try {
      await requestJson(`/api/chats/${encodeURIComponent(chatId)}`, { method: 'DELETE' });
      if (selectedChatSessionId === chatId) selectedChatSessionId = null;
      chatSessionPendingDeletionId = null;
      document.getElementById('delete-chat-session-dialog').close();
      await loadChatSessions();
      setChatSessionsFeedback('Чат удалён.');
    } catch (error) {
      setChatSessionsFeedback(`Не удалось удалить чат: ${error.message}`);
    } finally {
      button.disabled = false;
    }
  };

  const renderChat = (entries) => {
    const list = document.getElementById('chat-messages');
    list.replaceChildren();
    const chatEntries = entries.filter((entry) => entry.operation === 'chat' || entry.operation === 'orchestrated-task').reverse();
    document.getElementById('chat-empty').hidden = chatEntries.length > 0;
    chatEntries.forEach((entry) => {
      appendMessage('user', entry.input, entry.createdAt);
      const assistant = appendMessage('assistant', entry.output, entry.createdAt);
      appendChatAttachments(assistant, entry);
      appendResponseTruncation(assistant, { outputTruncated: entry.outputTruncated, truncation: entry.outputTruncation, attachments: entry.attachments ?? entry.artifacts });
    });
  };

  const renderFullHistory = (entries) => {
    const list = document.getElementById('history-list');
    list.replaceChildren();
    if (!entries.length) {
      const empty = document.createElement('li');
      empty.className = 'history-entry';
      empty.textContent = 'История пока пуста.';
      list.append(empty);
      return;
    }
    entries.forEach((entry) => {
      const item = document.createElement('li');
      item.className = 'history-entry';
      const details = document.createElement('details');
      const summary = document.createElement('summary');
      summary.textContent = entry.operation === 'chat' ? `Чат: ${entry.input.slice(0, 90)}` : `${entry.operation}: ${entry.input.slice(0, 90)}`;
      const output = document.createElement('p');
      output.textContent = entry.output;
      const time = document.createElement('time');
      time.textContent = formatTime(entry.createdAt);
      details.append(summary, output, time);
      if (entry.outputTruncated) {
        const note = document.createElement('p');
        note.className = 'response-truncation';
        note.textContent = `Сохранённый результат сокращён: исходная длина ${entry.outputCharacters || 'неизвестна'} символов.`;
        details.append(note);
      }
      item.append(details);
      list.append(item);
    });
  };

  const loadHistory = async () => {
    try {
      const entries = await requestJson('/api/history');
      renderChat(entries);
      renderFullHistory(entries);
    } catch (error) {
      appendMessage('error', `Не удалось прочитать историю: ${error.message}`);
    }
  };

  const loadPolicy = async () => {
    const policy = await requestJson('/api/policy');
    policyIds.forEach((id) => { document.getElementById(id).checked = Boolean(policy[id]); });
    updateFileWriteWarning();
  };

  const setBehaviorRulesFeedback = (message, isError = false) => {
    const feedback = document.getElementById('behavior-rules-feedback');
    feedback.textContent = message;
    feedback.classList.toggle('form-feedback-error', isError);
  };

  const createBehaviorRuleEditor = (value = '') => {
    const editor = document.createElement('div');
    editor.className = 'behavior-rule-editor';
    const inputId = `behavior-rule-${++behaviorRuleEditorSequence}`;
    const label = document.createElement('label');
    label.className = 'sr-only';
    label.htmlFor = inputId;
    label.textContent = 'Правило поведения';
    const input = document.createElement('input');
    input.id = inputId;
    input.type = 'text';
    input.maxLength = behaviorRulesConfiguration.limits.maxRuleLength;
    input.autocomplete = 'off';
    input.dataset.behaviorRule = '';
    input.value = typeof value === 'string' ? value : '';
    input.placeholder = 'Например: Если не уверен в факте, явно укажи ограничение.';
    input.setAttribute('aria-describedby', 'behavior-rules-help');
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'button button-danger button-small';
    remove.textContent = 'Удалить';
    remove.setAttribute('aria-label', 'Удалить правило');
    remove.addEventListener('click', () => {
      editor.remove();
      renderBehaviorRulesEmptyState();
      setBehaviorRulesFeedback('Изменение не сохранено. Нажмите «Сохранить правила».');
    });
    editor.append(label, input, remove);
    return editor;
  };

  const renderBehaviorRulesEmptyState = () => {
    const list = document.getElementById('behavior-rules-list');
    if (list.querySelector('[data-behavior-rule]')) return;
    list.replaceChildren();
    const empty = document.createElement('p');
    empty.className = 'behavior-rules-empty muted';
    empty.textContent = 'Дополнительных глобальных правил нет. Базовые правила безопасности остаются активными.';
    list.append(empty);
  };

  const addBehaviorRule = (value = '', shouldFocus = true) => {
    const list = document.getElementById('behavior-rules-list');
    const existing = list.querySelectorAll('[data-behavior-rule]').length;
    if (existing >= behaviorRulesConfiguration.limits.maxRules) {
      setBehaviorRulesFeedback(`Можно добавить не более ${behaviorRulesConfiguration.limits.maxRules} правил.`, true);
      return null;
    }
    list.querySelector('.behavior-rules-empty')?.remove();
    const editor = createBehaviorRuleEditor(value);
    list.append(editor);
    const input = editor.querySelector('[data-behavior-rule]');
    if (shouldFocus) input.focus();
    return input;
  };

  const renderBehaviorRules = (rules) => {
    const list = document.getElementById('behavior-rules-list');
    list.replaceChildren();
    (Array.isArray(rules) ? rules : []).forEach((rule) => addBehaviorRule(rule, false));
    renderBehaviorRulesEmptyState();
  };

  const updateBehaviorRulesHelp = () => {
    const { maxRules, maxRuleLength, maxCompiledRuleCharacters } = behaviorRulesConfiguration.limits;
    document.getElementById('behavior-rules-help').textContent = `Пишите коротко и проверяемо. До ${maxRules} правил, до ${maxRuleLength} символов каждое и до ${maxCompiledRuleCharacters} символов всего; повторяющиеся и пустые строки не сохраняются.`;
  };

  const getBehaviorRules = () => {
    const rules = [...document.querySelectorAll('[data-behavior-rule]')]
      .map((input) => input.value.trim())
      .filter(Boolean);
    const uniqueRules = new Set(rules.map((rule) => rule.toLocaleLowerCase()));
    if (uniqueRules.size !== rules.length) throw new Error('Повторяющиеся правила не сохраняются. Оставьте одно из них.');
    return rules;
  };

  const loadBehaviorRules = async () => {
    try {
      const configuration = await requestJson('/api/behavior-rules');
      behaviorRulesConfiguration = {
        revision: typeof configuration?.revision === 'string' ? configuration.revision : null,
        limits: { ...behaviorRulesConfiguration.limits, ...(configuration?.limits || {}) }
      };
      updateBehaviorRulesHelp();
      renderBehaviorRules(configuration?.rules);
      setBehaviorRulesFeedback('');
    } catch (error) {
      renderBehaviorRules([]);
      setBehaviorRulesFeedback(`Не удалось прочитать правила: ${error.message}`, true);
    }
  };

  const readOptionalJson = async (url) => {
    try {
      return { available: true, value: await requestJson(url) };
    } catch {
      return { available: false, value: null };
    }
  };

  const addSafeConfigurationRow = (list, label, value, unavailable = false) => {
    const row = document.createElement('div');
    const term = document.createElement('dt');
    term.textContent = label;
    const detail = document.createElement('dd');
    detail.textContent = value;
    if (unavailable) detail.classList.add('safe-config-unavailable');
    row.append(term, detail);
    list.append(row);
  };

  const formatSafeServerConfiguration = (configuration) => {
    const servers = Array.isArray(configuration?.servers) ? configuration.servers : [];
    if (!servers.length) return 'Разрешённых MCP-серверов нет.';
    return servers.map((server) => {
      const tools = Array.isArray(server.allowedTools) && server.allowedTools.length
        ? `tools: ${server.allowedTools.join(', ')}`
        : 'tools не указаны';
      const profile = server.runtimeProfile === 'bcs-runtime'
        ? 'минимальный BCS runtime-профиль'
        : server.runtimeProfile ? 'настроен runtime-профиль' : 'без runtime-профиля';
      return `${server.id || 'сервер без ID'} — ${tools}; ${profile}.`;
    }).join('\n');
  };

  const loadSafeConfiguration = async () => {
    const feedback = document.getElementById('safe-config-feedback');
    const list = document.getElementById('safe-config-list');
    feedback.textContent = 'Читаю доступную локальную сводку…';
    list.replaceChildren();
    const [health, status, configuration] = await Promise.all([
      readOptionalJson('/api/health'),
      readOptionalJson('/api/mcp-client/status'),
      readOptionalJson('/api/mcp-client/configuration')
    ]);

    addSafeConfigurationRow(
      list,
      'Runtime',
      health.available
        ? health.value.llamaServerReachable ? 'llama-server доступен на loopback.' : 'llama-server сейчас недоступен.'
        : 'Endpoint /api/health недоступен.',
      !health.available
    );
    addSafeConfigurationRow(
      list,
      'Очередь модели',
      health.available && health.value.modelQueue
        ? `ожидают ${health.value.modelQueue.waiting ?? 0}; активно ${health.value.modelQueue.active ?? 0}/${health.value.modelQueue.limit ?? '—'}.`
        : 'Состояние очереди недоступно.',
      !health.available
    );
    addSafeConfigurationRow(
      list,
      'Исходящий MCP',
      status.available
        ? status.value.enabled ? 'Разрешён глобальной политикой.' : 'Выключен глобальной политикой.'
        : 'Endpoint /api/mcp-client/status недоступен.',
      !status.available
    );
    addSafeConfigurationRow(
      list,
      'Разрешённые MCP-серверы',
      configuration.available
        ? formatSafeServerConfiguration(configuration.value)
        : 'Endpoint /api/mcp-client/configuration недоступен.',
      !configuration.available
    );

    const unavailable = [health, status, configuration].filter((result) => !result.available).length;
    feedback.textContent = unavailable
      ? `Часть сводки недоступна: ${unavailable} из 3 локальных endpoint не ответили. Остальные данные показаны.`
      : 'Сводка обновлена. Показаны только безопасные поля конфигурации.';
  };

  const updateFileWriteWarning = () => {
    const enabled = document.getElementById('fileWriteEnabled').checked;
    const warning = document.getElementById('file-write-warning');
    warning.classList.toggle('is-enabled', enabled);
    warning.textContent = enabled
      ? 'Запись включена. Перед каждым созданием или изменением Yuki должен получить явное задание; запись ограничена рабочим каталогом.'
      : 'Запись выключена. Yuki может подготовить план и содержимое, но не создаст и не изменит файлы.';
  };

  const setSimpleAppFeedback = (message, isError = false) => {
    const feedback = document.getElementById('simple-app-feedback');
    feedback.textContent = message;
    feedback.classList.toggle('form-feedback-error', isError);
  };

  const loadSimpleAppWritePolicy = async () => {
    const warning = document.getElementById('simple-app-policy-warning');
    const proposeButton = document.getElementById('propose-simple-app');
    try {
      const policy = await requestJson('/api/policy');
      const enabled = Boolean(policy.fileWriteEnabled);
      warning.classList.toggle('is-enabled', enabled);
      warning.textContent = enabled
        ? 'Создание файлов включено. Сначала сформируйте план, затем проверьте список и подтвердите одноразовое применение.'
        : 'Создание файлов выключено политикой. План можно подготовить, но для применения включите «Создание файлов приложений» в настройках.';
      proposeButton.disabled = false;
    } catch (error) {
      warning.classList.remove('is-enabled');
      warning.textContent = `Политику записи не удалось прочитать: ${error.message}`;
      proposeButton.disabled = true;
    }
  };

  const getSimpleAppFiles = (proposal) => Array.isArray(proposal.files) ? proposal.files : Array.isArray(proposal.plannedFiles) ? proposal.plannedFiles : [];

  const renderSimpleAppProposal = (proposal) => {
    currentSimpleAppProposal = proposal;
    const panel = document.getElementById('simple-app-proposal');
    const status = document.getElementById('simple-app-proposal-status');
    const summary = document.getElementById('simple-app-summary');
    const warnings = document.getElementById('simple-app-warnings');
    const files = document.getElementById('simple-app-files');
    const checkbox = document.getElementById('simple-app-approved');
    panel.hidden = false;
    status.className = 'status-badge status-badge-neutral';
    status.textContent = 'Ожидает подтверждения';
    summary.textContent = proposal.summary || proposal.description || 'Yuki подготовил план файлов. Проверьте его до записи.';
    warnings.replaceChildren();
    (Array.isArray(proposal.warnings) ? proposal.warnings : []).forEach((warning) => {
      const item = document.createElement('li');
      item.textContent = typeof warning === 'string' ? warning : (warning.message || JSON.stringify(warning));
      warnings.append(item);
    });
    files.replaceChildren();
    const plannedFiles = getSimpleAppFiles(proposal);
    if (!plannedFiles.length) {
      const item = document.createElement('li');
      item.textContent = 'Backend не вернул список файлов. Применение плана заблокировано.';
      files.append(item);
      currentSimpleAppProposal = null;
    } else {
      plannedFiles.forEach((file) => {
        const item = document.createElement('li');
        const content = document.createElement('div');
        const path = document.createElement('code');
        path.textContent = typeof file === 'string' ? file : (file.path || file.relativePath || 'Файл без пути');
        const purpose = document.createElement('small');
        if (typeof file !== 'string') purpose.textContent = file.purpose || file.description || file.operation || 'Будет создан внутри рабочего каталога.';
        content.append(path, purpose);
        item.append(content);
        files.append(item);
      });
    }
    checkbox.checked = false;
    document.getElementById('apply-simple-app').disabled = true;
    panel.scrollIntoView({ block: 'start', behavior: 'smooth' });
  };

  const showSimpleAppApplyResult = (result) => {
    const status = document.getElementById('simple-app-proposal-status');
    const feedback = document.getElementById('simple-app-apply-feedback');
    status.className = 'status-badge status-badge-enabled';
    status.textContent = 'Применено';
    feedback.classList.remove('form-feedback-error');
    const createdFiles = result.createdFiles || result.files || result.manifest?.files || [];
    const createdCount = result.manifest?.createdCount;
    const suffix = Number.isInteger(createdCount) ? ` Создано файлов: ${createdCount}.` : createdFiles.length ? ` Создано файлов: ${createdFiles.length}.` : '';
    feedback.textContent = `${result.message || 'План применён в рабочем каталоге.'}${suffix}`;
    const projectResult = document.getElementById('simple-app-project-result');
    projectResult.hidden = !result.project;
    projectResult.replaceChildren();
    if (result.project) {
      const text = document.createTextNode('Проект зарегистрирован. ');
      const link = document.createElement('a');
      link.href = '?view=projects';
      link.dataset.route = 'projects';
      link.className = 'text-link';
      link.textContent = 'Открыть проект и чат →';
      link.addEventListener('click', (event) => { event.preventDefault(); showRoute('projects', true, true); });
      projectResult.append(text, link);
    }
    document.getElementById('simple-app-approved').checked = false;
    document.getElementById('apply-simple-app').disabled = true;
    currentSimpleAppProposal = null;
  };

  const renderProjectMessages = (messages) => {
    const list = document.getElementById('project-chat-messages');
    list.replaceChildren();
    (Array.isArray(messages) ? messages : []).forEach((message) => {
      const item = document.createElement('li');
      item.className = `message is-${message.role === 'user' ? 'user' : 'assistant'}`;
      const meta = document.createElement('span');
      meta.className = 'message-meta';
      meta.textContent = `${message.role === 'user' ? 'Вы' : 'small-yuki'} · ${formatTime(message.createdAt)}`;
      const body = document.createElement('div');
      body.className = 'message-body';
      body.textContent = message.content;
      item.append(meta, body);
      if (message.wasTruncated) appendResponseTruncation(item, { outputTruncated: true });
      list.append(item);
    });
  };

  const showProject = (project) => {
    currentProject = project;
    const detail = document.getElementById('project-detail');
    detail.hidden = false;
    document.getElementById('project-title').textContent = project.name || 'Проект';
    document.getElementById('project-summary').textContent = project.summary || 'Локальное статическое приложение.';
    document.getElementById('project-path').textContent = `Папка: ${project.relativeRoot || '—'} · тип: ${project.appType || '—'}`;
    const preview = document.getElementById('project-preview-link');
    preview.href = project.previewUrl || '#';
    preview.hidden = !project.previewUrl;
    renderProjectMessages(project.messages);
    detail.scrollIntoView({ block: 'start', behavior: 'smooth' });
  };

  const renderProjects = (projects) => {
    const list = document.getElementById('project-list');
    list.replaceChildren();
    if (!projects.length) {
      const empty = document.createElement('li');
      empty.className = 'project-card muted';
      empty.textContent = 'Применённых проектов пока нет. Создайте план на странице «Приложения» и подтвердите запись.';
      list.append(empty);
      return;
    }
    projects.forEach((project) => {
      const item = document.createElement('li');
      item.className = 'project-card';
      const title = document.createElement('strong');
      title.textContent = project.name || 'Проект без имени';
      const description = document.createElement('span');
      description.textContent = `${project.appType || 'static'} · ${project.relativeRoot || 'workspace'} · ${formatTime(project.updatedAt)}`;
      const open = document.createElement('button');
      open.type = 'button';
      open.className = 'button button-secondary';
      open.textContent = 'Открыть чат';
      open.addEventListener('click', async () => {
        try { showProject(await requestJson(`/api/projects/${encodeURIComponent(project.id)}`)); }
        catch (error) { list.setAttribute('aria-label', `Не удалось открыть проект: ${error.message}`); }
      });
      item.append(title, description, open);
      list.append(item);
    });
  };

  const loadProjects = async () => {
    const list = document.getElementById('project-list');
    try {
      const projects = await requestJson('/api/projects');
      renderProjects(Array.isArray(projects) ? projects : []);
    } catch (error) {
      list.replaceChildren();
      const item = document.createElement('li');
      item.className = 'project-card form-feedback-error';
      item.textContent = `Не удалось загрузить проекты: ${error.message}`;
      list.append(item);
    }
  };

  const renderDesignPhases = (phases) => {
    const list = document.getElementById('simple-app-design-phases');
    list.replaceChildren();
    (Array.isArray(phases) ? phases : []).forEach((phase) => {
      const item = document.createElement('li');
      item.className = 'phase-trace-step is-complete';
      const name = document.createElement('strong');
      name.textContent = phase.name || 'Этап подготовки';
      const summary = document.createElement('span');
      summary.textContent = phase.output || phase.purpose || 'Короткий результат не предоставлен.';
      item.append(name, summary);
      if (phase.wasTruncated) appendResponseTruncation(item, { isTruncated: true });
      list.append(item);
    });
  };

  const setMcpConfigurationFeedback = (message, isError = false) => {
    const feedback = document.getElementById('mcp-configuration-feedback');
    feedback.textContent = message;
    feedback.classList.toggle('form-feedback-error', isError);
  };

  const splitExactLines = (value) => value.split('\n').map((line) => line.trim()).filter(Boolean);

  const createMcpTextField = (editorId, field, label, hint, value, required = false, placeholder = '') => {
    const wrapper = document.createElement('label');
    wrapper.className = 'mcp-field';
    const title = document.createElement('span');
    title.className = 'mcp-field-title';
    title.textContent = label;
    const input = document.createElement(field === 'arguments' || field === 'allowedTools' ? 'textarea' : 'input');
    input.id = `${editorId}-${field}`;
    input.dataset.field = field;
    input.value = value || '';
    input.required = required;
    input.placeholder = placeholder;
    if (input instanceof HTMLTextAreaElement) input.rows = field === 'allowedTools' ? 4 : 2;
    else input.type = 'text';
    const description = document.createElement('small');
    description.textContent = hint;
    wrapper.append(title, input, description);
    return wrapper;
  };

  const addMcpServerEditor = (server = {}) => {
    const list = document.getElementById('mcp-configuration-list');
    list.querySelector('.mcp-configuration-empty')?.remove();
    const editorId = `mcp-server-${++mcpEditorSequence}`;
    const card = document.createElement('fieldset');
    card.className = 'mcp-server-editor';
    card.dataset.editorId = editorId;
    const runtimeProfile = server.runtimeProfile || (server.id === 'bcs-mcp-gateway' ? 'bcs-runtime' : '');
    if (runtimeProfile) card.dataset.runtimeProfile = runtimeProfile;
    const heading = document.createElement('h3');
    heading.textContent = 'Локальный MCP-сервер';
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'button button-danger button-small';
    remove.textContent = 'Удалить';
    remove.addEventListener('click', () => {
      card.remove();
      setMcpConfigurationFeedback('Изменение не сохранено. Нажмите «Сохранить MCP-конфигурацию».');
    });
    const header = document.createElement('div');
    header.className = 'mcp-editor-header';
    header.append(heading, remove);
    card.append(header);
    card.append(
      createMcpTextField(editorId, 'id', 'ID сервера', 'Только строчные латинские буквы, цифры и дефис.', server.id, true, 'project-memory'),
      createMcpTextField(editorId, 'command', 'Абсолютный путь к command', 'Например: /opt/local/bin/trusted-mcp. Shell-команды, URL и относительные пути отклоняются.', server.command, true, '/absolute/path/to/trusted-mcp'),
      createMcpTextField(editorId, 'arguments', 'Аргументы', 'По одному точному аргументу на строку. Пробелы внутри строки сохраняются.', Array.isArray(server.arguments) ? server.arguments.join('\n') : '', false, '--stdio'),
      createMcpTextField(editorId, 'workingDirectory', 'Рабочий каталог', 'Необязательно. Если указан, должен быть абсолютным и разрешённым каталогом проекта.', server.workingDirectory, false, '/absolute/path/to/workspace'),
      createMcpTextField(editorId, 'allowedTools', 'Разрешённые tools', 'По одному точному имени на строку. Нужен непустой allowlist; wildcard не поддерживается.', Array.isArray(server.allowedTools) ? server.allowedTools.join('\n') : '', true, 'search_memory')
    );
    if (runtimeProfile === 'bcs-runtime') {
      const profile = document.createElement('p');
      profile.className = 'mcp-runtime-profile';
      profile.textContent = 'Профиль BCS runtime: дочернему процессу передаются только HOME, USER и PATH. Proxy, токены, ключи и остальные переменные окружения не передаются.';
      card.append(profile);
    }
    list.append(card);
    return card;
  };

  const renderMcpConfiguration = (configuration) => {
    const list = document.getElementById('mcp-configuration-list');
    list.replaceChildren();
    const servers = Array.isArray(configuration && configuration.servers) ? configuration.servers : [];
    servers.forEach((server) => addMcpServerEditor(server));
    if (!servers.length) {
      const empty = document.createElement('p');
      empty.className = 'mcp-configuration-empty muted';
      empty.textContent = 'Серверов пока нет. Добавьте доверенный локальный stdio MCP-процесс или начните с BCS Gateway preset.';
      list.append(empty);
    }
  };

  const getMcpConfiguration = () => {
    const editors = [...document.querySelectorAll('.mcp-server-editor')];
    const ids = new Set();
    const servers = editors.map((editor, index) => {
      const read = (field) => editor.querySelector(`[data-field="${field}"]`).value.trim();
      const id = read('id');
      const command = read('command');
      const workingDirectory = read('workingDirectory');
      const argumentsList = splitExactLines(editor.querySelector('[data-field="arguments"]').value);
      const allowedTools = splitExactLines(editor.querySelector('[data-field="allowedTools"]').value);
      const prefix = `Сервер ${index + 1}`;
      if (!/^[a-z0-9][a-z0-9-]{0,63}$/.test(id)) throw new Error(`${prefix}: ID использует только строчные латинские буквы, цифры и дефис.`);
      if (ids.has(id)) throw new Error(`${prefix}: ID «${id}» повторяется.`);
      ids.add(id);
      if (!command.startsWith('/')) throw new Error(`${prefix}: укажите абсолютный путь к command.`);
      if (workingDirectory && !workingDirectory.startsWith('/')) throw new Error(`${prefix}: рабочий каталог должен быть абсолютным путём.`);
      if (!allowedTools.length) throw new Error(`${prefix}: добавьте хотя бы один точный tool в allowlist.`);
      if (new Set(allowedTools).size !== allowedTools.length) throw new Error(`${prefix}: имена tools не должны повторяться.`);
      if (allowedTools.some((tool) => tool.includes('*'))) throw new Error(`${prefix}: wildcard в именах tools не поддерживается.`);
      const server = { id, command, arguments: argumentsList, workingDirectory: workingDirectory || null, allowedTools };
      const runtimeProfile = editor.dataset.runtimeProfile || (id === 'bcs-mcp-gateway' ? 'bcs-runtime' : '');
      if (runtimeProfile) server.runtimeProfile = runtimeProfile;
      return server;
    });
    return { servers };
  };

  const loadMcpConfiguration = async () => {
    try {
      const configuration = await requestJson('/api/mcp-client/configuration');
      renderMcpConfiguration(configuration);
      setMcpConfigurationFeedback('');
    } catch (error) {
      renderMcpConfiguration({ servers: [] });
      setMcpConfigurationFeedback(`Не удалось прочитать конфигурацию: ${error.message}`, true);
    }
  };

  const loadMcpClientStatus = async () => {
    const badge = document.getElementById('mcp-client-status');
    const description = document.getElementById('mcp-client-description');
    const list = document.getElementById('mcp-server-list');
    try {
      const status = await requestJson('/api/mcp-client/status');
      const servers = status.configuredServerIds || [];
      badge.classList.toggle('status-badge-enabled', status.enabled);
      badge.classList.toggle('status-badge-neutral', !status.enabled);
      badge.textContent = status.enabled ? 'Разрешено политикой' : 'Выключено политикой';
      description.textContent = servers.length
        ? `В конфигурации: ${servers.length}. Для вызова всё равно нужен точный whitelist tool и явный запрос контроллера.`
        : 'Подключения не настроены. Модель не получает доступ к чужим MCP-серверам и не вызывает инструменты автоматически.';
      list.replaceChildren();
      servers.forEach((serverId) => {
        const item = document.createElement('li');
        item.textContent = serverId;
        list.append(item);
      });
      if (!servers.length) {
        const item = document.createElement('li');
        item.textContent = 'Разрешённых серверов нет.';
        list.append(item);
      }
    } catch (error) {
      badge.classList.remove('status-badge-enabled');
      badge.classList.add('status-badge-neutral');
      badge.textContent = 'Конфигурация недоступна';
      description.textContent = `Статус MCP-клиента не прочитан: ${error.message}`;
      list.replaceChildren();
    }
  };

  const setBcsDiagnosticsHelp = (message) => {
    document.getElementById('bcs-diagnostics-help').textContent = message;
  };

  const renderBcsResult = (result, fallbackServer = 'bcs-mcp-gateway') => {
    const panel = document.getElementById('bcs-query-result');
    const truncation = document.getElementById('bcs-result-truncation');
    const isError = Boolean(result.isError);
    panel.hidden = false;
    panel.classList.toggle('bcs-query-result-error', isError);
    panel.querySelector('h3').textContent = isError ? 'Ошибка MCP-вызова' : 'Результат MCP-вызова';
    document.getElementById('bcs-result-server').textContent = result.serverId || result.server || fallbackServer;
    document.getElementById('bcs-result-tool').textContent = result.toolName || result.tool || 'не указан backend';
    document.getElementById('bcs-result-provenance').textContent = result.provenance || result.source || 'Локальный MCP-вызов через Small Yuki';
    const output = result.output ?? result.result ?? result.message ?? result;
    document.getElementById('bcs-result-output').textContent = typeof output === 'string' ? output : JSON.stringify(output, null, 2);
    const isTruncated = isExplicitlyTruncated(result);
    truncation.hidden = !isTruncated;
    truncation.textContent = isTruncated
      ? 'Внешний MCP-ответ был сокращён локальным gateway по лимиту размера. Это preview, а не полный исходный ответ.'
      : '';
    return isError;
  };

  const runBcsDiagnostics = async () => {
    const button = document.getElementById('run-bcs-diagnostics');
    button.disabled = true;
    button.textContent = 'Проверяю…';
    try {
      const result = await requestJson('/api/mcp-client/bcs/diagnostics');
      renderBcsResult({ ...result, toolName: result.toolName || 'diagnostics', provenance: result.provenance || 'Явная локальная диагностика BCS' });
      setBcsDiagnosticsHelp('Диагностика завершена. Результат показан ниже с источником и именем tool.');
    } catch (error) {
      document.getElementById('bcs-query-result').hidden = true;
      setBcsDiagnosticsHelp(`Диагностика BCS завершилась ошибкой: ${error.message}`);
    } finally {
      button.disabled = false;
      button.textContent = 'Проверить BCS';
    }
  };

  const updateHealth = async () => {
    const state = document.getElementById('runtime-state');
    try {
      const health = await requestJson('/api/health');
      const queue = health.modelQueue;
      state.classList.toggle('is-ready', health.llamaServerReachable);
      state.classList.toggle('is-offline', !health.llamaServerReachable);
      state.textContent = `${health.llamaServerReachable ? 'Модель готова' : 'llama-server не запущен'} · очередь ${queue.waiting}, активно ${queue.active}/${queue.limit}`;
    } catch {
      state.classList.add('is-offline');
      state.textContent = 'Статус runtime недоступен';
    }
  };

  document.querySelectorAll('[data-route]').forEach((link) => link.addEventListener('click', (event) => {
    event.preventDefault();
    showRoute(link.dataset.route, true, true);
  }));

  // Browser history restores a previous route; it is not a new user visit. Keeping
  // these distinct avoids polluting the persistent visit log during Back/Forward.
  window.addEventListener('popstate', () => showRoute(getRoute(), false, false));

  document.getElementById('chat-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const input = document.getElementById('chat-input');
    const button = document.getElementById('send-message');
    const message = input.value.trim();
    if (!message) return;
    appendMessage('user', message);
    const run = createChatRunStatus();
    input.value = '';
    input.focus();
    button.disabled = true;
    button.textContent = 'Думаю…';
    try {
      const chatId = chatSessionsAvailable === true ? selectedChatSessionId : null;
      const response = await requestJson('/api/chat', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(chatId ? { message, chatId } : { message })
      });
      const assistantMessage = appendMessage('assistant', response.message);
      appendChatAttachments(assistantMessage, response);
      appendResponseTruncation(assistantMessage, response);
      updateChatRunStatus(run, 'completed', response.subchats, response);
      if (response.context) renderChatContextBudget(response.context);
      const responseChatId = response.chatId ?? response.sessionId;
      if (chatSessionsAvailable === true && responseChatId) {
        selectedChatSessionId = responseChatId;
        await loadChatSessions();
      }
    } catch (error) {
      updateChatRunStatus(run, 'failed');
      appendMessage('error', error.message);
    } finally {
      button.disabled = false;
      button.textContent = 'Отправить';
      updateHealth();
    }
  });

  document.getElementById('chat-input').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && (event.metaKey || event.ctrlKey)) document.getElementById('chat-form').requestSubmit();
  });
  document.getElementById('refresh-chat').addEventListener('click', async () => {
    if (!(await loadChatSessions())) await loadHistory();
  });
  document.getElementById('chat-input').addEventListener('input', scheduleChatContextPreview);
  document.getElementById('new-chat-session').addEventListener('click', createChatSession);
  document.getElementById('delete-chat-session-form').addEventListener('submit', async (event) => {
    if (event.submitter?.value !== 'delete') {
      chatSessionPendingDeletionId = null;
      return;
    }
    event.preventDefault();
    await deleteChatSession();
  });
  document.getElementById('refresh-history').addEventListener('click', loadHistory);
  document.getElementById('refresh-projects').addEventListener('click', loadProjects);
  document.getElementById('project-chat-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    if (!currentProject) return;
    const input = document.getElementById('project-chat-input');
    const button = document.getElementById('send-project-message');
    const message = input.value.trim();
    if (!message) return;
    button.disabled = true;
    button.textContent = 'Готовлю план…';
    try {
      const response = await requestJson(`/api/projects/${encodeURIComponent(currentProject.id)}/chat`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ message })
      });
      currentProject.messages = [...(currentProject.messages || []),
        { role: 'user', content: message, createdAt: new Date().toISOString(), wasTruncated: false },
        { role: 'assistant', content: response.message, createdAt: new Date().toISOString(), wasTruncated: isExplicitlyTruncated(response) }];
      input.value = '';
      renderProjectMessages(currentProject.messages);
      await loadProjects();
    } catch (error) {
      const list = document.getElementById('project-chat-messages');
      const item = document.createElement('li');
      item.className = 'message is-error';
      item.textContent = `Не удалось подготовить план доработки: ${error.message}`;
      list.append(item);
    } finally {
      button.disabled = false;
      button.textContent = 'Обсудить доработку';
    }
  });
  document.getElementById('refresh-safe-configuration').addEventListener('click', loadSafeConfiguration);
  document.getElementById('fileWriteEnabled').addEventListener('change', updateFileWriteWarning);
  document.getElementById('policy-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const feedback = document.getElementById('policy-feedback');
    const policy = Object.fromEntries(policyIds.map((id) => [id, document.getElementById(id).checked]));
    try {
      await requestJson('/api/policy', { method: 'PUT', headers: { 'content-type': 'application/json' }, body: JSON.stringify(policy) });
      feedback.textContent = 'Настройки сохранены.';
    } catch (error) {
      feedback.textContent = `Не удалось сохранить: ${error.message}`;
    }
  });
  document.getElementById('add-behavior-rule').addEventListener('click', () => addBehaviorRule());
  document.getElementById('add-image-limitation-rule').addEventListener('click', () => {
    addBehaviorRule('Если не можешь сгенерировать картинку, явно сообщи об этом и не описывай несуществующий результат.');
  });
  document.getElementById('add-fact-limitation-rule').addEventListener('click', () => {
    addBehaviorRule('Если факт невозможно проверить доступными средствами, явно сообщи об этом и не выдавай предположение за факт.');
  });
  document.getElementById('behavior-rules-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const button = event.submitter || document.querySelector('#behavior-rules-form button[type="submit"]');
    try {
      const rules = getBehaviorRules();
      button.disabled = true;
      setBehaviorRulesFeedback('Сохраняю…');
      const saved = await requestJson('/api/behavior-rules', {
        method: 'PUT',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ expectedRevision: behaviorRulesConfiguration.revision, rules })
      });
      behaviorRulesConfiguration = {
        revision: typeof saved?.revision === 'string' ? saved.revision : behaviorRulesConfiguration.revision,
        limits: { ...behaviorRulesConfiguration.limits, ...(saved?.limits || {}) }
      };
      updateBehaviorRulesHelp();
      renderBehaviorRules(saved?.rules ?? rules);
      setBehaviorRulesFeedback(rules.length ? 'Глобальные правила сохранены.' : 'Дополнительные правила удалены. Базовые правила безопасности остаются активными.');
    } catch (error) {
      setBehaviorRulesFeedback(`Правила не сохранены: ${error.message}`, true);
    } finally {
      button.disabled = false;
    }
  });

  document.getElementById('refresh-mcp-configuration').addEventListener('click', async () => {
    await loadMcpClientStatus();
    await loadMcpConfiguration();
  });
  document.getElementById('add-mcp-server').addEventListener('click', () => {
    addMcpServerEditor();
    setMcpConfigurationFeedback('Новый сервер добавлен в черновик. Заполните обязательные поля и сохраните.');
  });
  document.getElementById('add-bcs-preset').addEventListener('click', () => {
    addMcpServerEditor({ id: 'bcs-mcp-gateway', arguments: ['gateway'], allowedTools: [], runtimeProfile: 'bcs-runtime' });
    setMcpConfigurationFeedback('Черновик BCS Gateway добавлен с минимальным runtime-профилем HOME/USER/PATH. Укажите абсолютный command и точные разрешённые tools перед сохранением.');
  });
  document.getElementById('mcp-configuration-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    try {
      const configuration = getMcpConfiguration();
      await requestJson('/api/mcp-client/configuration', {
        method: 'PUT',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(configuration)
      });
      await loadMcpClientStatus();
      await loadMcpConfiguration();
      setMcpConfigurationFeedback('MCP-конфигурация сохранена. При необходимости включите MCP-клиент отдельно в настройках.');
    } catch (error) {
      setMcpConfigurationFeedback(`Конфигурация не сохранена: ${error.message}`, true);
    }
  });

  document.getElementById('simple-app-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const projectName = document.getElementById('simple-app-name').value.trim();
    const appType = document.getElementById('simple-app-template').value;
    const task = document.getElementById('simple-app-task').value.trim();
    const button = document.getElementById('propose-simple-app');
    if (!/^[a-z][a-z0-9-]{0,47}$/.test(projectName) || projectName.includes('--')) {
      setSimpleAppFeedback('Имя проекта: до 48 строчных латинских символов, цифр или дефисов; оно начинается с буквы и не содержит двойной дефис.', true);
      return;
    }
    if (!task) {
      setSimpleAppFeedback('Опишите задачу приложения.', true);
      return;
    }
    button.disabled = true;
    button.textContent = appType === 'fishing-game' ? 'Запускаю последовательные сабчаты…' : 'Планирую в 3 этапа…';
    setSimpleAppFeedback('');
    try {
      const design = await requestJson('/api/simple-app/design', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ projectName, appType, task })
      });
      renderSimpleAppProposal(design.proposal || design);
      renderDesignPhases(design.phases);
      setSimpleAppFeedback(appType === 'fishing-game'
        ? 'Yuki завершила видимые сабчаты по ролям. Игра собрана из фиксированного локального HTML/JS/SVG-шаблона и ждёт вашего подтверждения.'
        : 'Модель подготовила краткий product-план в три этапа. Файлы остаются детерминированными и ждут вашего подтверждения.');
    } catch (error) {
      currentSimpleAppProposal = null;
      document.getElementById('simple-app-proposal').hidden = true;
      setSimpleAppFeedback(`План не подготовлен: ${error.message}`, true);
    } finally {
      button.disabled = false;
      button.textContent = 'Подготовить план';
    }
  });

  document.getElementById('simple-app-approved').addEventListener('change', (event) => {
    document.getElementById('apply-simple-app').disabled = !event.target.checked || !currentSimpleAppProposal;
  });

  document.getElementById('simple-app-apply-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const button = document.getElementById('apply-simple-app');
    const feedback = document.getElementById('simple-app-apply-feedback');
    if (!currentSimpleAppProposal || !document.getElementById('simple-app-approved').checked) {
      feedback.textContent = 'Сначала подготовьте план и подтвердите его конкретный список файлов.';
      feedback.classList.add('form-feedback-error');
      return;
    }
    button.disabled = true;
    button.textContent = 'Применяю…';
    feedback.textContent = '';
    feedback.classList.remove('form-feedback-error');
    try {
      const result = await requestJson('/api/simple-app/apply', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ proposalId: currentSimpleAppProposal.proposalId || currentSimpleAppProposal.id, approved: true })
      });
      showSimpleAppApplyResult(result || {});
    } catch (error) {
      feedback.textContent = `План не применён: ${error.message}`;
      feedback.classList.add('form-feedback-error');
    } finally {
      button.textContent = 'Применить план';
      button.disabled = !currentSimpleAppProposal || !document.getElementById('simple-app-approved').checked;
    }
  });

  document.getElementById('run-bcs-diagnostics').addEventListener('click', runBcsDiagnostics);
  document.getElementById('bcs-query-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const query = document.getElementById('bcs-query-input').value.trim();
    const button = document.getElementById('run-bcs-query');
    const feedback = document.getElementById('bcs-query-feedback');
    if (!query) return;
    button.disabled = true;
    button.textContent = 'Вызываю MCP…';
    feedback.textContent = '';
    feedback.classList.remove('form-feedback-error');
    try {
      const result = await requestJson('/api/mcp-client/bcs/search', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ query, approved: true })
      });
      const isError = renderBcsResult(result);
      feedback.textContent = isError ? 'BCS вернул ошибку tool. Её подробности показаны ниже; это не ответ чата.' : 'BCS-вызов завершён. Это отдельный результат MCP, не ответ чата.';
      feedback.classList.toggle('form-feedback-error', isError);
    } catch (error) {
      document.getElementById('bcs-query-result').hidden = true;
      feedback.textContent = `BCS-вызов не выполнен: ${error.message}`;
      feedback.classList.add('form-feedback-error');
    } finally {
      button.disabled = false;
      button.textContent = 'Выполнить BCS-запрос';
    }
  });

  const initialRoute = getRoute();
  history.replaceState({ route: initialRoute }, '', window.location.href);
  showRoute(initialRoute, false, true);
  updateHealth();
  window.setInterval(updateHealth, 10_000);
})();
