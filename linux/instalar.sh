#!/usr/bin/env bash
# Instala Liviano para Linux en tu usuario (sin sudo): la app, el acceso en el
# menú de aplicaciones y el comando "liviano".
# Si faltan las bibliotecas que necesita, dice cómo instalarlas y pregunta
# antes de hacerlo.
set -euo pipefail

AQUI="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(dirname "$AQUI")"
DATOS="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$DATOS/liviano-app"
BIN="$HOME/.local/bin"
APPID="io.github.lorennsw.Liviano"

# --- Bibliotecas -----------------------------------------------------------------
tiene_todo() {
  python3 - <<'EOF' 2>/dev/null
import gi
gi.require_version("Gtk", "3.0")
try:
    gi.require_version("WebKit2", "4.1")
except ValueError:
    gi.require_version("WebKit2", "4.0")
from gi.repository import Gtk, WebKit2
EOF
}

comando_paquetes() {
  local id="" like=""
  if [ -r /etc/os-release ]; then
    # shellcheck disable=SC1091
    . /etc/os-release
    id="${ID:-}"
    like="${ID_LIKE:-}"
  fi
  case " $id $like " in
    *" debian "*|*" ubuntu "*) echo "sudo apt install python3-gi python3-gi-cairo gir1.2-gtk-3.0 gir1.2-webkit2-4.1" ;;
    *" fedora "*|*" rhel "*) echo "sudo dnf install python3-gobject gtk3 webkit2gtk4.1" ;;
    *" arch "*) echo "sudo pacman -S --needed python-gobject gtk3 webkit2gtk-4.1" ;;
    *" suse "*|*" opensuse "*) echo "sudo zypper install python3-gobject python3-gobject-cairo typelib-1_0-Gtk-3_0 typelib-1_0-WebKit2-4_1" ;;
    *) echo "" ;;
  esac
}

if ! command -v python3 >/dev/null 2>&1 || ! tiene_todo; then
  echo "A Liviano le faltan bibliotecas: Python 3, PyGObject (GTK 3) y WebKitGTK."
  cmd="$(comando_paquetes)"
  if [ -z "$cmd" ]; then
    echo "Instalá con el gestor de paquetes de tu distribución: PyGObject, GTK 3 y WebKit2GTK 4.1 (o 4.0)."
    echo "Después volvé a ejecutar este archivo."
    exit 1
  fi
  echo "En tu sistema se instalan con:"
  echo "    $cmd"
  read -r -p "¿Instalarlas ahora? Te va a pedir tu contraseña. [s/N] " r
  case "$r" in
    s|S|si|sí|Si|Sí) $cmd ;;
    *) echo "No se instaló nada. Cuando las tengas, volvé a ejecutar este archivo."; exit 1 ;;
  esac
  if ! tiene_todo; then
    echo "Todavía falta algo: revisá que se haya instalado WebKit2GTK 4.1 (o 4.0)."
    exit 1
  fi
fi

# --- Archivos ----------------------------------------------------------------------
echo "Instalando en $DEST ..."
rm -rf "$DEST"
mkdir -p "$DEST/web" "$DEST/inject" "$BIN"
cp "$AQUI/liviano.py" "$DEST/liviano.py"
cp "$REPO"/app/web/* "$DEST/web/"
cp "$REPO/liviano/content/calm.css" "$DEST/inject/"
cp "$REPO/liviano/rules/trackers.json" "$DEST/"
cp "$REPO/liviano/icons/icon128.png" "$DEST/liviano.png"
chmod +x "$DEST/liviano.py"

for t in 16 32 48 128; do
  mkdir -p "$DATOS/icons/hicolor/${t}x${t}/apps"
  cp "$REPO/liviano/icons/icon$t.png" "$DATOS/icons/hicolor/${t}x${t}/apps/$APPID.png"
done

cat > "$BIN/liviano" <<EOF
#!/bin/sh
exec python3 "$DEST/liviano.py" "\$@"
EOF
chmod +x "$BIN/liviano"

mkdir -p "$DATOS/applications"
cat > "$DATOS/applications/$APPID.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Liviano
GenericName=Navegador web
Comment=Navegador liviano para PCs de gama baja
Exec=python3 "$DEST/liviano.py" %U
Icon=$APPID
Terminal=false
StartupNotify=true
StartupWMClass=$APPID
Categories=Network;WebBrowser;
Keywords=web;navegador;internet;browser;
MimeType=text/html;application/xhtml+xml;x-scheme-handler/http;x-scheme-handler/https;
Actions=nueva-pestana;

[Desktop Action nueva-pestana]
Name=Nueva pestaña
Exec=python3 "$DEST/liviano.py"
EOF

command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATOS/applications" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -f -t "$DATOS/icons/hicolor" >/dev/null 2>&1 || true

echo
echo "Listo: Liviano está en el menú de aplicaciones."
case ":$PATH:" in
  *":$BIN:"*) echo "También podés abrirlo con el comando: liviano" ;;
  *) echo "Para abrirlo desde la terminal: $BIN/liviano (o agregá $BIN a tu PATH)." ;;
esac
echo "Para usarlo como navegador principal: menú ☰ → Usar como navegador predeterminado."
