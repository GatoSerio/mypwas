// Runs in the app's page, after bridge.js, and in its service worker, before the app's own code.
// The engine keeps the notifications shown through a registration but puts none on the screen.
// Here each one is also handed to the program, and what is done to it in Windows comes back.
(() => {
  const page = self === self.window, once = Symbol.for('mypwas');
  if (page && (window !== window.top || !window.chrome?.webview) || self[once]) return;
  Object.defineProperty(self, once, { value: true });

  // A worker has no line to the program: its page passes the message on.
  let channel;
  const tell = page ? (m) => window.chrome.webview.postMessage(m) : (m) => channel.postMessage({ id: crypto.randomUUID(), scope: registration.scope, message: m });

  // One after the other, so that a notification closed at once is not shown after that.
  let queue = Promise.resolve();
  const inTurn = (f) => { queue = queue.then(f).catch(() => {}); };

  // Every notification gets a tag, to find it again. The app does not see the ones it did not give.
  const ours = 'mypwas:';

  /** The picture as a small PNG, or nothing if the site does not let it be read. */
  const picture = async (url, side) => {
    if (!url) return '';
    try {
      const response = await fetch(url, { signal: AbortSignal.timeout(3000) });
      const bitmap = await createImageBitmap(await response.blob());
      const scale = Math.min(1, side / Math.max(bitmap.width, bitmap.height));
      const canvas = new OffscreenCanvas(Math.max(1, Math.round(bitmap.width * scale)), Math.max(1, Math.round(bitmap.height * scale)));
      canvas.getContext('2d').drawImage(bitmap, 0, 0, canvas.width, canvas.height);
      return new Uint8Array(await (await canvas.convertToBlob()).arrayBuffer()).toBase64();
    } catch { return ''; }
  };

  // The program shows some itself, such as those of new Notification() and of a new song. The pictures
  // may need the app's sign-in, so it asks the page for them.
  if (page) {
    window.chrome.webview.addEventListener('message', async ({ data: m }) => {
      if (m?.type !== 'pictures') return;
      const [icon, image] = await Promise.all([picture(m.icon, 192), picture(m.image, 728)]);
      tell({ type: 'pictures', id: m.id, icon, image });
    });
    if (!window.ServiceWorkerRegistration) return; // a site without https
  }

  let close; // the engine's own, once ready
  const ready = () => {
    if (close || !self.ServiceWorkerRegistration) return;
    channel = new BroadcastChannel('mypwas');
    const tagOf = Object.getOwnPropertyDescriptor(Notification.prototype, 'tag');
    Object.defineProperty(Notification.prototype, 'tag', { ...tagOf, get() { const tag = tagOf.get.call(this); return tag.startsWith(ours) ? '' : tag; } });

    const show = ServiceWorkerRegistration.prototype.showNotification;
    ServiceWorkerRegistration.prototype.showNotification = async function (title, options) {
      const tag = options?.tag ? String(options.tag) : ours + crypto.randomUUID();
      await show.call(this, title, { ...options, tag }); // throws as it should without permission
      const [n] = await this.getNotifications({ tag });
      if (!n) return; // closed already
      const url = typeof n.data?.url === 'string' && n.data.url ? URL.parse(n.data.url, this.scope)?.href ?? '' : '';
      inTurn(async () => {
        const [icon, image] = await Promise.all([picture(n.icon, 192), picture(n.image, 728)]);
        tell({ type: 'notify', scope: this.scope, tag, title: n.title, body: n.body, silent: n.silent === true, stay: n.requireInteraction, actions: n.actions.map((a) => ({ action: a.action, title: a.title })), url, icon, image });
      });
    };

    close = Notification.prototype.close;
    Notification.prototype.close = function () {
      close.call(this);
      if (page) this.addEventListener('show', () => close.call(this), { once: true }); // too early, the engine forgets it
      const tag = tagOf.get.call(this);
      if (tag) inTurn(() => tell({ type: 'unnotify', tag }));
    };

    if (page) return;
    // The engine allows these two only after a click it saw itself. The program saw it, and decides.
    Clients.prototype.openWindow = async (url) => { tell({ type: 'open', url: new URL(url, location.href).href }); return null; };
    WindowClient.prototype.focus = async function () { tell({ type: 'open', url: '' }); return this; };
  };

  if (page) {
    ready();
    channel.onmessage = async ({ data }) => {
      // Two apps of one site share its worker. The one it serves answers first, and only one does.
      if (!location.href.startsWith(data.scope)) await new Promise((done) => setTimeout(done, 100));
      navigator.locks.request('mypwas-' + data.id, { ifAvailable: true }, (lock) => {
        if (!lock) return;
        tell(data.message);
        return new Promise((done) => setTimeout(done, 3000));
      });
    };
    window.chrome.webview.addEventListener('message', async ({ data: m }) => {
      if (m?.type !== 'notification') return;
      const worker = (await navigator.serviceWorker.getRegistration(m.scope))?.active;
      const handled = worker && await new Promise((done) => {
        const answer = new MessageChannel();
        answer.port1.onmessage = (e) => done(e.data);
        setTimeout(done, 5000, false);
        worker.postMessage({ mypwas: m }, [answer.port2]);
      });
      if (!handled && m.event === 'click') tell({ type: 'open', url: m.url });
    });
    return;
  }

  // From here on, the service worker. This runs so early that much of what it needs is not there yet:
  // the rest waits for the app's code to start, which shows when it adds its first listener.
  let listening = false;
  const listen = self.addEventListener;
  self.addEventListener = function (type) { ready(); listening ||= type === 'notificationclick'; return listen.apply(this ?? self, arguments); };

  setTimeout(ready); // or it adds none
  ready(); // or it was running already

  listen.call(self, 'message', (e) => {
    ready();
    const m = e.data?.mypwas;
    if (!m) return;
    e.stopImmediatePropagation();
    e.waitUntil((async () => {
      const [n] = await registration.getNotifications({ tag: m.tag });
      e.ports[0].postMessage(!!n && (listening || !!self.onnotificationclick));
      if (!n) return;
      const event = new NotificationEvent('notification' + m.event, { notification: n, action: m.action }), work = [];
      Object.defineProperty(event, 'waitUntil', { value: (p) => { work.push(p); } }); // refused on events made by a script
      self.dispatchEvent(event);
      while (work.length) try { await work.shift(); } catch (x) { console.error(x); }
      close.call(n); // Windows took it away when it was pressed
    })());
  });
})();
