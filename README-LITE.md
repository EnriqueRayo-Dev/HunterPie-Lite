# HunterPie.Lite (para Monster Hunter Wilds) — v1.5.0

Overlay ultra-ligero para **Monster Hunter Wilds** enfocado en **rendimiento puro**, **seguridad antibaneo** y **mínimo impacto en FPS / input lag** (incluso con **G-Sync** y **Frame Generation**), construido sobre el backend oficial de [HunterPie](https://github.com/HunterPie/HunterPie) (licencia Apache-2.0) y una interfaz gráfica completamente nueva en **1 sola ventana DirectComposition + Direct2D + DirectWrite** (`.NET 10`, sin WPF).

---

## Arquitectura y ventajas frente a HunterPie tradicional

1. **Seguridad antibaneo (estrictamente solo-lectura):**
   - Abre el proceso del juego únicamente con `PROCESS_VM_READ | PROCESS_QUERY_INFORMATION` (sin `PROCESS_ALL_ACCESS`).
   - **Cero** inyección de DLL (`HunterPie.Native.dll` no existe aquí), **cero** hooks a DirectX, **cero** `WriteProcessMemory` y **cero** modificación de archivos del juego.
2. **1 sola ventana DirectComposition + Direct2D (sin WPF):**
   - Elimina todas las ventanas transparentes de WPF (`AllowsTransparency="True"`) y el bucle continuo `CompositionTarget.Rendering`.
   - Usa **1 única ventana** (`WS_EX_NOREDIRECTIONBITMAP` + DXGI Flip Model), 100% *click-through* en modo normal, que solo redibuja cuando cambian los datos reales (tope configurable, 20 FPS por defecto; **0% GPU** en reposo o cuando el juego pierde el foco).
3. **Backend optimizado y 100% offline:**
   - Caché de páginas OS de 4 KB sin asignaciones (elimina `Task.Run` y `Marshal.AllocHGlobal` por lectura).
   - Omite escáneres pesados que no se usan en combate y cachea entidades rechazadas.
   - 100% offline: sin updater, cuentas, telemetría ni Discord Rich Presence; todos los iconos vectoriales y de monstruos vienen integrados.

---

## Funciones principales (`v1.5.0`)

### Widget de Monstruos
- **Tarjeta personalizable:** los 35 iconos oficiales de monstruos de MH Wilds integrados offline, barra de vida limpia con HP restante/total arriba, debilidades elementales, corona, furia, indicador **CAPTURABLE** y marcador de captura configurable en la barra de vida, además de filtro de objetivo (solo monstruo rastreado o todos los de la zona).
- **Estados alterados y mecánicas de MH Wilds:** veneno, sueño, parálisis, nitro, fatiga, aturdimiento (KO), **Montura**, **Parry / Offset** (acumulación + conteo), **Choque de Poder (Power Clash)**, **Trampas y Flash** con duración y alertas de degradación/límite (`MAX`), y **Desollador (Flayer)** opcional (desactivado por defecto).
  - Píldoras organizables en **2, 3 o 4 columnas**, con pulso dorado de aviso cuando un efecto está a punto de activarse y posiciones estables.
  - Control granular de **cuándo** y **cómo** aparecen, además de activar/desactivar cada estado individualmente.
- **Partes rompibles y cercenables:** bloque dedicado debajo de los estados con configuración independiente de visibilidad (`≤33%`, `≤50%`, `Al golpear`, `Siempre`) y estilo (`Píldora %`, `Barra + %`, `Valor`, `Barra + HP`).

### Widget de Daño / DPS
- Muestra **daño total**, **DPS real**, **porcentaje del grupo** e **iconos/nombres de las 14 armas** (y opcionalmente cazadores NPC).
- **Dos modos de cronómetro DPS:** `1er golpe → Fin` (desde el primer impacto hasta matar/capturar) o `Solo pegando` (tiempo activo de combate).
- **Soporte inteligente para Mundo Abierto:** evita daño congelado de investigaciones de campo previas y permite elegir cuándo reiniciar el medidor (`Al golpear otro`, `Al morir` o `Manual / Mapa`), más botón de reinicio manual en 1 clic.

### Modo Diseño, Multi-Monitor y Configuración Integrada
- **Panel de configuración dentro del Modo Diseño** (3 pestañas: `Monstruos` con sub-pestañas `Tarjeta` / `Estados` / `Partes`, `Daño / DPS` y `General`) escalable (`75%–220%`) y con tooltips explicativos en cada opción.
- **Velo protector en Modo Diseño:** bloquea clics y teclas hacia el juego mientras reacomodas tus widgets; salir (`ScrollLock`, `Esc`, clic derecho o `Alt+Tab`) guarda todo al instante sin desplazar los widgets.
- **Estiramiento horizontal** desde los bordes izquierdo/derecho de cada widget (o con botones `−/+` si no usas rueda del ratón).
- **Soporte Multi-Monitor:** elige mostrar el overlay sobre la ventana del juego, en un monitor secundario específico o abarcando todos los monitores.
- **Opciones generales:** formato de decimales global (`.0`), **Modo Demo** no destructivo (conserva tu caza real en segundo plano), frecuencia de escaneo (`50–250 ms`), FPS máx. (`15–60 FPS`) e idioma configurable (`es-mx` por defecto, `en-us`, etc.).

---

## Controles y Uso

Ejecuta `HunterPie.Lite.exe` (el icono aparece en la **bandeja del sistema** junto al reloj de Windows).

* **`ScrollLock`** *(o clic izquierdo en el icono de la bandeja)*: activa / desactiva el **Modo Diseño**:
  * **Arrastrar con clic izquierdo:** mueve libremente cualquier widget o el panel de configuración.
  * **Arrastrar borde izquierdo/derecho:** ajusta el ancho horizontal del widget.
  * **Rueda del ratón sobre un widget o panel:** cambia la **escala** (también disponible con botones `−/+` en el panel).
  * **`Ctrl + Rueda` sobre un widget:** cambia la **opacidad** (`20%` – `100%`).
  * **`Esc` / clic derecho / `Alt+Tab`:** sale del Modo Diseño y guarda automáticamente en `lite-config.json`.
* **`F9`**: oculta o muestra el overlay al instante.
* **Clic derecho en el icono de la bandeja:** accesos rápidos (Modo Diseño, Mostrar/Ocultar, Modo Demo, restablecer posiciones, salir).

### Probar sin abrir el juego (Modo Demo)
```powershell
.\HunterPie.Lite.exe --demo --design
```

---

## Configuración recomendada para G-Sync + Frame Generation (NVIDIA)

Para mantener 0 ms extra de input lag:
1. En el **Panel de Control de NVIDIA → Configurar G-SYNC**, selecciona **"Activar para modo de pantalla completa"** *(en lugar de "modo de ventana y pantalla completa")*.
   * *Alternativa si prefieres G-Sync en modo ventana:* abre **NVIDIA Profile Inspector**, crea un perfil para `HunterPie.Lite.exe` y pon **GSYNC - Application Mode** en `Off`.
2. Ejecuta **Monster Hunter Wilds** en **Ventana sin bordes (Borderless Windowed)**.
3. En la pestaña `General` de `HunterPie.Lite`, deja la frecuencia de escaneo en **`100 ms`** y el límite del overlay en **`20 FPS`**.

---

## Cómo actualizar tras un nuevo parche de Monster Hunter Wilds

### Para usuarios finales (sin recompilar)
1. Descarga el nuevo archivo `MonsterHunterWilds.<version>.map` desde [HunterPie/HunterPie (`HunterPie/Address`)](https://github.com/HunterPie/HunterPie/tree/main/HunterPie/Address).
2. Cópialo dentro de la carpeta `Address\` junto a `HunterPie.Lite.exe`.
3. Reinicia `HunterPie.Lite.exe`.

### Para desarrollo (sincronizando con `upstream`)
```powershell
git fetch upstream
git checkout main
git merge --ff-only upstream/main
git checkout lite/main
git merge main
```

---

## Compilar y empaquetar

Requisitos: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) en Windows x64 *(y opcionalmente Inno Setup 6 para generar el instalador `.exe`)*.

```powershell
# Compilar y ejecutar pruebas unitarias
dotnet test HunterPie.Lite.slnx -c Release

# Generar instalador Setup .exe + paquetes ZIP portables (self-contained y slim) en dist\
powershell -ExecutionPolicy Bypass -File Scripts\Publish-Lite.ps1 -Version "1.5.0"
```

Los paquetes en `dist\` soportan múltiples resoluciones y escalados DPI (`PerMonitorV2`), y guardan `lite-config.json` en su propia carpeta si tiene permisos de escritura o en `%LOCALAPPDATA%\HunterPie.Lite` cuando se instalan en `Program Files`.

---

## Licencia y créditos

Basado en el backend open-source de [HunterPie/HunterPie](https://github.com/HunterPie/HunterPie), distribuido bajo licencia **Apache-2.0** (ver [LICENSE](LICENSE)).
