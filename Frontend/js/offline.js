/**
 * Offline status indicator shared by every page.
 *
 * Runs as a classic script so the start-page gate can use it too, before any
 * ES module loads. It keeps the header connection pill and the persistent
 * offline banner in sync with `navigator.onLine`.
 */
(function initOfflineStatus() {
  const BANNER_TEXT =
    'شما آفلاین هستید؛ برای ثبت تغییرات و همگام‌سازی به اتصال اینترنت نیاز دارید.';

  function start() {
    const status = document.querySelector('#connection-status');
    let banner = document.querySelector('[data-offline-banner]');

    if (!banner && document.body) {
      banner = document.createElement('div');
      banner.className = 'offline-banner';
      banner.dataset.offlineBanner = '';
      banner.setAttribute('role', 'status');
      banner.setAttribute('aria-live', 'polite');
      banner.textContent = BANNER_TEXT;
      banner.hidden = true;
      document.body.prepend(banner);
    }

    const setBannerHeight = () => {
      document.documentElement.style.setProperty(
        '--offline-banner-height',
        banner && !banner.hidden ? `${banner.offsetHeight}px` : '0px',
      );
    };

    const sync = () => {
      const online = navigator.onLine;

      if (status) {
        status.dataset.state = online ? 'online' : 'offline';
        status.textContent = online ? 'آنلاین' : 'آفلاین';
      }

      if (banner) {
        banner.hidden = online;
        if (!banner.textContent || !banner.textContent.trim()) {
          banner.textContent = BANNER_TEXT;
        }
      }

      if (document.body) {
        document.body.dataset.offline = online ? 'false' : 'true';
      }
      setBannerHeight();
    };

    window.addEventListener('online', sync);
    window.addEventListener('offline', sync);
    window.addEventListener('resize', setBannerHeight);
    sync();
  }

  if (document.readyState === 'loading' && !document.body) {
    document.addEventListener('DOMContentLoaded', start, { once: true });
  } else {
    start();
  }
})();
