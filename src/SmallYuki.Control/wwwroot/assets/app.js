(() => {
  'use strict';

  const routeNames = { chat: 'Чат', builder: 'Приложения', projects: 'Проекты', history: 'История', connect: 'Подключение', extensions: 'Расширения', settings: 'Настройки', about: 'О проекте' };
  const policyIds = ['summarizeEnabled', 'extractEnabled', 'searchEnabled', 'memoryWriteEnabled', 'fileReadEnabled', 'fileWriteEnabled', 'historyEnabled', 'mcpClientEnabled'];
  const visitsKey = 'small-yuki.ui-visits.v1';
  const taskRunKeyPrefix = 'small-yuki.task-run-key.';
  const taskRunPendingPrefix = 'small-yuki.task-run-pending.';
  let currentRoute = 'chat';
  let mcpEditorSequence = 0;
  let currentSimpleAppProposal = null;
  let currentProject = null;
  let currentProjectRevisionProposal = null;
  let behaviorRuleEditorSequence = 0;
  let behaviorRulesConfiguration = { revision: null, limits: { maxRules: 8, maxRuleLength: 180, maxCompiledRuleCharacters: 960 } };
  let iconProfileEditorSequence = 0;
  let iconProfilesConfiguration = { revision: null, maxCustomProfiles: 20 };
  let chatSessionsAvailable = null;
  let chatSessions = [];
  let selectedChatSessionId = null;
  let chatSessionPendingDeletionId = null;
  let chatContextPreviewTimer = 0;
  let chatContextRequestSequence = 0;
  let chatContextAbort = null;
  const chatDrafts = window.SmallYukiChatDrafts?.create(document.getElementById('chat-input'));
  let chatSelectionGeneration = 0;
  let chatDraftRevision = 0;
  let activeNormalChatRequest = null;
  let workspaceProjects = null;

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
    // A layout may omit decoration; keep the full presentation contract without starting a timer.
    if (!sprite) return { setState: () => {}, syncRoute: () => {} };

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
      if (reducedMotion.matches || document.hidden || ['compact', 'dot'].includes(document.body.dataset.nativeMode) || currentRoute !== 'chat') {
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
      if (!reducedMotion.matches && !document.hidden && !['compact', 'dot'].includes(document.body.dataset.nativeMode) && currentRoute === 'chat') animationFrameId = window.requestAnimationFrame(tick);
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
    const syncVisibility = () => document.hidden || ['compact', 'dot'].includes(document.body.dataset.nativeMode) ? stop() : start();
    window.addEventListener('small-yuki:presentation', syncVisibility);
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
    const contentType = response.headers.get('content-type') || '';
    if (!response.ok) {
      let message = `Ошибка ${response.status}`;
      try { message = (await response.json()).detail || message; } catch { /* the server can return an empty response */ }
      throw new Error(message);
    }
    if (response.status === 204) return null;
    if (!contentType.includes('application/json')) {
      const preview = (await response.text()).trimStart();
      if (preview.startsWith('<!')) {
        throw new Error('Сервер вернул HTML вместо JSON. Перезапустите приложение Small Yuki — после обновления Control нужно открыть заново.');
      }
      throw new Error('Ответ сервера не JSON.');
    }
    return response.json();
  };

  const formatTime = (value) => new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

  // Model answers are untrusted text. Build the small Markdown subset with DOM nodes rather than assigning HTML so
  // a reply can be readable without becoming executable markup in the local Control page.
  const appendMarkdownInline = (container, text) => {
    const pattern = /(`[^`]*`|\*\*[^*]+\*\*|\*[^*]+\*|\[([^\]]+)\]\(([^\s)]+)\))/g;
    let position = 0;
    for (const match of text.matchAll(pattern)) {
      container.append(document.createTextNode(text.slice(position, match.index)));
      const token = match[0];
      if (token.startsWith('`')) {
        const code = document.createElement('code');
        code.textContent = token.slice(1, -1);
        container.append(code);
      } else if (token.startsWith('**')) {
        const strong = document.createElement('strong');
        strong.textContent = token.slice(2, -2);
        container.append(strong);
      } else if (token.startsWith('*')) {
        const emphasis = document.createElement('em');
        emphasis.textContent = token.slice(1, -1);
        container.append(emphasis);
      } else {
        const label = match[2];
        const destination = match[3];
        try {
          const url = new URL(destination, window.location.origin);
          if (url.protocol === 'http:' || url.protocol === 'https:') {
            const link = document.createElement('a');
            link.href = url.href;
            link.textContent = label;
            link.target = '_blank';
            link.rel = 'noopener noreferrer';
            container.append(link);
          } else {
            container.append(document.createTextNode(token));
          }
        } catch {
          container.append(document.createTextNode(token));
        }
      }
      position = match.index + token.length;
    }
    container.append(document.createTextNode(text.slice(position)));
  };

  const renderMarkdown = (container, value) => {
    const lines = String(value ?? '').replace(/\r\n?/g, '\n').split('\n');
    let index = 0;
    let paragraph = [];
    const flushParagraph = () => {
      if (!paragraph.length) return;
      const node = document.createElement('p');
      appendMarkdownInline(node, paragraph.join(' '));
      container.append(node);
      paragraph = [];
    };
    while (index < lines.length) {
      const line = lines[index];
      if (!line.trim()) { flushParagraph(); index += 1; continue; }
      if (line.startsWith('```')) {
        flushParagraph();
        const language = line.slice(3).trim();
        const source = [];
        index += 1;
        while (index < lines.length && !lines[index].startsWith('```')) source.push(lines[index++]);
        if (index < lines.length) index += 1;
        if (language.toLowerCase() === 'mermaid') {
          const wrapper = document.createElement('div');
          wrapper.className = 'mermaid-block';
          const toolbar = document.createElement('div');
          toolbar.className = 'mermaid-toolbar';
          const toggle = document.createElement('button');
          toggle.type = 'button';
          toggle.className = 'text-button mermaid-toggle';
          toggle.textContent = 'Исходник';
          const diagramHost = document.createElement('div');
          diagramHost.className = 'mermaid-diagram';
          diagramHost.dataset.mermaidSource = source.join('\n');
          const sourcePre = document.createElement('pre');
          sourcePre.className = 'mermaid-source';
          sourcePre.hidden = true;
          const code = document.createElement('code');
          code.textContent = source.join('\n');
          sourcePre.append(code);
          toggle.addEventListener('click', () => {
            sourcePre.hidden = !sourcePre.hidden;
            diagramHost.hidden = !sourcePre.hidden;
            toggle.textContent = sourcePre.hidden ? 'Исходник' : 'Диаграмма';
          });
          toolbar.append(toggle);
          wrapper.append(toolbar, diagramHost, sourcePre);
          container.append(wrapper);
          queueMicrotask(() => renderMermaidDiagram(diagramHost));
          continue;
        }
        const pre = document.createElement('pre');
        const code = document.createElement('code');
        if (language) code.dataset.language = language;
        code.textContent = source.join('\n');
        pre.append(code);
        container.append(pre);
        continue;
      }
      const heading = /^(#{1,6})\s+(.+)$/.exec(line);
      if (heading) {
        flushParagraph();
        const node = document.createElement(`h${heading[1].length}`);
        appendMarkdownInline(node, heading[2]);
        container.append(node);
        index += 1;
        continue;
      }
      const listMatch = /^\s*([-*+]|\d+[.)])\s+(.+)$/.exec(line);
      if (listMatch) {
        flushParagraph();
        const ordered = /^\d/.test(listMatch[1]);
        const list = document.createElement(ordered ? 'ol' : 'ul');
        do {
          const itemMatch = /^\s*([-*+]|\d+[.)])\s+(.+)$/.exec(lines[index]);
          if (!itemMatch || /^\d/.test(itemMatch[1]) !== ordered) break;
          const item = document.createElement('li');
          appendMarkdownInline(item, itemMatch[2]);
          list.append(item);
          index += 1;
        } while (index < lines.length);
        container.append(list);
        continue;
      }
      const quote = /^>\s?(.+)$/.exec(line);
      if (quote) {
        flushParagraph();
        const node = document.createElement('blockquote');
        appendMarkdownInline(node, quote[1]);
        container.append(node);
        index += 1;
        continue;
      }
      paragraph.push(line.trim());
      index += 1;
    }
    flushParagraph();
  };

  let mermaidReady;
  const ensureMermaid = () => {
    if (window.mermaid) return Promise.resolve(window.mermaid);
    if (!mermaidReady) {
      mermaidReady = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = '/assets/vendor/mermaid.min.js';
        script.onload = () => {
          window.mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: 'neutral' });
          resolve(window.mermaid);
        };
        script.onerror = () => reject(new Error('Mermaid failed to load'));
        document.head.append(script);
      });
    }
    return mermaidReady;
  };

  const renderMermaidDiagram = async (host) => {
    const source = host.dataset.mermaidSource || '';
    if (!source.trim()) return;
    try {
      const mermaid = await ensureMermaid();
      const id = `mermaid-${crypto.randomUUID()}`;
      const { svg } = await mermaid.render(id, source);
      const parsed = new DOMParser().parseFromString(svg, 'image/svg+xml');
      const svgNode = parsed.documentElement;
      if (svgNode.querySelector('parsererror')) throw new Error('Invalid SVG');
      host.replaceChildren(svgNode);
    } catch {
      host.textContent = 'Не удалось отобразить диаграмму. Откройте исходник.';
    }
  };

  /** Optional browser history must never prevent a route or local API from working. */
  const readVisits = () => {
    try {
      const value = JSON.parse(localStorage.getItem(visitsKey) || '[]');
      if (!Array.isArray(value)) return [];
      return value.filter(visit => visit && Object.hasOwn(routeNames, visit.route) && typeof visit.at === 'string').slice(0, 100);
    } catch { return []; }
  };

  /** Records only known routes; unavailable browser storage is a nonfatal preference. */
  const rememberVisit = (route) => {
    const visits = readVisits();
    visits.unshift({ route, at: new Date().toISOString() });
    try { localStorage.setItem(visitsKey, JSON.stringify(visits.slice(0, 100))); }
    catch { /* Route content stays available when browser history cannot be saved. */ }
    renderVisits();
  };

  const renderVisits = () => {
    const list = document.getElementById('visit-list');
    if (!list) return;
    const visits = readVisits();
    list.replaceChildren();
    if (!visits.length) {
      const empty = document.createElement('li');
      empty.textContent = 'Переходов пока нет или история браузера недоступна.';
      list.append(empty);
      return;
    }
    for (const visit of visits.slice(0, 12)) {
      const item = document.createElement('li');
      item.append(document.createTextNode(routeNames[visit.route]));
      const time = document.createElement('time');
      time.textContent = formatTime(visit.at);
      item.append(time); list.append(item);
    }
  };

  /** Commits route identity and focus before loading independent feature data. */
  const showRoute = async (route, shouldPush, shouldRemember) => {
    if (!Object.hasOwn(routeNames, route)) route = 'chat';
    currentRoute = route;
    document.title = `${routeNames[route]} · small-yuki`;
    chatMascot.syncRoute();
    document.querySelectorAll('[data-view]').forEach((view) => { view.hidden = view.dataset.view !== route; });
    document.querySelectorAll('[data-route]').forEach((link) => {
      if (link.dataset.route === route) link.setAttribute('aria-current', 'page');
      else link.removeAttribute('aria-current');
    });
    if (shouldPush) {
      const url = new URL(window.location.href);
      url.searchParams.set('view', route);
      history.pushState({ route }, '', url);
    }
    window.SmallYukiNative?.routeChanged(route, shouldPush);
    if (shouldPush || !shouldRemember) document.getElementById('main').focus();
    if (route === 'chat') revealRelevantIconOptions();
    else clearChatContextBudget();
    if (shouldRemember) rememberVisit(route);
    if (route === 'chat' && !(await loadChatSessions()) && !workspaceProjects?.getSelectedId()) await loadHistory();
    if (route === 'history') await loadHistory();
    if (route === 'settings') {
      await window.SmallYukiModels?.refresh();
      try {
        await loadPolicy();
      } catch (error) {
        document.getElementById('policy-feedback').textContent = `Не удалось прочитать настройки: ${error.message}`;
      }
      await loadBehaviorRules();
      await loadIconProfiles();
      await loadSelfLearningSkills();
      renderVisits();
      await loadSafeConfiguration();
    }
    if (route === 'builder') await loadSimpleAppWritePolicy();
    if (route === 'projects') { await workspaceProjects?.refresh(); await loadProjects(); }
    if (route === 'connect') {
      await loadMcpClientStatus();
      await loadMcpConfiguration();
    }
    if (route === 'extensions') await loadExtensions();
  };

  // Transcript rendering never scrolls an item into the viewport: that would also move the
  // outer page and can steal a reader away from an older message. Each transcript gets an
  // explicit, keyboard-accessible controller for only its own scroll container.
  const createTranscriptScrollController = (regionId, buttonId) => {
    const threshold = 48;
    const getRegion = () => document.getElementById(regionId);
    const getButton = () => document.getElementById(buttonId);
    const isNearBottom = (region) => region.scrollHeight - region.clientHeight - region.scrollTop <= threshold;
    const sync = () => {
      const region = getRegion();
      const button = getButton();
      if (!region || !button) return;
      button.hidden = isNearBottom(region);
    };
    const snapshot = () => {
      const region = getRegion();
      return region ? { top: region.scrollTop, height: region.scrollHeight, nearBottom: isNearBottom(region) } : null;
    };
    const restoreAfterRefresh = (before) => {
      const region = getRegion();
      if (!region) return;
      if (!before || before.nearBottom) {
        region.scrollTop = region.scrollHeight;
      } else {
        region.scrollTop = Math.max(0, before.top + region.scrollHeight - before.height);
      }
      sync();
    };
    const followLatest = () => {
      const region = getRegion();
      if (!region) return;
      window.requestAnimationFrame(() => {
        if (typeof region.scrollTo === 'function') {
          region.scrollTo({ top: region.scrollHeight, behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
        } else {
          region.scrollTop = region.scrollHeight;
        }
        sync();
      });
    };
    const button = getButton();
    if (button) button.addEventListener('click', followLatest);
    const region = getRegion();
    if (region) region.addEventListener('scroll', sync, { passive: true });
    return { snapshot, restoreAfterRefresh, followLatest, sync };
  };

  const chatTranscriptScroll = createTranscriptScrollController('chat-scroll-region', 'chat-scroll-to-latest');
  const projectTranscriptScroll = createTranscriptScrollController('project-chat-messages', 'project-chat-scroll-to-latest');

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
    if (role === 'assistant') {
      body.classList.add('is-markdown');
      renderMarkdown(body, text);
    } else {
      body.textContent = text;
    }
    item.append(meta, body);
    window.SmallYukiChatExperience?.addMessageCopy(item, text);
    list.append(item);
    return item;
  };

  // The server returns only a validated, host-generated SVG data URI. Keep the
  // preview isolated from Markdown and never put SVG markup into the document.
  const appendIconPreviews = (message, generation) => {
    const variants = Array.isArray(generation?.variants) ? generation.variants : [];
    if (variants.length < 2 || variants.length > 3) return;
    const gallery = document.createElement('section');
    gallery.className = 'icon-variant-gallery';
    gallery.setAttribute('aria-label', 'Варианты SVG-иконки');
    const heading = document.createElement('strong');
    heading.textContent = `SVG-варианты · стиль ${generation.profileId || 'minimal'}`;
    if (Array.isArray(generation.resolvedFeatures) && generation.resolvedFeatures.length > 0) {
      const features = document.createElement('p');
      features.className = 'icon-variant-features muted';
      features.textContent = `Контроль силуэта: ${generation.resolvedFeatures.join(' · ')}`;
      gallery.append(heading, features);
    } else {
      gallery.append(heading);
    }
    if (typeof generation.compositionPlan === 'string' && generation.compositionPlan.trim()) {
      const plan = document.createElement('details');
      plan.className = 'icon-variant-plan';
      const summary = document.createElement('summary');
      summary.textContent = 'План композиции';
      const body = document.createElement('pre');
      body.textContent = generation.compositionPlan.trim();
      plan.append(summary, body);
      gallery.append(plan);
    }
    const cards = document.createElement('div');
    cards.className = 'icon-variant-cards';
    variants.forEach((variant, index) => {
      const uri = typeof variant?.previewDataUri === 'string' ? variant.previewDataUri : '';
      if (!/^data:image\/svg\+xml;base64,[A-Za-z0-9+/]+={0,2}$/.test(uri)) return;
      const card = document.createElement('figure');
      card.className = 'icon-variant-card';
      const image = document.createElement('img');
      image.src = uri;
      image.width = 96;
      image.height = 96;
      image.alt = typeof variant?.title === 'string' && variant.title.trim() ? variant.title.trim() : `Вариант ${index + 1}`;
      image.decoding = 'async';
      const caption = document.createElement('figcaption');
      const quality = typeof variant?.qualityScore === 'number' ? ` · ${variant.qualityScore}%` : '';
      const note = typeof variant?.qualityNote === 'string' && variant.qualityNote.trim() ? ` · ${variant.qualityNote.trim()}` : '';
      const provenance = variant?.provenance === 'host-template' ? ' · встроенный шаблон' : variant?.provenance === 'model-basic' ? ' · базовый вариант модели' : variant?.provenance === 'model-strict' ? ' · строгий вариант модели' : '';
      caption.textContent = `${image.alt}${quality}${note}${provenance}`;
      const exportPng = document.createElement('button');
      exportPng.type = 'button';
      exportPng.className = 'text-button icon-variant-export';
      exportPng.textContent = 'PNG без фона';
      exportPng.setAttribute('aria-label', `Скачать ${image.alt} в PNG без фона`);
      exportPng.addEventListener('click', async () => {
        exportPng.disabled = true;
        try {
          await exportIconPng(uri, `${variant?.id || `icon-${index + 1}`}.png`);
        } catch {
          exportPng.textContent = 'Экспорт не удался';
        } finally {
          exportPng.disabled = false;
        }
      });
      const exportSvg = document.createElement('button');
      exportSvg.type = 'button';
      exportSvg.className = 'text-button icon-variant-export';
      exportSvg.textContent = 'Оригинал SVG';
      exportSvg.setAttribute('aria-label', `Скачать оригинал ${image.alt} в SVG`);
      exportSvg.addEventListener('click', () => exportIconSvg(uri, `${variant?.id || `icon-${index + 1}`}.svg`));
      card.append(image, caption, exportSvg, exportPng);
      cards.append(card);
    });
    if (!cards.childElementCount) return;
    gallery.append(cards);
    message.append(gallery);
  };

  const appendSlidePreview = (message, generation) => {
    const uri = typeof generation?.composedSlidePreviewDataUri === 'string' ? generation.composedSlidePreviewDataUri : '';
    if (!/^data:image\/svg\+xml;base64,[A-Za-z0-9+/]+={0,2}$/.test(uri)) return;
    const section = document.createElement('section');
    section.className = 'icon-slide-preview';
    section.setAttribute('aria-label', 'Компоновка слайда');
    const heading = document.createElement('strong');
    heading.textContent = 'SVG-компоновка слайда';
    const image = document.createElement('img');
    image.src = uri;
    image.width = 640;
    image.height = 360;
    image.alt = 'Компоновка слайда с текстом и иконкой';
    image.decoding = 'async';
    image.className = 'icon-slide-preview-image';
    section.append(heading, image);
    message.append(section);
  };

  const appendMermaidMetadata = (message, diagram) => {
    if (!diagram || typeof diagram !== 'object' || diagram.isFallback) return;
    const section = document.createElement('section');
    section.className = 'mermaid-diagram-meta';
    section.setAttribute('aria-label', 'Mermaid diagram metadata');
    const heading = document.createElement('strong');
    heading.textContent = `Mermaid · ${diagram.diagramType || 'diagram'}`;
    section.append(heading);
    if (typeof diagram.compositionPlan === 'string' && diagram.compositionPlan.trim()) {
      const plan = document.createElement('details');
      plan.className = 'mermaid-diagram-plan';
      const summary = document.createElement('summary');
      summary.textContent = 'План блоков';
      const body = document.createElement('pre');
      body.textContent = diagram.compositionPlan.trim();
      plan.append(summary, body);
      section.append(plan);
    }
    if (typeof diagram.qualityScore === 'number') {
      const quality = document.createElement('p');
      quality.className = 'muted';
      const note = typeof diagram.qualityNote === 'string' && diagram.qualityNote.trim() ? ` · ${diagram.qualityNote.trim()}` : '';
      quality.textContent = `Оценка критика: ${diagram.qualityScore}%${note}`;
      section.append(quality);
    }
    message.append(section);
  };

  // The canvas begins transparent. It receives only the host-created SVG data URI and never uploads or persists it.
  const exportIconSvg = (uri, filename) => {
    if (!/^data:image\/svg\+xml;base64,[A-Za-z0-9+/]+={0,2}$/.test(uri)) return;
    const encoded = uri.slice('data:image/svg+xml;base64,'.length);
    const binary = atob(encoded);
    const bytes = Uint8Array.from(binary, (character) => character.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes], { type: 'image/svg+xml' }));
    const download = document.createElement('a');
    download.href = url; download.download = filename; download.hidden = true;
    document.body.append(download); download.click(); download.remove();
    window.setTimeout(() => URL.revokeObjectURL(url), 0);
  };

  const exportIconPng = (uri, filename) => new Promise((resolve, reject) => {
    if (!/^data:image\/svg\+xml;base64,[A-Za-z0-9+/]+={0,2}$/.test(uri)) { reject(new Error('Invalid icon preview.')); return; }
    const image = new Image();
    image.onload = () => {
      const canvas = document.createElement('canvas');
      canvas.width = 512; canvas.height = 512;
      const context = canvas.getContext('2d');
      if (!context) { reject(new Error('Canvas unavailable.')); return; }
      context.drawImage(image, 0, 0, 512, 512);
      canvas.toBlob((blob) => {
        if (!blob) { reject(new Error('PNG export failed.')); return; }
        const url = URL.createObjectURL(blob);
        const download = document.createElement('a');
        download.href = url; download.download = filename; download.hidden = true;
        document.body.append(download); download.click(); download.remove();
        window.setTimeout(() => URL.revokeObjectURL(url), 0);
        resolve();
      }, 'image/png');
    };
    image.onerror = () => reject(new Error('Preview could not be loaded.'));
    image.src = uri;
  });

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
    return { item, details, title, status, description, content };
  };

  // A task run is a host-owned local pipeline, not a roster of agents. The capability key is deliberately kept
  // only in this tab's same-origin session storage and is sent only as a header to the relative Control endpoint.
  const getTaskRunAdmission = (response) => {
    // New async admission is the 202 body itself; the nested shape remains accepted for older Control responses.
    const admission = response?.taskRun ?? response;
    if (!admission || typeof admission !== 'object' || !admission.run || typeof admission.run !== 'object') return null;
    const id = typeof admission.run.id === 'string' ? admission.run.id.trim() : '';
    const key = typeof admission.capabilityKey === 'string' ? admission.capabilityKey.trim() : '';
    return id && key ? { id, key, run: admission.run } : null;
  };

  const taskRunKeyName = (id) => taskRunKeyPrefix + id;
  const taskRunPendingKeyName = (chatId) => taskRunPendingPrefix + chatId;
  const rememberTaskRunKey = (id, key) => {
    try { window.sessionStorage.setItem(taskRunKeyName(id), key); return true; } catch { return false; }
  };
  const readTaskRunKey = (id) => {
    try { return window.sessionStorage.getItem(taskRunKeyName(id)); } catch { return null; }
  };
  const rememberPendingTaskRun = (chatId, id) => {
    if (!chatId || !id) return;
    try { window.sessionStorage.setItem(taskRunPendingKeyName(chatId), id); } catch { /* Session storage is optional UI convenience. */ }
  };
  /** Keeps the accepted run's receipt independently of a replaceable transcript generation. */
  const retainTaskRunAdmission = (admission) => {
    if (!admission || !rememberTaskRunKey(admission.id, admission.key)) return false;
    rememberPendingTaskRun(admission.run.chatId, admission.id);
    return true;
  };
  const forgetPendingTaskRun = (chatId, id) => {
    try {
      if (chatId && window.sessionStorage.getItem(taskRunPendingKeyName(chatId)) === id) window.sessionStorage.removeItem(taskRunPendingKeyName(chatId));
      if (id) window.sessionStorage.removeItem(taskRunKeyName(id));
    } catch { /* No stored capability means no reattachment. */ }
  };
  // The Control API now serializes enums as names. Keep the numeric mapping while
  // an already-open tab can still talk to an older local bundle during an update.
  // The mapping is intentionally closed: an unknown value remains unknown rather
  // than being presented as a completed task.
  const normalizeTaskRunStatus = (status) => {
    if (typeof status === 'number') return ({ 0: 'queued', 1: 'running', 2: 'complete', 3: 'partial', 4: 'failed' })[status] || '';
    return typeof status === 'string' ? status.trim().toLowerCase() : '';
  };
  const isTerminalTaskRun = (status) => ['complete', 'partial', 'failed'].includes(normalizeTaskRunStatus(status));
  const taskRunStatusLabel = (status) => ({
    queued: 'в очереди', running: 'выполняется', complete: 'завершено', partial: 'частично завершено', failed: 'не завершено'
  })[normalizeTaskRunStatus(status)] || 'статус неизвестен';
  const taskRunUnitStatusLabel = (status) => ({
    pending: 'ожидает', running: 'выполняется', complete: 'готово', partial: 'неполный результат', omitted: 'не выполнено'
  })[typeof status === 'number'
    ? ({ 0: 'pending', 1: 'running', 2: 'complete', 3: 'partial', 4: 'omitted' })[status]
    : String(status || '').toLowerCase()] || 'статус неизвестен';

  // This is an observable host trace, not a rendering of private model reasoning.
  // Every label is either a safe work-plan label returned by the host or a fixed
  // UI phrase for a lifecycle transition.
  const taskRunEventPresentation = (event, workPlan) => {
    const kind = String(event?.kind || '').toLowerCase();
    const stageId = typeof event?.stageId === 'string' ? event.stageId : '';
    const stage = workPlan.find((unit) => unit?.id === stageId);
    const label = typeof event?.stageLabel === 'string' && event.stageLabel.trim()
      ? event.stageLabel.trim()
      : typeof stage?.title === 'string' && stage.title.trim() ? stage.title.trim()
        : kind.includes('stage') ? 'Локальный этап' : 'Локальный конвейер';
    const action = ({
      queued: 'принял запрос', accepted: 'принял запрос', started: 'начал работу', running: 'начал работу',
      stage_started: 'начал работу', unit_started: 'начал работу',
      stage_completed: 'завершил этап', unit_completed: 'завершил этап', complete: 'завершил работу', completed: 'завершил работу',
      stage_partial: 'завершил этап частично', unit_partial: 'завершил этап частично', partial: 'завершил работу частично',
      stage_skipped: 'пропустил этап', failed: 'не смог завершить этап', interrupted: 'остановил работу'
    })[kind] || 'обновил состояние';
    return { label, action, state: normalizeTaskRunStatus(event?.status), kind };
  };

  const safeTaskRunArtifacts = (artifacts) => Array.isArray(artifacts) ? artifacts.filter((artifact) => artifact
    && typeof artifact === 'object'
    && typeof artifact.id === 'string' && artifact.id.trim()
    && typeof artifact.kind === 'string' && artifact.kind.trim()
    && typeof artifact.label === 'string' && artifact.label.trim()
    && (typeof artifact.available === 'boolean' || typeof artifact.status === 'string')) : [];

  const stageStatusClass = (status) => {
    const value = String(status || '').toLowerCase();
    return ['pending', 'running', 'complete', 'partial', 'omitted', 'failed'].includes(value) ? value : 'unknown';
  };

  const chooseVisibleStage = (timeline, workPlan) => {
    const selected = typeof timeline.selectedStageId === 'string' ? timeline.selectedStageId : '';
    if (selected && workPlan.some((unit) => unit?.id === selected)) return selected;
    const current = workPlan.find((unit) => String(unit?.status || '').toLowerCase() === 'running');
    return current?.id || workPlan.at(-1)?.id || '';
  };

  const renderTaskRunTimeline = (timeline, snapshot, events, artifacts = []) => {
    timeline.content.replaceChildren();
    const status = normalizeTaskRunStatus(snapshot?.status);
    const workPlan = Array.isArray(snapshot?.workPlan) ? snapshot.workPlan : [];
    const coverage = snapshot?.coverage && typeof snapshot.coverage === 'object' ? snapshot.coverage : {};
    const selectedStageId = chooseVisibleStage(timeline, workPlan);
    timeline.selectedStageId = selectedStageId;
    const activity = document.createElement('p');
    activity.className = 'task-run-activity';
    activity.setAttribute('aria-live', 'polite');
    activity.textContent = `Статус: ${taskRunStatusLabel(status)}.`;
    timeline.content.append(activity);

    const metrics = document.createElement('dl');
    metrics.className = 'task-run-metrics';
    const metricValues = [
      ['План', Number.isFinite(coverage.planned) ? String(coverage.planned) : String(workPlan.length)],
      ['Готово', Number.isFinite(coverage.completed) ? String(coverage.completed) : '0'],
      ['Не завершено', Number.isFinite(coverage.omitted) ? String(coverage.omitted) : '0'],
      ['Бюджет этапов', Number.isFinite(coverage.planned) ? String(coverage.planned) : String(workPlan.length)]
    ];
    metricValues.forEach(([label, value]) => {
      const term = document.createElement('dt'); term.textContent = label;
      const detail = document.createElement('dd'); detail.textContent = value;
      metrics.append(term, detail);
    });
    timeline.content.append(metrics);

    if (workPlan.length) {
      const unitsHeading = document.createElement('h3');
      unitsHeading.textContent = 'Этапы выполнения';
      const layout = document.createElement('div'); layout.className = 'task-run-stage-layout';
      const units = document.createElement('ol'); units.className = 'task-run-unit-list task-run-stage-list';
      workPlan.forEach((unit, index) => {
        const id = typeof unit?.id === 'string' ? unit.id : `unit-${index}`;
        const item = document.createElement('li');
        const button = document.createElement('button');
        const unitStatusValue = stageStatusClass(unit?.status);
        button.type = 'button';
        button.className = `task-run-stage is-${unitStatusValue}${id === selectedStageId ? ' is-selected' : ''}`;
        if (id === selectedStageId) button.setAttribute('aria-current', 'true');
        const name = document.createElement('strong');
        name.textContent = typeof unit?.title === 'string' && unit.title.trim() ? unit.title : `Этап ${index + 1}`;
        const unitStatus = document.createElement('span'); unitStatus.textContent = taskRunUnitStatusLabel(unit?.status);
        button.append(name, unitStatus);
        button.addEventListener('click', () => {
          timeline.selectedStageId = id;
          renderTaskRunTimeline(timeline, snapshot, events, artifacts);
        });
        item.append(button); units.append(item);
      });
      const panel = document.createElement('section');
      panel.className = 'task-run-stage-panel';
      panel.setAttribute('aria-live', 'polite');
      const selected = workPlan.find((unit) => unit?.id === selectedStageId);
      const panelTitle = document.createElement('h4');
      panelTitle.textContent = typeof selected?.title === 'string' && selected.title.trim() ? selected.title : 'Выберите этап';
      const panelStatus = document.createElement('p');
      panelStatus.className = 'task-run-stage-status';
      panelStatus.textContent = `Статус: ${taskRunUnitStatusLabel(selected?.status)}.`;
      panel.append(panelTitle, panelStatus);
      const stageArtifacts = safeTaskRunArtifacts(artifacts).filter((artifact) => artifact.stageId === selectedStageId);
      if (stageArtifacts.length) {
        const artifactHeading = document.createElement('strong'); artifactHeading.textContent = 'Артефакты этапа';
        const artifactList = document.createElement('ul'); artifactList.className = 'task-run-artifact-list';
        stageArtifacts.forEach((artifact) => {
          const artifactItem = document.createElement('li');
          const available = artifact.available === true || String(artifact.status || '').toLowerCase() === 'available';
          artifactItem.className = available ? 'is-available' : 'is-pending';
          const label = document.createElement('strong'); label.textContent = artifact.label.trim();
          const availability = document.createElement('span'); availability.textContent = available ? 'готово' : 'ожидается';
          artifactItem.append(label, availability); artifactList.append(artifactItem);
        });
        panel.append(artifactHeading, artifactList);
      } else {
        const noArtifacts = document.createElement('p'); noArtifacts.className = 'task-run-stage-empty';
        noArtifacts.textContent = 'Для этого этапа пока нет доступных артефактов.';
        panel.append(noArtifacts);
      }
      layout.append(units, panel);
      timeline.content.append(unitsHeading, layout);
    }

    const visibleArtifacts = safeTaskRunArtifacts(artifacts).filter((artifact) => artifact.stageId === undefined || artifact.stageId === null || artifact.stageId === '');
    if (visibleArtifacts.length) {
      const artifactStatus = document.createElement('p'); artifactStatus.className = 'task-run-available-artifacts';
      const labels = visibleArtifacts.map((artifact) => artifact.label.trim()).join(', ');
      artifactStatus.textContent = `Доступные артефакты: ${labels}.`;
      timeline.content.append(artifactStatus);
    }

    const safeEvents = Array.isArray(events) ? events.slice(-12) : [];
    if (safeEvents.length) {
      const eventDetails = document.createElement('details'); eventDetails.className = 'task-run-events';
      eventDetails.open = false;
      const summary = document.createElement('summary'); summary.textContent = `Ход выполнения: ${safeEvents.length} событий`;
      const list = document.createElement('ol'); list.className = 'task-run-activity-feed';
      safeEvents.forEach((event) => {
        const presentation = taskRunEventPresentation(event, workPlan);
        const item = document.createElement('li');
        item.className = `is-${presentation.state || 'unknown'}`;
        const chip = document.createElement('strong'); chip.className = 'task-run-activity-chip'; chip.textContent = presentation.label;
        const action = document.createElement('span'); action.textContent = presentation.action;
        item.append(chip, action); list.append(item);
      });
      eventDetails.append(summary, list); timeline.content.append(eventDetails);
    }
  };

  const attachTaskRunTimeline = (run, response, onArtifact) => {
    const admission = getTaskRunAdmission(response);
    if (!retainTaskRunAdmission(admission)) return;
    const details = document.createElement('details'); details.className = 'task-run-timeline';
    details.open = false;
    details.dataset.taskRunId = admission.id;
    const summary = document.createElement('summary'); summary.textContent = 'Этапы локального конвейера';
    const content = document.createElement('div'); content.className = 'task-run-timeline-content';
    details.append(summary, content); run.content.prepend(details);
    const timeline = { content };
    let latestSnapshot = admission.run;
    let latestEvents = Array.isArray(admission.run.events) ? admission.run.events : [];
    let latestArtifacts = [];
    let after = latestEvents.reduce((maximum, event) => Math.max(maximum, Number(event?.sequence) || 0), 0);
    let terminalHandled = false;
    let streamStopped = false;
    let polling = false;
    let reconnectAttempts = 0;
    const headersFor = () => {
      const key = readTaskRunKey(admission.id);
      return key ? { 'X-Small-Yuki-Run-Key': key } : null;
    };
    const mergeEvent = (event) => {
      const sequence = Number(event?.sequence) || 0;
      if (!sequence || latestEvents.some((candidate) => Number(candidate?.sequence) === sequence)) return;
      latestEvents.push(event);
      after = Math.max(after, sequence);
    };
    /** A refreshed or replaced transcript owns a new row, even if the chat ID stayed the same. */
    const ownsCurrentTranscript = () => run.details.isConnected && currentRoute === 'chat'
      && (!admission.run.chatId || selectedChatSessionId === admission.run.chatId);

    /** Fetches one terminal artifact, keeping transport failure separate from UI rendering. */
    const finishWhenReady = async () => {
      if (terminalHandled || !isTerminalTaskRun(latestSnapshot?.status)) return;
      terminalHandled = true;
      streamStopped = true;
      if (!ownsCurrentTranscript()) return;
      const headers = headersFor();
      if (!headers || typeof onArtifact !== 'function') return;
      // Events contain availability only. The caller-visible final result stays
      // behind this capability-protected endpoint until terminal status.
      let artifact = null;
      try {
        artifact = await requestJson(`/api/task-runs/${encodeURIComponent(admission.id)}/result`, { headers });
      } catch { /* A transport failure is distinct from an exception in the UI callback. */ }
      // A stale observer must neither append into the new transcript nor clear its shared capability.
      if (!ownsCurrentTranscript()) return;
      onArtifact(artifact, latestSnapshot);
      forgetPendingTaskRun(admission.run.chatId, admission.id);
    };
    const renderLatest = () => {
      renderTaskRunTimeline(timeline, latestSnapshot, latestEvents, latestArtifacts);
      void finishWhenReady();
    };
    /** Applies run state and stage state independently, including deltas from older hosts. */
    const applyStreamUpdate = (update) => {
      if (!update || typeof update !== 'object') return;
      const stage = update.stage && typeof update.stage === 'object' ? update.stage : null;
      const isStageUpdate = stage || update.kind === 'unit_started' || update.kind === 'unit_completed';
      const updateStatus = normalizeTaskRunStatus(update.status);
      // Older hosts place the stage status in update.status. Only a run snapshot or
      // run lifecycle event may finish the request and authorize fetching its result.
      if (updateStatus && !isStageUpdate) latestSnapshot = { ...latestSnapshot, status: updateStatus };
      if (update.coverage && typeof update.coverage === 'object') latestSnapshot = { ...latestSnapshot, coverage: update.coverage };
      if (Array.isArray(update.stages)) {
        latestSnapshot = {
          ...latestSnapshot,
          workPlan: update.stages.filter((stage) => stage && typeof stage.id === 'string').map((stage, index) => ({
            id: stage.id,
            title: typeof stage.label === 'string' && stage.label.trim() ? stage.label.trim() : `Этап ${index + 1}`,
            status: typeof stage.status === 'string' ? stage.status : 'pending'
          }))
        };
      }
      if (stage && typeof stage.id === 'string' && stage.id.trim()) {
        const plan = Array.isArray(latestSnapshot?.workPlan) ? latestSnapshot.workPlan.slice() : [];
        const index = plan.findIndex((unit) => unit?.id === stage.id);
        if (index >= 0) {
          plan[index] = {
            ...plan[index],
            title: typeof stage.label === 'string' && stage.label.trim() ? stage.label.trim() : plan[index].title,
            status: typeof stage.status === 'string' ? stage.status : plan[index].status
          };
          latestSnapshot = { ...latestSnapshot, workPlan: plan };
        }
      }
      if (Number.isFinite(Number(update.sequence))) {
        const eventStatus = normalizeTaskRunStatus(stage?.status) || updateStatus;
        mergeEvent({ sequence: Number(update.sequence), at: update.at, kind: update.kind, status: eventStatus || update.status, stageId: stage?.id, stageLabel: stage?.label });
      }
      if (Number.isFinite(Number(update.latestSequence))) after = Math.max(after, Number(update.latestSequence));
      safeTaskRunArtifacts(update.artifacts).forEach((artifact) => {
        const index = latestArtifacts.findIndex((candidate) => candidate.id === artifact.id);
        if (index < 0) latestArtifacts.push(artifact); else latestArtifacts[index] = artifact;
      });
    };
    const poll = async () => {
      if (polling || streamStopped) return;
      polling = true;
      const headers = headersFor();
      if (!headers) { polling = false; return; }
      try {
        const [snapshot, events] = await Promise.all([
          requestJson(`/api/task-runs/${encodeURIComponent(admission.id)}/progress`, { headers }),
          requestJson(`/api/task-runs/${encodeURIComponent(admission.id)}/progress/events?after=${encodeURIComponent(after)}`, { headers })
        ]);
        if (snapshot?.formatId === 'task-run-progress/v1' || Array.isArray(snapshot?.stages)) applyStreamUpdate(snapshot);
        else latestSnapshot = snapshot;
        if (Array.isArray(events)) {
          events.forEach((event) => {
            if (event?.formatId === 'task-run-progress/v1' || event?.stage) applyStreamUpdate(event);
            else mergeEvent(event);
          });
        }
        renderLatest();
        if (!isTerminalTaskRun(latestSnapshot?.status) && !streamStopped) window.setTimeout(poll, 700);
      } catch {
        const notice = document.createElement('p'); notice.className = 'task-run-unavailable';
        notice.textContent = 'Текущий статус локального конвейера больше недоступен.';
        timeline.content.append(notice);
      } finally {
        polling = false;
      }
    };
    const consumeTaskRunStream = async () => {
      const headers = headersFor();
      if (!headers || streamStopped || !window.ReadableStream || !window.TextDecoder) return false;
      const response = await fetch(`/api/task-runs/${encodeURIComponent(admission.id)}/stream?after=${encodeURIComponent(after)}`, {
        headers: { ...headers, Accept: 'text/event-stream' }, cache: 'no-store'
      });
      if (!response.ok || !response.body) return false;
      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';
      const processFrame = (frame) => {
        const data = frame.split(/\r?\n/).filter((line) => line.startsWith('data:')).map((line) => line.slice(5).trimStart()).join('\n');
        if (!data) return;
        try { applyStreamUpdate(JSON.parse(data)); renderLatest(); } catch { /* A malformed transient event is ignored; reconnect/fallback follows. */ }
      };
      while (!streamStopped) {
        const chunk = await reader.read();
        if (chunk.done) break;
        buffer += decoder.decode(chunk.value, { stream: true });
        let boundary;
        while ((boundary = buffer.search(/\r?\n\r?\n/)) >= 0) {
          const frame = buffer.slice(0, boundary);
          buffer = buffer.slice(boundary).replace(/^\r?\n\r?\n/, '');
          processFrame(frame);
        }
      }
      return true;
    };
    const streamOrPoll = async () => {
      try {
        // An admission has an internal snapshot which may carry numeric enums or request-derived labels.
        // Always establish the content-free v1 base state before subscribing to its delta stream.
        const headers = headersFor();
        if (!headers) return;
        applyStreamUpdate(await requestJson(`/api/task-runs/${encodeURIComponent(admission.id)}/progress`, { headers }));
        renderLatest();
        const connected = await consumeTaskRunStream();
        if (streamStopped || isTerminalTaskRun(latestSnapshot?.status)) return;
        if (!connected) { void poll(); return; }
        reconnectAttempts += 1;
        window.setTimeout(() => void streamOrPoll(), Math.min(2000, 250 * reconnectAttempts));
      } catch {
        // Older Control bundles do not expose SSE. The protected delta endpoint
        // remains the compatibility path and continues to update the same UI.
        void poll();
      }
    };
    renderLatest();
    void streamOrPoll();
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
    const timeline = run.content.querySelector('.task-run-timeline');
    run.content.replaceChildren();
    if (state === 'running' || state === 'queued') {
      setChatMascotState('thinking');
      // Progress is readable in the summary; detailed stages open only at the user's request.
      run.details.classList.remove('is-failed');
      run.title.textContent = 'Yuki обрабатывает запрос';
      run.status.className = 'chat-run-indicator is-pending';
      run.description.textContent = state === 'queued' ? 'задача принята в локальную очередь' : 'выполняется локальный конвейер';
      return;
    }
    if (state === 'failed') {
      setChatMascotState('failed');
      run.details.open = false;
      run.details.classList.add('is-failed');
      run.title.textContent = 'Ответ не получен';
      run.status.className = 'chat-run-indicator is-failed';
      run.description.textContent = 'локальный API не подтвердил выполнение этапов';
      if (timeline) { timeline.open = false; run.content.append(timeline); }
      return;
    }

    const decomposition = normalizeDecomposition(response);
    // A direct answer has no process to inspect. Keep partial/failed runs and actual stage evidence visible.
    run.item.hidden = state === 'completed' && !isExplicitlyTruncated(response) && !subchats?.length && !decomposition && !timeline;
    if (run.item.hidden) {
      setChatMascotState('completed');
      return;
    }
    if (decomposition?.unable || decomposition?.localCapability === false) setChatMascotState('unable');
    else if (decomposition?.isComplex === true) setChatMascotState('complex');
    else setChatMascotState('completed');

    run.details.open = false;
    run.details.classList.remove('is-failed');
    run.title.textContent = state === 'partial' ? 'Получен частичный результат' : 'Обработка завершена';
    run.status.className = 'chat-run-indicator is-complete';
    const decompositionLabel = decomposition?.isComplex === true ? 'сложная задача' : decomposition?.isComplex === false ? 'простая задача' : 'статус получен';
    const scenario = response?.scenario;
    const source = typeof scenario?.source === 'string' ? scenario.source.toLowerCase() : scenario?.source;
    const scenarioLabel = scenario?.scenarioId
      ? source === 'manual' || source === 1 ? ` · сценарий вручную: ${scenario.scenarioId}`
        : source === 'automatic' || source === 2 ? ` · сценарий автоматически: ${scenario.scenarioId}`
          : ` · маршрут: ${scenario.scenarioId}`
      : source === 'projectfileupdate' || source === 0 ? ' · предпросмотр файлов'
          : '';
    run.description.textContent = `${state === 'partial' ? 'не все этапы завершены · ' : ''}${decompositionLabel} · этапов: ${subchats?.length || 0}${scenarioLabel}`;
    if (timeline) { timeline.open = false; run.content.append(timeline); }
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

  /** Publishes a terminal artifact into its own progress row, never treating it as the row itself. */
  const finishTaskRun = (run, artifact, snapshot) => {
    if (artifact?.message) {
      const assistantMessage = appendMessage('assistant', artifact.message);
      workspaceProjects?.appendReceipt(assistantMessage, artifact.workspaceProject);
      appendSlidePreview(assistantMessage, artifact.icons);
      appendIconPreviews(assistantMessage, artifact.icons);
      appendMermaidMetadata(assistantMessage, artifact.mermaid);
      appendChatAttachments(assistantMessage, artifact);
      appendResponseTruncation(assistantMessage, artifact);
      appendResponseCompletion(assistantMessage, artifact);
      updateChatRunStatus(run, normalizeTaskRunStatus(snapshot?.status) === 'complete' ? 'completed' : 'partial', artifact.subchats, artifact);
      if (artifact.context) renderChatContextBudget(artifact.context);
    } else {
      updateChatRunStatus(run, normalizeTaskRunStatus(snapshot?.status) === 'partial' ? 'partial' : 'failed');
    }
    chatTranscriptScroll.followLatest();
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
    const truncation = response?.truncation && typeof response.truncation === 'object'
      ? response.truncation
      : response?.outputTruncation && typeof response.outputTruncation === 'object' ? response.outputTruncation : null;
    const serverMessage = typeof truncation?.message === 'string' ? truncation.message.trim() : '';
    // The backend owns the reason and recovery guidance. Older payloads that contain only a
    // boolean stay visibly bounded by their content but do not receive a guessed explanation.
    if (!serverMessage) return;
    const note = document.createElement('section');
    note.className = 'response-truncation';
    note.setAttribute('role', 'status');
    const title = document.createElement('strong');
    title.textContent = 'Ответ сокращён';
    const description = document.createElement('p');
    description.textContent = serverMessage;
    if (hasChatAttachments(response)) description.append(' Прикреплённые файлы доступны отдельно, но не обязательно содержат полный ответ.');
    note.append(title, description);
    messageItem.append(note);
  };

  const appendResponseCompletion = (messageItem, response) => {
    const completion = response?.completion;
    const serverMessage = completion && typeof completion === 'object' && typeof completion.message === 'string'
      ? completion.message.trim()
      : '';
    const status = completion && typeof completion === 'object' && typeof completion.status === 'string'
      ? completion.status.trim()
      : '';
    const continuationsUsed = Number.isInteger(completion?.continuationsUsed) ? completion.continuationsUsed : null;
    const continuationCap = Number.isInteger(completion?.continuationCap) ? completion.continuationCap : null;
    // Do not add a client-authored recovery claim. A supplied completion state is still useful
    // when a server version has not added a message field yet.
    if (!serverMessage && !status) return;
    if (!serverMessage && status === 'complete' && (!continuationsUsed || continuationsUsed === 0)) return;
    const note = document.createElement('section');
    note.className = 'response-completion';
    note.setAttribute('role', 'status');
    if (serverMessage) {
      note.textContent = serverMessage;
    } else {
      note.textContent = `Состояние завершения: ${status}${continuationsUsed !== null && continuationCap !== null ? ` · продолжений: ${continuationsUsed}/${continuationCap}` : ''}.`;
    }
    messageItem.append(note);
  };

  // Chat sessions use a dedicated local API. A temporary list-load failure must
  // not hide the controls or turn the chat feature off: creating a fresh session
  // remains a safe recovery path, while browser history is never model context.
  const getChatSessionId = (session) => session?.id ?? session?.chatId ?? session?.sessionId ?? null;
  const pendingChatContextModes = new Map();
  let chatContextModeRevision = 0;
  const chatContextModeRevisions = new Map();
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
    chatContextAbort?.abort(); ++chatContextRequestSequence;
    window.clearTimeout(chatContextPreviewTimer);
    document.getElementById('chat-context-budget').hidden = true;
  };

  /** Shows estimated input usage as a short percent; exact counts and uncertainty remain in the disclosure. */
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
    const detail = hasNumbers
      ? `${format.format(used)} / ${format.format(budget)} токенов оценочного входа · ${percent}%`
      : 'Сервер не предоставил числовую оценку контекстного бюджета.';
    summary.textContent = hasNumbers ? `${percent}%` : 'Нет оценки';
    summary.title = detail;
    document.getElementById('chat-context-budget-detail').textContent = detail;
    meter.setAttribute('aria-valuetext', detail);
    meter.setAttribute('aria-valuenow', String(percent));
    fill.style.width = `${percent}%`;
    meter.classList.toggle('is-warning', percent >= 70);
    meter.classList.toggle('is-critical', percent >= 90);

    const serverNotice = typeof context.notice === 'string' ? context.notice.trim() : '';
    const historyNotice = context.historyIsAutomaticallySentToModel === false
      ? (workspaceProjects?.getSelectedId() ? 'История чата не добавлена; контекст выбранной папки учитывается отдельно.' : 'История этой сессии не отправляется модели автоматически: в текущем запросе передаётся только новое сообщение.')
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

  const renderChatSessionMessages = (chat, { preserveScroll = false } = {}) => {
    const list = document.getElementById('chat-messages');
    const empty = document.getElementById('chat-empty');
    const scrollBeforeRefresh = preserveScroll ? chatTranscriptScroll.snapshot() : null;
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
      if (role === 'assistant') appendResponseCompletion(item, message);
    });
    chatTranscriptScroll.restoreAfterRefresh(scrollBeforeRefresh);
  };

  /** Filters visible rows while keeping selected chat identity independent of the search result. */
  const renderChatSessions = () => {
    const selected = chatSessions.find(session => getChatSessionId(session) === selectedChatSessionId);
    const contextMode = document.getElementById('chat-context-mode');
    contextMode.value = selected?.contextMode === 'laboratory-graph' ? 'laboratory-graph' : 'recent';
    contextMode.disabled = !selected || pendingChatContextModes.has(selectedChatSessionId);
    if (contextMode.dataset.chatId !== (selectedChatSessionId || '')) {
      contextMode.dataset.chatId = selectedChatSessionId || '';
      document.getElementById('chat-context-mode-feedback').textContent = contextMode.value === 'laboratory-graph'
        ? 'Граф включён для этого чата. Приоритет не означает достоверность.'
        : 'Выбраны последние обмены и короткие выдержки старой истории.';
    }
    document.getElementById('chat-form').dataset.chatTitle = selected ? getChatSessionTitle(selected) : 'Новый чат';
    window.dispatchEvent(new Event('small-yuki:chat-context'));
    const list = document.getElementById('chat-session-list');
    list.replaceChildren();
    if (!chatSessions.length) {
      const empty = document.createElement('li');
      empty.className = 'chat-session-empty';
      empty.textContent = 'Сохранённых обычных чатов пока нет. Нажмите «Новый чат», чтобы начать отдельную сессию.';
      list.append(empty);
      return;
    }

    const query = (document.getElementById('chat-session-search')?.value ?? '').trim().toLocaleLowerCase();
    const visibleSessions = chatSessions.filter(session => getChatSessionTitle(session).toLocaleLowerCase().includes(query));
    if (!visibleSessions.length) {
      const empty = document.createElement('li'); empty.className = 'chat-session-empty'; empty.textContent = 'Чаты не найдены'; list.append(empty);
    }
    visibleSessions.forEach((session) => {
      const id = getChatSessionId(session);
      if (!id) return;
      const item = document.createElement('li');
      item.className = 'chat-session-item';
      const select = document.createElement('button');
      select.type = 'button';
      select.className = 'chat-session-select';
      select.setAttribute('aria-pressed', String(id === selectedChatSessionId));
      select.textContent = getChatSessionTitle(session);
      select.title = getChatSessionTitle(session);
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
    chatContextAbort?.abort();
    const controller = new AbortController(); chatContextAbort = controller;
    const suffix = pendingMessage ? `?message=${encodeURIComponent(pendingMessage)}` : '';
    try {
      const context = await requestJson(`/api/chats/${encodeURIComponent(chatId)}/context${suffix}`, { signal: controller.signal });
      if (requestSequence === chatContextRequestSequence && chatId === selectedChatSessionId) renderChatContextBudget(context);
    } catch {
      if (requestSequence === chatContextRequestSequence) clearChatContextBudget();
    }
  };

  /** Persists the choice for this chat only; stale responses cannot change another selected chat. */
  document.getElementById('chat-context-mode').addEventListener('change', async (event) => {
    const select = event.target;
    const chatId = selectedChatSessionId;
    const mode = select.value;
    if (!chatId) return;
    if (pendingChatContextModes.has(chatId)) { renderChatSessions(); return; }
    const requestToken = Symbol('context-mode-request');
    pendingChatContextModes.set(chatId, requestToken);
    select.disabled = true;
    const feedback = document.getElementById('chat-context-mode-feedback');
    feedback.textContent = 'Сохраняю режим истории…';
    try {
      const chat = await requestJson(`/api/chats/${encodeURIComponent(chatId)}/context-mode`, {
        method: 'PUT', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ mode })
      });
      if (pendingChatContextModes.get(chatId) !== requestToken) return;
      chatContextModeRevisions.set(chatId, ++chatContextModeRevision);
      const index = chatSessions.findIndex(session => getChatSessionId(session) === chatId);
      if (index >= 0) chatSessions[index] = chat;
      if (chatId !== selectedChatSessionId) return;
      feedback.textContent = mode === 'laboratory-graph'
        ? 'Граф включён для этого чата. Дополнительных вызовов модели нет. Приоритет не означает достоверность.'
        : 'Выбраны последние обмены и короткие выдержки старой истории.';
      await loadChatContextBudget(chatId, document.getElementById('chat-input').value);
    } catch (error) {
      if (chatId === selectedChatSessionId) feedback.textContent = `Режим не изменён: ${error.message}`;
    } finally {
      if (pendingChatContextModes.get(chatId) === requestToken) pendingChatContextModes.delete(chatId);
      if (chatId === selectedChatSessionId) renderChatSessions();
    }
  });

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
    const selectionGeneration = ++chatSelectionGeneration;
    selectedChatSessionId = chatId;
    chatDrafts?.select(chatId);
    ++chatDraftRevision;
    renderChatSessions();
    setChatSessionsFeedback('Открываю чат…');
    try {
      const chat = await requestJson(`/api/chats/${encodeURIComponent(chatId)}`);
      if (selectionGeneration !== chatSelectionGeneration || chatId !== selectedChatSessionId || currentRoute !== 'chat') return;
      renderChatSessionMessages(chat, { preserveScroll: options.preserveScroll === true });
      await loadChatContextBudget(chatId, document.getElementById('chat-input').value);
      if (selectionGeneration !== chatSelectionGeneration || chatId !== selectedChatSessionId || currentRoute !== 'chat') return;
      restorePendingTaskRun(chatId);
      setChatSessionsFeedback('');
    } catch (error) {
      if (selectionGeneration === chatSelectionGeneration && chatId === selectedChatSessionId && !options.silent) setChatSessionsFeedback(`Не удалось открыть чат: ${error.message}`);
    }
  };

  /** Restored success reloads persisted history once, avoiding a duplicate answer after reconnect. */
  const restorePendingTaskRun = (chatId) => {
    const id = chatId ? (() => { try { return window.sessionStorage.getItem(taskRunPendingKeyName(chatId)); } catch { return null; } })() : null;
    const key = id ? readTaskRunKey(id) : null;
    if (!id || !key || document.querySelector(`[data-task-run-id="${CSS.escape(id)}"]`)) return;
    const run = createChatRunStatus();
    updateChatRunStatus(run, 'running');
    attachTaskRunTimeline(run, { taskRun: { run: { id, chatId, status: 'running', events: [] }, capabilityKey: key } }, (artifact, snapshot) => {
      if (artifact?.message) {
        forgetPendingTaskRun(chatId, id);
        void selectChatSession(chatId, { preserveScroll: true, silent: true });
      } else finishTaskRun(run, artifact, snapshot);
    });
    run.details.dataset.taskRunId = id;
  };

  const loadChatSessions = async (options = {}) => {
    const container = document.getElementById('chat-sessions');
    const scopeGeneration = chatSelectionGeneration;
    const modeReadRevision = chatContextModeRevision;
    const projectId = workspaceProjects?.getSelectedId();
    try {
      if (projectId && !workspaceProjects.canListChats()) {
        chatSessionsAvailable = true; chatSessions = []; selectedChatSessionId = null;
        container.hidden = false; renderChatSessions(); clearChatContextBudget(); renderChatSessionMessages({ messages: [] });
        setChatSessionsFeedback('Проект недоступен. Обновите каталог проектов.'); return true;
      }
      const response = await requestJson(projectId ? `/api/chats?projectId=${encodeURIComponent(projectId)}` : '/api/chats');
      if (scopeGeneration !== chatSelectionGeneration || (workspaceProjects?.getSelectedId() ?? null) !== (projectId ?? null)) return true;
      chatSessionsAvailable = true;
      const incoming = getChatSessions(response).filter((session) => getChatSessionId(session));
      // A list GET begun before an accepted PUT cannot undo that newer local mode receipt.
      chatSessions = incoming.map(session => {
        const id = getChatSessionId(session);
        if ((chatContextModeRevisions.get(id) ?? 0) <= modeReadRevision) return session;
        const current = chatSessions.find(item => getChatSessionId(item) === id);
        return current ? { ...session, contextMode: current.contextMode } : session;
      });
      container.hidden = false;
      const responseSelected = getChatSessionId(response?.selectedChat ?? response?.activeChat);
      const nextSelected = chatSessions.some((session) => getChatSessionId(session) === selectedChatSessionId)
        ? selectedChatSessionId
        : responseSelected ?? getChatSessionId(chatSessions[0]);
      renderChatSessions();
      if (nextSelected && (nextSelected !== selectedChatSessionId || options.refreshSelected === true)) {
        await selectChatSession(nextSelected, { silent: true, preserveScroll: nextSelected === selectedChatSessionId });
      }
      else if (!nextSelected) {
        clearChatContextBudget();
        renderChatSessionMessages({ messages: [] });
      }
      return true;
    } catch (error) {
      if (scopeGeneration !== chatSelectionGeneration || (workspaceProjects?.getSelectedId() ?? null) !== (projectId ?? null)) return true;
      // Do not mistake a transient request failure for an unavailable feature.
      // Keeping the control available lets the user create a new session or
      // refresh the list once the local server is reachable again.
      chatSessionsAvailable = true;
      container.hidden = false;
      renderChatSessions();
      clearChatContextBudget();
      setChatSessionsFeedback(`Не удалось загрузить список чатов: ${error.message}. Можно создать новый чат или обновить список.`);
      return false;
    }
  };

  const createChatSession = async () => {
    if (chatSessionsAvailable !== true) return;
    const button = document.getElementById('new-chat-session');
    button.disabled = true;
    setChatSessionsFeedback('Создаю новый чат…');
    try {
      if (workspaceProjects && !workspaceProjects.canSubmit()) throw new Error('Проект недоступен или находится в архиве.');
      const projectId = workspaceProjects?.getSelectedId();
      const selectionGeneration = chatSelectionGeneration;
      const created = await requestJson('/api/chats', { method: 'POST', headers: { 'content-type': 'application/json' },
        body: projectId ? JSON.stringify({ projectId }) : '{}' });
      if (selectionGeneration !== chatSelectionGeneration || (workspaceProjects?.getSelectedId() ?? null) !== (projectId ?? null)) return;
      const chat = created?.chat ?? created;
      const id = getChatSessionId(chat);
      if (!id) throw new Error('API не вернул идентификатор нового чата.');
      ++chatSelectionGeneration;
      selectedChatSessionId = id;
      chatDrafts?.select(id);
      // POST already returned the durable session. Show it immediately so a
      // temporary list refresh cannot make a successfully created chat vanish.
      const localSession = {
        id,
        title: getChatSessionTitle(chat),
        createdAt: chat?.createdAt,
        updatedAt: chat?.updatedAt ?? chat?.createdAt
      };
      chatSessions = [localSession, ...chatSessions.filter((session) => getChatSessionId(session) !== id)];
      renderChatSessions();
      const refreshed = await loadChatSessions();
      if (refreshed) await selectChatSession(id, { silent: true });
      else renderChatSessionMessages({ messages: [] });
      document.getElementById('chat-input').focus();
      setChatSessionsFeedback(refreshed
        ? 'Создан новый обычный чат.'
        : 'Чат создан. Список временно недоступен; обновите его, чтобы открыть сохранённые сообщения.');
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
      chatDrafts?.remove(chatId);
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
    const scrollBeforeRefresh = chatTranscriptScroll.snapshot();
    list.replaceChildren();
    const chatEntries = entries.filter((entry) => entry.operation === 'chat' || entry.operation === 'orchestrated-task').reverse();
    document.getElementById('chat-empty').hidden = chatEntries.length > 0;
    chatEntries.forEach((entry) => {
      appendMessage('user', entry.input, entry.createdAt);
      const assistant = appendMessage('assistant', entry.output, entry.createdAt);
      appendChatAttachments(assistant, entry);
      appendResponseTruncation(assistant, { outputTruncated: entry.outputTruncated, truncation: entry.outputTruncation, attachments: entry.attachments ?? entry.artifacts });
      appendResponseCompletion(assistant, entry);
    });
    chatTranscriptScroll.restoreAfterRefresh(scrollBeforeRefresh);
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
      appendHistoryProcess(details, entry.process);
      const historicalIcons = toHistoryIconGeneration(entry.icons);
      if (historicalIcons) appendIconPreviews(details, historicalIcons);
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

  const toHistoryIconGeneration = (icons) => {
    const variants = Array.isArray(icons?.variants) ? icons.variants : [];
    if (variants.length < 2 || variants.length > 3) return null;
    const encoded = variants.map((variant) => {
      if (typeof variant?.svg !== 'string' || !variant.svg.startsWith('<svg') || variant.svg.length > 80_000) return null;
      const bytes = new TextEncoder().encode(variant.svg);
      let binary = '';
      for (let offset = 0; offset < bytes.length; offset += 8192) binary += String.fromCharCode(...bytes.subarray(offset, offset + 8192));
      return { ...variant, previewDataUri: `data:image/svg+xml;base64,${btoa(binary)}` };
    });
    return encoded.every(Boolean) ? { variants: encoded, profileId: icons.profileId || 'minimal' } : null;
  };

  const appendHistoryProcess = (container, process) => {
    if (!process || process.formatId !== 'interaction-process/v1' || !Array.isArray(process.stages)) return;
    const section = document.createElement('section');
    section.className = 'history-process';
    const heading = document.createElement('strong'); heading.textContent = 'Процесс выполнения';
    const coverage = process.coverage && typeof process.coverage === 'object' ? process.coverage : {};
    const accounting = document.createElement('p'); accounting.className = 'muted';
    accounting.textContent = `Статус: ${taskRunStatusLabel(process.status)}. Этапов: ${Number(coverage.planned) || process.stages.length}; готово: ${Number(coverage.completed) || 0}.`;
    const stages = document.createElement('ol'); stages.className = 'task-run-unit-list';
    process.stages.forEach((stage, index) => {
      const item = document.createElement('li'); item.className = `task-run-stage is-${stageStatusClass(stage?.status)}`;
      const label = document.createElement('strong'); label.textContent = typeof stage?.label === 'string' ? stage.label : `Этап ${index + 1}`;
      const status = document.createElement('span'); status.textContent = taskRunUnitStatusLabel(stage?.status);
      item.append(label, status); stages.append(item);
    });
    section.append(heading, accounting, stages);
    const subtasks = Array.isArray(process.subtasks) ? process.subtasks : [];
    if (subtasks.length) {
      const subtaskHeading = document.createElement('strong'); subtaskHeading.textContent = 'Подзадачи';
      const list = document.createElement('ul'); list.className = 'task-run-artifact-list';
      subtasks.forEach((subtask, index) => { const item = document.createElement('li'); item.textContent = `${typeof subtask?.label === 'string' ? subtask.label : `Подзадача ${index + 1}`} — ${taskRunUnitStatusLabel(subtask?.status)}`; list.append(item); });
      section.append(subtaskHeading, list);
    }
    const artifacts = safeTaskRunArtifacts(process.artifacts).filter((artifact) => artifact.available === true || artifact.status === 'available');
    if (artifacts.length) {
      const artifactHeading = document.createElement('strong'); artifactHeading.textContent = 'Артефакты процесса';
      const list = document.createElement('ul'); list.className = 'task-run-artifact-list';
      artifacts.forEach((artifact) => { const item = document.createElement('li'); item.className = 'is-available'; item.textContent = artifact.label; list.append(item); });
      section.append(artifactHeading, list);
    }
    container.append(section);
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

  const setIconProfilesFeedback = (message, isError = false) => {
    const feedback = document.getElementById('icon-profiles-feedback');
    feedback.textContent = message;
    feedback.classList.toggle('form-feedback-error', isError);
  };

  const updateChatIconProfiles = (profiles) => {
    const select = document.getElementById('chat-icon-profile');
    const selected = select.value || 'minimal';
    select.replaceChildren();
    (Array.isArray(profiles) ? profiles : []).forEach((profile) => {
      const option = document.createElement('option');
      option.value = profile.id;
      option.textContent = profile.name || profile.id;
      select.append(option);
    });
    select.value = [...select.options].some((option) => option.value === selected) ? selected : 'minimal';
    revealRelevantIconOptions();
  };

  const createIconProfileEditor = (profile = {}, isBuiltIn = false) => {
    const editor = document.createElement('fieldset');
    editor.className = 'icon-profile-editor';
    editor.dataset.iconProfile = '';
    editor.dataset.builtIn = isBuiltIn ? 'true' : 'false';
    const legend = document.createElement('legend');
    legend.textContent = isBuiltIn ? `Встроенный: ${profile.name || profile.id}` : 'Пользовательский профиль';
    const makeInput = (field, label, value, options = {}) => {
      const wrapper = document.createElement('label');
      wrapper.className = 'icon-profile-field';
      const title = document.createElement('span');
      title.textContent = label;
      const input = document.createElement(options.select ? 'select' : 'input');
      input.dataset.iconProfileField = field;
      input.disabled = isBuiltIn;
      if (options.select) {
        options.select.forEach(([id, text]) => {
          const option = document.createElement('option'); option.value = id; option.textContent = text; input.append(option);
        });
        input.value = value || options.select[0][0];
      } else {
        input.type = options.type || 'text'; input.value = value ?? ''; input.maxLength = options.maxLength || 48;
        if (options.min !== undefined) input.min = String(options.min);
        if (options.max !== undefined) input.max = String(options.max);
        if (options.step !== undefined) input.step = String(options.step);
      }
      wrapper.append(title, input);
      return wrapper;
    };
    editor.append(legend,
      makeInput('id', 'ID', profile.id, { maxLength: 32 }),
      makeInput('name', 'Название', profile.name, { maxLength: 48 }),
      makeInput('palette', 'Палитра', profile.palette, { select: [['mono', 'Монохром'], ['ocean', 'Океан'], ['sunset', 'Закат']] }),
      makeInput('strokeWidth', 'Линия', profile.strokeWidth ?? 2, { type: 'number', min: 1, max: 8, step: 1 }));
    const rounded = document.createElement('label');
    rounded.className = 'toggle icon-profile-rounded';
    const check = document.createElement('input');
    check.type = 'checkbox'; check.dataset.iconProfileField = 'rounded'; check.checked = profile.rounded === true; check.disabled = isBuiltIn;
    const copy = document.createElement('span'); copy.textContent = 'Скруглённые углы';
    rounded.append(check, copy); editor.append(rounded);
    if (!isBuiltIn) {
      const remove = document.createElement('button');
      remove.type = 'button'; remove.className = 'button button-danger button-small'; remove.textContent = 'Удалить';
      remove.addEventListener('click', () => { editor.remove(); setIconProfilesFeedback('Изменение не сохранено. Нажмите «Сохранить профили».'); });
      editor.append(remove);
    }
    return editor;
  };

  const renderIconProfiles = (profiles) => {
    const list = document.getElementById('icon-profiles-list');
    list.replaceChildren();
    const values = Array.isArray(profiles) ? profiles : [];
    values.filter((profile) => profile.isBuiltIn === true).forEach((profile) => list.append(createIconProfileEditor(profile, true)));
    values.filter((profile) => profile.isBuiltIn !== true).forEach((profile) => list.append(createIconProfileEditor(profile)));
    updateChatIconProfiles(values);
  };

  const loadIconProfiles = async () => {
    try {
      const snapshot = await requestJson('/api/icon-style-profiles');
      iconProfilesConfiguration = { revision: snapshot?.revision || null, maxCustomProfiles: snapshot?.maxCustomProfiles || 20 };
      renderIconProfiles(snapshot?.profiles);
      setIconProfilesFeedback('');
    } catch (error) {
      renderIconProfiles([{ id: 'minimal', name: 'Минималистичный', isBuiltIn: true, palette: 'mono', strokeWidth: 2, rounded: false }]);
      setIconProfilesFeedback(`Не удалось прочитать профили: ${error.message}`, true);
    }
  };

  const setSelfLearningSkillsFeedback = (text, isError = false) => {
    const feedback = document.getElementById('self-learning-skills-feedback');
    if (!feedback) return;
    feedback.textContent = text;
    feedback.classList.toggle('is-error', isError);
  };

  const selfLearningSkillsState = { revision: null, usageRevision: null };

  const formatSkillUsage = (skill) => {
    const count = Number(skill.useCount || 0);
    const lastUsed = skill.lastUsedAtUtc ? new Date(skill.lastUsedAtUtc).toLocaleString('ru-RU') : 'ещё не использовался';
    return `Использований: ${count}. Последний раз: ${lastUsed}.`;
  };

  const deleteSelfLearningSkill = async (skillId) => {
    if (!window.confirm(`Удалить навык «${skillId}»? Это действие необратимо.`)) return;
    setSelfLearningSkillsFeedback('Удаляю навык…');
    try {
      const query = selfLearningSkillsState.revision ? `?expectedRevision=${encodeURIComponent(selfLearningSkillsState.revision)}` : '';
      const snapshot = await requestJson(`/api/self-learning-skills/${encodeURIComponent(skillId)}${query}`, { method: 'DELETE' });
      renderSelfLearningSkills(snapshot);
      setSelfLearningSkillsFeedback(`Навык «${skillId}» удалён.`);
    } catch (error) {
      setSelfLearningSkillsFeedback(`Не удалось удалить навык: ${error.message}`, true);
    }
  };

  const renderSelfLearningSkills = (snapshot) => {
    selfLearningSkillsState.revision = snapshot?.revision || null;
    selfLearningSkillsState.usageRevision = snapshot?.usageRevision || null;
    const list = document.getElementById('self-learning-skills-list');
    if (!list) return;
    list.replaceChildren();
    const skills = Array.isArray(snapshot?.skills) ? snapshot.skills : [];
    if (!skills.length) {
      const empty = document.createElement('li');
      empty.className = 'muted';
      empty.textContent = 'Каталог навыков пуст.';
      list.append(empty);
      return;
    }
    skills.forEach((skill) => {
      const item = document.createElement('li');
      item.className = `self-learning-skill-card${skill.isSelfLearned ? ' is-learned' : ''}`;
      const header = document.createElement('header');
      const title = document.createElement('h3');
      title.textContent = skill.title || skill.id;
      const badge = document.createElement('span');
      badge.className = `self-learning-skill-badge${skill.isSelfLearned ? ' is-learned' : ''}`;
      badge.textContent = skill.isSelfLearned ? 'самообучение' : 'встроенный';
      header.append(title, badge);
      const description = document.createElement('p');
      description.textContent = `${skill.description || ''} (${skill.kind || 'prompt'})`;
      const usage = document.createElement('p');
      usage.className = 'self-learning-skill-usage';
      usage.textContent = formatSkillUsage(skill);
      const triggers = document.createElement('ul');
      triggers.className = 'self-learning-skill-triggers';
      (Array.isArray(skill.triggerPhrases) ? skill.triggerPhrases : []).forEach((phrase) => {
        const trigger = document.createElement('li');
        trigger.textContent = phrase;
        triggers.append(trigger);
      });
      const actions = document.createElement('div');
      actions.className = 'self-learning-skill-actions';
      if (skill.isSelfLearned) {
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'button button-danger button-small';
        remove.textContent = 'Удалить';
        remove.addEventListener('click', () => deleteSelfLearningSkill(skill.id));
        actions.append(remove);
      }
      item.append(header, description, usage, triggers, actions);
      list.append(item);
    });
    setSelfLearningSkillsFeedback(
      `Встроенные: ${snapshot?.builtinSkillsDirectory || '—'}. Самообучение: ${snapshot?.selfLearningSkillsDirectory || '—'}. Навыков: ${skills.length}.`
    );
  };

  const loadSelfLearningSkills = async () => {
    try {
      const snapshot = await requestJson('/api/self-learning-skills');
      renderSelfLearningSkills(snapshot);
    } catch (error) {
      renderSelfLearningSkills({ skills: [] });
      setSelfLearningSkillsFeedback(`Не удалось прочитать навыки самообучения: ${error.message}`, true);
    }
  };

  const readCustomIconProfiles = () => [...document.querySelectorAll('[data-icon-profile]')]
    .filter((editor) => editor.dataset.builtIn !== 'true')
    .map((editor) => {
      const field = (name) => editor.querySelector(`[data-icon-profile-field="${name}"]`);
      return { id: field('id').value.trim(), name: field('name').value.trim(), palette: field('palette').value, strokeWidth: Number(field('strokeWidth').value), rounded: field('rounded').checked };
    });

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
      return `${server.id || 'сервер без ID'} — ${tools}; без runtime-профиля.`;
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

  /** Offers the existing protected file preview; a chat response never applies files by itself. */
  const appendMcpWorkflowPreview = (message, workflow) => {
    if (!workflow?.proposal) return;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'button button-secondary';
    button.textContent = 'Посмотреть файлы сайта';
    button.addEventListener('click', async () => {
      await showRoute('builder', true, true);
      renderSimpleAppProposal(workflow.proposal);
    });
    message.append(button);
  };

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
    summary.textContent = (proposal.summary || proposal.description || 'Yuki подготовил план файлов. Проверьте его до записи.') +
      (proposal.workspaceRoot ? ` Папка рабочего проекта: ${proposal.workspaceRoot}` : '');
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
        if (typeof file !== 'string' && file.preview) {
          const details = document.createElement('details');
          const previewSummary = document.createElement('summary');
          previewSummary.textContent = 'Предпросмотр изменений';
          const preview = document.createElement('pre');
          preview.textContent = file.preview;
          details.append(previewSummary, preview);
          item.append(details);
        }
        files.append(item);
      });
    }
    checkbox.checked = false;
    document.getElementById('apply-simple-app').disabled = true;
    panel.scrollIntoView({ block: 'start', behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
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
    const scrollBeforeRefresh = projectTranscriptScroll.snapshot();
    list.replaceChildren();
    (Array.isArray(messages) ? messages : []).forEach((message) => {
      const item = document.createElement('li');
      item.className = `message is-${message.role === 'user' ? 'user' : 'assistant'}`;
      const meta = document.createElement('span');
      meta.className = 'message-meta';
      meta.textContent = `${message.role === 'user' ? 'Вы' : 'small-yuki'} · ${formatTime(message.createdAt)}`;
      const body = document.createElement('div');
      body.className = 'message-body';
      if (message.role === 'assistant') {
        body.classList.add('is-markdown');
        renderMarkdown(body, message.content);
      } else {
        body.textContent = message.content;
      }
      item.append(meta, body);
      if (message.wasTruncated) appendResponseTruncation(item, message);
      appendResponseCompletion(item, message);
      list.append(item);
    });
    projectTranscriptScroll.restoreAfterRefresh(scrollBeforeRefresh);
  };

  const renderProjectRevisionProposal = (proposal) => {
    currentProjectRevisionProposal = proposal;
    const panel = document.getElementById('project-revision-proposal');
    const list = document.getElementById('project-revision-files');
    const checkbox = document.getElementById('project-revision-approved');
    panel.hidden = false;
    document.getElementById('project-revision-status').className = 'status-badge status-badge-neutral';
    document.getElementById('project-revision-status').textContent = 'Ожидает подтверждения';
    document.getElementById('project-revision-summary').textContent = proposal.summary || 'Yuki подготовила изменения файлов для проверки.';
    list.replaceChildren();
    const files = getSimpleAppFiles(proposal);
    if (!files.length) {
      currentProjectRevisionProposal = null;
      const item = document.createElement('li');
      item.textContent = 'Backend не вернул список изменений. Применение заблокировано.';
      list.append(item);
    } else {
      files.forEach((file) => {
        const item = document.createElement('li');
        const path = document.createElement('code');
        path.textContent = file.path || 'Файл без пути';
        const purpose = document.createElement('small');
        purpose.textContent = file.purpose || file.operation || 'Будет обновлён в рабочем каталоге.';
        item.append(path, purpose);
        if (file.preview) {
          const details = document.createElement('details');
          const summary = document.createElement('summary');
          summary.textContent = 'Предпросмотр изменений';
          const preview = document.createElement('pre');
          preview.textContent = file.preview;
          details.append(summary, preview);
          item.append(details);
        }
        list.append(item);
      });
    }
    checkbox.checked = false;
    document.getElementById('apply-project-revision').disabled = true;
    document.getElementById('project-revision-feedback').textContent = '';
    panel.scrollIntoView({ block: 'nearest', behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
  };

  const showProject = (project) => {
    if (currentProject?.id !== project.id) {
      currentProjectRevisionProposal = null;
      document.getElementById('project-revision-proposal').hidden = true;
    }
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
    detail.scrollIntoView({ block: 'start', behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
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
      empty.textContent = 'Серверов пока нет. Добавьте доверенный локальный stdio MCP-процесс.';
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

  const extensionStatusText = (status) => ({ enabled: 'Включено', disabled: 'Выключено', 'restart-required': 'Нужен перезапуск', invalid: 'Не прошло проверку' }[status] || 'Неизвестно');
  const extensionStatusBadgeClass = (extension) => extension.status === 'restart-required'
    ? 'status-badge-restart'
    : extension.isEnabled ? 'status-badge-enabled' : 'status-badge-neutral';

  const renderExtensions = (extensions) => {
    const list = document.getElementById('extensions-list');
    const summary = document.getElementById('extensions-summary');
    const packages = Array.isArray(extensions) ? extensions : [];
    const enabledCount = packages.filter((extension) => extension.isEnabled).length;
    const restartCount = packages.filter((extension) => extension.restartRequired === true).length;
    summary.textContent = !packages.length ? 'Нет пакетов' : restartCount ? `Нужен перезапуск: ${restartCount}` : `${enabledCount} из ${packages.length} включено`;
    summary.className = `status-badge ${restartCount ? 'status-badge-restart' : enabledCount ? 'status-badge-enabled' : 'status-badge-neutral'}`;
    list.replaceChildren();
    if (!packages.length) {
      const empty = document.createElement('li');
      empty.className = 'extension-card muted';
      empty.textContent = 'Проверенных локальных расширений пока нет.';
      list.append(empty);
      return;
    }
    packages.forEach((extension) => {
      const item = document.createElement('li');
      item.className = 'extension-card';
      const heading = document.createElement('div');
      heading.className = 'extension-card-heading';
      const title = document.createElement('h3');
      title.textContent = extension.name || extension.id || 'Расширение';
      const badge = document.createElement('span');
      badge.className = `status-badge ${extensionStatusBadgeClass(extension)}`;
      badge.textContent = extensionStatusText(extension.status);
      heading.append(title, badge);
      const details = document.createElement('p');
      details.className = 'muted';
      const source = extension.isFirstParty ? 'встроенное' : 'локальное';
      details.textContent = `${extension.id || '—'} · v${extension.version || '—'} · ${source}`;
      const description = document.createElement('p');
      description.textContent = extension.description || 'Описание не предоставлено.';
      const capabilities = document.createElement('p');
      capabilities.className = 'extension-capabilities';
      const names = Array.isArray(extension.capabilities) && extension.capabilities.length ? extension.capabilities.join(', ') : 'нет заявленных возможностей';
      capabilities.textContent = `Возможности: ${names}`;
      item.append(heading, details, description, capabilities);
      if (extension.restartRequired === true) {
        const restart = document.createElement('p');
        restart.className = 'extension-restart-note';
        restart.textContent = extension.isEnabled
          ? 'Расширение будет доступно после перезапуска small-yuki. Текущий процесс ещё не использует его.'
          : 'Расширение перестанет быть доступно после перезапуска small-yuki. Текущий процесс ещё сохраняет прежнее состояние.';
        item.append(restart);
      }
      if (extension.isFirstParty) {
        const fixed = document.createElement('p');
        fixed.className = 'muted';
        fixed.textContent = 'Встроенное расширение всегда включено.';
        item.append(fixed);
      } else if (extension.status !== 'invalid') {
        const toggle = document.createElement('label');
        toggle.className = 'toggle extension-toggle';
        const input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = extension.isEnabled === true;
        input.setAttribute('aria-label', `${input.checked ? 'Выключить' : 'Включить'} ${extension.name || extension.id}`);
        const label = document.createElement('span');
        const labelTitle = document.createElement('strong');
        labelTitle.textContent = input.checked ? 'Расширение включено' : 'Расширение выключено';
        const labelHint = document.createElement('small');
        labelHint.textContent = 'Меняет только локальное состояние; код не скачивается и не запускается.';
        label.append(labelTitle, labelHint);
        toggle.append(input, label);
        input.addEventListener('change', async () => {
          input.disabled = true;
          try {
            const stateChange = await requestJson(`/api/extensions/${encodeURIComponent(extension.id)}/enabled`, {
              method: 'PUT',
              headers: { 'content-type': 'application/json' },
              body: JSON.stringify({ enabled: input.checked })
            });
            document.getElementById('extensions-feedback').textContent = stateChange?.restartRequired
              ? `Состояние «${extension.name || extension.id}» сохранено. Перезапустите small-yuki, чтобы применить его.`
              : `Состояние «${extension.name || extension.id}» сохранено.`;
            await loadExtensions();
          } catch (error) {
            input.checked = !input.checked;
            document.getElementById('extensions-feedback').textContent = `Состояние не изменено: ${error.message}`;
          } finally {
            input.disabled = false;
          }
        });
        item.append(toggle);
      } else {
        const invalid = document.createElement('p');
        invalid.className = 'muted';
        invalid.textContent = 'Пакет отключён до исправления локальной проверки.';
        item.append(invalid);
      }
      list.append(item);
    });
  };

  const loadExtensions = async () => {
    const feedback = document.getElementById('extensions-feedback');
    try {
      renderExtensions(await requestJson('/api/extensions'));
      feedback.textContent = 'Показаны только проверенные локальные манифесты; содержимое пакетов не раскрывается. Изменения включения применяются после перезапуска.';
    } catch (error) {
      renderExtensions([]);
      feedback.textContent = `Не удалось прочитать локальные расширения: ${error.message}`;
    }
  };

  /** Refreshes readiness and setup from one probe without repeating live-region announcements. */
  const updateHealth = async () => {
    const state = document.getElementById('runtime-state');
    try {
      const health = await requestJson('/api/runtime-status');
      const setup = health.modelSetup;
      window.SmallYukiModels?.update(health.modelSelection);
      renderModelSetupBanner(setup);
      const queue = health.modelQueue;
      const canChat = setup?.canChat ?? health.llamaServerReachable;
      state.classList.toggle('is-ready', canChat);
      state.classList.toggle('is-offline', !canChat);
      const message = setup && !canChat
        ? setup.message
        : `${health.llamaServerReachable ? (health.modelSelection?.models?.find(model => model.id === health.modelSelection.activeId)?.name || 'Модель готова') : 'llama-server не запущен'} · очередь ${queue.waiting}, активно ${queue.active}/${queue.limit}`;
      if (state.textContent !== message) state.textContent = message;
      const sendButton = document.getElementById('send-message');
      if (sendButton && sendButton.textContent === 'Отправить') sendButton.disabled = !canChat;
    } catch {
      state.classList.remove('is-ready');
      state.classList.add('is-offline');
      renderModelSetupBanner({ phase: 'Failed', canChat: false, message: 'Статус сервера модели недоступен. Проверьте запуск приложения.' });
      const message = 'Статус runtime недоступен';
      if (state.textContent !== message) state.textContent = message;
    }
  };

  const renderModelSetupBanner = (setup) => {
    window.SmallYukiModelSetup = setup;
    window.SmallYukiModelLoader?.update(setup);
    const banner = document.getElementById('model-setup-banner');
    const title = document.getElementById('model-setup-banner-title');
    const message = document.getElementById('model-setup-banner-message');
    const progress = document.getElementById('model-setup-progress');
    if (!banner || !title || !message || !progress) return;
    if (!setup || setup.canChat) {
      banner.hidden = true;
      progress.hidden = true;
      return;
    }

    banner.hidden = false;
    let titleText = 'Подготовка локальной модели';
    if (setup.phase === 'Downloading') titleText = `Скачиваю ${setup.fileName}`;
    if (setup.phase === 'StartingServer') titleText = 'Модель запускается, подождите';
    if (setup.phase === 'Failed' || setup.phase === 'MissingServer') titleText = 'Не удалось запустить модель';
    if (title.textContent !== titleText) title.textContent = titleText;
    if (message.textContent !== setup.message) message.textContent = setup.message;
    if (setup.phase === 'Downloading' && setup.percentComplete != null) {
      progress.hidden = false;
      if (!progress.hasAttribute('value') || progress.value !== setup.percentComplete) progress.value = setup.percentComplete;
      const progressText = `${setup.percentComplete}%`;
      if (progress.textContent !== progressText) progress.textContent = progressText;
    } else {
      progress.hidden = true;
      progress.removeAttribute('value');
    }
  };

  const isSlideRequestText = (text) => /^\/slide\s+/i.test(text.trim()) || /^(?:можешь\s+)?(?:создай|создать|сделай|сгенерируй)\s+(?:слайд|slide)\b/i.test(text.trim());

  const isIconRequestText = (text) => {
    const trimmed = text.trim();
    if (/^\/icon2?\s+/i.test(trimmed)) return true;
    if (isSlideRequestText(trimmed)) return true;
    return /^(?:можешь\s+)?(?:создай|создать|сгенерируй)\s+иконку(?:\s*[-:]\s*|\s+)/i.test(trimmed);
  };

  /** Reveal advanced icon controls when relevant without resetting their values or hiding a custom choice. */
  const revealRelevantIconOptions = () => {
    const input = document.getElementById('chat-input');
    const profile = document.getElementById('chat-icon-profile');
    const strict = document.getElementById('chat-icon-strict');
    if (isIconRequestText(input.value) || (profile.value && profile.value !== 'minimal') || !strict.checked) {
      document.getElementById('chat-icon-options').open = true;
      document.getElementById('chat-composer-options').open = true;
    }
  };
  document.getElementById('chat-icon-profile').addEventListener('change', revealRelevantIconOptions);
  document.getElementById('chat-icon-strict').addEventListener('change', revealRelevantIconOptions);

  document.querySelectorAll('[data-route]').forEach((link) => link.addEventListener('click', (event) => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || link.target) return;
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
    // Native requestSubmit and keyboard shortcuts must respect the same busy/offline state as Send.
    if (activeNormalChatRequest || button.disabled) return;
    if (workspaceProjects && !workspaceProjects.canSubmit()) {
      appendMessage('error', 'Проект недоступен или находится в архиве. Обновите каталог или восстановите проект.'); return;
    }
    const message = input.value.trim();
    if (!message) return;
    if (document.getElementById('chat-mode')?.value === 'fast' && !workspaceProjects?.getSelectedId()) {
      if (!window.SmallYukiMiniAssistant) { appendMessage('error', 'Быстрый режим недоступен. Обновите страницу.'); return; }
      const submittedChatId = selectedChatSessionId;
      await window.SmallYukiMiniAssistant.submit(message, {
        appendMessage, followLatest: () => chatTranscriptScroll.followLatest(), setState: setChatMascotState,
        isCurrent: () => currentRoute === 'chat' && selectedChatSessionId === submittedChatId
      });
      return;
    }
    const requestToken = Symbol('normal-chat-request');
    activeNormalChatRequest = requestToken;
    const submittedChatId = selectedChatSessionId;
    const submittedSelection = chatSelectionGeneration;
    const submittedDraftRevision = chatDraftRevision;
    const isCurrentSubmission = () => currentRoute === 'chat' && selectedChatSessionId === submittedChatId && chatSelectionGeneration === submittedSelection;
    appendMessage('user', message);
    const run = createChatRunStatus();
    const isIconRequest = isIconRequestText(message);
    if (isIconRequest) run.description.textContent = isSlideRequestText(message)
      ? 'слайд: текст, иконка и SVG-компоновка'
      : 'генерация иконки: декомпозиция и SVG-варианты';
    chatTranscriptScroll.followLatest();
    if (chatDrafts) chatDrafts.clear(); else input.value = '';
    input.focus();
    button.disabled = true;
    button.textContent = 'Думаю…';
    try {
      const chatId = chatSessionsAvailable === true ? selectedChatSessionId : null;
      const iconProfileId = document.getElementById('chat-icon-profile').value || 'minimal';
      const payload = { message, iconProfileId };
      if (chatId) payload.chatId = chatId;
      if (workspaceProjects?.getSelectedId()) payload.projectId = workspaceProjects.getSelectedId();
      if (isIconRequest) {
        payload.iconVariantCount = message.trimStart().toLowerCase().startsWith('/icon2 ') || isSlideRequestText(message) ? 2 : 3;
        payload.iconStrictSilhouette = document.getElementById('chat-icon-strict')?.checked !== false;
      }
      const response = await requestJson('/api/chat', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const admission = getTaskRunAdmission(response);
      if (admission) retainTaskRunAdmission(admission);
      if (!isCurrentSubmission()) {
        if (admission) {
          // Refresh can replace the row before admission arrives; attach a current owner to the retained receipt.
          run.details.closest('.message')?.remove();
          if (currentRoute === 'chat' && admission.run.chatId === selectedChatSessionId)
            restorePendingTaskRun(admission.run.chatId);
        } else {
          // A direct answer may finish after Refresh too. Re-read persisted history instead of appending to a replaced transcript.
          const responseChatId = response.chatId ?? response.sessionId;
          if (currentRoute === 'chat' && responseChatId === selectedChatSessionId)
            await selectChatSession(responseChatId, { preserveScroll: true, silent: true });
        }
        return;
      }
      if (admission) {
        updateChatRunStatus(run, 'running', [], response);
        attachTaskRunTimeline(run, response, (artifact, snapshot) => finishTaskRun(run, artifact, snapshot));
        chatTranscriptScroll.followLatest();
      } else {
        const assistantMessage = appendMessage('assistant', response.message);
        appendMcpWorkflowPreview(assistantMessage, response.mcpWorkflow);
        workspaceProjects?.appendReceipt(assistantMessage, response.workspaceProject);
        appendSlidePreview(assistantMessage, response.icons);
        appendIconPreviews(assistantMessage, response.icons);
        appendMermaidMetadata(assistantMessage, response.mermaid);
        appendChatAttachments(assistantMessage, response);
        appendResponseTruncation(assistantMessage, response);
        appendResponseCompletion(assistantMessage, response);
        updateChatRunStatus(run, 'completed', response.subchats, response);
        attachTaskRunTimeline(run, response);
        chatTranscriptScroll.followLatest();
        if (response.context) renderChatContextBudget(response.context);
      }
      const responseChatId = response.chatId ?? response.sessionId;
      if (chatSessionsAvailable === true && responseChatId) {
        selectedChatSessionId = responseChatId;
        chatDrafts?.bind(responseChatId);
        await loadChatSessions();
      }
    } catch (error) {
      if (!isCurrentSubmission()) return;
      if (input.value === '' && chatDraftRevision === submittedDraftRevision) input.value = message;
      updateChatRunStatus(run, 'failed');
      appendMessage('error', error.message);
      chatTranscriptScroll.followLatest();
    } finally {
      if (activeNormalChatRequest === requestToken) {
        activeNormalChatRequest = null;
        button.disabled = false;
        button.textContent = 'Отправить';
        scheduleHealthUpdate();
      }
    }
  });

  document.getElementById('chat-input').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && (event.metaKey || event.ctrlKey) && !document.getElementById('send-message').disabled) document.getElementById('chat-form').requestSubmit();
  });
  document.getElementById('refresh-chat').addEventListener('click', async () => {
    if (!(await loadChatSessions({ refreshSelected: true })) && !workspaceProjects?.getSelectedId()) await loadHistory();
  });
  document.getElementById('chat-input').addEventListener('input', () => { chatDraftRevision++; scheduleChatContextPreview(); revealRelevantIconOptions(); });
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
    const prepareFileUpdate = document.getElementById('project-chat-prepare-update').checked;
    const message = input.value.trim();
    if (!message) return;
    button.disabled = true;
    button.textContent = prepareFileUpdate ? 'Yuki готовит обновление…' : 'Готовлю ответ…';
    try {
      const response = await requestJson(`/api/projects/${encodeURIComponent(currentProject.id)}/chat`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ message, prepareFileUpdate })
      });
      currentProject.messages = [...(currentProject.messages || []),
        { role: 'user', content: message, createdAt: new Date().toISOString(), wasTruncated: false },
        { role: 'assistant', content: response.message, createdAt: new Date().toISOString(), wasTruncated: isExplicitlyTruncated(response), truncation: response.truncation, completion: response.completion }];
      input.value = '';
      renderProjectMessages(currentProject.messages);
      projectTranscriptScroll.followLatest();
      if (response.revisionProposal) renderProjectRevisionProposal(response.revisionProposal);
      await loadProjects();
    } catch (error) {
      const list = document.getElementById('project-chat-messages');
      const item = document.createElement('li');
      item.className = 'message is-error';
      item.textContent = `Не удалось подготовить план доработки: ${error.message}`;
      list.append(item);
      projectTranscriptScroll.followLatest();
    } finally {
      button.disabled = false;
      button.textContent = 'Отправить';
    }
  });
  document.getElementById('project-revision-approved').addEventListener('change', (event) => {
    document.getElementById('apply-project-revision').disabled = !event.target.checked || !currentProjectRevisionProposal;
  });
  document.getElementById('project-revision-apply-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    if (!currentProjectRevisionProposal || !currentProject || !document.getElementById('project-revision-approved').checked) return;
    const button = document.getElementById('apply-project-revision');
    const feedback = document.getElementById('project-revision-feedback');
    button.disabled = true;
    button.textContent = 'Применяю…';
    try {
      const result = await requestJson('/api/simple-app/apply', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ proposalId: currentProjectRevisionProposal.proposalId, approved: true })
      });
      const changed = (result.manifest?.createdCount || 0) + (result.manifest?.overwrittenCount || 0);
      feedback.textContent = `Обновление применено. Изменено файлов: ${changed || 3}.`;
      document.getElementById('project-revision-status').className = 'status-badge status-badge-enabled';
      document.getElementById('project-revision-status').textContent = 'Применено';
      currentProjectRevisionProposal = null;
      document.getElementById('project-revision-approved').checked = false;
      if (result.project?.id) showProject(await requestJson(`/api/projects/${encodeURIComponent(result.project.id)}`));
      await loadProjects();
    } catch (error) {
      feedback.textContent = `Обновление не применено: ${error.message}`;
      feedback.classList.add('form-feedback-error');
    } finally {
      button.textContent = 'Применить обновление';
      button.disabled = !currentProjectRevisionProposal || !document.getElementById('project-revision-approved').checked;
    }
  });
  document.getElementById('refresh-safe-configuration').addEventListener('click', loadSafeConfiguration);
  document.getElementById('refresh-self-learning-skills')?.addEventListener('click', loadSelfLearningSkills);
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

  document.getElementById('add-icon-profile').addEventListener('click', () => {
    const list = document.getElementById('icon-profiles-list');
    const count = [...list.querySelectorAll('[data-icon-profile]')].filter((editor) => editor.dataset.builtIn !== 'true').length;
    if (count >= iconProfilesConfiguration.maxCustomProfiles) {
      setIconProfilesFeedback(`Можно добавить не более ${iconProfilesConfiguration.maxCustomProfiles} пользовательских профилей.`, true);
      return;
    }
    const editor = createIconProfileEditor({ id: `style-${++iconProfileEditorSequence}`, name: 'Новый стиль', palette: 'mono', strokeWidth: 2, rounded: false });
    list.append(editor);
    editor.querySelector('[data-icon-profile-field="id"]').focus();
    setIconProfilesFeedback('Новый профиль добавлен в черновик.');
  });
  document.getElementById('icon-profiles-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const button = event.submitter || document.querySelector('#icon-profiles-form button[type="submit"]');
    try {
      const profiles = readCustomIconProfiles();
      button.disabled = true;
      setIconProfilesFeedback('Сохраняю…');
      const saved = await requestJson('/api/icon-style-profiles', {
        method: 'PUT', headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ expectedRevision: iconProfilesConfiguration.revision, profiles })
      });
      iconProfilesConfiguration = { revision: saved?.revision || iconProfilesConfiguration.revision, maxCustomProfiles: saved?.maxCustomProfiles || iconProfilesConfiguration.maxCustomProfiles };
      renderIconProfiles(saved?.profiles);
      setIconProfilesFeedback('Профили стиля сохранены.');
    } catch (error) {
      setIconProfilesFeedback(`Профили не сохранены: ${error.message}`, true);
    } finally {
      button.disabled = false;
    }
  });

  document.getElementById('refresh-mcp-configuration').addEventListener('click', async () => {
    await loadMcpClientStatus();
    await loadMcpConfiguration();
  });
  document.getElementById('refresh-extensions').addEventListener('click', loadExtensions);
  document.getElementById('add-mcp-server').addEventListener('click', () => {
    addMcpServerEditor();
    setMcpConfigurationFeedback('Новый сервер добавлен в черновик. Заполните обязательные поля и сохраните.');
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

  /** Removes only this form's local error associations after a corrected submission. */
  const clearBuilderFieldErrors = () => {
    for (const id of ['simple-app-name', 'simple-app-task']) {
      document.getElementById(id).removeAttribute('aria-invalid');
      document.getElementById(`${id}-error`).textContent = '';
    }
  };

  /** Associates an actionable message with the first invalid input and focuses it. */
  const showBuilderFieldError = (id, message) => {
    const field = document.getElementById(id);
    field.setAttribute('aria-invalid', 'true');
    document.getElementById(`${id}-error`).textContent = message;
    field.focus();
    setSimpleAppFeedback(message, true);
  };

  for (const id of ['simple-app-name', 'simple-app-task']) {
    document.getElementById(id).addEventListener('input', () => {
      document.getElementById(id).removeAttribute('aria-invalid');
      document.getElementById(`${id}-error`).textContent = '';
    });
  }

  document.getElementById('simple-app-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    const projectName = document.getElementById('simple-app-name').value.trim();
    const appType = document.getElementById('simple-app-template').value;
    const task = document.getElementById('simple-app-task').value.trim();
    const button = document.getElementById('propose-simple-app');
    clearBuilderFieldErrors();
    if (!/^[a-z][a-z0-9-]{0,47}$/.test(projectName) || projectName.includes('--')) {
      showBuilderFieldError('simple-app-name', 'Имя проекта: до 48 строчных латинских символов, цифр или дефисов; оно начинается с буквы и не содержит двойной дефис.');
      return;
    }
    if (!task) {
      showBuilderFieldError('simple-app-task', 'Опишите задачу приложения.');
      return;
    }
    button.disabled = true;
    button.textContent = appType === 'fishing-game' ? 'Запускаю последовательные сабчаты…' : 'Yuki пишет код…';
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
        : 'Yuki подготовила план и исходный код для трёх статических файлов. Проверьте список и подтвердите запись в рабочий каталог.');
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
      const applyUrl = currentSimpleAppProposal.workspaceProjectId
        ? `/api/workspace-projects/${encodeURIComponent(currentSimpleAppProposal.workspaceProjectId)}/app-plans/apply` : '/api/simple-app/apply';
      const result = await requestJson(applyUrl, {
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

  const sessionDisclosure = document.getElementById('chat-session-disclosure');
  const sessionNarrowMedia = window.matchMedia('(max-width: 760px)');
  if (sessionNarrowMedia.matches) sessionDisclosure.open = false;
  // A closed mobile disclosure must not become inaccessible when its summary hides on desktop.
  sessionNarrowMedia.addEventListener('change', () => { if (!sessionNarrowMedia.matches) sessionDisclosure.open = true; });
  sessionDisclosure.addEventListener('keydown', event => {
    if (event.key === 'Escape' && sessionDisclosure.open && sessionNarrowMedia.matches) {
      sessionDisclosure.open = false;
      sessionDisclosure.querySelector('summary').focus();
      event.preventDefault();
    }
  });

  workspaceProjects = window.SmallYukiWorkspaceProjects?.create({
    requestJson,
    onSelect: async (_projectId, openChat) => {
      ++chatSelectionGeneration;
      selectedChatSessionId = null;
      chatSessions = [];
      clearChatContextBudget();
      renderChatSessionMessages({ messages: [] });
      if (chatDrafts) chatDrafts.select('new:' + (_projectId ?? ''));
      else document.getElementById('chat-input').value = '';
      ++chatDraftRevision;
      if (openChat) await showRoute('chat', true, true);
      else if (currentRoute === 'chat') await loadChatSessions();
    }
  }) ?? null;

  chatDrafts?.select('new:' + (workspaceProjects?.getSelectedId() ?? ''));
  document.getElementById('chat-session-search')?.addEventListener('input', renderChatSessions);
  const initialRoute = getRoute();
  history.replaceState({ route: initialRoute }, '', window.location.href);
  if (workspaceProjects) workspaceProjects.refresh().finally(() => showRoute(initialRoute, false, true));
  else showRoute(initialRoute, false, true);
  let healthTimer;
  let healthInFlight = false;
  let healthRefreshPending = false;

  /** Suspends polling while hidden or minimized to the dot, and never overlaps probes. */
  const scheduleHealthUpdate = () => {
    window.clearTimeout(healthTimer);
    if (document.hidden || document.body.dataset.nativeMode === 'dot') {
      healthRefreshPending = false;
      return;
    }
    if (healthInFlight) {
      healthRefreshPending = true;
      return;
    }
    healthInFlight = true;
    updateHealth().finally(() => {
      healthInFlight = false;
      if (healthRefreshPending) {
        healthRefreshPending = false;
        scheduleHealthUpdate();
        return;
      }
      if (document.hidden || document.body.dataset.nativeMode === 'dot') return;
      const banner = document.getElementById('model-setup-banner');
      healthTimer = window.setTimeout(scheduleHealthUpdate, banner && !banner.hidden ? 2_000 : 10_000);
    });
  };
  document.addEventListener('visibilitychange', scheduleHealthUpdate);
  window.addEventListener('small-yuki:presentation', scheduleHealthUpdate);
  scheduleHealthUpdate();
})();
