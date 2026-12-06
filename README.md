# vicefix

Fork personal de **OF-DL**, versión `1.10.6-vicefix.1`.

> **Créditos:** basado en [OF-DL](https://git.ofdl.tools/sim0n00ps/OF-DL) de **sim0n00ps** (versión 1.10.6).
> El servidor original ya no está disponible; este fork parte del código fuente archivado.
> El código original y sus derechos pertenecen a su autor. Este repositorio solo añade las modificaciones descritas abajo.

Solo descarga contenido al que tu cuenta ya tiene acceso. No salta muros de pago.

## Instalación rápida en otra PC (sin compilar)

📘 **Guía completa paso a paso: [INSTALAR.md](INSTALAR.md)**

1. **Descarga el paquete** desde **[Releases → última versión](https://github.com/Vicefix18/OF-DL/releases/latest)**: en *Assets*, `vicefix-1.10.6-vicefix.1-win-x86.zip`. No uses "Source code": ese es el código fuente.
2. **Descomprímelo** en una carpeta corta, por ejemplo `C:\vicefix`. Clic derecho, luego **Extraer todo**.
3. **Instala FFmpeg** (una sola vez). Abre PowerShell y ejecuta:
   ```powershell
   winget install Gyan.FFmpeg
   ```
4. **Rellena `auth.json`** con tu sesión: `USER_ID`, `USER_AGENT`, `X_BC` y `COOKIE`. El archivo `LEEME.txt` del paquete explica cómo sacarlos del navegador (F12, pestaña Network).
5. **Copia tus claves del CDM** (`device_client_id_blob` y `device_private_key`) a `cdm\devices\chrome_1610\`.
6. **Revisa `rules.json`.** Si tienes uno más nuevo, reemplázalo.
7. **Ejecuta `OF DL.exe`** con doble clic.

El paquete incluye: `OF DL.exe`, `e_sqlite3.dll`, `chromium-scripts\`, `config.conf` (con la configuración de vicefix), `auth.json` vacío, `rules.json` de ejemplo, la carpeta `cdm` vacía y `LEEME.txt`.
No incluye FFmpeg (se instala con un comando), tus claves del CDM ni tu sesión, por seguridad. Tampoco incluye `.playwright` (~550 MB), que solo hace falta para iniciar sesión con navegador; con `DisableBrowserAuth = true` no se usa.

## Cambios respecto a OF-DL 1.10.6

| Cambio | Archivos principales |
|---|---|
| **IDs de 64 bits**: los IDs mayores de 2.147.483.647 ya no fallan (`int` → `long`) | `ApiService.cs`, `FileNameService.cs`, `*SubscribeDto.cs`, `Streams/ListItemDto.cs` |
| **Reglas solo locales**: se leen siempre de `rules.json`, sin peticiones al servidor original | `ApiService.cs` |
| **Sin comprobación de actualizaciones** contra el servidor original | `Program.cs`, `VersionHelper.cs` |
| **DRM en cualquier CDN**: los videos con DRM de `cdn2`, `cdn3`, `cdnN`… se detectan bien (antes solo `cdn3`, el resto daba 403) | `DownloadService.cs` |
| **Cabeceras de navegador** (User-Agent, Referer) en descargas directas, y log del servidor que rechaza | `DownloadService.cs` |
| **Filtro de duración**: opción `MinVideoDurationSeconds` | `Config.cs`, `ConfigService.cs`, mappers, entidades `Medium`, `ApiService.cs` |
| **Filtro de fecha también en mensajes** y mensajes pagados | `ApiService.cs` |
| **Descargas en paralelo**: opción `MaxConcurrentDownloads` (1–5, por defecto 3) | `DownloadService.cs`, `Config.cs`, `ConfigService.cs` |
| **SQLite actualizado** a una versión sin la vulnerabilidad GHSA-2m69-gcr7-jv3q | `OF DL.Core.csproj` |

## Opciones nuevas en `config.conf`

```
Download {
  ...
  MinVideoDurationSeconds = 60     # salta videos de menos de 60 s (0 = desactivado)
}
Performance {
  ...
  MaxConcurrentDownloads = 3       # archivos a la vez, de 1 a 5
}
```

Filtro de fecha (ahora también aplica a mensajes):

```
  DownloadOnlySpecificDates = true
  DownloadDateSelection = "after"     # "after" incluye la fecha indicada
  CustomDate = "2026-01-01"
```

## Archivos necesarios junto al ejecutable

- `config.conf`: configuración
- `auth.json`: sesión (cookie, user-agent, x-bc, user-id)
- `rules.json`: reglas de firma de la API. **Hay que mantenerlo actualizado a mano**, porque este fork no las descarga.
- `cdm/devices/chrome_1610/`: claves del CDM, para videos con DRM
- `ffmpeg.exe` (y `ffprobe`): ruta en `config.conf` o en el PATH

## Autenticación

Con `DisableBrowserAuth = true` se usa `auth.json` directamente. Si la sesión caduca (errores 401 o lista vacía), actualiza la cookie y el user-agent en `auth.json` desde tu navegador.

## Compilar

Requiere el SDK de .NET 10.

```powershell
dotnet test "OF DL.Tests/OF DL.Tests.csproj"
dotnet publish "OF DL.Cli/OF DL.Cli.csproj" -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -o salida
```

El ejecutable queda en `salida\OF DL.exe`.

Para regenerar el paquete listo para usar (`release\*.zip`) con las plantillas de `paquete\`:

```powershell
powershell -ExecutionPolicy Bypass -File .\empaquetar.ps1
```

Para publicarlo como nueva Release (sube antes la versión en `Directory.Build.props`, por ejemplo `1.10.6-vicefix.2`):

```powershell
gh release create v1.10.6-vicefix.2 "release/vicefix-1.10.6-vicefix.2-win-x86.zip" --title "vicefix 1.10.6-vicefix.2" --notes "Cambios: ..."
```

## Aviso

Este proyecto no está asociado con la plataforma de la que descarga. Úsalo bajo tu propia responsabilidad y respeta los términos del servicio y los derechos de los creadores.
