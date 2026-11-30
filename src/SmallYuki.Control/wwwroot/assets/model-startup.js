import { createLoadingIndicator } from './vendor/ag-design/loading-indicator.js';

/** Binds the AG loader to confirmed startup; pausing animation never cancels model startup. */
export function mountModelStartup(document, view) {
  const host = document.getElementById('model-startup-loader');
  const visual = document.getElementById('model-startup-visual');
  const motion = document.getElementById('model-startup-motion');
  if (!host || !visual || !motion) return null;
  const loader = createLoadingIndicator({ document, variant: 'spinner', label: 'Модель запускается, подождите' });
  visual.append(loader.element);
  loader.setLoading(false);
  let active = false;
  let paused = false;
  let disposed = false;

  /** Readiness, failure and unknown state stop the indicator; only actual StartingServer keeps it visible. */
  function update(setup) {
    if (disposed) return;
    const next = setup?.phase === 'StartingServer' && setup?.canChat === false;
    if (next !== active) { active = next; loader.setLoading(active); }
    host.hidden = !active;
  }

  /** Pauses decoration while the operation and its waiting message remain active. */
  function toggleMotion() {
    paused = !paused;
    if (paused) loader.pause(); else loader.play();
    motion.textContent = paused ? 'Продолжить анимацию' : 'Приостановить анимацию';
  }

  /** Releases the component observer/listeners and this host's bindings on disposal. */
  function dispose() {
    if (disposed) return;
    disposed = true;
    motion.removeEventListener('click', toggleMotion);
    view.removeEventListener('pagehide', dispose);
    loader.dispose();
    host.hidden = true;
  }
  motion.addEventListener('click', toggleMotion);
  view.addEventListener('pagehide', dispose);
  update(view.SmallYukiModelSetup);
  return { update, dispose };
}

if (typeof window !== 'undefined' && typeof document !== 'undefined')
  window.SmallYukiModelLoader = mountModelStartup(document, window);
