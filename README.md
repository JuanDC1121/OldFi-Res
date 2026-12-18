# OldFi-Res

Reproductor de música en alta fidelidad para Windows. Muestra las carpetas tal como están en el disco y solo lee los archivos: nunca los mueve ni los modifica.

## Descargar

1. Baja `OldFi-Res-1.0.0-win-x64.zip` desde [Releases](https://github.com/JuanDC1121/OldFi-Res/releases/latest).
2. Descomprímelo donde quieras y abre `OldFi-Res.exe`. No hay que instalar nada más.
3. Pulsa **Elegir carpeta** y señala tu música.

Necesita Windows 10 (versión 2004 o posterior) u 11, de 64 bits. La aplicación no está firmada, así que Windows puede mostrar un aviso la primera vez: *Más información → Ejecutar de todas formas*. Esa primera apertura puede tardar unos 20 segundos mientras Windows analiza el archivo; las siguientes, un par.

## Qué hace

- Explora la música por carpetas y subcarpetas, con búsqueda y cola de reproducción.
- Reproduce FLAC y WAV en modo exclusivo, a la frecuencia original de cada canción. También MP3, M4A, AAC y WMA.
- Ecualizador de 10 bandas, balance izquierda/derecha y volumen propio, independiente del de Windows.
- Tema claro u oscuro según Windows, con los colores de la carátula.
- Barra de reproducción con la onda de la canción, en forma de serpiente o clásica.
- La ventana se reorganiza según su tamaño, hasta quedar como minirreproductor.

## Teclado

| Tecla | Acción |
|---|---|
| Espacio | Reproducir o pausar |
| Ctrl + ← / → | Canción anterior o siguiente |
| Mayús + ← / → | Retroceder o avanzar 10 segundos |
| Ctrl + ↑ / ↓ | Volumen de OldFi-Res |
| Ctrl + F | Buscar en la carpeta y sus subcarpetas |
| Retroceso | Subir una carpeta |
| F5 | Volver a leer la carpeta |

## Sonido

- **BIT-PERFECT** aparece cuando las muestras llegan al controlador idénticas a las del archivo: FLAC o WAV, modo exclusivo, volumen de OldFi-Res al 100 %, balance centrado y ecualizador plano.
- El volumen, el balance y el ecualizador se calculan en doble precisión. En su posición neutra no tocan el audio.
- Si el dispositivo no admite el formato de la canción en modo exclusivo, suena por el mezclador de Windows y el panel lo indica.
- Bluetooth: Windows elige el códec (aptX Adaptive, AAC, aptX, SBC, por ese orden). OldFi-Res solo puede desactivar AAC para dar paso a aptX, con un ajuste del registro que Microsoft no documenta. LDAC necesita un controlador de terceros.

## Compilar

Hace falta el SDK de .NET 10.

```powershell
dotnet run --project src/OldFi -c Release
```

Para generar el `.exe` independiente:

```powershell
dotnet publish src/OldFi -p:PublishProfile=win-x64 -o publish/OldFi-Res
```

## Código

| Carpeta | Contenido |
|---|---|
| `src/OldFi.Core` | Decodificadores, salida WASAPI, ecualizador, cola, carpetas y colores. Sin interfaz. |
| `src/OldFi` | Interfaz WPF. |
| `tests/OldFi.Tests` | Pruebas. |

Los ajustes se guardan en `%LOCALAPPDATA%\OldFi`.

## Pruebas

```powershell
dotnet test tests/OldFi.Tests
```

Hay dos grupos que solo se activan con variables de entorno:

- `OLDFI_TEST_MUSIC`: carpeta con FLAC. Comprueba que lo decodificado coincide con la firma MD5 de cada archivo.
- `OLDFI_TEST_OUTPUT=1`: abre el dispositivo real y reproduce silencio. `OLDFI_TEST_DEVICE` elige el dispositivo por una parte de su nombre.

## Bibliotecas de terceros

OldFi-Res usa [NAudio](https://github.com/naudio/NAudio) y .NET. Sus licencias están en la carpeta `licencias`.
