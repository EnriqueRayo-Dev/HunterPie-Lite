import { DurableObject } from "cloudflare:workers";
import { MAX_PEERS_PER_ROOM, normalizeRoomId } from "./protocol.ts";
import type { PeerAttachment } from "./protocol.ts";
import { SyncRoomEngine } from "./roomLogic.ts";
import type { RoomSocket } from "./roomLogic.ts";

export interface RelayEnv {
  SYNC_ROOMS: DurableObjectNamespace<SyncRoom>;
  RELAY_TOKEN?: string;
}

const textDecoder = new TextDecoder();

function wrapSocket(ws: WebSocket): RoomSocket {
  return {
    send: (data: string) => ws.send(data),
    close: (code?: number, reason?: string) => ws.close(code, reason),
    serializeAttachment: (att: PeerAttachment) => ws.serializeAttachment(att),
    deserializeAttachment: () => (ws.deserializeAttachment() as PeerAttachment | null) ?? null,
  };
}

/**
 * Isolated per-group Durable Object using Cloudflare's WebSocket Hibernation API.
 * Strictly zero persistent storage (no SQLite/KV writes) — rooms evaporate once empty.
 */
export class SyncRoom extends DurableObject<RelayEnv> {
  private readonly engine: SyncRoomEngine;
  private readonly socketCache = new WeakMap<WebSocket, RoomSocket>();

  constructor(ctx: DurableObjectState, env: RelayEnv) {
    super(ctx, env);
    this.engine = new SyncRoomEngine({
      getWebSockets: () => this.ctx.getWebSockets().map((ws) => this.getWrapped(ws)),
      nowMs: () => Date.now(),
    });
  }

  async fetch(request: Request): Promise<Response> {
    const url = new URL(request.url);
    const roomId = normalizeRoomId(url.searchParams.get("room"));
    if (!roomId) {
      return new Response("Invalid or missing room parameter.", { status: 400 });
    }

    // Allow up to MAX_PEERS_PER_ROOM joined peers; only reject pre-accept if even unjoined eviction ceiling (2x) is reached.
    if (this.ctx.getWebSockets().length >= MAX_PEERS_PER_ROOM * 2) {
      return new Response("Room is full.", { status: 429 });
    }

    const pair = new WebSocketPair();
    const [client, server] = Object.values(pair);

    this.ctx.acceptWebSocket(server);
    const wrapped = this.getWrapped(server);
    const accepted = this.engine.onAccept(wrapped, roomId);
    if (!accepted) {
      return new Response("Room is full.", { status: 429 });
    }

    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    const text = typeof message === "string" ? message : textDecoder.decode(message);
    this.engine.onMessage(this.getWrapped(ws), text, this.env.RELAY_TOKEN);
  }

  async webSocketClose(ws: WebSocket, code: number, reason: string): Promise<void> {
    this.engine.onClose(this.getWrapped(ws));
    try {
      ws.close(code, reason);
    } catch {
      // Ignore already-closed sockets.
    }
  }

  async webSocketError(ws: WebSocket): Promise<void> {
    this.engine.onClose(this.getWrapped(ws));
  }

  private getWrapped(ws: WebSocket): RoomSocket {
    let wrapped = this.socketCache.get(ws);
    if (!wrapped) {
      wrapped = wrapSocket(ws);
      this.socketCache.set(ws, wrapped);
    }
    return wrapped;
  }
}
