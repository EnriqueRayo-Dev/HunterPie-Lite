import {
  MAX_HOST_FRAMES_PER_SECOND,
  MAX_MESSAGE_BYTES,
  MAX_PEERS_PER_ROOM,
  normalizeRoomId,
  PROTOCOL_VERSION,
  TYPE_CLAIM_HOST,
  TYPE_ERROR,
  TYPE_HELLO,
  TYPE_PING,
  TYPE_PONG,
  TYPE_RELEASE_HOST,
  TYPE_ROOM_UPDATE,
  TYPE_STATE,
  TYPE_WELCOME,
  utf8ByteLength,
} from "./protocol.ts";
import type { PeerAttachment, SyncPeerInfo, SyncWireEnvelope } from "./protocol.ts";

const textEncoder = new TextEncoder();

function constantTimeEquals(a: string, b: string): boolean {
  const bufA = textEncoder.encode(a);
  const bufB = textEncoder.encode(b);
  const len = Math.max(bufA.length, bufB.length);
  let diff = bufA.length ^ bufB.length;
  for (let i = 0; i < len; i++) {
    diff |= (bufA[i] ?? 0) ^ (bufB[i] ?? 0);
  }
  return diff === 0;
}

export interface RoomSocket {
  send(data: string): void;
  close(code?: number, reason?: string): void;
  serializeAttachment(attachment: PeerAttachment): void;
  deserializeAttachment(): PeerAttachment | null;
}

export interface RoomRuntime {
  getWebSockets(): RoomSocket[];
  nowMs(): number;
}

/**
 * Pure, zero-storage room router decoupled from Cloudflare runtime imports so the exact
 * production logic can be tested natively under Node 24 (including hibernation wake-up).
 */
export class SyncRoomEngine {
  private readonly runtime: RoomRuntime;
  private lastStateJson: string | null = null;
  private stateTimestampsMs: number[] = [];

  constructor(runtime: RoomRuntime) {
    this.runtime = runtime;
  }

  onAccept(ws: RoomSocket, roomId: string): boolean {
    const otherSockets = this.runtime.getWebSockets().filter((s) => s !== ws);
    if (otherSockets.length >= MAX_PEERS_PER_ROOM) {
      // Evict stale unjoined sockets first so unauthenticated zombie connections cannot DoS a room.
      const unjoined = otherSockets.filter((s) => {
        const att = s.deserializeAttachment();
        return !att || !att.joined;
      });
      if (unjoined.length > 0) {
        this.sendError(unjoined[0], "HELLO_TIMEOUT", "Evicted idle unauthenticated socket.");
        this.safeClose(unjoined[0], 1008, "HELLO_TIMEOUT");
      } else {
        this.sendError(ws, "ROOM_FULL", "Room has reached maximum capacity.");
        this.safeClose(ws, 1013, "ROOM_FULL");
        return false;
      }
    }

    const initial: PeerAttachment = {
      id: `p_${crypto.randomUUID().slice(0, 8)}`,
      name: "",
      roomId,
      isHost: false,
      joined: false,
    };
    ws.serializeAttachment(initial);
    return true;
  }

  onMessage(ws: RoomSocket, rawText: string, requiredToken?: string): void {
    if (utf8ByteLength(rawText) > MAX_MESSAGE_BYTES) {
      this.sendError(ws, "TOO_LARGE", "Message exceeded 16 KB limit.");
      this.safeClose(ws, 1009, "TOO_LARGE");
      return;
    }

    let msg: SyncWireEnvelope;
    try {
      const parsed = JSON.parse(rawText) as unknown;
      if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed)) {
        this.sendError(ws, "BAD_JSON", "Invalid protocol frame.");
        return;
      }
      msg = parsed as SyncWireEnvelope;
    } catch {
      this.sendError(ws, "BAD_JSON", "Invalid JSON payload.");
      return;
    }

    if (typeof msg.t !== "string" || msg.t.length === 0) {
      this.sendError(ws, "BAD_JSON", "Missing message type.");
      return;
    }

    switch (msg.t) {
      case TYPE_HELLO:
        this.handleHello(ws, msg, requiredToken);
        break;
      case TYPE_CLAIM_HOST:
        this.handleClaimHost(ws);
        break;
      case TYPE_RELEASE_HOST:
        this.handleReleaseHost(ws);
        break;
      case TYPE_STATE:
        this.handleState(ws, rawText);
        break;
      case TYPE_PING:
        this.safeSend(ws, JSON.stringify({ t: TYPE_PONG, ts: msg.ts }));
        break;
      default:
        break;
    }
  }

  onClose(ws: RoomSocket): void {
    const att = ws.deserializeAttachment();
    if (!att || !att.joined) {
      return;
    }

    if (att.isHost) {
      this.lastStateJson = null;
      this.stateTimestampsMs = [];
    }

    this.broadcastRoomUpdate(att.roomId, ws);
  }

  private handleHello(ws: RoomSocket, msg: SyncWireEnvelope, requiredToken?: string): void {
    const existing = ws.deserializeAttachment();
    if (!existing) {
      this.sendError(ws, "BAD_STATE", "Socket attachment missing.");
      this.safeClose(ws, 1011, "BAD_STATE");
      return;
    }

    if (existing.joined) {
      return;
    }

    if (msg.v !== PROTOCOL_VERSION) {
      this.sendError(ws, "BAD_VERSION", `Expected protocol version ${PROTOCOL_VERSION}.`);
      this.safeClose(ws, 1008, "BAD_VERSION");
      return;
    }

    const requestedRoom = msg.room !== undefined ? normalizeRoomId(msg.room) : existing.roomId;
    const roomId = normalizeRoomId(existing.roomId) ?? requestedRoom;
    if (!roomId || (msg.room !== undefined && requestedRoom !== roomId)) {
      this.sendError(ws, "BAD_ROOM", "Room identifier does not match endpoint room.");
      this.safeClose(ws, 1008, "BAD_ROOM");
      return;
    }

    if (requiredToken && requiredToken.length > 0 && (typeof msg.tok !== "string" || !constantTimeEquals(msg.tok, requiredToken))) {
      this.sendError(ws, "BAD_TOKEN", "Invalid room token.");
      this.safeClose(ws, 1008, "BAD_TOKEN");
      return;
    }

    const otherJoined = this.getJoinedEntries(ws);
    if (otherJoined.length >= MAX_PEERS_PER_ROOM) {
      this.sendError(ws, "ROOM_FULL", "Room has reached maximum capacity.");
      this.safeClose(ws, 1013, "ROOM_FULL");
      return;
    }

    const rawName = typeof msg.name === "string" ? msg.name.trim() : "";
    const sanitizedName = rawName.length > 0 ? rawName.slice(0, 32) : existing.id;
    const hasCurrentHost = otherJoined.some((entry) => entry.att.isHost);
    const wantsHost = typeof msg.role === "string" && msg.role.toLowerCase() === "host";

    const updated: PeerAttachment = {
      id: existing.id,
      name: sanitizedName,
      roomId,
      isHost: !hasCurrentHost && wantsHost,
      joined: true,
    };
    ws.serializeAttachment(updated);

    const { peers, hostPeerId } = this.collectRoomSnapshot();
    const welcome: SyncWireEnvelope = {
      t: TYPE_WELCOME,
      v: PROTOCOL_VERSION,
      room: roomId,
      peerId: updated.id,
      hostPeerId,
      peers,
    };
    this.safeSend(ws, JSON.stringify(welcome));

    if (this.lastStateJson !== null) {
      this.safeSend(ws, this.lastStateJson);
    }

    this.broadcastRoomUpdate(roomId);
  }

  private handleClaimHost(ws: RoomSocket): void {
    const caller = ws.deserializeAttachment();
    if (!caller || !caller.joined) {
      return;
    }

    if (caller.isHost) {
      return;
    }

    for (const entry of this.getJoinedEntries()) {
      const nextIsHost = entry.ws === ws;
      if (entry.att.isHost !== nextIsHost) {
        entry.ws.serializeAttachment({
          id: entry.att.id,
          name: entry.att.name,
          roomId: entry.att.roomId,
          isHost: nextIsHost,
          joined: true,
        });
      }
    }

    this.lastStateJson = null;
    this.stateTimestampsMs = [];
    this.broadcastRoomUpdate(caller.roomId);
  }

  private handleReleaseHost(ws: RoomSocket): void {
    const caller = ws.deserializeAttachment();
    if (!caller || !caller.joined || !caller.isHost) {
      return;
    }

    ws.serializeAttachment({
      id: caller.id,
      name: caller.name,
      roomId: caller.roomId,
      isHost: false,
      joined: true,
    });

    this.lastStateJson = null;
    this.stateTimestampsMs = [];
    this.broadcastRoomUpdate(caller.roomId);
  }

  private handleState(ws: RoomSocket, rawText: string): void {
    const caller = ws.deserializeAttachment();
    if (!caller || !caller.joined || !caller.isHost) {
      return;
    }

    const now = this.runtime.nowMs();
    while (this.stateTimestampsMs.length > 0 && now - this.stateTimestampsMs[0] >= 1000) {
      this.stateTimestampsMs.shift();
    }

    if (this.stateTimestampsMs.length >= MAX_HOST_FRAMES_PER_SECOND) {
      this.sendError(ws, "RATE_LIMIT", "Host state rate limit exceeded.");
      return;
    }

    this.stateTimestampsMs.push(now);
    this.lastStateJson = rawText;

    for (const entry of this.getJoinedEntries(ws)) {
      this.safeSend(entry.ws, rawText);
    }
  }

  private getJoinedEntries(exclude?: RoomSocket): Array<{ ws: RoomSocket; att: PeerAttachment }> {
    const entries: Array<{ ws: RoomSocket; att: PeerAttachment }> = [];
    for (const socket of this.runtime.getWebSockets()) {
      if (socket === exclude) {
        continue;
      }
      const att = socket.deserializeAttachment();
      if (att && att.joined) {
        entries.push({ ws: socket, att });
      }
    }
    return entries;
  }

  private collectRoomSnapshot(exclude?: RoomSocket): { peers: SyncPeerInfo[]; hostPeerId: string | null } {
    const peers: SyncPeerInfo[] = [];
    let hostPeerId: string | null = null;
    for (const entry of this.getJoinedEntries(exclude)) {
      peers.push({ id: entry.att.id, n: entry.att.name });
      if (entry.att.isHost && hostPeerId === null) {
        hostPeerId = entry.att.id;
      }
    }
    return { peers, hostPeerId };
  }

  private broadcastRoomUpdate(roomId: string, exclude?: RoomSocket): void {
    const targets = this.getJoinedEntries(exclude);
    if (targets.length === 0) {
      return;
    }

    const { peers, hostPeerId } = this.collectRoomSnapshot(exclude);
    const update: SyncWireEnvelope = {
      t: TYPE_ROOM_UPDATE,
      v: PROTOCOL_VERSION,
      room: roomId,
      hostPeerId,
      peers,
    };
    const json = JSON.stringify(update);
    for (const entry of targets) {
      this.safeSend(entry.ws, json);
    }
  }

  private sendError(ws: RoomSocket, code: string, msg: string): void {
    const err: SyncWireEnvelope = { t: TYPE_ERROR, code, msg };
    this.safeSend(ws, JSON.stringify(err));
  }

  private safeSend(ws: RoomSocket, data: string): void {
    try {
      ws.send(data);
    } catch {
      // Closed socket cleanup is handled by webSocketClose / webSocketError.
    }
  }

  private safeClose(ws: RoomSocket, code: number, reason: string): void {
    try {
      ws.close(code, reason);
    } catch {
      // Ignore already-closed sockets.
    }
  }
}
