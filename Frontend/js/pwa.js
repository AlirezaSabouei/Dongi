/**
 * Progressive web app helpers: service-worker registration, update UX, and
 * the "Add to home screen" install prompt.
 *
 * Registration is skipped outside a secure context (HTTPS or localhost), where
 * browsers refuse to install service workers. When an updated worker is waiting,
 * a toast offers a reload; the old worker keeps serving the cached shell until
 * the user accepts, which avoids breaking open tabs mid-session.
 *
 * `beforeinstallprompt` is captured globally (and its default mini-infobar is
 * suppressed) so the app can show its own `[data-install-app]` buttons. The
 * buttons stay hidden until the browser says the app is installable, and are
 * removed again after installation or when the prompt is dismissed.
 */

const INSTALL_BUTTON_SELECTOR = '[data-install-app]';

let deferredInstallPrompt = null;
let installClickBound = false;

if (typeof window !== 'undefined') {
  window.addEventListener('beforeinstallprompt', (event) => {
    event.preventDefault();
    deferredInstallPrompt = event;
    syncInstallButtons();
  });

  window.addEventListener('appinstalled', () => {
    deferredInstallPrompt = null;
    syncInstallButtons();
  });
}

export function registerServiceWorker() {
  if (!('serviceWorker' in navigator)) return;

  if (!isSecureContextForServiceWorker()) {
    console.info(
      'Dongi: service worker registration skipped (requires HTTPS or localhost).',
    );
    return;
  }

  const toast = document.querySelector('#update-toast');
  const reloadButton = toast?.querySelector('[data-update-reload]');
  const dismissButton = toast?.querySelector('[data-update-dismiss]');
  let reloadRequested = false;

  navigator.serviceWorker.addEventListener('controllerchange', () => {
    if (!reloadRequested) return;
    window.location.reload();
  });

  window.addEventListener('load', async () => {
    try {
      const registration = await navigator.serviceWorker.register(
        new URL('../service-worker.js', import.meta.url),
      );

      registration.addEventListener('updatefound', () => {
        const worker = registration.installing;
        if (!worker) return;

        worker.addEventListener('statechange', () => {
          if (
            worker.state === 'installed' &&
            navigator.serviceWorker.controller
          ) {
            showUpdateToast(registration.waiting || worker);
          }
        });
      });

      function showUpdateToast(waitingWorker) {
        if (!toast || !waitingWorker) return;
        toast.hidden = false;

        reloadButton?.addEventListener(
          'click',
          () => {
            reloadRequested = true;
            waitingWorker.postMessage({ type: 'SKIP_WAITING' });
          },
          { once: true },
        );

        dismissButton?.addEventListener('click', () => {
          toast.hidden = true;
        }, { once: true });
      }
    } catch (error) {
      console.warn('Dongi: service worker registration failed.', error);
    }
  });
}

/** Wire the custom install buttons on the current page. */
export function initInstallPrompt() {
  syncInstallButtons();

  if (installClickBound) return;
  installClickBound = true;

  document.addEventListener('click', (event) => {
    const target = event.target;
    if (!(target instanceof Element)) return;

    const button = target.closest(INSTALL_BUTTON_SELECTOR);
    if (!button) return;
    void promptInstall(button);
  });
}

function syncInstallButtons() {
  if (typeof document === 'undefined') return;

  const canInstall = Boolean(deferredInstallPrompt) && !isStandalone();
  document.querySelectorAll(INSTALL_BUTTON_SELECTOR).forEach((button) => {
    button.hidden = !canInstall;
    if (!canInstall) button.disabled = false;
  });
}

async function promptInstall(button) {
  const promptEvent = deferredInstallPrompt;
  if (!promptEvent) {
    syncInstallButtons();
    return;
  }

  // A beforeinstallprompt event can only be prompted once; clear it first so a
  // double click cannot call `prompt()` twice.
  deferredInstallPrompt = null;
  button.disabled = true;

  try {
    await promptEvent.prompt();
    const choice = await promptEvent.userChoice;
    if (!choice || choice.outcome !== 'accepted') {
      // The browser may fire a fresh `beforeinstallprompt` on a later visit.
      button.hidden = true;
    }
  } catch (error) {
    console.warn('Dongi: install prompt failed.', error);
  } finally {
    button.disabled = false;
    syncInstallButtons();
  }
}

function isStandalone() {
  if (typeof window === 'undefined') return false;
  const media = window.matchMedia?.('(display-mode: standalone)');
  return Boolean(media?.matches) || window.navigator.standalone === true;
}

function isSecureContextForServiceWorker() {
  if (window.location.protocol === 'https:') return true;
  const hostname = window.location.hostname;
  return (
    hostname === 'localhost' ||
    hostname === '127.0.0.1' ||
    hostname === '[::1]' ||
    hostname === '::1'
  );
}
