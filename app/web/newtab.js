// Página de inicio de la app Liviano. Habla con la ventana por mensajes:
// la app guarda los ajustes y le avisa a la página cuando cambian.

const webview = window.chrome && window.chrome.webview;
const MODES = {
  eco: 'Eco: ahorra batería y memoria.',
  pro: 'Pro: rápido, sin romper nada.',
  extremo: 'Extremo: lo mínimo indispensable. Puede romper algunos sitios.',
};
const state = { mode: 'pro', noImages: false, suspended: 0, restart: false };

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

$('search').addEventListener('submit', (e) => {
  e.preventDefault();
  const text = $('q').value.trim();
  if (text) send({ type: 'go', text });
});

render();
send({ type: 'hello' });
