// The newest version when there is a network, the last one seen when there is not.
const FILES = ['/', '/style.css', '/app.js', '/manifest.json', '/icon.svg', '/icon-192.png'];
addEventListener('install', (e) => { skipWaiting(); e.waitUntil(caches.open('site').then((c) => c.addAll(FILES))); });
addEventListener('activate', (e) => e.waitUntil(clients.claim()));
addEventListener('fetch', (e) => {
  if (e.request.method !== 'GET' || new URL(e.request.url).origin !== location.origin) return;
  e.respondWith(fetch(e.request).then((r) => { if (r.ok) { const copy = r.clone(); e.waitUntil(caches.open('site').then((c) => c.put(e.request, copy))); } return r; })
    .catch(async () => await caches.match(e.request, { ignoreSearch: true }) ?? Response.error()));
});
