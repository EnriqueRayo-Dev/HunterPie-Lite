import { normalizeRoomId, PROTOCOL_VERSION } from "./protocol.ts";
import { SyncRoom } from "./room.ts";
import type { RelayEnv } from "./room.ts";

export { SyncRoom };

export default {
  async fetch(request: Request, env: RelayEnv): Promise<Response> {
    const url = new URL(request.url);

    if (request.method === "GET" && url.pathname === "/health") {
      return new Response(
        JSON.stringify({
          ok: true,
          service: "hunterpie-lite-relay",
          protocol: PROTOCOL_VERSION,
        }),
        {
          status: 200,
          headers: {
            "content-type": "application/json; charset=utf-8",
            "cache-control": "no-store",
          },
        }
      );
    }

    if (url.pathname === "/ws") {
      const upgrade = request.headers.get("Upgrade");
      if (!upgrade || upgrade.toLowerCase() !== "websocket") {
        return new Response("Expected Upgrade: websocket", { status: 426 });
      }

      const roomId = normalizeRoomId(url.searchParams.get("room"));
      if (!roomId) {
        return new Response("Invalid or missing ?room= parameter.", { status: 400 });
      }

      // Each hunting group (auto:<sha256> or MHW-XXXX) maps to its own isolated Durable Object.
      const id = env.SYNC_ROOMS.idFromName(roomId);
      const stub = env.SYNC_ROOMS.get(id);
      return stub.fetch(request);
    }

    return new Response("Not Found", { status: 404 });
  },
};
