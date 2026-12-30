/**
 * Shared app toast.
 *
 * Every page uses the same `[data-toast]` element (created lazily if the page
 * does not include one in its markup). API failures call `showToast` from
 * `api.js`, while page modules use it for success and validation notices.
 */

const TOAST_DURATION_MS = 5000;

let toastTimer = 0;

function getToastElement() {
  if (typeof document === 'undefined') return null;

  let toast = document.querySelector('[data-toast]');
  if (toast) return toast;

  if (!document.body) return null;
  toast = document.createElement('div');
  toast.className = 'app-toast';
  toast.dataset.toast = '';
  toast.setAttribute('role', 'status');
  toast.setAttribute('aria-live', 'polite');
  toast.hidden = true;
  document.body.append(toast);
  return toast;
}

/** Show a Persian message in the shared global toast. */
export function showToast(message, tone = 'info') {
  const toast = getToastElement();
  if (!toast || !message) return;

  toast.textContent = message;
  toast.dataset.tone = tone;
  toast.hidden = false;

  window.clearTimeout(toastTimer);
  toastTimer = window.setTimeout(() => {
    toast.hidden = true;
  }, TOAST_DURATION_MS);
}

/** Hide the toast immediately (used before full-page navigation if needed). */
export function hideToast() {
  const toast = getToastElement();
  if (!toast) return;
  window.clearTimeout(toastTimer);
  toast.hidden = true;
}
