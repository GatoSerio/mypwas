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

  // What is playing, for the buttons on the taskbar preview and the notice of a new song.
  const session = window.MediaSession?.prototype;
  if (session && navigator.mediaSession) {
    const ms = navigator.mediaSession, handlers = {}, players = new Map(); // player: whether it was in the page
    let sent = '', timer = 0;
    const tell = () => {
      timer = 0;
      for (const [p, inPage] of players) if (inPage && !p.isConnected) players.delete(p);
      const song = ms.metadata, state = ms.playbackState, heard = [...players.keys()];
      const playing = state === 'none' ? heard.some((p) => !p.paused && !p.ended) : state === 'playing';
      const active = !!song && (heard.length > 0 || state !== 'none');
      const m = { type: 'media', active, playing: active && playing, title: active ? String(song.title) : '', artist: active ? String(song.artist) : '', previous: !!handlers.previoustrack, next: !!handlers.nexttrack };
      if (JSON.stringify(m) !== sent) { sent = JSON.stringify(m); send(m); }
    };
    const soon = () => { timer ||= setTimeout(tell, 100); };
    const wrap = (name) => {
      const own = Object.getOwnPropertyDescriptor(session, name);
      if (own?.set) Object.defineProperty(session, name, { ...own, set(v) { own.set.call(this, v); soon(); } });
    };
    wrap('metadata'); wrap('playbackState');
    const setHandler = session.setActionHandler;
    session.setActionHandler = function (action, fn) { setHandler.call(this, action, fn); handlers[action] = fn; soon(); };
    const known = (p) => {
      if (!players.has(p)) for (const e of ['playing', 'pause', 'ended', 'emptied']) p.addEventListener(e, soon);
      players.set(p, p.isConnected); soon();
    };
    const start = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function () { known(this); return start.call(this); };
    addEventListener('playing', (e) => { if (e.target instanceof HTMLMediaElement) known(e.target); }, true); // autoplay and the page's own controls
    window.chrome.webview.addEventListener('message', (e) => {
      const action = e.data?.type === 'media' && e.data.action;
      if (!action) return;
      if (handlers[action]) return handlers[action]({ action });
      const last = [...players.keys()].at(-1);
      if (action === 'play') last?.play().catch(() => {}); else if (action === 'pause') for (const p of players.keys()) p.pause();
    });
  }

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
