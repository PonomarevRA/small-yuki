/** Native chat disclosures share focus, dismissal and viewport fitting; the host owns their content and commands. */
(() => {
  /** Enhances one native details element without replacing controls or their draft state. */
  function mount(root, trigger, panel) {
    if (!root || !trigger || !panel) return null;
    let disposed = false;
    /** Escape restores the trigger; pointer dismissal keeps the user's new focus target. */
    function close(restoreFocus = false) {
      root.open = false;
      if (restoreFocus) trigger.focus();
    }
    /** Fits around the anchor inside both the viewport and the scrolling chat view. */
    function place() {
      if (disposed || !root.open) return;
      const rect = root.getBoundingClientRect();
      const viewRect = root.closest('.view')?.getBoundingClientRect();
      const clipped = viewRect && viewRect.width > 0 && viewRect.height > 0;
      const top = clipped ? Math.max(8, viewRect.top + 8) : 8;
      const bottom = clipped ? Math.min(window.innerHeight - 8, viewRect.bottom - 8) : window.innerHeight - 8;
      const left = clipped ? Math.max(8, viewRect.left + 8) : 8;
      const right = clipped ? Math.min(window.innerWidth - 8, viewRect.right - 8) : window.innerWidth - 8;
      const fontSize = parseFloat(window.getComputedStyle(document.documentElement).fontSize) || 16;
      const gap = fontSize * .65;
      const above = Math.max(0, rect.top - gap - top);
      const below = Math.max(0, bottom - rect.bottom - gap);
      root.dataset.placement = below > above ? 'below' : 'above';
      const available = Math.max(above, below);
      panel.style.setProperty('--chat-panel-max-width', Math.max(0, right - left) + 'px');
      const width = panel.getBoundingClientRect().width;
      const rtl = window.getComputedStyle(root).direction === 'rtl';
      const desiredLeft = rtl ? rect.right - width : rect.left;
      const clampedLeft = Math.max(left, Math.min(desiredLeft, right - width));
      const offset = rtl ? rect.right - clampedLeft - width : clampedLeft - rect.left;
      panel.style.setProperty('--chat-panel-offset', offset + 'px');
      panel.style.setProperty('--chat-model-available-height', Math.floor(Math.max(0, available)) + 'px');
    }
    function outside(event) { if (!root.contains(event.target)) close(); }
    /** Handles only this disclosure's Escape key; native Tab/Enter behavior is retained. */
    function keydown(event) {
      if (event.key !== 'Escape' || !root.open) return;
      event.preventDefault(); event.stopPropagation(); close(true);
    }
    /** Releases listeners, including pending native toggle callbacks, when this page leaves. */
    function dispose() {
      if (disposed) return;
      disposed = true;
      root.removeEventListener('keydown', keydown);
      root.removeEventListener('toggle', place);
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
      document.removeEventListener('pointerdown', outside, true);
      document.removeEventListener('focusin', outside);
      window.removeEventListener('pagehide', dispose);
      close();
    }
    root.addEventListener('keydown', keydown);
    root.addEventListener('toggle', place);
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    document.addEventListener('pointerdown', outside, true);
    document.addEventListener('focusin', outside);
    window.addEventListener('pagehide', dispose);
    return { place, dispose };
  }
  window.SmallYukiChatDisclosure = { mount };
})();
