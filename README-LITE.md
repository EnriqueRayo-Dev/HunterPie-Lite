# HunterPie.Lite (para Monster Hunter Wilds) — v2.0.0

Overlay ultra-ligero para **Monster Hunter Wilds** enfocado en **rendimiento puro**, **seguridad antibaneo**, **sincronización Host → Cliente en multijugador** y **mínimo impacto en FPS / input lag** (compatible con **G-Sync**, **MPO3** y **DLSS Frame Generation**), construido sobre el backend oficial de [HunterPie](https://github.com/HunterPie/HunterPie) (licencia Apache-2.0) y una interfaz nativa en **1 sola ventana DirectComposition + Direct2D + DirectWrite** (`.NET 10`, sin WPF).

---

## Arquitectura y ventajas frente a HunterPie tradicional

1. **Seguridad antibaneo (estrictamente solo-lectura):**
   - Abre el proceso del juego únicamente con `PROCESS_VM_READ | PROCESS_QUERY_INFORMATION` (sin `PROCESS_ALL_ACCESS`).
   - **Cero** inyección de DLL (`HunterPie.Native.dll` no existe aquí), **cero** hooks a DirectX, **cero** `WriteProcessMemory` y **cero** modificación de archivos del juego.
2. **1 sola ventana DirectComposition + DXGI FlipDiscard (sin WPF):**
   - Selecciona explícitamente el adaptador DXGI del monitor donde corre el juego (evita copias entre iGPU y GPU dedicada), fija `MaximumFrameLatency = 1` y usa **2 buffers `FlipDiscard`** para coexistir con **MPO3**, **G-Sync** y **DLSS Frame Generation**.
   - 100% *click-through* en modo normal y **0% GPU** en reposo o cuando el juego pierde foco; diagnostica automáticamente si hardware MPO está activo en `HunterPie.Lite.log`.
3. **Backend optimizado y Sync opcional:**
   - Caché de páginas OS de 4 KB sin asignaciones y omisión de escáneres pesados no utilizados.
   - 100% offline por defecto (`Sync = Off`); todos los iconos vectoriales y los 35 iconos de monstruos vienen integrados.

---

## Novedades principales (`v2.0.0`)

### Sincronización Multijugador Host → Clientes (`Sync v2.0`)
En Monster Hunter Wilds, los clientes que se unen a la misión de otra persona no siempre reciben todos los datos de partes rotas, montura, flash, trampas o estados acumulados en memoria local. **Sync v2.0** resuelve esto sin tocar el juego:
- **Modos:** `Desactivado` (offline por defecto), `Automático` (genera una sala aislada SHA-256 anclada al líder de la misión/grupo y se desconecta en solitario) o `Sala Manual` (`MHW-XXXX`).
- **Dos transportes:**
  - **Relay WebSocket (BYOR / Cloudflare Workers Durable Objects):** incluido en [Relay/cloudflare-worker](Relay/cloudflare-worker), cero almacenamiento persistente, hibernación gratuita y soporte de `RELAY_TOKEN` opcional.
  - **Hub Directo LAN / VPN embebido:** servidor WebSocket sin permisos de Administrador ideal para LAN, Tailscale, Radmin VPN o ZeroTier (con protección anti-CSWSH, token opcional y broadcast paralelo).
- **Preferencias 100% independientes por jugador:** el Host transmite datos neutros y cada cliente aplica localmente su propio idioma, filtro de monstruos, visibilidad de NPCs, modo de DPS y resaltado de jugador local (`IsMyself`).
- **Invitación rápida:** copia/pega enlaces `hplite://...` (con soporte de archivo `sync-invite.txt` al lado del `.exe` que se importa y borra automáticamente) y failover automático si el Host desconecta.

### Widget de Monstruos
- Los **35 iconos oficiales** de monstruos de MH Wilds integrados offline, barra de vida limpia con HP restante/total arriba, debilidades elementales, corona, furia, etiqueta **CAPTURABLE** y marcador de captura configurable en la barra de vida.
- Estados alterados y mecánicas de Wilds (**Montura**, **Parry / Offset**, **Choque de Poder**, **Trampas y Flash** con degradación/límite `MAX`, **Desollador** opcional) en **2, 3 o 4 columnas** con pulso dorado suave y posiciones fijas. En multijugador cambia automáticamente a `%` real para evitar conteos inexactos entre varios cazadores.
- Bloque dedicado de partes rompibles y cercenables con reglas de aparición (`≤33%`, `≤50%`, `Al golpear`, `Siempre`) y estilos configurables.

### Widget de Daño / DPS
- Daño total, DPS real (`1er golpe → Fin` o `Solo pegando`), porcentaje, iconos/nombres de las 14 armas y soporte NPCs.
- Reinicio inteligente en **Mundo Abierto** (`Al golpear otro` / `Al morir` / `Manual / Mapa`), protección contra daño congelado de investigaciones previas y reinicio manual en 1 clic.

### Modo Diseño, Atajos Personalizables y Multi-Monitor
- **Panel de configuración integrado** (4 pestañas: `Monstruos`, `Daño / DPS`, `Sync`, `General`) escalable (`75%–220%`) con tooltips explicativos y velo protector que bloquea clics/teclas hacia el juego.
- **Atajos reasignables:** `ScrollLock` y **`Ctrl+Alt+D`** por defecto para teclados 60%/65%/TKL/laptops sin `ScrollLock`, más `F9` para mostrar/ocultar el overlay.
- **Soporte Multi-Monitor** (`Ventana del juego`, monitor específico o `Todos los monitores`), decimales globales (`.0`) y **Modo Demo** no destructivo.

---

## Controles y Uso

Ejecuta `HunterPie.Lite.exe` (el icono aparece en la **bandeja del sistema** junto al reloj de Windows).

* **`ScrollLock`** o **`Ctrl+Alt+D`** *(configurable en `General`, o clic izquierdo en la bandeja)*: activa / desactiva el **Modo Diseño**:
  * **Arrastrar con clic izquierdo:** mueve libremente cualquier widget o el panel.
  * **Arrastrar borde izquierdo/derecho:** ajusta el ancho horizontal del widget.
  * **Rueda del ratón (o botones `−/+`):** cambia la **escala**; **`Ctrl + Rueda`** cambia la **opacidad**.
  * **`Esc` / clic derecho fuera del panel / `Alt+Tab`:** sale y guarda en `lite-config.json`.
* **`F9`** *(configurable)*: oculta o muestra el overlay al instante.

### Probar sin abrir el juego (Modo Demo)
```powershell
.\HunterPie.Lite.exe --demo --design
```

---

## Configuración recomendada para G-Sync + DLSS Frame Generation (NVIDIA)

Para mantener **0 ms extra de input lag** con Frame Generation (2x / Multi Frame Gen 3x-4x):
1. **Panel de Control de NVIDIA / NVIDIA App:**
   - **Configurar G-SYNC:** **"Activar para modo de pantalla completa"** *(no "ventana y pantalla completa")*.
   - **Perfil de `HunterPie.Lite.exe`:** **Tecnología del monitor = Frecuencia de actualización fija** y **Sincronización vertical = Desactivado**.
   - **Perfil de `MonsterHunterWilds.exe`:** **Sincronización vertical = Activado** en NVIDIA, **V-Sync = Desactivado** dentro del juego y **NVIDIA Reflex = Activado + Boost**.
2. **Asegura que Hardware MPO esté activo (`MPO MaxPlanes > 1`, clave en monitores 240Hz+ HDR):**
   - En monitores 1440p/4K de 240Hz+ conectados por **DisplayPort 1.4a con DSC activo**, NVIDIA suele limitar `MPO MaxPlanes` a `1`, forzando composición DWM (`Composed: Flip`) sobre cualquier overlay.
   - **Solución:** desactiva **DSC** en el OSD de tu monitor (o conecta mediante un cable **HDMI 2.1 certificado de 48 Gbps** sin DSC para mantener 240Hz + 10-bit RGB Full + HDR + MPO3). `HunterPie.Lite.log` indica automáticamente al iniciar si `Hardware MPO` está activo en tu pantalla.
3. En `HunterPie.Lite` (`General`), deja el escaneo en **`100 ms`** y el tope de FPS en **`15–20 FPS`**.

---

## Cómo actualizar tras un nuevo parche de Monster Hunter Wilds

### Para usuarios finales (sin recompilar)
1. Descarga el nuevo archivo `MonsterHunterWilds.<version>.map` desde [HunterPie/HunterPie (`HunterPie/Address`)](https://github.com/HunterPie/HunterPie/tree/main/HunterPie/Address).
2. Cópialo dentro de la carpeta `Address\` junto a `HunterPie.Lite.exe` y reinicia.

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

Requisitos: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) en Windows x64 *(y opcionalmente Inno Setup 6 para el instalador `.exe`, y Node.js 22+ para pruebas del Relay)*.

```powershell
# Compilar y ejecutar pruebas unitarias (.NET)
dotnet test HunterPie.Lite.slnx -c Release

# Pruebas del Cloudflare Worker Relay
npm --prefix Relay\cloudflare-worker test

# Generar instalador Setup .exe + paquetes ZIP portables (self-contained y slim) en dist\
powershell -ExecutionPolicy Bypass -File Scripts\Publish-Lite.ps1 -Version "2.0.0"
```

---

## Licencia y créditos

Basado en el backend open-source de [HunterPie/HunterPie](https://github.com/HunterPie/HunterPie), distribuido bajo licencia **Apache-2.0** (ver [LICENSE](LICENSE)).
