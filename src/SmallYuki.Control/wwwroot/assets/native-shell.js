/** Native presentation adapter. A fixed state/command protocol; browser layout stays the default. */
(() => {
  'use strict';
  const routes = new Set(['chat', 'builder', 'projects', 'history', 'connect', 'extensions', 'settings', 'about']);
  let mode = 'full';
  let ready = false;
  let index = 0;
  let lastIndex = 0;
  let collapsed = false;
  let sidebarWidth = 320;
  let requested = false;
  let context;
  let sidebarController;

  /** Sends only a null notification. Native validates origin/frame and reads the state itself. */
  function notify() {
    if (requested) return;
    requested = true;
    requestAnimationFrame(() => {
      requested = false;
      window.webkit?.messageHandlers?.yukiState?.postMessage(null);
    });
  }

  /** Exposes only bounded presentation data; never paths, URLs, chat text or executable code. */
  function state() {
    return { version: 1, back: index > 0, forward: index < lastIndex, sidebarCollapsed: collapsed, sidebarWidth };
  }

  /** Tracks SPA history entries created by this document, independent of WebKit page navigation. */
  function routeChanged(route, push) {
    if (!routes.has(route)) return;
    if (push) { ++index; lastIndex = index; }
    else if (Number.isInteger(history.state?.nativeIndex)) index = Math.max(0, Math.min(lastIndex, history.state.nativeIndex));
    history.replaceState({ ...history.state, nativeIndex: index }, '', location.href);
    notify();
  }

  /** Handles the native allowlist through existing route links and ordinary browser history. */
  function command(name) {
    if (!ready) return;
    if (name === 'back' && index > 0) history.back();
    else if (name === 'forward' && index < lastIndex) history.forward();
    else if (name === 'sidebar') {
      if (sidebarController) sidebarController.setCollapsed(!collapsed);
      else { collapsed = !collapsed; document.body.classList.toggle('native-sidebar-collapsed', collapsed); notify(); }
    } else if (['chat', 'projects', 'settings'].includes(name)) document.querySelector(`[data-route="${name}"]`)?.click();
  }

  /** Acknowledges the native toolbar before removing the fallback web header. */
  function setMode(value) {
    if (!['full', 'compact', 'dot'].includes(value) || !window.webkit?.messageHandlers?.yukiState) return;
    const changed = !ready || mode !== value;
    ready = true;
    mode = value;
    document.body.classList.add('native-ready');
    document.body.dataset.nativeMode = value;
    if (value === 'compact' && document.querySelector('[data-view="chat"]')?.hidden) command('chat');
    if (changed) {
      window.dispatchEvent(new Event('small-yuki:presentation'));
      if (value === 'compact') document.getElementById('chat-input')?.focus({ preventScroll: true });
      notify();
    }
    syncContext();
  }

  /** Copies a short, content-free context label so mini chat cannot silently change project scope. */
  function syncContext() {
    if (!context) return;
    const picker = document.getElementById('workspace-project-picker');
    const project = picker?.selectedOptions?.[0]?.textContent ?? 'Без проекта';
    const selected = document.querySelector('#chat-session-list .chat-session-select[aria-pressed="true"]');
    const chat = document.getElementById('chat-form')?.dataset.chatTitle ?? selected?.textContent ?? 'Новый чат';
    const status = document.getElementById('runtime-state')?.textContent ?? '';
    context.textContent = `${project.slice(0, 80)} · ${chat.trim().slice(0, 80)}`;
    context.title = `${context.textContent}\n${status.trim().slice(0, 120)}`;
  }

  /** Installs an accessible inner-edge resizer; pointer capture keeps selection out of the transcript. */
  function installSidebarResize() {
    const sidebar = document.querySelector('.sidebar');
    if (!sidebar) return;
    const handle = document.createElement('div');
    handle.className = 'native-sidebar-resize'; handle.tabIndex = 0;
    handle.setAttribute('role', 'separator'); handle.setAttribute('aria-label', 'Ширина боковой панели');
    handle.setAttribute('aria-orientation', 'vertical'); handle.setAttribute('aria-valuemin', '280'); handle.setAttribute('aria-valuemax', '400');
    function resize(width) {
      sidebarWidth = Math.min(400, Math.max(280, width));
      document.body.style.setProperty('--native-sidebar-width', `${sidebarWidth}px`);
      handle.setAttribute('aria-valuenow', String(sidebarWidth)); notify();
    }
    let dragging = false;
    handle.addEventListener('pointerdown', event => { if (event.button !== 0 || collapsed) return; dragging = true; handle.setPointerCapture(event.pointerId); event.preventDefault(); });
    handle.addEventListener('pointermove', event => { if (dragging) resize(Math.round(event.clientX)); });
    handle.addEventListener('pointerup', () => { dragging = false; });
    handle.addEventListener('lostpointercapture', () => { dragging = false; });
    handle.addEventListener('keydown', event => { if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') { resize(sidebarWidth + (event.key === 'ArrowLeft' ? -10 : 10)); event.preventDefault(); } });
    sidebar.append(handle); resize(sidebarWidth);
    for (const link of sidebar.querySelectorAll('[data-route]')) { link.setAttribute('aria-label', link.textContent.trim()); link.title = link.textContent.trim(); }
  }

  /** Keeps the transcript and draft visible if the owned service unexpectedly exits. */
  function runtimeStopped() {
    const banner = document.getElementById('model-setup-banner');
    if (banner) banner.hidden = false;
    const title = document.getElementById('model-setup-banner-title');
    const message = document.getElementById('model-setup-banner-message');
    if (title) title.textContent = 'Локальный сервис остановлен';
    if (message) message.textContent = 'Перезапустите Small Yuki. Текущий черновик можно скопировать.';
  }

  window.SmallYukiNative = Object.freeze({ state, command, setMode, routeChanged, runtimeStopped });
  document.addEventListener('DOMContentLoaded', () => {
    context = document.createElement('p'); context.id = 'native-chat-context'; context.setAttribute('aria-label', 'Проект и чат');
    document.querySelector('[data-view="chat"]')?.prepend(context);
    installSidebarResize();
    const panel = document.getElementById('workspace-sidebar');
    const toggle = document.getElementById('sidebar-toggle');
    if (window.AGDesign && panel && toggle) {
      sidebarController = window.AGDesign.createSidebarController({ panel, toggle, storageKey: 'small-yuki.sidebar.v1', onChange(value) {
        collapsed = value;
        document.body.classList.toggle('native-sidebar-collapsed', value);
        notify();
      } });
      const disposeRail = window.AGDesign.bindNavigation(panel.querySelector('.navigation'), { selector: '[data-route]' });
      const disposeChats = window.AGDesign.bindNavigation(document.getElementById('chat-session-list'), { selector: '.chat-session-select' });
      const plus = window.AGDesign.createButtonIcon(document, 'plus');
      if (plus) document.getElementById('new-chat-session').replaceChildren(plus);
      window.addEventListener('pagehide', () => { sidebarController.dispose(); disposeRail(); disposeChats(); }, { once: true });
    }
    for (const id of ['chat-session-list', 'workspace-project-picker', 'runtime-state']) {
      const element = document.getElementById(id);
      if (element) new MutationObserver(syncContext).observe(element, { subtree: true, childList: true, attributes: true, characterData: true });
    }
    document.getElementById('workspace-project-picker')?.addEventListener('change', syncContext);
    window.addEventListener('small-yuki:chat-context', syncContext);
    syncContext(); notify();
  });
})();
