# PlayBPM

Reproductor de música para Windows pensado para recorrer carpetas de DJ, escuchar pistas y estimar sus BPM y tonalidad. Funciona con archivos locales, sin importar una biblioteca por álbumes.

![PlayBPM con el tema Glaciar y una pista de prueba](playbpm.png)

## Instalación

1. Descargá **[PlayBPM-Setup-x64.exe](https://github.com/JuliSabe/PlayBPM/releases/latest/download/PlayBPM-Setup-x64.exe)** para Windows 10/11 de 64 bits (x64).
2. Cerrá PlayBPM si ya está abierto. Ejecutá el instalador y pulsá **Instalar**. El paquete incluye .NET y LibVLC. Necesitás Internet durante la instalación para descargar FFmpeg y FFprobe desde [GyanD](https://github.com/GyanD/codexffmpeg/releases/tag/9.1). El instalador comprueba el SHA-256 del ZIP antes de extraerlo.
3. Abrí PlayBPM desde el escritorio o desde Inicio. Arrastrá una carpeta o elegí **+ CARPETA**.

El instalador no tiene firma digital. Windows puede mostrar una advertencia de editor desconocido. Verificá el origen y el SHA-256 en [Releases](https://github.com/JuliSabe/PlayBPM/releases).

## Uso

- Reproduce MP3, WAV, FLAC, AIFF, OGG, AAC, M4A y otros formatos compatibles con LibVLC.
- Seleccioná una carpeta en el panel izquierdo. **Subcarpetas** incluye las pistas de los niveles inferiores. **Todas las pistas** vuelve a la vista general.
- Hacé doble clic en un tema para reproducirlo. La forma de onda permite saltar a otra posición.
- Girá la rueda sobre la barra de volumen para subir o bajar dos puntos por paso.
- Muestra portada cuando está disponible, formato, tasa de bits, frecuencia de muestreo y duración.
- El análisis de la pista actual se hace en segundo plano. **Analizar lista** procesa las pistas visibles. Se puede cancelar.
- En **Ajustes** podés elegir Clásico, Naranja, Matrix, Glaciar, Violeta, Rubí, Ámbar, Grafito o Neón y combinar el tema con el modo nocturno.
- Seleccioná una o varias pistas con Ctrl o Shift. El clic derecho permite mover, copiar, renombrar, volver a analizar, mostrar en el Explorador, quitar de PlayBPM o enviar a la papelera. También podés arrastrar a una carpeta del árbol (Ctrl para copiar).
- El clic derecho en una carpeta permite crear una subcarpeta o quitar esa rama de PlayBPM. El botón de actualización vuelve a buscar archivos nuevos. Las carpetas sin conexión se conservan.

### Calidad del audio

PlayBPM analiza entre tres y siete fragmentos de dos segundos, mide los canales estéreo por separado y compara los agudos con el formato y la tasa de bits. Pasá el mouse sobre una pista para ver cuántos fragmentos aportaron información y hasta dónde llega la señal. Los kHz son una estimación del espectro, distinta de la frecuencia de muestreo.

- **Revisar**: un corte abrupto y repetido sugiere una posible conversión desde un archivo con pérdidas.
- **Amplia**: hay señal entre 18 y 19,5 kHz. **Corte** indica una caída que puede ser normal para ese formato.
- **Variable**: los fragmentos tienen distinta extensión o cortes inconsistentes. **Sin corte**: no se encontró una caída brusca repetida.
- **Limitada**: la frecuencia de muestreo limita los agudos. **Incierta**: faltan fragmentos con señal suficiente o el archivo es demasiado corto.

Un filtro aplicado durante la producción también puede generar un corte. El análisis no certifica el origen ni mide la calidad artística o audible.

### Rekordbox (opcional)

En **Ajustes → Rekordbox**, activá **Usar datos de Rekordbox**. Podés elegir el XML de una colección exportada para consultar BPM y tonalidad por ruta. Volvé a exportar el XML y pulsá F5 si los valores cambian. **Desvincular** deja de usar el XML sin borrarlo. PlayBPM también consulta los BPM de archivos `ANLZ*.DAT` locales en `%APPDATA%\Pioneer\rekordbox\share\PIONEER\USBANLZ`. Para esos archivos usa el tempo más frecuente de la cuadrícula.

Algunos análisis solo conservan el nombre del archivo. La opción **Buscar BPM por nombre de archivo** requiere un nombre único en ambos lados y puede confundir versiones. Está desactivada por defecto. Los datos importados son de solo lectura y tienen prioridad en pantalla. Si desactivás la integración, volvés a ver el análisis local. Al mover o renombrar pistas, es posible que tengas que reubicarlas en Rekordbox.

| Tecla | Acción |
| --- | --- |
| Espacio | Reproducir o pausar |
| ← / → | Retroceder o avanzar 5 segundos |
| Ctrl + ← / → | Pista anterior o siguiente |
| Ctrl + F | Buscar por nombre |
| Enter | Reproducir la selección de la lista |
| Esc | Limpiar la búsqueda |
| F5 | Actualizar carpetas y referencias |
| F2 / Supr | Renombrar / enviar a la papelera con confirmación |

### Análisis y privacidad

PlayBPM analiza hasta 55 segundos de audio para estimar el tempo (70–190 BPM) y la tonalidad con código Camelot. El resultado puede variar con cambios de tempo, modulaciones o ritmos ambiguos. Para la forma de onda procesa la pista completa si dura hasta dos horas.

El análisis se realiza localmente. `%LOCALAPPDATA%\PlayBPM` contiene `settings.json` y `library.db` (SQLite), con las carpetas, exclusiones, movimientos y análisis. La aplicación importa la caché JSON anterior al encontrar cada pista. **Limpiar** quita las carpetas y pistas de la biblioteca sin borrar audio ni análisis. Los movimientos desde PlayBPM conservan el análisis local.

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
