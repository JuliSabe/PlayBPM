# PlayBPM

Reproductor de música para Windows pensado para recorrer carpetas de DJ, escuchar pistas y estimar sus BPM y tonalidad. Funciona con archivos locales, sin importar una biblioteca por álbumes.

![PlayBPM con el tema Naranja y una pista de prueba](playbpm.png)

## Instalación

1. Descargá **[PlayBPM-Setup-x64.exe](https://github.com/JuliSabe/PlayBPM/releases/latest/download/PlayBPM-Setup-x64.exe)** para Windows 10/11 de 64 bits (x64).
2. Cerrá PlayBPM si ya está abierto. Ejecutá el instalador y pulsá **Instalar**. El paquete incluye .NET y LibVLC. Necesitás Internet durante la instalación para descargar FFmpeg y FFprobe desde [GyanD](https://github.com/GyanD/codexffmpeg/releases/tag/9.1). El instalador comprueba el SHA-256 del ZIP antes de extraerlo.
3. Abrí PlayBPM desde el escritorio o desde Inicio. Arrastrá una carpeta o elegí **+ CARPETA**.

El instalador no tiene firma digital. Windows puede mostrar una advertencia de editor desconocido. Verificá el origen y el SHA-256 en [Releases](https://github.com/JuliSabe/PlayBPM/releases).

## Uso

- Reproduce MP3, WAV, FLAC, AIFF, OGG, AAC, M4A y otros formatos compatibles con LibVLC.
- Seleccioná una carpeta en el panel izquierdo. **Subcarpetas** incluye las pistas de los niveles inferiores. **Todas las pistas** vuelve a la vista general.
- Hacé doble clic en un tema para reproducirlo. La forma de onda permite saltar a otra posición.
- Muestra portada cuando está disponible, formato, tasa de bits, frecuencia de muestreo y duración.
- El análisis de la pista actual se hace en segundo plano. **Analizar lista** procesa las pistas visibles. Se puede cancelar.
- Elegí **Clásico**, **Naranja** o **Matrix** y combiná cada tema con el modo nocturno.

| Tecla | Acción |
| --- | --- |
| Espacio | Reproducir o pausar |
| ← / → | Retroceder o avanzar 5 segundos |
| Ctrl + ← / → | Pista anterior o siguiente |
| Ctrl + F | Buscar por nombre |
| Enter | Reproducir la selección de la lista |
| Esc | Limpiar la búsqueda |

### Análisis y privacidad

PlayBPM analiza hasta 55 segundos de audio para estimar el tempo (70–190 BPM) y la tonalidad con código Camelot. El resultado puede variar con cambios de tempo, modulaciones o ritmos ambiguos. Para la forma de onda procesa la pista completa si dura hasta dos horas.

El análisis se realiza localmente. `%LOCALAPPDATA%\PlayBPM` contiene la configuración, las rutas de la lista y la caché JSON. **Limpiar** vacía la lista sin borrar el audio. Mover o modificar una pista genera una nueva entrada de caché.

Para desinstalar, cerrá la aplicación, eliminá `%LOCALAPPDATA%\Programs\PlayBPM` y los accesos directos de Inicio y del escritorio. Si también querés quitar las preferencias y los análisis, eliminá `%LOCALAPPDATA%\PlayBPM`.

## Desarrollo

Windows x64, SDK de .NET 9 y PowerShell. Para analizar pistas al ejecutar desde el código fuente, instalá `ffmpeg.exe` y `ffprobe.exe` en el `PATH`.

```powershell
dotnet run --project PlayBPM.csproj
```

Para generar el instalador, ejecutá en Windows PowerShell desde la raíz del repositorio:

```powershell
.\packaging\build.ps1
```

El script publica una compilación autónoma x64, incorpora los avisos de terceros y genera `artifacts\PlayBPM-Setup-x64.exe` con el compilador de .NET Framework de Windows. `instalar.ps1` solo recrea los accesos directos de una instalación existente.

Dependencias: [LibVLCSharp y LibVLC](https://www.videolan.org/vlc/libvlc.html), [NAudio.Core](https://github.com/naudio/NAudio) y [FFmpeg](https://ffmpeg.org/). Ver [avisos de terceros](packaging/ThirdParty.txt).
