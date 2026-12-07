# Liviano

Un navegador liviano para PCs de gama baja, con bloqueo de anuncios, suspensión de pestañas y tres modos: **Eco**, **Pro** y **Extremo**.

## Dos formas de usarlo

| | **App Liviano** (recomendada) | **Extensión + Thorium** |
|---|---|---|
| Qué es | Un navegador propio: su ventana, sus pestañas, su barra. | Thorium o Chromium recortado, con Liviano como extensión. |
| Motor | El motor web que trae Windows (WebView2, el de Edge). | El de Thorium o Chromium. |
| Descarga | Menos de 1 MB. | La carpeta del proyecto, más Thorium si no lo tenés. |
| Actualizaciones de seguridad | Llegan solas con Windows Update. | Las de Thorium. |
| Para quién | Cualquiera con Windows 10 u 11 de 64 bits. | Quien prefiera Thorium o sus extensiones. |

¿Usás Linux? Mirá [Liviano para Linux](#liviano-para-linux).

## App Liviano

### Instalación

1. En la sección **Releases** de este repositorio, bajá `Liviano-app.zip`.
2. Descomprimilo en una carpeta fija, por ejemplo `Documentos\Liviano`.
3. Abrí **Liviano.exe**. Para tenerlo a mano, clic derecho → **Anclar a la barra de tareas**.

Windows puede mostrar un aviso de SmartScreen la primera vez, porque la app no está firmada: tocá **Más información → Ejecutar de todas formas**.

Si tu Windows no tiene el motor WebView2 (viene incluido en Windows 11 y en Windows 10 actualizado), la app te ofrece abrir la página oficial de Microsoft para instalarlo.

### Qué trae

- **Pestañas en la barra de título**, como los navegadores grandes. Clic del medio cierra una pestaña; clic derecho da más opciones.
- **Botón de modo** en la barra: muestra el modo y cuántos anuncios y rastreadores bloqueó en la página. Desde ahí también se activa "Solo texto", se pausa Liviano en un sitio y se suspenden las demás pestañas.
- **Página de inicio** con el buscador y los mismos controles.
- **Atajos:** Ctrl+T nueva pestaña, Ctrl+W cerrar, Ctrl+L barra de direcciones, Ctrl+Tab cambiar de pestaña, Alt+flechas atrás y adelante, F5 recargar, F11 pantalla completa.
- **Ventanas emergentes** (inicios de sesión, pagos) se abren como pestaña, conectadas a la página que las abrió.

Las pestañas suspendidas quedan congeladas en memoria: al volver siguen igual, con lo que hayas escrito. Las que tienen sonido no se suspenden.

### Compilarla vos

La app es un solo archivo de C# ([app/Liviano.cs](app/Liviano.cs)) y se compila con el compilador que ya trae Windows, sin instalar nada: abrí `app\compilar.cmd`. Baja el kit oficial de Microsoft para WebView2 desde nuget.org (9,4 MB, comprobado por su hash) y deja la app en `app\dist\Liviano`.

## Extensión + Thorium

### Qué necesitás

- Windows 10 u 11 de 64 bits.
- Thorium o Chromium. Si no tenés ninguno, Liviano ofrece instalar Thorium.

### Instalación

1. Bajá el proyecto: botón verde **Code → Download ZIP**.
2. Descomprimilo en una carpeta fija, por ejemplo `Documentos\Liviano`.
3. Abrí **Instalar.cmd**. Crea el acceso **Liviano** en el Escritorio.
4. Abrí **Liviano** desde el Escritorio.

Windows puede mostrar un aviso de seguridad al abrir archivos `.cmd` bajados de internet. Son archivos de texto: podés abrirlos con el Bloc de notas y leer qué hacen antes de ejecutarlos.

### Si no tenés Thorium

La primera vez, Liviano detecta tu procesador, elige la versión de Thorium que le corresponde (AVX2, SSE4 o SSE3) y te pregunta si querés instalarla con `winget`, el instalador de paquetes de Windows. Antes de preguntar muestra la versión y la dirección de descarga.

**Leé esa dirección antes de aceptar.** Thorium lo mantiene un grupo chico de voluntarios y el origen de los instaladores puede cambiar. Un navegador maneja tus contraseñas: instalalo solo si confiás en ese origen. Si preferís, instalá Thorium o Chromium por tu cuenta y Liviano lo va a encontrar.

### Controles

- **Nueva pestaña:** buscador, selector de modo, suspender las demás pestañas, mostrar tus sitios más visitados y "Solo texto" (sin imágenes).
- **Clic derecho en una página:** pausar o reanudar Liviano en ese sitio, y activar o quitar "Solo texto".

Las pestañas fijadas, las que tienen sonido y las que tienen texto escrito sin enviar no se suspenden.

### Usar solo la extensión en Chrome o Edge

La carpeta `liviano` es una extensión normal. En `chrome://extensions` activá **Modo de desarrollador**, tocá **Cargar descomprimida** y elegí esa carpeta. Ahí funcionan los modos en las páginas, pero no los recortes del motor.

### Otras formas de abrirlo

```
Liviano.cmd /ver                 muestra qué navegador, modo y opciones usaría, sin abrir nada
Liviano.cmd extremo              fuerza el recorte del motor solo por esta vez
```

Si tu navegador está en otra carpeta o es portable, creá un archivo `navegador.txt` al lado de `Liviano.cmd` con la ruta completa del `.exe` adentro.

## Los tres modos

Valen para las dos formas. La primera vez Liviano elige uno según la memoria de la PC: hasta 4 GB, Extremo; hasta 8 GB, Eco; más, Pro.

| Modo | En las páginas | En el motor |
|---|---|---|
| **Eco** | Bloquea anuncios y rastreadores. Suspende pestañas sin usar a los 10 min. Sin animaciones, sin video o audio que arranca solo, sin precarga. | Un proceso por sitio, sin desplazamiento suave, sin transmisión a otros dispositivos. |
| **Pro** | Bloquea anuncios y rastreadores. Suspende a los 30 min. Precarga enlaces del mismo sitio al pasar el mouse. | Sin recortes visibles; descargas en paralelo. |
| **Extremo** | Todo lo de Eco. Suspende a los 3 min. Bloquea fuentes web y video/audio directo (en la extensión, también marcos de terceros). Sin traductor. | Todo lo de Eco, más un tope de 4 procesos de páginas y sin caché de páginas anteriores. |

Los cambios en las páginas rigen al instante. Los del motor se completan al reiniciar Liviano; la app ofrece un botón para hacerlo y vuelve a abrir tus pestañas.

En los tres modos se apagan además los reportes de fallos, la telemetría, las funciones de IA de Google y el sistema de anuncios integrado en el motor. Extremo puede romper sitios; si pasa, pausá Liviano en ese sitio.

## Límites

- La lista de bloqueo tiene unos 120 dominios conocidos, bastante menos que un bloqueador dedicado como uBlock Origin.
- La app todavía no guarda historial de sesión al cerrarla ni tiene marcadores.
- Con la extensión, la barra de arriba es la de Thorium: el botón de inicio, el del matraz y el menú de extensiones siguen ahí.
- Está probado en una sola PC (Windows 10, Intel i3 de dos núcleos, 4 GB de RAM), con WebView2 157, Thorium 156 y Edge 157. No hay mediciones de cuánta memoria ahorra cada opción.

## Liviano para Linux

Un navegador propio, como la app de Windows, sobre **WebKitGTK** (el motor de GNOME Web). Está escrito en Python ([linux/liviano.py](linux/liviano.py)) y usa la misma página de inicio y la misma lista de bloqueo que las otras versiones.

### Instalación

1. Bajá el proyecto: botón verde **Code → Download ZIP**, y descomprimilo.
2. En una terminal, dentro de la carpeta del proyecto:
   ```
   bash linux/instalar.sh
   ```
   Instala Liviano en tu usuario, sin `sudo`: queda en el menú de aplicaciones y como comando `liviano`.
   Si faltan bibliotecas (PyGObject, GTK 3, WebKit2GTK 4.1 o 4.0), muestra el comando para tu distribución (Debian, Ubuntu, Mint, Fedora, Arch, openSUSE) y pregunta antes de ejecutarlo.
3. Para usarlo como navegador principal: menú ☰ → **Usar como navegador predeterminado**. En Linux esto se hace desde el propio Liviano, sin pasar por la configuración del sistema.

También se puede abrir sin instalar: `python3 linux/liviano.py`.

### Qué trae

- Pestañas, barra con dirección, botón de modo y menú, con el aspecto de tu escritorio (GTK).
- Los tres modos, "Solo texto", pausar Liviano en un sitio y suspender pestañas. Los cambios rigen al instante, sin reiniciar.
- Página de inicio con buscador, accesos rápidos y tema.
- Tema automático, claro u oscuro. En automático sigue al de GNOME.
- Una sola ventana: los enlaces que abrís desde otras apps entran como pestaña nueva.
- Las pestañas suspendidas se liberan de la memoria y, al volver, se recargan con su historial de atrás y adelante.
- Descargas en tu carpeta de Descargas, con aviso al terminar.
- Los mismos atajos que la app de Windows, más Ctrl+Q para salir y Ctrl+más / Ctrl+menos para el zoom.

### Diferencias con la app de Windows

- El botón de modo no muestra cuántos anuncios bloqueó: WebKit no avisa cada bloqueo.
- En Pro no hay precarga de enlaces, y en Eco y Extremo no hay recortes del motor por procesos: WebKitGTK no ofrece esas opciones.
- Se escribió y revisó en Windows, sin abrirlo en Linux: puede necesitar ajustes la primera vez. Si algo falla, abrilo desde la terminal con `liviano` para ver el error.

## Desinstalar

- **App:** borrá la carpeta, y si querés también `%LOCALAPPDATA%\Liviano` (configuración, historial y datos de sesión).
- **Extensión + Thorium:** borrá el acceso del Escritorio y la carpeta. Thorium queda instalado como cualquier programa y se quita desde Configuración → Aplicaciones.
- **Linux:** `bash linux/desinstalar.sh`. Pregunta antes de borrar tus datos.

## Licencia

MIT. Ver [LICENSE](LICENSE).
