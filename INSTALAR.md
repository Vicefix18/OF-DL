# Cómo instalar vicefix en una PC nueva (Windows)

No hace falta compilar nada. Tiempo aproximado: 10 minutos.

## Lo que necesitas tener a mano

- Tu cuenta de GitHub (el repositorio es privado).
- Tus **claves del CDM**: los archivos `device_client_id_blob` y `device_private_key` de tu instalación anterior (carpeta `cdm\devices\chrome_1610\`). Guárdalos en un USB o en un lugar privado. **Nunca los subas al repositorio.**
- Opcional: tu `rules.json` más reciente.

---

## Paso 1: Descargar el paquete (desde Releases)

1. Inicia sesión en **https://github.com**. El repositorio es privado: sin sesión verás "404".
2. Entra en **https://github.com/Vicefix18/OF-DL/releases/latest**.
   (También desde la página del repositorio: columna derecha, sección **Releases**, versión **vicefix 1.10.6-vicefix.1**, marcada como *Latest*.)
3. Baja hasta **Assets** y haz clic en **`vicefix-1.10.6-vicefix.1-win-x86.zip`** (33 MB). La descarga empieza directamente.

> Ignora los enlaces "Source code (zip)" y "Source code (tar.gz)": son el código fuente, no el programa listo para usar.
>
> Alternativa: el mismo zip está en la carpeta [`release/`](release/) del repositorio (ábrelo y pulsa ⬇ *Download raw file*).

## Paso 2: Descomprimir

1. Clic derecho en el zip, luego **Extraer todo...**
2. Elige una ruta **corta**, por ejemplo `C:\vicefix`. Así evitas errores de "ruta demasiado larga".

Dentro tendrás:

```
OF DL.exe           <- el programa
e_sqlite3.dll
config.conf         <- configuración (ya viene con tus ajustes)
auth.json           <- tu sesión (vacío: hay que rellenarlo)
rules.json          <- reglas de la API (ejemplo)
cdm\devices\chrome_1610\   <- aquí van tus claves del CDM
chromium-scripts\
LEEME.txt           <- versión corta de estas instrucciones
```

## Paso 3: Instalar FFmpeg (una sola vez)

1. Abre el menú Inicio, escribe **PowerShell** y ábrelo.
2. Ejecuta:
   ```powershell
   winget install Gyan.FFmpeg
   ```
3. Cierra PowerShell cuando termine. El programa encuentra FFmpeg solo.

> Si `winget` no existe en esa PC, descarga FFmpeg de https://www.gyan.dev/ffmpeg/builds/ y copia `ffmpeg.exe` y `ffprobe.exe` dentro de `C:\vicefix`.

## Paso 4: Rellenar `auth.json` (tu sesión)

1. Abre el navegador e **inicia sesión en la web** normalmente.
2. Pulsa **F12**, luego la pestaña **Network** (Red).
3. Pulsa **F5** para recargar y escribe **`api2`** en el cuadro de filtro.
4. Haz clic en cualquier fila de la lista y busca la sección **Request Headers**.
5. Abre `C:\vicefix\auth.json` con el Bloc de notas y copia cada valor **entre las comillas**:

   | En `auth.json` | Cabecera a copiar |
   |---|---|
   | `USER_ID` | `user-id` |
   | `USER_AGENT` | `user-agent` |
   | `X_BC` | `x-bc` |
   | `COOKIE` | `cookie` (el valor **completo**, es largo) |

   Quedará así (con tus valores):
   ```json
   {
     "USER_ID": "123456789",
     "USER_AGENT": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ...",
     "X_BC": "abc123...",
     "COOKIE": "sess=...; auth_id=...; ..."
   }
   ```
6. Guarda el archivo.

> ⚠️ `auth.json` da acceso a tu cuenta. No lo compartas ni lo subas a ningún sitio.

## Paso 5: Copiar las claves del CDM

Copia `device_client_id_blob` y `device_private_key` a:

```
C:\vicefix\cdm\devices\chrome_1610\
```

Sin ellas, los videos con DRM no se descargan.

## Paso 6: `rules.json`

Si tienes un `rules.json` más nuevo que el de ejemplo (por ejemplo el de tu otra PC), **reemplaza** el de `C:\vicefix`.

## Paso 7: Ejecutar

Doble clic en **`OF DL.exe`**. Si todo está bien, verás:

```
vicefix v1.10.6-vicefix.1
FFmpeg located successfully...
device_client_id_blob located successfully!
device_private_key located successfully!
auth.json located successfully!
rules.json located successfully!
Logged In successfully as ...
```

Las descargas se guardan en `C:\vicefix\__user_data__\sites\OnlyFans\<creador>\`, o en la carpeta que pongas en `DownloadPath` dentro de `config.conf` (usa `\\` en la ruta, por ejemplo `"D:\\Descargas\\OF"`).

---

## Ajustes útiles (`config.conf`)

| Opción | Qué hace |
|---|---|
| `CustomDate = "2026-01-01"` | Solo contenido desde esa fecha (con `DownloadOnlySpecificDates = true` y `DownloadDateSelection = "after"`) |
| `MinVideoDurationSeconds = 60` | Salta videos de menos de 60 segundos (`0` = desactivado) |
| `MaxConcurrentDownloads = 3` | Archivos descargándose a la vez (1 a 5) |
| `DownloadImages = true` | Descargar también fotos |
| `LoggingLevel = "warning"` | Más detalle en `logs\` para diagnosticar problemas |

## Problemas frecuentes

| Mensaje | Solución |
|---|---|
| `auth.json esta vacio o incompleto` | Haz el paso 4 |
| `Cannot locate FFmpeg` | Haz el paso 3, o copia `ffmpeg.exe` en la carpeta |
| 401, o la lista de posts sale vacía | Sesión caducada: repite el paso 4. Si sigue igual, actualiza `rules.json` |
| 403 en videos | Faltan las claves del CDM (paso 5) |
| `JSON integer ... too large` | Estás usando una versión vieja; usa el `OF DL.exe` de este paquete |
| Ruta demasiado larga | Usa una carpeta corta (`C:\vicefix`) o `DownloadPath = "C:\\OF"` |

## Actualizar a una versión nueva

Descarga el zip de la versión más nueva en **[Releases](https://github.com/Vicefix18/OF-DL/releases/latest)**, descomprímelo **encima** de tu carpeta y conserva tus `auth.json`, `config.conf`, `rules.json`, `cdm\` y `users.db`. Para no sobrescribirlos, no copies esos archivos del zip nuevo.
