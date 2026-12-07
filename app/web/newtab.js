// Página de inicio de la app Liviano. Habla con la ventana por mensajes:
// la app guarda los ajustes y le avisa a la página cuando cambian.

const webview = window.chrome && window.chrome.webview;
const MODES = {
  eco: 'Eco: ahorra batería y memoria.',
  pro: 'Pro: rápido, sin romper nada.',
  extremo: 'Extremo: lo mínimo indispensable. Puede romper algunos sitios.',
};
const state = { mode: 'pro', noImages: false, suspended: 0, restart: false, theme: 'auto' };
const THEMES = ['auto', 'claro', 'oscuro'];
let iconsWithoutImages = false;

try {
  const saved = localStorage.getItem('mode');
  if (MODES[saved]) state.mode = saved;
} catch {
  // Sin almacenamiento: solo se pierde el pintado instantáneo.
}

const send = (msg) => webview && webview.postMessage(msg);
const $ = (id) => document.getElementById(id);
const modeButtons = [...document.querySelectorAll('.modes button')];

function render() {
  const mode = MODES[state.mode] ? state.mode : 'pro';
  document.body.dataset.mode = mode;
  for (const b of modeButtons) b.setAttribute('aria-checked', String(b.dataset.mode === mode));
  $('toggleText').setAttribute('aria-pressed', String(Boolean(state.noImages)));
  const n = Number(state.suspended) || 0;
  $('sleepCount').hidden = n === 0;
  $('sleepCount').textContent = n;
  $('note').textContent = MODES[mode] + (state.restart ? ' Se completa al reiniciar Liviano.' : '');
  $('restart').hidden = !state.restart;
  $('themeLabel').textContent = 'Tema: ' + (THEMES.includes(state.theme) ? state.theme : 'auto');
  // Con "Solo texto" los accesos no piden íconos: muestran la inicial.
  if (Boolean(state.noImages) !== iconsWithoutImages) {
    iconsWithoutImages = Boolean(state.noImages);
    renderShortcuts();
  }
  try {
    localStorage.setItem('mode', mode);
  } catch {
    // Igual que arriba.
  }
}

if (webview) {
  webview.addEventListener('message', (e) => {
    if (e.data && typeof e.data === 'object') Object.assign(state, e.data);
    render();
  });
}

for (const b of modeButtons) {
  b.addEventListener('click', () => {
    if (b.dataset.mode === state.mode) return;
    state.mode = b.dataset.mode;
    render();
    send({ type: 'mode', mode: b.dataset.mode });
  });
}

$('toggleText').addEventListener('click', () => send({ type: 'noImages' }));

$('sleep').addEventListener('click', () => {
  $('sleep').disabled = true;
  send({ type: 'sleep' });
  setTimeout(() => ($('sleep').disabled = false), 1500);
});

$('restart').addEventListener('click', () => send({ type: 'restart' }));

$('theme').addEventListener('click', () => {
  const next = THEMES[(THEMES.indexOf(state.theme) + 1) % THEMES.length];
  send({ type: 'theme', theme: next });
});

$('search').addEventListener('submit', (e) => {
  e.preventDefault();
  const text = $('q').value.trim();
  if (text) send({ type: 'go', text });
});

// --- Accesos rápidos ----------------------------------------------------------
// Se guardan en esta página (localStorage), dentro de los datos de Liviano.
const MAX_SHORTCUTS = 16;
let shortcuts = [];
let editing = -1;

try {
  const saved = JSON.parse(localStorage.getItem('accesos') || '[]');
  if (Array.isArray(saved)) shortcuts = saved.filter((s) => s && typeof s.url === 'string').slice(0, MAX_SHORTCUTS);
} catch {
  shortcuts = [];
}

function saveShortcuts() {
  try {
    localStorage.setItem('accesos', JSON.stringify(shortcuts));
  } catch {
    // Sin almacenamiento: duran hasta cerrar la pestaña.
  }
}

// "youtube.com" → "https://youtube.com/". Solo http y https.
function toShortcutUrl(text) {
  let t = text.trim();
  if (!t) return null;
  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(t)) t = 'https://' + t;
  try {
    const u = new URL(t);
    if ((u.protocol !== 'http:' && u.protocol !== 'https:') || !u.hostname.includes('.')) return null;
    return u.href;
  } catch {
    return null;
  }
}

function defaultName(url) {
  const host = new URL(url).hostname.replace(/^www\./, '');
  const base = host.split('.')[0];
  return base.charAt(0).toUpperCase() + base.slice(1);
}

function makeIcon(s) {
  const ico = document.createElement('span');
  ico.className = 'ico';
  const letter = () => (ico.textContent = (s.name || '?').charAt(0).toUpperCase());
  if (iconsWithoutImages) {
    letter();
  } else {
    const img = document.createElement('img');
    img.alt = '';
    img.src = new URL('/favicon.ico', s.url).href;
    img.addEventListener('error', () => {
      img.remove();
      letter();
    });
    ico.append(img);
  }
  return ico;
}

function renderShortcuts() {
  const list = $('tiles');
  list.replaceChildren();
  shortcuts.forEach((s, i) => {
    const li = document.createElement('li');
    const a = document.createElement('a');
    a.className = 'tile';
    a.href = s.url;
    a.title = s.name + '\n' + s.url;
    const name = document.createElement('span');
    name.className = 'name';
    name.textContent = s.name;
    a.append(makeIcon(s), name);

    const actions = document.createElement('div');
    actions.className = 'tile-actions';
    const edit = document.createElement('button');
    edit.type = 'button';
    edit.textContent = '✎';
    edit.title = edit.ariaLabel = 'Editar ' + s.name;
    edit.addEventListener('click', () => openDialog(i));
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.textContent = '✕';
    remove.title = remove.ariaLabel = 'Quitar ' + s.name;
    remove.addEventListener('click', () => {
      shortcuts.splice(i, 1);
      saveShortcuts();
      renderShortcuts();
    });
    actions.append(edit, remove);
    li.append(a, actions);
    list.append(li);
  });

  if (shortcuts.length < MAX_SHORTCUTS) {
    const li = document.createElement('li');
    const add = document.createElement('button');
    add.type = 'button';
    add.className = 'tile add';
    const ico = document.createElement('span');
    ico.className = 'ico';
    ico.textContent = '+';
    const name = document.createElement('span');
    name.className = 'name';
    name.textContent = 'Agregar';
    add.append(ico, name);
    add.addEventListener('click', () => openDialog(-1));
    li.append(add);
    list.append(li);
  }
}

function openDialog(index) {
  editing = index;
  const s = shortcuts[index];
  $('shortcutTitle').textContent = s ? 'Editar acceso' : 'Agregar acceso';
  $('scName').value = s ? s.name : '';
  $('scUrl').value = s ? s.url : '';
  $('scError').hidden = true;
  $('shortcutDlg').showModal();
  (s ? $('scName') : $('scUrl')).focus();
}

$('shortcutForm').addEventListener('submit', (e) => {
  const url = toShortcutUrl($('scUrl').value);
  if (!url) {
    e.preventDefault();
    $('scError').hidden = false;
    $('scUrl').focus();
    return;
  }
  const s = { name: $('scName').value.trim() || defaultName(url), url };
  if (editing >= 0) shortcuts[editing] = s;
  else shortcuts.push(s);
  saveShortcuts();
  renderShortcuts();
});

$('scCancel').addEventListener('click', () => $('shortcutDlg').close());

renderShortcuts();
render();
send({ type: 'hello' });
