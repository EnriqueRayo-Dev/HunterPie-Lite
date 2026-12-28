export const PROTOCOL_VERSION = 2;
export const MAX_MESSAGE_BYTES = 16 * 1024;
export const MAX_PEERS_PER_ROOM = 8;
export const MAX_HOST_FRAMES_PER_SECOND = 8;

export const TYPE_HELLO = "hello";
export const TYPE_WELCOME = "welcome";
export const TYPE_CLAIM_HOST = "claim_host";
export const TYPE_RELEASE_HOST = "release_host";
export const TYPE_ROOM_UPDATE = "room_update";
export const TYPE_STATE = "state";
export const TYPE_PING = "ping";
export const TYPE_PONG = "pong";
export const TYPE_ERROR = "error";

export interface SyncPeerInfo {
  id: string;
  n: string;
}

export interface SyncWireEnvelope {
  t: string;
  v?: number;
  room?: string;
  name?: string;
  role?: string;
  tok?: string;
  peerId?: string;
  hostPeerId?: string | null;
  peers?: SyncPeerInfo[];
  seq?: number;
  ts?: number;
  code?: string;
  msg?: string;
  s?: unknown;
}

export interface PeerAttachment {
  id: string;
  name: string;
  roomId: string;
  isHost: boolean;
  joined: boolean;
}

const textEncoder = new TextEncoder();

export function utf8ByteLength(text: string): number {
  return textEncoder.encode(text).byteLength;
}

/**
 * Mirrors HunterPie.Lite/Sync/SyncProtocol.TryNormalizeRoomId exactly:
 * - "auto:<16 hex chars>" -> normalized lowercase
 * - manual codes (3..32 ASCII letters/digits/-/_) -> normalized uppercase
 */
export function normalizeRoomId(raw: string | null | undefined): string | null {
  if (typeof raw !== "string") {
    return null;
  }

  const trimmed = raw.trim();
  if (trimmed.length === 0) {
    return null;
  }

  if (trimmed.toLowerCase().startsWith("auto:")) {
    if (/^auto:[0-9a-fA-F]{16}$/.test(trimmed)) {
      return trimmed.toLowerCase();
    }
    return null;
  }

  if (trimmed.length < 3 || trimmed.length > 32) {
    return null;
  }

  if (!/^[A-Za-z0-9_-]+$/.test(trimmed)) {
    return null;
  }

  return trimmed.toUpperCase();
}
