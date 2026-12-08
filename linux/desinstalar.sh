#!/usr/bin/env bash
# Quita Liviano para Linux de tu usuario. Pregunta antes de borrar tus datos
# (historial, cookies, accesos rápidos y ajustes).
set -euo pipefail

DATOS="${XDG_DATA_HOME:-$HOME/.local/share}"
APPID="io.github.lorennsw.Liviano"

rm -rf "$DATOS/liviano-app"
rm -f "$HOME/.local/bin/liviano" "$DATOS/applications/$APPID.desktop"
for t in 16 32 48 128; do
  rm -f "$DATOS/icons/hicolor/${t}x${t}/apps/$APPID.png"
done
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATOS/applications" >/dev/null 2>&1 || true
echo "Se quitó la app Liviano."

CONF="${XDG_CONFIG_HOME:-$HOME/.config}/liviano"
CACHE="${XDG_CACHE_HOME:-$HOME/.cache}/liviano"
read -r -p "¿Borrar también tus datos de Liviano (cookies, sesiones, accesos rápidos y ajustes)? No se puede deshacer. [s/N] " r
case "$r" in
  s|S|si|sí|Si|Sí)
    rm -rf "$DATOS/liviano" "$CONF" "$CACHE"
    echo "Datos borrados." ;;
  *) echo "Tus datos quedaron en $DATOS/liviano y $CONF." ;;
esac
