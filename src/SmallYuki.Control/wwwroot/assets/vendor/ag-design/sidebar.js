var AGDesign = (() => {
  var __defProp = Object.defineProperty;
  var __getOwnPropDesc = Object.getOwnPropertyDescriptor;
  var __getOwnPropNames = Object.getOwnPropertyNames;
  var __hasOwnProp = Object.prototype.hasOwnProperty;
  var __export = (target, all) => {
    for (var name in all)
      __defProp(target, name, { get: all[name], enumerable: true });
  };
  var __copyProps = (to, from, except, desc) => {
    if (from && typeof from === "object" || typeof from === "function") {
      for (let key of __getOwnPropNames(from))
        if (!__hasOwnProp.call(to, key) && key !== except)
          __defProp(to, key, { get: () => from[key], enumerable: !(desc = __getOwnPropDesc(from, key)) || desc.enumerable });
    }
    return to;
  };
  var __toCommonJS = (mod) => __copyProps(__defProp({}, "__esModule", { value: true }), mod);

  // ../ag-package/entry.js
  var entry_exports = {};
  __export(entry_exports, {
    bindNavigation: () => bindNavigation,
    createButtonIcon: () => createButtonIcon,
    createSidebarController: () => createSidebarController
  });

  // ../ag-package/package/button-icons.js
  var paths = Object.freeze({
    close: "M6 6l12 12M18 6 6 18",
    minimize: "M5 12h14",
    expand: "M6 18 18 6M8 6h10v10",
    restore: "M18 6 6 18M6 8v10h10",
    "arrow-up": "M12 19V5m-6 6 6-6 6 6",
    "arrow-down": "M12 5v14m-6-6 6 6 6-6",
    dot: "M20 12a8 8 0 1 1-16 0 8 8 0 0 1 16 0Z",
    back: "M19 12H5m6-6-6 6 6 6",
    forward: "M5 12h14m-6-6 6 6-6 6",
    "panel-left": "M9 4v16M5 4h14a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1Z",
    "panel-right": "M15 4v16M5 4h14a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1Z",
    refresh: "M20 5v5h-5m5 0a8 8 0 1 0 0 5",
    plus: "M12 5v14M5 12h14"
  });
  var aliases = Object.freeze({
    "\xD7": "close",
    "\u2212": "minimize",
    "\u2197": "expand",
    "\u2199": "restore",
    "\u2191": "arrow-up",
    "\u2193": "arrow-down",
    "\u25CF": "dot"
  });
  function createButtonIcon(document, name) {
    const key = Object.hasOwn(aliases, name) ? aliases[name] : name;
    if (!Object.hasOwn(paths, key)) return null;
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("width", "20");
    svg.setAttribute("height", "20");
    svg.setAttribute("fill", key === "dot" ? "currentColor" : "none");
    svg.setAttribute("stroke", key === "dot" ? "none" : "currentColor");
    svg.setAttribute("stroke-width", "1.75");
    svg.setAttribute("stroke-linecap", "round");
    svg.setAttribute("stroke-linejoin", "round");
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("focusable", "false");
    const path = document.createElementNS(svg.namespaceURI, "path");
    path.setAttribute("d", paths[key]);
    svg.append(path);
    return svg;
  }

  // ../ag-package/package/primitives.js
  function bindNavigation(nav, { selector = "button" } = {}) {
    const keydown = (event) => {
      if (event.defaultPrevented || event.altKey || event.metaKey || event.ctrlKey || event.shiftKey)
        return;
      if (!["ArrowUp", "ArrowDown", "Home", "End"].includes(event.key)) return;
      const buttons = [...nav.querySelectorAll(selector)].filter(
        (button) => !button.disabled && !button.hidden && !button.closest("[hidden],[inert]")
      );
      const index = buttons.indexOf(nav.ownerDocument.activeElement);
      if (index < 0) return;
      event.preventDefault();
      let next = index + (event.key === "ArrowUp" ? -1 : 1);
      if (event.key === "Home") next = 0;
      if (event.key === "End") next = buttons.length - 1;
      buttons[(next + buttons.length) % buttons.length].focus();
    };
    nav.addEventListener("keydown", keydown);
    return () => nav.removeEventListener("keydown", keydown);
  }
  function createSidebarController({
    panel,
    toggle,
    storageKey,
    storage,
    onChange = () => {
    }
  }) {
    let collapsed = panel.dataset.collapsed === "true";
    try {
      if (storageKey)
        collapsed = (storage ?? panel.ownerDocument.defaultView.localStorage).getItem(
          storageKey
        ) === "true";
    } catch {
    }
    const apply = () => {
      panel.dataset.collapsed = String(collapsed);
      toggle.setAttribute("aria-expanded", String(!collapsed));
      toggle.setAttribute("aria-controls", panel.id);
      onChange(collapsed);
    };
    const setCollapsed = (value) => {
      collapsed = Boolean(value);
      apply();
      try {
        if (storageKey)
          (storage ?? panel.ownerDocument.defaultView.localStorage).setItem(
            storageKey,
            String(collapsed)
          );
      } catch {
      }
    };
    const click = () => setCollapsed(!collapsed);
    toggle.addEventListener("click", click);
    apply();
    return {
      setCollapsed,
      dispose: () => toggle.removeEventListener("click", click)
    };
  }
  return __toCommonJS(entry_exports);
})();
