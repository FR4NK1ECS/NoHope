# NoHope v0.1.0

Lanzador personalizado **100 % local y sin red** (basado en Tauri + Rust + TypeScript) con optimizaciones de CPU, disco, streaming y D3D12 sin pérdida visual, tema negro + carmesí de alto contraste y gestión portable.

## Estructura del proyecto

- `launcher/` — Código fuente del launcher **NoHope** (`src/` frontend TypeScript/CSS, `src-tauri/` backend Rust/Win32, `public/brand/` e iconos).
- `crates/` y `shaders/` — Crates base y shaders de reemplazo requeridos por la compilación del launcher.
- `loader/` — Código fuente del cargador ligero en C# (`vodka-loader.cs`).
- `loader-leonida/` — Otra edición del cargador en C#, con temática de Leonida y los perfiles de consola y calidad del lanzador oficial.
- `scripts/build-nohope.ps1` — Script de compilación y despliegue automático hacia `runtime\vodka-launcher.exe`.
- `runtime/` *(ignorado por Git)* — Copia local ejecutable en tu PC (`vodka.exe`, `vodka-launcher.exe`, DLLs de DLSS/XeSS/D3D12, `vodka-portable.txt`, `launcher-config.json`).

## Características principales (v0.1.0)

- **100 % offline / sin red:** sin auto-actualizador ni conexiones a dominios externos.
- **Identidad NoHope:** tema de alto contraste **NoHope Rojo**, pantalla de arranque e iconos integrados.
- **Optimizaciones de CPU, disco y streaming:** presets de 1 clic, caché Zlib en RAM, topología DirectStorage v2, prioridad de proceso `AboveNormal`, Modo Juego (cierre de apps pesadas en segundo plano), plan Alto rendimiento opcional y control de Reflex Sleep (`LARP_SL_REFLEX_SLEEP`), Wave Boost y Targeted Wake.
- **Aceleración interna D3D12 (0 % pérdida visual, opt-in):**
  - `LARP_CARRIERS` (Listas D3D12 compartidas)
  - `LARP_BUNDLE_RECORD_CACHE` (Caché de bundles de descriptores)
  - `LARP_ASYNC_CLOSE` (Cierre asíncrono de listas D3D12; en la prueba de VODKA 0.7.7 salió peor: compárala en tu PC)
  - `LARP_PRELUDE_UPLOADS` (Subidas rápidas en cola gráfica)
- **Mando de PS5 en el menú:** con un DualSense en uso, **Settings → Control Scheme** muestra un DualSense en vez del mando de Xbox. Va dentro de `vodka.exe`, no del launcher: hace falta un `vodka.exe` compilado con este cambio.

## Requisitos para compilar (Windows)

- **Rust** (`rustup` + toolchain MSVC) y **Visual Studio Build Tools** (C++ Desktop / Windows SDK).
- **Node.js** + **pnpm**.

## Cómo compilar y desplegar

1. Primera vez (instalar dependencias del frontend):
   ```powershell
   cd launcher
   pnpm install
   ```
2. Compilar el launcher en modo release y desplegar automáticamente a `runtime\vodka-launcher.exe`:
   ```powershell
   .\scripts\build-nohope.ps1
   ```

## Cómo ejecutar el juego (para el equipo)

Los archivos pesados (`vodka.exe`, DLLs de DLSS/XeSS) no se guardan en commits de Git. Descarga el paquete `NoHope-0.1.0-portable.zip` desde la pestaña **Releases** de este repositorio privado, extrae su contenido dentro de la carpeta `runtime/` de tu copia local y ejecuta `runtime\vodka-launcher.exe`.

> Documentación técnica original conservada en `docs/UPSTREAM-README.md`.
