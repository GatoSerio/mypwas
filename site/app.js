const $ = (q) => document.querySelector(q), en = () => document.documentElement.lang === 'en', t = (pt, e) => en() ? e : pt;
const store = { get: (k) => { try { return localStorage.getItem(k) } catch { return null } }, set: (k, v) => { try { localStorage.setItem(k, v) } catch {} } };
const icon = (bg, d) => `<svg viewBox="0 0 36 36" aria-hidden="true"><rect width="36" height="36" rx="9" fill="${bg}"/>${d}</svg>`;
const APPS = {
  oven: ['Forno', 'Oven', icon('#ffc83d', '<path d="M7 21c0-7 5-10 11-10s11 3 11 10v3H7z" fill="#a8590f"/><path d="M13 16l3 4M19 15l3 4" stroke="#ffe9b0" stroke-width="2.4" stroke-linecap="round"/>')],
  music: ['Música', 'Music', icon('#8a3fd1', '<path d="M14 24V11l12-2v13" fill="none" stroke="#fff" stroke-width="2.6"/><circle cx="11.500" cy="24" r="3.500" fill="#fff"/><circle cx="23.500" cy="22" r="3.500" fill="#fff"/>')],
  notes: ['Notas', 'Notes', icon('#3fa877', '<path d="M10 12h16M10 18h16M10 24h9" stroke="#fff" stroke-width="2.8" stroke-linecap="round"/>')],
  panel: ['O painel', 'The panel', icon('#2c4184', '<rect x="6" y="7" width="24" height="13" rx="3" fill="#8fb0ff"/><rect x="6" y="24" width="6" height="6" rx="1.800" fill="#ffc83d"/><rect x="15" y="24" width="6" height="6" rx="1.800" fill="#ff8d6b"/><rect x="24" y="24" width="6" height="6" rx="1.800" fill="#6fd6a4"/>')],
  help: ['Ajuda', 'Help', icon('#8fb0ff', '<path d="M13 14a5 5 0 1 1 7 4.500c-1.500.8-2 1.500-2 3.500" fill="none" stroke="#1b2452" stroke-width="2.8" stroke-linecap="round"/><circle cx="18" cy="26.500" r="1.900" fill="#1b2452"/>')],
  about: ['Sobre', 'About', icon('#2f4fc4', '<path d="M7 28V15a7 7 0 0 1 7-7h8a7 7 0 0 1 7 7v13z" fill="#ffc83d"/><path d="M14.500 15v5M21.500 15v5" stroke="#1b2452" stroke-width="3.600" stroke-linecap="round"/><path d="M0 27h36v0a9 9 0 0 1-9 9H9a9 9 0 0 1-9-9z" fill="#1b2452"/>')],
  dev: ['Para devs', 'For devs', icon('#dfe8ff', '<path d="M13 12l-6 6 6 6M23 12l6 6-6 6" fill="none" stroke="#1b2452" stroke-width="2.800" stroke-linecap="round" stroke-linejoin="round"/>')],
};
let moving = store.get('move') ? store.get('move') === '1' : !matchMedia('(prefers-reduced-motion: reduce)').matches;
let top_ = 10, playing = false, left = 20, held = 0; const redraw = []; const counts = {}, tray = new Set();
const app = (id) => $(`.app[data-id=${id}]`), label = (id) => t(...APPS[id]);

for (const id in APPS) {
  const b = document.createElement('button'); b.className = 'app'; b.dataset.id = id; b.innerHTML = APPS[id][2] + '<span class="count"></span>';
  b.onclick = () => { const w = $('#' + id); !w.hidden && +w.style.zIndex === top_ ? shut(id) : open(id); }; $('#apps').append(b);
  const w = $('#' + id), h = document.createElement('header'); w.tabIndex = -1;
  h.innerHTML = '<span class="name"></span><button class="x">×</button>'; w.prepend(h);
  h.querySelector('.x').onclick = () => shut(id);
  w.addEventListener('pointerdown', () => front(w));
  w.addEventListener('pointermove', (e) => w.classList.toggle('peek', e.clientY - w.getBoundingClientRect().top < 42));
  w.addEventListener('pointerleave', () => w.classList.remove('peek'));
  w.addEventListener('keydown', (e) => { if (e.key === 'Escape') { shut(id); app(id).focus(); } });
  h.addEventListener('pointerdown', (e) => {
    if (e.target.closest('button')) return;
    const x = e.clientX - w.offsetLeft, y = e.clientY - w.offsetTop; h.setPointerCapture(e.pointerId);
    h.onpointermove = (m) => { w.dataset.moved = 1; put(w, m.clientX - x, m.clientY - y); };
    h.onpointerup = h.onpointercancel = () => { h.onpointermove = null; };
  });
}
// Pictures of the real panel, in the page's language. Loaded only once the window opens.
let shot = 'pisco';
const SHOTS = { pisco: ['O Pisco equilibra as apps ligadas e diz quanto gasta cada uma.', 'Pisco balances the running apps and says what each one uses.'], panel: ['Cada app tem as suas opções, e estão todas na mesma prateleira.', 'Each app has its own options, and they all sit on one shelf.'] };
redraw.push(() => {
  const src = `/${shot}-${en() ? 'en' : 'pt'}.webp`, img = $('#shot'); if (!$('#panel').hidden && img.getAttribute('src') !== src) img.src = src;
  img.alt = $('#caption').textContent = t(...SHOTS[shot]);
  for (const b of $('#shots').children) b.setAttribute('aria-pressed', b.value === shot);
});
for (const b of $('#shots').children) b.onclick = () => { shot = b.value; draw(); };
function put(w, x, y) { const d = $('#desk'); w.style.left = Math.max(12, Math.min(x, d.clientWidth - w.offsetWidth - 12)) + 'px'; w.style.top = Math.max(0, Math.min(y, d.clientHeight - 60)) + 'px'; }
const small = () => $('#desk').clientWidth < 760;
function home(id) { const w = $('#' + id), d = $('#desk'), n = Object.keys(APPS).indexOf(id); small() ? put(w, (d.clientWidth - w.offsetWidth) / 2, d.clientHeight - $('#pal').offsetHeight - w.offsetHeight - 14) : put(w, d.clientWidth - w.offsetWidth - 60 - n * 45, Math.min(50 + n * 40, Math.max(12, d.clientHeight - w.offsetHeight - 12))); }
function front(w) { if (+w.style.zIndex !== top_) w.style.zIndex = ++top_; }
function fly(w, to, back) {
  if (!moving) return Promise.resolve();
  const a = w.getBoundingClientRect(), b = to.getBoundingClientRect();
  const away = { transform: `translate(${b.x + b.width / 2 - a.x - a.width / 2}px,${b.y - a.y - a.height / 2}px) scale(.06)`, opacity: .2 }, here = { transform: 'none', opacity: 1 };
  return w.animate(back ? [away, here] : [here, away], { duration: 260, easing: 'cubic-bezier(.3,0,.2,1)' }).finished;
}
function open(id) {
  const w = $('#' + id), from = tray.has(id) && !small() ? $('#tray .slot') : app(id), was = w.hidden;
  w.hidden = false; tray.delete(id); count(id, 0); front(w);
  if (small()) for (const o in APPS) if (o !== id && !$('#' + o).hidden) { $('#' + o).hidden = true; tray.add(o); }
  if (!w.dataset.moved) home(id);
  draw(); if (was) { fly(w, from, true); w.focus({ preventScroll: true }); } glance(w);
}
async function shut(id) { const w = $('#' + id); if (w.hidden) return; tray.add(id); if (id === 'oven' && left <= 0) bake(8); draw(); const to = small() ? app(id) : $('#tray .slot'); glance(to); await fly(w, to); if (tray.has(id)) w.hidden = true; draw(); }
function count(id, n) { counts[id] = n; app(id).querySelector('.count').textContent = n || ''; const all = Object.values(counts).reduce((a, b) => a + b, 0); if (navigator.setAppBadge) (all ? navigator.setAppBadge(all) : navigator.clearAppBadge()).catch(() => {}); }
function draw() {
  for (const id in APPS) { const b = app(id), on = !$('#' + id).hidden && !tray.has(id); b.classList.toggle('on', on); b.classList.toggle('tray', tray.has(id)); b.title = label(id); b.setAttribute('aria-label', label(id)); $(`#${id} .name`).textContent = label(id); $(`#${id} .x`).setAttribute('aria-label', t('Fechar', 'Close')); }
  $('#tray .slot').replaceChildren(...[...tray].map((id) => { const b = document.createElement('button'); b.innerHTML = APPS[id][2]; b.title = label(id); b.setAttribute('aria-label', label(id)); b.onclick = () => open(id); return b; }));
  $('#lang').textContent = en() ? 'PT' : 'EN'; $('#move').setAttribute('aria-pressed', moving); $('#move').style.background = moving ? '#ffffff2e' : '';
  $('#play').textContent = playing ? t('Pausa', 'Pause') : t('Tocar', 'Play');
  for (const f of redraw) f();
}
function bake(n) { left = n; $('#time').textContent = '0:' + String(n).padStart(2, '0'); }
function toast(id, title, text) { const b = $('#toast'); b.innerHTML = '<b></b><span></span>'; b.firstChild.textContent = title; b.lastChild.textContent = text; b.hidden = false; b.onclick = () => { b.hidden = true; open(id); }; glance(b); clearTimeout(toast.t); toast.t = setTimeout(() => b.hidden = true, 8000); }

 const eyes = $('#eyes');
function look(x, y) { const r = $('#pal').getBoundingClientRect(), dx = x - r.x - r.width / 2, dy = y - r.y - r.height * .56, d = Math.hypot(dx, dy) || 1, k = Math.min(1, d / 260); eyes.style.transform = `translate(${dx / d * k * 17}px,${dy / d * k * 13}px)`; }
function glance(el) { const r = el.getBoundingClientRect(); held = Date.now() + 700; look(r.x + r.width / 2, r.y + r.height / 2); }
addEventListener('pointermove', (e) => { if (Date.now() > held) look(e.clientX, e.clientY); });
function blink() { for (const e of eyes.children) e.animate([{ transform: 'none' }, { transform: 'scale(1.15,.19)', offset: .4 }, { transform: 'scale(1.15,.19)', offset: .6 }, { transform: 'none' }], 220); }
(function again() { setTimeout(() => { if (moving) { blink(); if (Math.random() < .3) setTimeout(blink, 300); } again(); }, 2200 + Math.random() * 3200); })();
$('#pal').onclick = () => { blink(); if (moving) $('#pal svg').animate([{ transform: 'none' }, { transform: 'translateY(78%)', offset: .35 }, { transform: 'translateY(78%)', offset: .6 }, { transform: 'none' }], { duration: 900, easing: 'ease-in-out' }); };
function hands() { const r = $('#pal').getBoundingClientRect(), u = r.width / 156, h = $('#hands').children; [70, 152].forEach((x, i) => Object.assign(h[i].style, { left: r.x + (x - 50) * u + 'px', top: r.bottom - 14 * u + 'px', width: 34 * u + 'px', height: 30 * u + 'px' })); }
addEventListener('resize', () => { hands(); document.querySelectorAll('.win:not([hidden])').forEach((w) => w.dataset.moved ? put(w, w.offsetLeft, w.offsetTop) : home(w.id)); });

setInterval(() => {
  if (playing) { $('#prog').value = ($('#prog').value + 1) % 60; score(); }
  if (left <= 0) return;
  left--; $('#time').textContent = '0:' + String(left).padStart(2, '0');
  if (!left && $('#oven').hidden) { count('oven', 1); toast('oven', t('O pão está pronto', 'The bread is done'), t('A janela estava fechada. A app não.', 'The window was closed. The app was not.')); }
}, 1000);
$('#bake').onclick = () => bake(20);

// A small waltz, written ahead of time so it holds while the window is hidden and timers are slow.
const TUNE = [67, 71, 74, 76, 74, 71, 69, 72, 76, 74, 72, 69, 67, 71, 74, 79, 78, 76, 74, 72, 69, 67, 0, 0], BASS = [43, 45, 43, 50, 48, 45, 50, 43];
let sound, next = 0, beat = 0;
function note(m, at, long, loud, type) { const o = sound.createOscillator(), g = sound.createGain(); o.type = type; o.frequency.value = 440 * 2 ** ((m - 69) / 12); g.gain.setValueAtTime(0, at); g.gain.linearRampToValueAtTime(loud, at + .02); g.gain.exponentialRampToValueAtTime(.0001, at + long); o.connect(g).connect(sound.destination); o.start(at); o.stop(at + long); }
function score() { while (next < sound.currentTime + 2.5) { const m = TUNE[beat % 24], b = BASS[(beat / 3 | 0) % 8]; if (m) note(m, next, .55, .07, 'triangle'); beat % 3 ? note(b + 12, next, .18, .035, 'square') : note(b, next, .5, .09, 'triangle'); next += .38; beat++; } }
function play() { playing = !playing; sound ??= new AudioContext(); if (playing) { sound.resume(); next = Math.max(next, sound.currentTime + .05); score(); } else sound.suspend(); draw(); }
$('#play').onclick = play;
if (navigator.mediaSession) {
  const ms = navigator.mediaSession; let heard = false;
  ms.setActionHandler('play', () => playing || play()); ms.setActionHandler('pause', () => playing && play());
  redraw.push(() => { heard ||= playing; if (!heard) return; ms.metadata = new MediaMetadata({ title: t('Valsa do Tabuleiro', 'Taskbar Waltz'), artist: t('Os Minimizados', 'The Minimised'), artwork: [{ src: '/icon-512.png', sizes: '512x512', type: 'image/png' }] }); ms.playbackState = playing ? 'playing' : 'paused'; });
}

let pip;
async function mini() {
  if (pip && !pip.closed) return pip.close();
  if (!window.documentPictureInPicture) return toast('music', t('Este browser não tem mini player', 'This browser has no mini player'), t('Experimenta no Edge, no Chrome ou no MyPWAs.', 'Try Edge, Chrome or MyPWAs.'));
  try { pip = await documentPictureInPicture.requestWindow({ width: 380, height: 150 }); } catch { return; }
  const d = pip.document, css = d.createElement('link'); css.rel = 'stylesheet'; css.href = new URL('/style.css', location).href; d.head.append(css);
  d.documentElement.lang = document.documentElement.lang; d.body.className = 'pip'; d.title = t('Valsa do Tabuleiro', 'Taskbar Waltz');
  d.body.innerHTML = '<div><h2></h2><p></p><button class="btn"></button></div>'; d.body.prepend(d.importNode($('#pal svg'), true));
  const [title, by, b] = d.body.lastChild.children;
  const show = () => { title.textContent = t('Valsa do Tabuleiro', 'Taskbar Waltz'); by.textContent = t('Os Minimizados', 'The Minimised'); b.textContent = playing ? t('Pausa', 'Pause') : t('Tocar', 'Play'); };
  b.onclick = play; redraw.push(show); show(); pip.addEventListener('pagehide', () => redraw.splice(redraw.indexOf(show), 1));
}
$('#mini').onclick = mini;

const meta = $('meta[name=theme-color]'), colours = ['#e08a1e', '#2c7a57', '#8a3fd1', '#2f4fc4']; let colour = 0;
const RECIPES = [
  [['Contador no ícone', 'Count on the icon'], ['Aparece na barra de tarefas e no tray. Em alternativa, começa o título da página por um número, como "(3) Correio".', 'Shows on the taskbar and in the tray. Or start the page title with a number, such as "(3) Mail".'],
    () => `navigator.setAppBadge(3);\n\n// ${t('nada por ler', 'nothing left to read')}\nnavigator.clearAppBadge();`, () => { count('dev', counts.dev ? 0 : 3); glance(app('dev')); }],
  [['Notificação', 'Notification'], ['No MyPWAs não há pergunta de autorização: decide a opção da app no painel. Clicar traz a janela de volta.', 'In MyPWAs there is no permission prompt: the app\'s option in the panel decides. Clicking brings the window back.'],
    () => `if (await Notification.requestPermission() === 'granted')\n  new Notification('${t('O pão está pronto', 'The bread is done')}', {\n    body: '${t('Vai buscá-lo ao forno.', 'Go and get it.')}',\n  });`,
    async () => { const ok = window.Notification && await Notification.requestPermission() === 'granted'; if (ok) try { new Notification(t('O pão está pronto', 'The bread is done'), { body: t('Vai buscá-lo ao forno.', 'Go and get it.'), icon: '/icon-192.png' }); return; } catch {} toast('dev', t('Sem autorização para notificar', 'No permission to notify'), t('Podes mudá-la nas opções deste site.', 'You can change it in this site\'s options.')); }],
  [['Notificação com botões', 'Notification with buttons'], ['Criada com o service worker, que recebe o clique e decide o que abrir. Pode levar imagem, e carregar num botão não traz a janela, a não ser que o peças. A partir da versão 0.9.0.', 'Made with the service worker, which gets the click and decides what to open. It can carry a picture, and pressing a button does not bring the window back unless you ask. From version 0.9.0.'],
    () => `const sw = await navigator.serviceWorker.ready;\nsw.showNotification('${t('O pão está pronto', 'The bread is done')}', {\n  icon: '/icon-192.png',\n  actions: [{ action: 'bake', title: '${t('Outra fornada', 'Bake another')}' }],\n});\n\n// ${t('no service worker', 'in the service worker')}\naddEventListener('notificationclick', (e) => {\n  e.notification.close();\n  if (e.action === 'bake') e.waitUntil(bake());\n  else e.waitUntil(clients.openWindow('/'));\n});`,
    async () => { try { if (await Notification.requestPermission() === 'granted') return await (await navigator.serviceWorker.ready).showNotification(t('O pão está pronto', 'The bread is done'), { body: t('Carrega em mim ou no botão.', 'Press me or the button.'), icon: '/icon-192.png', tag: 'bread', actions: [{ action: 'bake', title: t('Outra fornada', 'Bake another') }] }); } catch {} toast('dev', t('Sem autorização para notificar', 'No permission to notify'), t('Podes mudá-la nas opções deste site.', 'You can change it in this site\'s options.')); }],
  [['Atalhos', 'Shortcuts'], ['Páginas da app no botão direito do ícone, na barra de tarefas e no tray. Vêm do manifesto, até dez, só do teu site e sem ícones SVG. A partir da versão 0.10.0.', 'Pages of the app in its icon\'s right-click menu, on the taskbar and in the tray. They come from the manifest, up to ten, only from your own site and without SVG icons. From version 0.10.0.'],
    () => `// manifest.json\n"shortcuts": [{\n  "name": "${t('Ajuda', 'Help')}",\n  "url": "/#help",\n  "icons": [{ "src": "/help.png", "sizes": "96x96" }]\n}]`, () => { location.hash = '#help'; open('help'); }],
  [['Ecrã inteiro', 'Full screen'], ['Enche o monitor, por cima da barra de tarefas, e a tecla Esc volta à janela. A partir da versão 0.9.0.', 'Fills the monitor, over the taskbar, and the Esc key goes back to the window. From version 0.9.0.'],
    () => `await video.requestFullscreen();`, () => (document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen()).catch(() => {})],
  [['Cor da barra', 'Bar colour'], ['A barra da janela acompanha o theme-color, mesmo quando muda. Usa uma cor opaca.', 'The window\'s bar follows theme-color, even as it changes. Use an opaque colour.'],
    () => `document.querySelector('meta[name=theme-color]')\n  .content = '${colours[colour]}';`, () => { meta.content = colours[colour]; $('#dev').style.setProperty('--c', colours[colour]); $('#dev').classList.add('peek'); colour = (colour + 1) % colours.length; draw(); }],
  [['Mini player', 'Mini player'], ['Uma janela pequena, sem barra de endereço e sempre por cima, que continua aberta com a app no tray. A partir da versão 0.4.1.', 'A small window with no address bar, always on top, that stays open with the app in the tray. From version 0.4.1.'],
    () => `const mini = await documentPictureInPicture\n  .requestWindow({ width: 380, height: 150 });\nmini.document.body.append(${t('leitor', 'player')});`, mini],
  [['Música', 'Music'], ['Com a Media Session, o Windows mostra o que está a tocar e as teclas de música funcionam. A partir da versão 0.5.0, há também botões na pré-visualização da barra de tarefas e, se a pessoa quiser, um aviso a cada música nova.', 'With Media Session, Windows shows what is playing and media keys work. From version 0.5.0 there are also buttons on the taskbar preview and, if the person wants it, a notice for each new song.'],
    () => `const media = navigator.mediaSession;\nmedia.metadata = new MediaMetadata({\n  title: '${t('Valsa do Tabuleiro', 'Taskbar Waltz')}',\n  artist: '${t('Os Minimizados', 'The Minimised')}',\n});\nmedia.playbackState = 'playing';\nmedia.setActionHandler('play', play);\nmedia.setActionHandler('pause', pause);\nmedia.setActionHandler('nexttrack', next);`, () => { if (!playing) play(); open('music'); }],
];
for (const [name, text, code, run] of RECIPES) {
  const s = document.createElement('section'); s.innerHTML = '<h3></h3><p></p><pre tabindex="0"></pre><button class="btn"></button>'; $('#recipes').append(s);
  const [h, p, c, b] = s.children; b.onclick = run; redraw.push(() => { h.textContent = t(...name); p.textContent = t(...text); c.textContent = code(); b.textContent = t('Experimentar', 'Try it'); b.setAttribute('aria-label', t('Experimentar: ', 'Try it: ') + t(...name)); });
}
redraw.push(() => { $('#inside').textContent = window.chrome?.webview ? t('Estás a ver isto dentro do MyPWAs: os botões fazem as coisas a sério.', 'You are inside MyPWAs: the buttons do the real thing.') : t('Abre este site no MyPWAs para veres os botões a funcionar a sério.', 'Open this site in MyPWAs to see the buttons do the real thing.'); });
$('#mark a').parentNode.querySelectorAll('a').forEach((a) => a.addEventListener('pointerenter', blink));
$('#notes textarea').value = store.get('notes') ?? ''; $('#notes textarea').oninput = (e) => store.set('notes', e.target.value);
$('#move').onclick = () => { moving = !moving; store.set('move', moving ? '1' : '0'); draw(); blink(); };
const speak = (l) => { document.documentElement.lang = l; document.title = t('MyPWAs: fecha a janela, a app fica', 'MyPWAs: close the window, keep the app'); $('#notes textarea').placeholder = t('Escreve aqui, fecha, e volta a abrir.', 'Write here, close it, open it again.'); draw(); };
$('#lang').onclick = () => { const l = en() ? 'pt' : 'en'; store.set('lang', l); speak(l); };
speak(store.get('lang') ?? (navigator.language.startsWith('pt') ? 'pt' : 'en')); hands();
const PAGES = { ajuda: 'help', help: 'help', devs: 'dev', sobre: 'about', about: 'about' }, visit = () => { const id = PAGES[location.hash.slice(1)]; if (id) open(id); return id; };
addEventListener('hashchange', visit); if (!visit() && !small()) open('oven');
navigator.serviceWorker?.addEventListener('message', (e) => { if (e.data === 'bake') { bake(20); toast('oven', t('Outra fornada', 'Another batch'), t('Pedida na notificação.', 'Asked for in the notification.')); } else if (e.data === 'oven') open('oven'); });
if ('serviceWorker' in navigator && location.protocol !== 'file:') navigator.serviceWorker.register('/sw.js').catch(() => {});
