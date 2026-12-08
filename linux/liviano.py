#!/usr/bin/env python3
# Liviano para Linux: navegador propio sobre WebKitGTK (el motor de GNOME Web).
# Ventana, pestañas, barra, bloqueo de anuncios, suspensión de pestañas, modos
# Eco, Pro y Extremo, accesos rápidos y tema claro u oscuro.
#
# Usa la misma página de inicio que la app de Windows (app/web) y la misma
# lista de rastreadores que la extensión (liviano/rules/trackers.json).
#
# Necesita Python 3, PyGObject y WebKitGTK (WebKit2 4.1 o 4.0): instalar.sh
# dice qué paquetes faltan en cada distribución.

import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path
from urllib.parse import quote, unquote, urlparse

import gi

gi.require_version("Gtk", "3.0")
try:
    gi.require_version("WebKit2", "4.1")
except ValueError:
    gi.require_version("WebKit2", "4.0")
from gi.repository import Gdk, GdkPixbuf, Gio, GLib, Gtk, Pango, WebKit2  # noqa: E402

APP_ID = "io.github.lorennsw.Liviano"
REPO_URL = "https://github.com/lorennsw/liviano"
SEARCH_URL = "https://www.google.com/search?q="

MODES = ("eco", "pro", "extremo")
MODE_NAMES = {"eco": "Eco", "pro": "Pro", "extremo": "Extremo"}
MODE_DESC = {
    "eco": "ahorra batería y memoria",
    "pro": "rápido, sin romper nada",
    "extremo": "lo mínimo indispensable",
}
# Minutos sin usar antes de suspender una pestaña.
SLEEP_MINUTES = {"eco": 10, "pro": 30, "extremo": 3}
THEMES = ("auto", "claro", "oscuro")
THEME_NAMES = {"auto": "Automático (como el sistema)", "claro": "Claro", "oscuro": "Oscuro"}

# --- Archivos ------------------------------------------------------------------
# Instalado, todo queda junto a este archivo. Desde el repositorio, se usan las
# carpetas de la app de Windows y de la extensión.
HERE = Path(__file__).resolve().parent


def _first(*paths):
    for p in paths:
        if p.exists():
            return p
    return paths[0]


WEB_DIR = _first(HERE / "web", HERE.parent / "app" / "web")
CALM_CSS = _first(HERE / "inject" / "calm.css", HERE.parent / "liviano" / "content" / "calm.css")
TRACKERS = _first(HERE / "trackers.json", HERE.parent / "liviano" / "rules" / "trackers.json")
ICON = _first(HERE / "liviano.png", HERE.parent / "liviano" / "icons" / "icon128.png")
NEWTAB_URI = (WEB_DIR / "newtab.html").as_uri()

# --perfil=CARPETA usa otra carpeta de datos (sirve para pruebas) y otra
# instancia, para no mezclarse con el Liviano de todos los días.
PROFILE = None
for _a in list(sys.argv[1:]):
    if _a.startswith("--perfil="):
        PROFILE = Path(_a[len("--perfil="):]).expanduser().resolve()
        sys.argv.remove(_a)


def _xdg(var, default):
    return Path(os.environ.get(var) or (Path.home() / default))


if PROFILE:
    CONFIG_DIR, DATA_DIR, CACHE_DIR = PROFILE, PROFILE / "datos", PROFILE / "cache"
    APP_ID += ".p" + hashlib.sha1(str(PROFILE).encode()).hexdigest()[:8]
else:
    CONFIG_DIR = _xdg("XDG_CONFIG_HOME", ".config") / "liviano"
    DATA_DIR = _xdg("XDG_DATA_HOME", ".local/share") / "liviano"
    CACHE_DIR = _xdg("XDG_CACHE_HOME", ".cache") / "liviano"

DESKTOP_FILE = "io.github.lorennsw.Liviano.desktop"


# --- Configuración -------------------------------------------------------------
class Settings:
    """Mismo formato que la app de Windows: clave=valor en config.txt."""

    def __init__(self):
        self.mode = "pro"
        self.no_images = False
        self.theme = "auto"
        self.paused = []

    @property
    def path(self):
        return CONFIG_DIR / "config.txt"

    @classmethod
    def load(cls):
        s = cls()
        try:
            lines = s.path.read_text(encoding="utf-8-sig").splitlines()
        except OSError:
            s.mode = recommended_mode()
            s.save()
            return s
        for line in lines:
            k, sep, v = line.partition("=")
            if not sep:
                continue
            k, v = k.strip(), v.strip()
            if k == "modo" and v in MODES:
                s.mode = v
            elif k == "solo_texto":
                s.no_images = v == "si"
            elif k == "tema" and v in THEMES:
                s.theme = v
            elif k == "pausados":
                seen = []
                for h in v.split(","):
                    h = h.strip().lower()
                    if h and h not in seen:
                        seen.append(h)
                s.paused = seen
        return s

    def save(self):
        try:
            CONFIG_DIR.mkdir(parents=True, exist_ok=True)
            self.path.write_text(
                "modo=%s\nsolo_texto=%s\ntema=%s\npausados=%s\n"
                % (self.mode, "si" if self.no_images else "no", self.theme, ",".join(self.paused)),
                encoding="utf-8",
            )
        except OSError:
            pass


def recommended_mode():
    """Primera vez: hasta 4 GB de memoria, Extremo; hasta 8 GB, Eco; más, Pro."""
    try:
        with open("/proc/meminfo", encoding="ascii") as f:
            for line in f:
                if line.startswith("MemTotal:"):
                    gb = int(line.split()[1]) / (1024 * 1024)
                    if gb <= 4.5:
                        return "extremo"
                    if gb <= 8.5:
                        return "eco"
                    break
    except (OSError, ValueError):
        pass
    return "pro"


def load_trackers():
    try:
        rules = json.loads(TRACKERS.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return []
    domains = []
    for r in rules:
        for d in r.get("condition", {}).get("requestDomains", []):
            d = d.strip().lower()
            if re.fullmatch(r"[a-z0-9.-]+", d) and d not in domains:
                domains.append(d)
    return domains


def build_rules(trackers, mode, no_images, paused):
    """Reglas de bloqueo en el formato de WebKit (content blockers)."""
    rules = []
    unless = ["*" + h for h in paused]

    def block(trigger):
        if unless:
            trigger["unless-domain"] = unless
        rules.append({"trigger": trigger, "action": {"type": "block"}})

    for d in trackers:
        block({
            "url-filter": "^[^:]+://+([^:/]+\\.)?" + d.replace(".", "\\.") + "[:/]",
            "load-type": ["third-party"],
        })
    if mode == "extremo":
        block({"url-filter": ".*", "resource-type": ["font", "media"]})
    if no_images:
        block({"url-filter": ".*", "resource-type": ["image"]})
    if not rules:
        # WebKit no acepta una lista vacía.
        rules.append({"trigger": {"url-filter": "^liviano-sin-reglas:"}, "action": {"type": "block"}})
    return rules


# --- Direcciones ---------------------------------------------------------------
def to_url(text):
    """Lo que se escribe en la barra: una dirección o una búsqueda."""
    t = (text or "").strip()
    if not t:
        return None
    if re.match(r"^[a-zA-Z][a-zA-Z0-9+.-]*://", t) or t.startswith(("about:", "data:", "file:")):
        return t
    if t.startswith(("/", "~/")):
        p = Path(t).expanduser()
        if p.exists():
            return p.resolve().as_uri()
    if " " not in t:
        if re.match(r"^(localhost|\d{1,3}(\.\d{1,3}){3})(:\d+)?(/.*)?$", t):
            return "http://" + t
        if re.match(r"^[^/\s:]+\.[a-zA-Z]{2,}(:\d+)?([/?#].*)?$", t):
            return "https://" + t
    return SEARCH_URL + quote(t)


def host_of(uri):
    try:
        h = urlparse(uri or "").hostname or ""
    except ValueError:
        return ""
    return h[4:] if h.startswith("www.") else h


def is_newtab(uri):
    return bool(uri) and uri.split("#")[0].split("?")[0] == NEWTAB_URI


def address_text(uri):
    if not uri or is_newtab(uri):
        return ""
    if uri.startswith("file://"):
        return unquote(uri)
    return uri


# La página de inicio se escribió para la app de Windows, que habla con ella
# por window.chrome.webview. Acá se le da lo mismo sobre los mensajes de WebKit.
NEWTAB_SHIM = """
(() => {
  if (location.href.split('#')[0].split('?')[0] !== %s) return;
  const listeners = [];
  window.chrome = window.chrome || {};
  window.chrome.webview = {
    postMessage: (m) => window.webkit.messageHandlers.liviano.postMessage(JSON.stringify(m)),
    addEventListener: (type, cb) => { if (type === 'message') listeners.push(cb); },
  };
  window.__livianoRecibir = (data) => { for (const cb of listeners) cb({ data }); };
})();
""" % json.dumps(NEWTAB_URI)

CSS = b"""
.liviano-estado {
  background-color: alpha(@theme_bg_color, 0.96);
  color: @theme_fg_color;
  border: 1px solid alpha(@theme_fg_color, 0.15);
  border-radius: 0 6px 0 0;
  padding: 2px 8px;
  font-size: 90%;
}
.modo-eco .modo-punto { color: #3ebd72; }
.modo-pro .modo-punto { color: #5b8ff5; }
.modo-extremo .modo-punto { color: #f0646a; }
.liviano-suspendida { opacity: 0.55; }
.liviano-cerrar { padding: 0; min-width: 20px; min-height: 20px; }
"""


# --- Pestaña -------------------------------------------------------------------
class Tab:
    def __init__(self):
        self.view = None
        self.ucm = None
        self.title = "Nueva pestaña"
        self.saved_uri = None
        self.saved_state = None
        self.pending_uri = None
        self.loading = False
        self.last_active = time.monotonic()

        self.box = Gtk.Overlay()
        self.status = Gtk.Label(xalign=0, ellipsize=Pango.EllipsizeMode.END, max_width_chars=90)
        self.status.get_style_context().add_class("liviano-estado")
        self.status.set_halign(Gtk.Align.START)
        self.status.set_valign(Gtk.Align.END)
        self.status.set_no_show_all(True)
        self.box.add_overlay(self.status)
        self.box.set_overlay_pass_through(self.status, True)

        self.icon = Gtk.Image()
        self.spinner = Gtk.Spinner()
        self.spinner.set_no_show_all(True)
        self.label = Gtk.Label(label=self.title, xalign=0, ellipsize=Pango.EllipsizeMode.END, width_chars=14, max_width_chars=22)
        self.close_btn = Gtk.Button.new_from_icon_name("window-close-symbolic", Gtk.IconSize.MENU)
        self.close_btn.set_relief(Gtk.ReliefStyle.NONE)
        self.close_btn.get_style_context().add_class("liviano-cerrar")
        row = Gtk.Box(spacing=6)
        row.pack_start(self.icon, False, False, 0)
        row.pack_start(self.spinner, False, False, 0)
        row.pack_start(self.label, True, True, 0)
        row.pack_start(self.close_btn, False, False, 0)
        self.tab_widget = Gtk.EventBox(visible_window=False)
        self.tab_widget.add(row)
        self.tab_widget.show_all()

    @property
    def uri(self):
        if self.view is not None:
            return self.view.get_uri() or self.pending_uri or ""
        return self.saved_uri or self.pending_uri or ""

    @property
    def suspended(self):
        return self.view is None and self.saved_uri is not None


# --- Ventana -------------------------------------------------------------------
class Window(Gtk.ApplicationWindow):
    def __init__(self, app):
        super().__init__(application=app, title="Liviano")
        self.app = app
        self.tabs = []
        self.is_fullscreen = False
        self.set_default_size(1200, 780)
        try:
            self.set_icon_from_file(str(ICON))
        except GLib.Error:
            pass

        # Barra: botones, dirección, modo y menú.
        self.header = Gtk.HeaderBar(show_close_button=True)
        self.back_btn = self._icon_button("go-previous-symbolic", "Atrás (Alt+Izquierda)", "win.back")
        self.fwd_btn = self._icon_button("go-next-symbolic", "Adelante (Alt+Derecha)", "win.forward")
        self.reload_btn = self._icon_button("view-refresh-symbolic", "Recargar (F5)", "win.reload")
        self.home_btn = self._icon_button("go-home-symbolic", "Nueva pestaña de inicio", "win.home")
        nav = Gtk.Box()
        nav.get_style_context().add_class("linked")
        for b in (self.back_btn, self.fwd_btn):
            nav.pack_start(b, False, False, 0)
        self.header.pack_start(nav)
        self.header.pack_start(self.reload_btn)
        self.header.pack_start(self.home_btn)

        self.address = Gtk.Entry(hexpand=True, placeholder_text="Buscar en Google o escribir una dirección")
        self.address.set_size_request(360, -1)
        self.address.connect("activate", self.on_address_activate)
        self.address.connect("key-press-event", self.on_address_key)
        self.address.connect("focus-in-event", lambda e, ev: GLib.idle_add(e.select_region, 0, -1) and False)
        self.header.set_custom_title(self.address)

        self.menu_btn = Gtk.MenuButton(tooltip_text="Menú")
        self.menu_btn.add(Gtk.Image.new_from_icon_name("open-menu-symbolic", Gtk.IconSize.BUTTON))
        self.menu_btn.set_menu_model(self._main_menu())
        self.mode_btn = Gtk.MenuButton()
        mode_row = Gtk.Box(spacing=6)
        dot = Gtk.Label(label="●")
        dot.get_style_context().add_class("modo-punto")
        self.mode_label = Gtk.Label()
        mode_row.pack_start(dot, False, False, 0)
        mode_row.pack_start(self.mode_label, False, False, 0)
        self.mode_btn.add(mode_row)
        self.mode_btn.set_menu_model(self._mode_menu())
        self.header.pack_end(self.menu_btn)
        self.header.pack_end(self.mode_btn)
        self.set_titlebar(self.header)

        # Pestañas y aviso de descargas.
        self.notebook = Gtk.Notebook(scrollable=True, show_border=False)
        self.notebook.connect("switch-page", self.on_switch_page)
        add = Gtk.Button.new_from_icon_name("list-add-symbolic", Gtk.IconSize.MENU)
        add.set_relief(Gtk.ReliefStyle.NONE)
        add.set_tooltip_text("Nueva pestaña (Ctrl+T)")
        add.connect("clicked", lambda b: self.new_tab(None, True))
        add.show()
        self.notebook.set_action_widget(add, Gtk.PackType.END)

        self.info = Gtk.InfoBar(show_close_button=True, revealed=False)
        self.info_label = Gtk.Label(xalign=0, wrap=True)
        self.info.get_content_area().add(self.info_label)
        self.info_folder = self.info.add_button("Abrir carpeta", 1)
        self.info.connect("response", self.on_info_response)

        vbox = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        vbox.pack_start(self.notebook, True, True, 0)
        vbox.pack_start(self.info, False, False, 0)
        self.add(vbox)

        self._setup_actions()
        self.update_mode_button()
        self.connect("window-state-event", self.on_window_state)
        GLib.timeout_add_seconds(60, self.on_sweep_timer)
        self.show_all()

    # --- Armado -----------------------------------------------------------------
    def _icon_button(self, icon, tip, action):
        b = Gtk.Button.new_from_icon_name(icon, Gtk.IconSize.BUTTON)
        b.set_tooltip_text(tip)
        b.set_action_name(action)
        return b

    def _mode_menu(self):
        menu = Gio.Menu()
        modes = Gio.Menu()
        for m in MODES:
            it = Gio.MenuItem.new("%s  —  %s" % (MODE_NAMES[m], MODE_DESC[m]), None)
            it.set_action_and_target_value("win.mode", GLib.Variant("s", m))
            modes.append_item(it)
        menu.append_section(None, modes)
        extra = Gio.Menu()
        extra.append("Solo texto (sin imágenes)", "win.no-images")
        extra.append("Pausar Liviano en este sitio", "win.pause-site")
        extra.append("Suspender las demás pestañas", "win.sleep-tabs")
        menu.append_section(None, extra)
        return menu

    def _main_menu(self):
        menu = Gio.Menu()
        a = Gio.Menu()
        a.append("Nueva pestaña", "win.new-tab")
        a.append("Descargas", "win.downloads")
        a.append("Imprimir…", "win.print")
        a.append("Pantalla completa", "win.fullscreen")
        menu.append_section(None, a)
        b = Gio.Menu()
        themes = Gio.Menu()
        for t in THEMES:
            it = Gio.MenuItem.new(THEME_NAMES[t], None)
            it.set_action_and_target_value("win.theme", GLib.Variant("s", t))
            themes.append_item(it)
        b.append_submenu("Tema", themes)
        b.append("Usar como navegador predeterminado", "win.default-browser")
        b.append("Herramientas de desarrollo", "win.devtools")
        b.append("Acerca de Liviano", "win.about")
        menu.append_section(None, b)
        c = Gio.Menu()
        c.append("Salir", "app.quit")
        menu.append_section(None, c)
        return menu

    def _setup_actions(self):
        cfg = self.app.cfg
        simple = {
            "new-tab": lambda: self.new_tab(None, True, focus_address=True),
            "close-tab": lambda: self.close_tab(self.current()),
            "focus-address": self.focus_address,
            "next-tab": lambda: self.cycle_tab(1),
            "prev-tab": lambda: self.cycle_tab(-1),
            "back": lambda: self._with_view(lambda v: v.can_go_back() and v.go_back()),
            "forward": lambda: self._with_view(lambda v: v.can_go_forward() and v.go_forward()),
            "reload": self.reload_or_stop,
            "home": lambda: self.navigate(self.current(), NEWTAB_URI),
            "fullscreen": lambda: self.set_fullscreen(not self.is_fullscreen),
            "devtools": lambda: self._with_view(lambda v: v.get_inspector().show()),
            "print": lambda: self._with_view(lambda v: WebKit2.PrintOperation.new(v).run_dialog(self)),
            "downloads": lambda: self.open_folder(self.app.download_dir()),
            "about": lambda: self.new_tab(REPO_URL, True),
            "default-browser": self.app.make_default_browser,
            "sleep-tabs": lambda: self.sweep(True),
            "zoom-in": lambda: self._with_view(lambda v: v.set_zoom_level(min(v.get_zoom_level() + 0.1, 3))),
            "zoom-out": lambda: self._with_view(lambda v: v.set_zoom_level(max(v.get_zoom_level() - 0.1, 0.3))),
            "zoom-reset": lambda: self._with_view(lambda v: v.set_zoom_level(1.0)),
        }
        for name, fn in simple.items():
            act = Gio.SimpleAction.new(name, None)
            act.connect("activate", lambda a, p, fn=fn: fn())
            self.add_action(act)

        self.mode_action = Gio.SimpleAction.new_stateful("mode", GLib.VariantType.new("s"), GLib.Variant("s", cfg.mode))
        self.mode_action.connect("activate", lambda a, p: self.app.set_mode(p.get_string()))
        self.add_action(self.mode_action)

        self.theme_action = Gio.SimpleAction.new_stateful("theme", GLib.VariantType.new("s"), GLib.Variant("s", cfg.theme))
        self.theme_action.connect("activate", lambda a, p: self.app.set_theme(p.get_string()))
        self.add_action(self.theme_action)

        self.images_action = Gio.SimpleAction.new_stateful("no-images", None, GLib.Variant("b", cfg.no_images))
        self.images_action.connect("activate", lambda a, p: self.app.set_no_images(not self.app.cfg.no_images))
        self.add_action(self.images_action)

        self.pause_action = Gio.SimpleAction.new_stateful("pause-site", None, GLib.Variant("b", False))
        self.pause_action.connect("activate", lambda a, p: self.app.toggle_pause(host_of(self.current_uri())))
        self.add_action(self.pause_action)

    # --- Pestañas ---------------------------------------------------------------
    def current(self):
        page = self.notebook.get_nth_page(self.notebook.get_current_page())
        for t in self.tabs:
            if t.box is page:
                return t
        return None

    def current_uri(self):
        t = self.current()
        return t.uri if t else ""

    def tab_of(self, view):
        for t in self.tabs:
            if t.view is view:
                return t
        return None

    def _with_view(self, fn):
        t = self.current()
        if t is not None and t.view is not None:
            fn(t.view)

    def new_tab(self, uri=None, select=True, related=None, after_current=False, focus_address=False):
        tab = Tab()
        tab.tab_widget.connect("button-press-event", self.on_tab_click, tab)
        tab.close_btn.connect("clicked", lambda b: self.close_tab(tab))
        cur = self.current()
        pos = self.notebook.page_num(cur.box) + 1 if after_current and cur else -1
        self.notebook.insert_page(tab.box, tab.tab_widget, pos)
        self.notebook.set_tab_reorderable(tab.box, True)
        self.tabs.append(tab)
        self.make_view(tab, related)
        tab.box.show_all()
        if related is None:
            self.navigate(tab, uri or NEWTAB_URI)
        self.set_tab_icon(tab, None)
        if select:
            self.notebook.set_current_page(self.notebook.page_num(tab.box))
            if focus_address or not uri:
                self.focus_address()
            elif tab.view is not None:
                tab.view.grab_focus()
        return tab

    def make_view(self, tab, related=None):
        ucm = WebKit2.UserContentManager()
        ucm.register_script_message_handler("liviano")
        ucm.connect("script-message-received::liviano", self.on_message, tab)
        self.app.apply_content(ucm)
        if related is not None:
            view = WebKit2.WebView(related_view=related, user_content_manager=ucm)
        else:
            view = WebKit2.WebView(web_context=self.app.context, user_content_manager=ucm)
        view.set_settings(self.app.wsettings)
        tab.ucm = ucm
        tab.view = view
        view.connect("notify::title", self.on_title, tab)
        view.connect("notify::uri", self.on_uri, tab)
        view.connect("notify::estimated-load-progress", self.on_progress, tab)
        view.connect("notify::favicon", self.on_favicon, tab)
        view.connect("notify::is-playing-audio", lambda v, p: self.update_tab_label(tab))
        view.connect("load-changed", self.on_load_changed, tab)
        view.connect("create", self.on_create)
        view.connect("close", lambda v: self.close_tab(tab))
        view.connect("decide-policy", self.on_decide_policy)
        view.connect("mouse-target-changed", self.on_mouse_target, tab)
        view.connect("enter-fullscreen", lambda v: self.set_fullscreen(True) or False)
        view.connect("leave-fullscreen", lambda v: self.set_fullscreen(False) or False)
        tab.box.add(view)
        view.show()
        return view

    def navigate(self, tab, uri):
        if tab is None or not uri:
            return
        if tab.view is None:
            self.restore(tab)
        if not self.app.ready:
            # Se espera a que estén listas las reglas de bloqueo.
            tab.pending_uri = uri
            return
        tab.pending_uri = None
        tab.view.load_uri(uri)

    def close_tab(self, tab):
        if tab is None or tab not in self.tabs:
            return
        if len(self.tabs) == 1:
            self.close()
            return
        self.tabs.remove(tab)
        self.notebook.remove_page(self.notebook.page_num(tab.box))
        if tab.view is not None:
            tab.view.destroy()
        tab.box.destroy()

    def close_others(self, keep):
        for t in [t for t in self.tabs if t is not keep]:
            self.close_tab(t)

    def duplicate(self, tab):
        uri = tab.uri
        self.new_tab(uri if uri and not is_newtab(uri) else None, True, after_current=True)

    def cycle_tab(self, step):
        n = self.notebook.get_n_pages()
        if n > 1:
            self.notebook.set_current_page((self.notebook.get_current_page() + step) % n)

    def reload_or_stop(self):
        t = self.current()
        if t is None:
            return
        if t.view is None:
            self.restore(t)
        elif t.loading:
            t.view.stop_loading()
        else:
            t.view.reload()

    # --- Suspensión -------------------------------------------------------------
    def on_sweep_timer(self):
        self.sweep(False)
        return True

    def sweep(self, force):
        limit = SLEEP_MINUTES[self.app.cfg.mode] * 60
        now = time.monotonic()
        cur = self.current()
        for t in self.tabs:
            if t is cur or t.view is None:
                continue
            if force or now - t.last_active > limit:
                self.suspend(t)
        self.app.broadcast()

    def suspend(self, tab):
        """Libera la memoria de la pestaña. Al volver, se recarga con su historial."""
        v = tab.view
        uri = v.get_uri() or ""
        if not uri or is_newtab(uri):
            return
        try:
            if v.is_playing_audio():
                return
        except AttributeError:
            pass
        try:
            tab.saved_state = v.get_session_state().serialize()
        except (AttributeError, GLib.Error):
            tab.saved_state = None
        tab.saved_uri = uri
        tab.view = None
        tab.ucm = None
        tab.loading = False
        v.destroy()
        self.update_tab_label(tab)

    def restore(self, tab):
        view = self.make_view(tab)
        uri, state = tab.saved_uri, tab.saved_state
        tab.saved_uri = tab.saved_state = None
        self.update_tab_label(tab)
        if state is not None:
            try:
                view.restore_session_state(WebKit2.WebViewSessionState.new(state))
                item = view.get_back_forward_list().get_current_item()
                if item is not None:
                    view.go_to_back_forward_list_item(item)
                    return
            except (AttributeError, TypeError, GLib.Error):
                pass
        if uri:
            view.load_uri(uri)

    # --- Eventos de páginas -----------------------------------------------------
    def on_title(self, view, pspec, tab):
        tab.title = view.get_title() or host_of(view.get_uri()) or "Nueva pestaña"
        self.update_tab_label(tab)
        if tab is self.current():
            self.update_window_title()

    def on_uri(self, view, pspec, tab):
        if tab is self.current():
            self.update_address()
            self.update_nav()
        # Hasta que llegue el ícono del sitio (notify::favicon).
        self.set_tab_icon(tab, None)

    def on_progress(self, view, pspec, tab):
        if tab is self.current():
            p = view.get_estimated_load_progress()
            self.address.set_progress_fraction(p if tab.loading and p < 1 else 0)

    def on_load_changed(self, view, event, tab):
        tab.loading = event != WebKit2.LoadEvent.FINISHED
        self.update_tab_label(tab)
        if tab is self.current():
            self.update_nav()
            if not tab.loading:
                self.address.set_progress_fraction(0)
        if event == WebKit2.LoadEvent.FINISHED and is_newtab(view.get_uri()):
            self.app.send_state(tab)

    def on_favicon(self, view, pspec, tab):
        pix = None
        try:
            surface = view.get_favicon()
            if surface is not None:
                w, h = surface.get_width(), surface.get_height()
                pix = Gdk.pixbuf_get_from_surface(surface, 0, 0, w, h)
        except Exception:  # sin pycairo o sin ícono
            pix = None
        self.set_tab_icon(tab, pix)

    def set_tab_icon(self, tab, pix):
        if pix is None and is_newtab(tab.uri or NEWTAB_URI):
            pix = self.app.logo16
        if pix is not None:
            if pix.get_width() != 16:
                pix = pix.scale_simple(16, 16, GdkPixbuf.InterpType.BILINEAR)
            tab.icon.set_from_pixbuf(pix)
        else:
            tab.icon.set_from_icon_name("applications-internet-symbolic", Gtk.IconSize.MENU)

    def on_create(self, view, action):
        # Ventanas emergentes (inicios de sesión, pagos): pestaña conectada a la
        # página que la abrió.
        tab = self.new_tab(None, True, related=view, after_current=True)
        return tab.view

    def on_decide_policy(self, view, decision, kind):
        if kind == WebKit2.PolicyDecisionType.NAVIGATION_ACTION:
            act = decision.get_navigation_action()
            ctrl = bool(act.get_modifiers() & Gdk.ModifierType.CONTROL_MASK)
            if act.get_mouse_button() == 2 or (ctrl and act.get_mouse_button() == 1):
                uri = act.get_request().get_uri()
                if uri:
                    self.new_tab(uri, False, after_current=True)
                    decision.ignore()
                    return True
        elif kind == WebKit2.PolicyDecisionType.RESPONSE:
            if not decision.is_mime_type_supported():
                decision.download()
                return True
        return False

    def on_mouse_target(self, view, hit, modifiers, tab):
        if hit.context_is_link():
            tab.status.set_text(hit.get_link_uri() or "")
            tab.status.show()
        else:
            tab.status.hide()

    def on_message(self, ucm, js_result, tab):
        # Solo se aceptan órdenes de la página de inicio de Liviano.
        if tab.view is None or not is_newtab(tab.view.get_uri()):
            return
        try:
            msg = json.loads(js_result.get_js_value().to_string())
        except (ValueError, AttributeError, GLib.Error):
            return
        if not isinstance(msg, dict):
            return
        kind = msg.get("type")
        if kind == "hello":
            self.app.send_state(tab)
        elif kind == "mode":
            self.app.set_mode(msg.get("mode"))
        elif kind == "noImages":
            self.app.set_no_images(not self.app.cfg.no_images)
        elif kind == "sleep":
            self.sweep(True)
        elif kind == "go":
            url = to_url(msg.get("text"))
            if url:
                self.navigate(tab, url)
                tab.view.grab_focus()
        elif kind == "theme":
            self.app.set_theme(msg.get("theme"))

    # --- Barra y estado ---------------------------------------------------------
    def on_switch_page(self, notebook, page, num):
        for t in self.tabs:
            if t.box is page:
                t.last_active = time.monotonic()
                if t.view is None:
                    GLib.idle_add(self._restore_if_current, t)
                break
        GLib.idle_add(self.update_all)

    def _restore_if_current(self, tab):
        if tab is self.current() and tab.view is None and tab in self.tabs:
            self.restore(tab)
            tab.view.grab_focus()
            self.update_all()
        return False

    def update_all(self):
        self.update_address(force=True)
        self.update_nav()
        self.update_window_title()
        self.update_pause_state()
        return False

    def update_address(self, force=False):
        if self.address.has_focus() and not force:
            return
        uri = self.current_uri()
        self.address.set_text(address_text(uri))
        secure = uri.startswith("https://")
        self.address.set_icon_from_icon_name(
            Gtk.EntryIconPosition.PRIMARY,
            "channel-secure-symbolic" if secure else "system-search-symbolic",
        )

    def update_nav(self):
        t = self.current()
        v = t.view if t else None
        self.back_btn.set_sensitive(bool(v and v.can_go_back()))
        self.fwd_btn.set_sensitive(bool(v and v.can_go_forward()))
        loading = bool(t and t.loading)
        self.reload_btn.set_image(Gtk.Image.new_from_icon_name(
            "process-stop-symbolic" if loading else "view-refresh-symbolic", Gtk.IconSize.BUTTON))
        self.reload_btn.set_tooltip_text("Detener" if loading else "Recargar (F5)")
        self.update_pause_state()

    def update_window_title(self):
        t = self.current()
        self.set_title((t.title + " — Liviano") if t and not is_newtab(t.uri) else "Liviano")

    def update_tab_label(self, tab):
        title = tab.title
        try:
            if tab.view is not None and tab.view.is_playing_audio():
                title = "🔊 " + title
        except AttributeError:
            pass
        tab.label.set_text(title)
        tab.tab_widget.set_tooltip_text(tab.title + (" (suspendida)" if tab.suspended else ""))
        ctx = tab.label.get_style_context()
        if tab.suspended:
            ctx.add_class("liviano-suspendida")
        else:
            ctx.remove_class("liviano-suspendida")
        tab.spinner.set_visible(tab.loading)
        tab.icon.set_visible(not tab.loading)
        if tab.loading:
            tab.spinner.start()
        else:
            tab.spinner.stop()

    def update_pause_state(self):
        h = host_of(self.current_uri())
        self.pause_action.set_enabled(bool(h))
        self.pause_action.set_state(GLib.Variant("b", bool(h) and h in self.app.cfg.paused))

    def update_mode_button(self):
        cfg = self.app.cfg
        ctx = self.mode_btn.get_style_context()
        for m in MODES:
            ctx.remove_class("modo-" + m)
        ctx.add_class("modo-" + cfg.mode)
        self.mode_label.set_text(MODE_NAMES[cfg.mode])
        self.mode_btn.set_tooltip_text("Modo %s: %s.\nAnuncios y rastreadores bloqueados." % (MODE_NAMES[cfg.mode], MODE_DESC[cfg.mode]))
        self.mode_action.set_state(GLib.Variant("s", cfg.mode))
        self.theme_action.set_state(GLib.Variant("s", cfg.theme))
        self.images_action.set_state(GLib.Variant("b", cfg.no_images))
        self.update_pause_state()

    def on_address_activate(self, entry):
        url = to_url(entry.get_text())
        t = self.current()
        if url and t is not None:
            self.navigate(t, url)
            if t.view is not None:
                t.view.grab_focus()

    def on_address_key(self, entry, ev):
        if ev.keyval == Gdk.KEY_Escape:
            self.update_address(force=True)
            t = self.current()
            if t is not None and t.view is not None:
                t.view.grab_focus()
            return True
        return False

    def focus_address(self):
        if not self.header.get_visible():
            return
        self.address.grab_focus()

    def on_tab_click(self, widget, ev, tab):
        if ev.type != Gdk.EventType.BUTTON_PRESS:
            return False
        if ev.button == 2:
            self.close_tab(tab)
            return True
        if ev.button == 3:
            menu = Gtk.Menu()
            for text, fn, ok in (
                ("Nueva pestaña", lambda: self.new_tab(None, True), True),
                ("Recargar", lambda: self.reload_tab(tab), True),
                ("Duplicar", lambda: self.duplicate(tab), True),
                (None, None, True),
                ("Cerrar pestaña", lambda: self.close_tab(tab), True),
                ("Cerrar las demás", lambda: self.close_others(tab), len(self.tabs) > 1),
            ):
                if text is None:
                    menu.append(Gtk.SeparatorMenuItem())
                    continue
                it = Gtk.MenuItem(label=text)
                it.set_sensitive(ok)
                it.connect("activate", lambda i, fn=fn: fn())
                menu.append(it)
            menu.show_all()
            menu.attach_to_widget(widget, None)
            menu.popup_at_pointer(ev)
            return True
        return False

    def reload_tab(self, tab):
        if tab.view is None:
            self.restore(tab)
        else:
            tab.view.reload()

    # --- Pantalla completa y avisos ---------------------------------------------
    def set_fullscreen(self, on):
        if on == self.is_fullscreen:
            return
        self.is_fullscreen = on
        if on:
            self.fullscreen()
        else:
            self.unfullscreen()

    def on_window_state(self, widget, ev):
        full = bool(ev.new_window_state & Gdk.WindowState.FULLSCREEN)
        self.is_fullscreen = full
        self.header.set_visible(not full)
        self.notebook.set_show_tabs(not full)
        return False

    def show_info(self, text, folder=None, error=False):
        self.info_label.set_text(text)
        self.info.set_message_type(Gtk.MessageType.ERROR if error else Gtk.MessageType.INFO)
        self.info_folder.set_visible(folder is not None)
        self._info_folder = folder
        self.info.show_all()
        self.info_folder.set_visible(folder is not None)
        self.info.set_revealed(True)

    def on_info_response(self, bar, response):
        if response == 1 and getattr(self, "_info_folder", None):
            self.open_folder(self._info_folder)
        bar.set_revealed(False)

    def open_folder(self, folder):
        try:
            Gtk.show_uri_on_window(self, Path(folder).as_uri(), Gdk.CURRENT_TIME)
        except GLib.Error as e:
            self.show_info("No se pudo abrir la carpeta: %s" % e.message, error=True)


# --- Aplicación ----------------------------------------------------------------
class Liviano(Gtk.Application):
    def __init__(self):
        super().__init__(application_id=APP_ID, flags=Gio.ApplicationFlags.HANDLES_OPEN)
        self.window = None
        self.ready = False

    def do_startup(self):
        Gtk.Application.do_startup(self)
        GLib.set_application_name("Liviano")
        self.cfg = Settings.load()
        for d in (DATA_DIR, CACHE_DIR):
            d.mkdir(parents=True, exist_ok=True)

        manager = WebKit2.WebsiteDataManager(base_data_directory=str(DATA_DIR), base_cache_directory=str(CACHE_DIR))
        try:
            manager.set_itp_enabled(True)  # prevención de rastreo de WebKit
        except AttributeError:
            pass
        self.context = WebKit2.WebContext.new_with_website_data_manager(manager)
        self.context.get_cookie_manager().set_persistent_storage(
            str(DATA_DIR / "cookies.sqlite"), WebKit2.CookiePersistentStorage.SQLITE)
        try:
            self.context.set_favicon_database_directory(str(CACHE_DIR / "iconos"))
        except (AttributeError, GLib.Error):
            pass
        self.context.connect("download-started", self.on_download)

        self.wsettings = WebKit2.Settings()
        self.wsettings.set_enable_developer_extras(True)
        self.apply_engine_settings()

        try:
            self.logo16 = GdkPixbuf.Pixbuf.new_from_file_at_size(str(ICON), 16, 16)
        except GLib.Error:
            self.logo16 = None
        try:
            self.calm_css = CALM_CSS.read_text(encoding="utf-8")
        except OSError:
            self.calm_css = ""
        self.trackers = load_trackers()
        self.filter = None
        self.filter_store = WebKit2.UserContentFilterStore.new(str(CACHE_DIR / "filtros"))

        provider = Gtk.CssProvider()
        provider.load_from_data(CSS)
        Gtk.StyleContext.add_provider_for_screen(
            Gdk.Screen.get_default(), provider, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        self.watch_system_theme()
        self.apply_theme()

        quit_action = Gio.SimpleAction.new("quit", None)
        quit_action.connect("activate", lambda a, p: self.quit())
        self.add_action(quit_action)
        for action, keys in (
            ("win.new-tab", ["<Primary>t"]),
            ("win.close-tab", ["<Primary>w", "<Primary>F4"]),
            ("win.focus-address", ["<Primary>l", "F6", "<Alt>d"]),
            ("win.next-tab", ["<Primary>Tab", "<Primary>Page_Down"]),
            ("win.prev-tab", ["<Primary><Shift>ISO_Left_Tab", "<Primary>Page_Up"]),
            ("win.back", ["<Alt>Left"]),
            ("win.forward", ["<Alt>Right"]),
            ("win.reload", ["F5", "<Primary>r"]),
            ("win.fullscreen", ["F11"]),
            ("win.devtools", ["F12", "<Primary><Shift>i"]),
            ("win.print", ["<Primary>p"]),
            ("win.zoom-in", ["<Primary>plus", "<Primary>equal", "<Primary>KP_Add"]),
            ("win.zoom-out", ["<Primary>minus", "<Primary>KP_Subtract"]),
            ("win.zoom-reset", ["<Primary>0", "<Primary>KP_0"]),
            ("app.quit", ["<Primary>q"]),
        ):
            self.set_accels_for_action(action, keys)

        self.compile_filters(self.on_ready)

    def get_window(self):
        if self.window is None:
            self.window = Window(self)
            self.window.connect("destroy", lambda w: setattr(self, "window", None))
        return self.window

    def do_activate(self):
        # La primera vez abre la ventana; si Liviano ya estaba abierto, suma una
        # pestaña nueva en esa ventana.
        w = self.get_window()
        w.new_tab(None, True)
        w.present()

    def do_open(self, files, n_files, hint):
        w = self.get_window()
        for i, f in enumerate(files):
            w.new_tab(f.get_uri(), True if i == len(files) - 1 else False)
        if not w.tabs:
            w.new_tab(None, True)
        w.present()

    def on_ready(self):
        self.ready = True
        if self.window is not None:
            for t in self.window.tabs:
                if t.pending_uri and t.view is not None:
                    uri, t.pending_uri = t.pending_uri, None
                    t.view.load_uri(uri)

    # --- Motor y bloqueo --------------------------------------------------------
    def apply_engine_settings(self):
        m = self.cfg.mode
        s = self.wsettings
        s.set_enable_smooth_scrolling(m == "pro")
        s.set_enable_webgl(m != "extremo")
        s.set_enable_page_cache(m != "extremo")
        # Eco y Extremo: ningún video o audio arranca solo.
        s.set_media_playback_requires_user_gesture(m != "pro")
        self.context.set_cache_model(
            WebKit2.CacheModel.DOCUMENT_VIEWER if m == "extremo" else WebKit2.CacheModel.WEB_BROWSER)

    def compile_filters(self, done=None):
        rules = build_rules(self.trackers, self.cfg.mode, self.cfg.no_images, self.cfg.paused)
        data = GLib.Bytes.new(json.dumps(rules).encode("utf-8"))
        self.filter_store.save("liviano", data, None, self.on_filters_saved, done)

    def on_filters_saved(self, store, result, done):
        try:
            self.filter = store.save_finish(result)
        except GLib.Error as e:
            print("Liviano: no se pudieron preparar las reglas de bloqueo:", e.message, file=sys.stderr)
            self.filter = None
        if self.window is not None:
            for t in self.window.tabs:
                if t.ucm is not None:
                    self.apply_content(t.ucm)
        if done is not None:
            done()

    def apply_content(self, ucm):
        """Lo que se agrega a cada página: puente de la página de inicio,
        animaciones recortadas (Eco y Extremo) y reglas de bloqueo."""
        ucm.remove_all_scripts()
        ucm.remove_all_style_sheets()
        ucm.remove_all_filters()
        ucm.add_script(WebKit2.UserScript.new(
            NEWTAB_SHIM, WebKit2.UserContentInjectedFrames.TOP_FRAME,
            WebKit2.UserScriptInjectionTime.START, None, None))
        if self.cfg.mode != "pro" and self.calm_css:
            blocked = []
            for h in self.cfg.paused:
                blocked += ["*://%s/*" % h, "*://*.%s/*" % h]
            ucm.add_style_sheet(WebKit2.UserStyleSheet.new(
                self.calm_css, WebKit2.UserContentInjectedFrames.ALL_FRAMES,
                WebKit2.UserStyleLevel.USER, None, blocked or None))
        if self.filter is not None:
            ucm.add_filter(self.filter)

    # --- Ajustes ----------------------------------------------------------------
    def set_mode(self, mode):
        if mode not in MODES or mode == self.cfg.mode:
            return
        self.cfg.mode = mode
        self.cfg.save()
        self.apply_engine_settings()
        self.compile_filters()
        self.after_settings_change()

    def set_no_images(self, on):
        self.cfg.no_images = bool(on)
        self.cfg.save()
        self.compile_filters()
        self.after_settings_change()

    def toggle_pause(self, host):
        if not host:
            return
        if host in self.cfg.paused:
            self.cfg.paused.remove(host)
        else:
            self.cfg.paused.append(host)
        self.cfg.save()
        self.compile_filters(lambda: self.window and self.window._with_view(lambda v: v.reload()))
        self.after_settings_change()

    def set_theme(self, theme):
        if theme not in THEMES:
            return
        self.cfg.theme = theme
        self.cfg.save()
        self.apply_theme()
        self.after_settings_change()

    def after_settings_change(self):
        if self.window is not None:
            self.window.update_mode_button()
        self.broadcast()

    # --- Tema -------------------------------------------------------------------
    def watch_system_theme(self):
        self.gnome_settings = None
        try:
            src = Gio.SettingsSchemaSource.get_default()
            schema = src.lookup("org.gnome.desktop.interface", True) if src else None
            if schema is not None and schema.has_key("color-scheme"):
                self.gnome_settings = Gio.Settings.new("org.gnome.desktop.interface")
                self.gnome_settings.connect("changed::color-scheme", lambda s, k: self.on_system_theme())
        except GLib.Error:
            self.gnome_settings = None

    def on_system_theme(self):
        if self.cfg.theme == "auto":
            self.apply_theme()
            self.broadcast()

    def system_prefers_dark(self):
        if self.gnome_settings is not None:
            try:
                return self.gnome_settings.get_string("color-scheme") == "prefer-dark"
            except GLib.Error:
                pass
        theme = (Gtk.Settings.get_default().props.gtk_theme_name or "").lower()
        return theme.endswith("-dark") or ":dark" in theme

    def apply_theme(self):
        t = self.cfg.theme
        dark = self.system_prefers_dark() if t == "auto" else t == "oscuro"
        # GTK y las páginas (prefers-color-scheme) siguen esta preferencia.
        Gtk.Settings.get_default().props.gtk_application_prefer_dark_theme = dark

    # --- Página de inicio -------------------------------------------------------
    def send_state(self, tab):
        if tab.view is None or not is_newtab(tab.view.get_uri()):
            return
        state = {
            "mode": self.cfg.mode,
            "noImages": self.cfg.no_images,
            "suspended": sum(1 for t in self.window.tabs if t.suspended) if self.window else 0,
            "restart": False,
            "theme": self.cfg.theme,
        }
        script = "window.__livianoRecibir && window.__livianoRecibir(%s);" % json.dumps(state)
        # evaluate_javascript desde WebKitGTK 2.40; antes, run_javascript.
        try:
            tab.view.evaluate_javascript(script, -1, None, None, None, None)
        except (AttributeError, TypeError):
            try:
                tab.view.run_javascript(script, None, None)
            except TypeError:
                tab.view.run_javascript(script, None, None, None)

    def broadcast(self):
        if self.window is not None:
            for t in self.window.tabs:
                self.send_state(t)

    # --- Descargas --------------------------------------------------------------
    def download_dir(self):
        d = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOWNLOAD)
        return Path(d) if d else Path.home() / "Descargas"

    def on_download(self, context, download):
        download.connect("decide-destination", self.on_download_destination)
        download.connect("finished", self.on_download_finished)
        download.connect("failed", self.on_download_failed)

    def on_download_destination(self, download, suggested):
        folder = self.download_dir()
        folder.mkdir(parents=True, exist_ok=True)
        name = re.sub(r"[/\\\x00]", "_", suggested or "").strip(" .") or "descarga"
        target = folder / name
        stem, suffix, n = target.stem, target.suffix, 1
        while target.exists():
            target = folder / ("%s (%d)%s" % (stem, n, suffix))
            n += 1
        download.set_allow_overwrite(False)
        download.set_destination(target.as_uri())
        download._liviano_path = target
        return True

    def on_download_finished(self, download):
        path = getattr(download, "_liviano_path", None)
        if self.window is not None and path is not None and not getattr(download, "_liviano_failed", False):
            self.window.show_info("Descarga lista: %s" % path.name, folder=path.parent)

    def on_download_failed(self, download, error):
        download._liviano_failed = True
        if error.code == int(WebKit2.DownloadError.CANCELLED_BY_USER):
            return
        if self.window is not None:
            self.window.show_info("La descarga falló: %s" % error.message, error=True)

    # --- Navegador predeterminado ------------------------------------------------
    def make_default_browser(self):
        w = self.window
        dirs = [_xdg("XDG_DATA_HOME", ".local/share")] + [
            Path(p) for p in (os.environ.get("XDG_DATA_DIRS") or "/usr/local/share:/usr/share").split(":") if p]
        if not any((d / "applications" / DESKTOP_FILE).exists() for d in dirs):
            if w:
                w.show_info("Primero instalá Liviano con linux/instalar.sh: crea el acceso que el sistema necesita.", error=True)
            return
        ok = False
        if shutil.which("xdg-settings"):
            ok = subprocess.run(["xdg-settings", "set", "default-web-browser", DESKTOP_FILE]).returncode == 0
        if shutil.which("xdg-mime"):
            r = subprocess.run(["xdg-mime", "default", DESKTOP_FILE, "x-scheme-handler/http",
                                "x-scheme-handler/https", "text/html", "application/xhtml+xml"])
            ok = ok or r.returncode == 0
        if w:
            if ok:
                w.show_info("Listo: Liviano es tu navegador predeterminado.")
            else:
                w.show_info("No se pudo cambiar el navegador predeterminado. Elegí Liviano en la configuración de tu sistema.", error=True)


def main():
    GLib.set_prgname("io.github.lorennsw.Liviano")
    app = Liviano()
    return app.run(sys.argv)


if __name__ == "__main__":
    sys.exit(main())
