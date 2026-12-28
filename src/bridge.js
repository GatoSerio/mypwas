// Injected into every page before its own scripts. Fills in what a browser
// gives an installed PWA and WebView2 does not: badges, and notifications
// shown through a service worker registration.
(() => {
  if (window !== window.top || !window.chrome?.webview) return;
  const send = (m) => window.chrome.webview.postMessage(m);

  const setBadge = async (n) => send({ type: 'badge', count: n === undefined ? -1 : Math.max(0, Math.trunc(Number(n)) || 0) });
  const define = (name, value) => Object.defineProperty(Navigator.prototype, name, { value, configurable: true, writable: true });
  define('setAppBadge', setBadge);
  define('clearAppBadge', () => setBadge(0));

  // The title bar takes the page's own theme-color, as an installed PWA's does.
  let last;
  const theme = () => {
    const meta = [...document.querySelectorAll('meta[name="theme-color"]')].find((m) => m.content && (!m.media || matchMedia(m.media).matches));
    let rgb = null;
    if (meta && CSS.supports('color', meta.content)) {
      const g = new OffscreenCanvas(1, 1).getContext('2d');
      g.fillStyle = meta.content; g.fillRect(0, 0, 1, 1);
      const [r, gr, b, a] = g.getImageData(0, 0, 1, 1).data;
      if (a === 255) rgb = [r, gr, b];
    }
    if (String(rgb) !== last) { last = String(rgb); send({ type: 'theme', rgb }); }
  };
  addEventListener('DOMContentLoaded', () => {
    theme();
    if (document.head) new MutationObserver(theme).observe(document.head, { childList: true, subtree: true, attributes: true, attributeFilter: ['content', 'media'] });
    matchMedia('(prefers-color-scheme: dark)').addEventListener('change', theme);
  });

  // WebView2 does not tell the program what size a picture-in-picture window asked for.
  const mini = window.DocumentPictureInPicture?.prototype, request = mini?.requestWindow;
  if (request) mini.requestWindow = function (o) {
    send({ type: 'mini', width: Math.trunc(Number(o?.width)) || 0, height: Math.trunc(Number(o?.height)) || 0 });
    return request.apply(this, arguments);
  };

  if (window.ServiceWorkerRegistration) {
    ServiceWorkerRegistration.prototype.showNotification = async function (title, o = {}) {
      if (Notification.permission !== 'granted') throw new TypeError('No notification permission has been granted for this origin.');
      const url = typeof o?.data?.url === 'string' && o.data.url ? new URL(o.data.url, this.scope).href : '';
      send({ type: 'notify', title: String(title), body: String(o?.body ?? ''), tag: String(o?.tag ?? ''), url });
    };
  }
})();
