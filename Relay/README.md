# Micro-Relay BYOR para HunterPie.Lite v2

Este directorio contiene el micro-relay **open-source y sin almacenamiento persistente** para sincronizar datos `Host → Clientes` en **HunterPie.Lite v2** sin depender de ninguna cuenta personal.

---

## 3 formas de usar Sync (sin atarse a una cuenta personal)

1. **Modo Directo (cero nube, cero cuentas):**
   - `HunterPie.Lite.exe` incluye su propio Hub WebSocket embebido (`DirectWebSocketHub`, sin permisos de Administrador).
   - Funciona directo en **LAN, Tailscale, Radmin VPN o ZeroTier**.
2. **BYOR (*Bring Your Own Relay* — 2 minutos, plan gratuito \$0):**
   - Despliega `Relay/cloudflare-worker/` en tu propia cuenta gratuita de Cloudflare (o una de tu grupo de amigos).
   - Pega la URL resultante `wss://<tu-worker>.workers.dev/ws` en la pestaña **`Sala / Sync`**.
3. **Relay comunitario opcional:**
   - Si deseas compartir un relay público por defecto para una publicación, usa una **cuenta gratuita separada exclusiva del proyecto (sin tarjeta de crédito)**. Si algún día alcanza su cuota diaria o se apaga, los clientes vuelven solos a lectura local o cambian de URL en `lite-config.json`.

---

## Despliegue rápido en Cloudflare Workers (Plan Gratuito \$0)

Requisitos: [Node.js](https://nodejs.org/) y una cuenta gratuita de Cloudflare (no requiere tarjeta de crédito).

```powershell
cd Relay\cloudflare-worker
npm install
npx wrangler login
npx wrangler deploy
```

### Verificar que quedó activo
Abre en tu navegador o consulta:
```text
https://<tu-worker>.workers.dev/health
```
Debe responder:
```json
{"ok":true,"service":"hunterpie-lite-relay","protocol":2}
```

### Usarlo en HunterPie.Lite
1. Abre **Modo Diseño** (`ScrollLock` o `Ctrl+Alt+D`).
2. Ve a la pestaña **`Sala / Sync`**.
3. Elige **`Relay (Nube)`**.
4. Pega `wss://<tu-worker>.workers.dev/ws` en **`URL Relay`** y pulsa `Enter` (o **`Aplicar`**).
5. Activa **`Automático`** (crea/une salas aisladas SHA-256 por `Slot 0` cuando hay 2+ humanos) o **`Sala manual`** (código privado tipo `MHW-7K4P`).

> [!TIP]
> **Token privado opcional:** si quieres que solo tus amigos puedan usar tu Worker, ejecuta:
> ```powershell
> npx wrangler secret put RELAY_TOKEN
> ```

---

## Cómo funciona la cuota gratuita (Durable Objects + WebSocket Hibernation)

- Usa `new_sqlite_classes` en `wrangler.toml` únicamente para habilitar Durable Objects en el **plan gratuito** de Cloudflare Workers (**no realiza ninguna escritura en SQLite**).
- Cada grupo de cacería (`?room=auto:<sha256>` o `?room=MHW-XXXX`) se enruta a un **Durable Object independiente** en RAM.
- **Conteo de Cloudflare:**
  - Los mensajes entrantes del Host cuentan en proporción **20:1** (20 mensajes entrantes = 1 request).
  - Los reenvíos salientes hacia clientes son **gratis**.
  - Con la **WebSocket Hibernation API**, los sockets inactivos no cobran duración.
  - Con 100,000 requests/día en el plan gratuito y emisión a ~4.5 Hz, alcanza para **>120 horas de cacería activa diaria a \$0**.

---

## Garantías de seguridad y privacidad

- **Cero PII:** solo reenvía snapshots de combate (IDs numéricos, HP, partes, estados y contadores). Nunca transmite IPs, SteamIDs, rutas locales ni configuraciones.
- **100% efímero:** el último `state` vive solo en RAM mientras el Durable Object está activo y desaparece cuando la sala queda vacía.
- **Límites duros:**
  - Tamaño máximo por mensaje: **16 KB** (`TOO_LARGE`, cierre `1009`).
  - Máximo de jugadores por sala: **8** (`ROOM_FULL`).
  - *Rate-limit* del Host: **8 msg/s** (`RATE_LIMIT`).
  - Solo el `hostPeerId` activo puede emitir `state`.
  - Validación de versión de protocolo (`v = 2`, `BAD_VERSION`).

---

## Pruebas locales del micro-relay (Node 24+)

No requiere `npm install` para ejecutar la suite unitaria del router de salas:

```powershell
node --test Relay/cloudflare-worker/test/room.test.mjs
```
