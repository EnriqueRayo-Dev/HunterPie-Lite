import test from "node:test";
import assert from "node:assert/strict";
import {
  MAX_HOST_FRAMES_PER_SECOND,
  MAX_MESSAGE_BYTES,
  MAX_PEERS_PER_ROOM,
  normalizeRoomId,
  PROTOCOL_VERSION,
} from "../src/protocol.ts";
import { SyncRoomEngine } from "../src/roomLogic.ts";

class FakeSocket {
  constructor() {
    this.sent = [];
    this.closed = null;
    this.attachment = null;
  }

  send(data) {
    this.sent.push(JSON.parse(data));
  }

  close(code, reason) {
    this.closed = { code, reason };
  }

  serializeAttachment(att) {
    this.attachment = structuredClone(att);
  }

  deserializeAttachment() {
    return this.attachment ? structuredClone(this.attachment) : null;
  }

  lastOfType(type) {
    for (let i = this.sent.length - 1; i >= 0; i--) {
      if (this.sent[i].t === type) return this.sent[i];
    }
    return null;
  }
}

function createRoomHarness(initialNow = 1000) {
  let now = initialNow;
  const sockets = [];
  const runtime = {
    getWebSockets: () => sockets,
    nowMs: () => now,
  };
  let engine = new SyncRoomEngine(runtime);

  return {
    get engine() {
      return engine;
    },
    sockets,
    advanceTime(ms) {
      now += ms;
    },
    simulateHibernationWakeUp() {
      // Recreate engine with zero RAM state — only surviving sockets + serialized attachments remain.
      engine = new SyncRoomEngine(runtime);
    },
    accept(roomId) {
      const ws = new FakeSocket();
      sockets.push(ws);
      const ok = engine.onAccept(ws, roomId);
      if (!ok) {
        sockets.pop();
      }
      return { ws, ok };
    },
    sendJson(ws, obj, requiredToken) {
      engine.onMessage(ws, JSON.stringify(obj), requiredToken);
    },
    close(ws) {
      engine.onClose(ws);
      const idx = sockets.indexOf(ws);
      if (idx >= 0) sockets.splice(idx, 1);
    },
  };
}

test("normalizeRoomId matches C# SyncProtocol rules", () => {
  assert.equal(normalizeRoomId("  auto:0123456789ABCDEF  "), "auto:0123456789abcdef");
  assert.equal(normalizeRoomId("mhw-7k4p"), "MHW-7K4P");
  assert.equal(normalizeRoomId("TEAM_ROOM-1"), "TEAM_ROOM-1");

  assert.equal(normalizeRoomId("auto:short"), null);
  assert.equal(normalizeRoomId("auto:0123456789abcdeg"), null);
  assert.equal(normalizeRoomId("MHW 7K4P"), null);
  assert.equal(normalizeRoomId("ab"), null);
  assert.equal(normalizeRoomId(""), null);
  assert.equal(normalizeRoomId(null), null);
});

test("Host broadcasts state to clients, ignores non-host state, serves late-join cache, and answers ping", () => {
  const room = createRoomHarness();
  const roomId = "MHW-TEST";

  const { ws: host } = room.accept(roomId);
  const { ws: c1 } = room.accept(roomId);
  const { ws: c2 } = room.accept(roomId);

  room.sendJson(host, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "HostHunter", role: "host" });
  room.sendJson(c1, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "ClientOne", role: "client" });
  room.sendJson(c2, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "ClientTwo", role: "client" });

  const hostWelcome = host.lastOfType("welcome");
  assert.equal(hostWelcome.hostPeerId, hostWelcome.peerId);
  assert.equal(c1.lastOfType("welcome").hostPeerId, hostWelcome.peerId);

  // Non-host state MUST be silently ignored
  room.sendJson(c1, { t: "state", v: PROTOCOL_VERSION, seq: 1, s: { hp: 99999 } });
  assert.equal(host.lastOfType("state"), null);
  assert.equal(c2.lastOfType("state"), null);

  // Host state fans out ONLY to other clients (not echoed back to host)
  room.sendJson(host, { t: "state", v: PROTOCOL_VERSION, seq: 2, s: { hp: 14500 } });
  assert.equal(host.lastOfType("state"), null);
  assert.equal(c1.lastOfType("state").s.hp, 14500);
  assert.equal(c2.lastOfType("state").s.hp, 14500);

  // Late-joining client receives cached state immediately after welcome
  const { ws: late } = room.accept(roomId);
  room.sendJson(late, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "LateJoiner", role: "client" });
  assert.equal(late.lastOfType("welcome").hostPeerId, hostWelcome.peerId);
  assert.equal(late.lastOfType("state").s.hp, 14500);

  // Ping -> Pong echo
  room.sendJson(c1, { t: "ping", ts: 123456 });
  assert.deepEqual(c1.lastOfType("pong"), { t: "pong", ts: 123456 });
});

test("claim_host, release_host, and host rotation survive Durable Object hibernation wake-up", () => {
  const room = createRoomHarness();
  const roomId = "auto:0123456789abcdef";

  const { ws: a } = room.accept(roomId);
  const { ws: b } = room.accept(roomId);

  room.sendJson(a, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "Alice", role: "host" });
  room.sendJson(b, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "Bob", role: "client" });

  const aliceId = a.lastOfType("welcome").peerId;
  const bobId = b.lastOfType("welcome").peerId;

  // Simulate Cloudflare hibernating the DO and waking it up with fresh RAM
  room.simulateHibernationWakeUp();

  // Bob claims host post-hibernation -> Alice yields cleanly
  room.sendJson(b, { t: "claim_host", v: PROTOCOL_VERSION });
  assert.equal(a.lastOfType("room_update").hostPeerId, bobId);
  assert.equal(b.lastOfType("room_update").hostPeerId, bobId);

  // Alice can no longer emit state, Bob can
  room.sendJson(a, { t: "state", v: PROTOCOL_VERSION, seq: 10, s: { hp: 1 } });
  assert.equal(b.lastOfType("state"), null);

  room.sendJson(b, { t: "state", v: PROTOCOL_VERSION, seq: 11, s: { hp: 2222 } });
  assert.equal(a.lastOfType("state").s.hp, 2222);

  // Simulate another hibernation wake-up and release_host
  room.simulateHibernationWakeUp();
  room.sendJson(b, { t: "release_host", v: PROTOCOL_VERSION });
  assert.equal(a.lastOfType("room_update").hostPeerId, null);
  assert.equal(b.lastOfType("room_update").hostPeerId, null);

  // Alice can claim host again
  room.sendJson(a, { t: "claim_host", v: PROTOCOL_VERSION });
  assert.equal(b.lastOfType("room_update").hostPeerId, aliceId);
});

test("enforces 16 KB cap, 8 peer limit, 8 msg/s rate limit, version, token, and disconnect cleanup", () => {
  const room = createRoomHarness();
  const roomId = "MHW-SEC1";

  // Version mismatch
  const { ws: badVer } = room.accept(roomId);
  room.sendJson(badVer, { t: "hello", v: 1, room: roomId, name: "Old", role: "client" });
  assert.equal(badVer.lastOfType("error").code, "BAD_VERSION");
  assert.equal(badVer.closed?.code, 1008);
  room.close(badVer);

  // Token mismatch
  const { ws: badTok } = room.accept(roomId);
  room.sendJson(badTok, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "NoTok", role: "client", tok: "wrong" }, "secret");
  assert.equal(badTok.lastOfType("error").code, "BAD_TOKEN");
  assert.equal(badTok.closed?.code, 1008);
  room.close(badTok);

  // Oversized >16 KB frame
  const { ws: big } = room.accept(roomId);
  room.engine.onMessage(big, JSON.stringify({ t: "state", pad: "x".repeat(MAX_MESSAGE_BYTES) }));
  assert.equal(big.lastOfType("error").code, "TOO_LARGE");
  assert.equal(big.closed?.code, 1009);
  room.close(big);

  // Fill room to MAX_PEERS_PER_ROOM (8) and confirm 9th is rejected
  const peers = [];
  for (let i = 0; i < MAX_PEERS_PER_ROOM; i++) {
    const { ws, ok } = room.accept(roomId);
    assert.equal(ok, true);
    room.sendJson(ws, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: `P${i}`, role: i === 0 ? "host" : "client" });
    peers.push(ws);
  }
  const { ws: ninth, ok: ninthOk } = room.accept(roomId);
  assert.equal(ninthOk, false);
  assert.equal(ninth.lastOfType("error").code, "ROOM_FULL");
  assert.equal(ninth.closed?.code, 1013);

  // Rate limit: 8 allowed in 1000ms, 9th triggers RATE_LIMIT
  const host = peers[0];
  for (let i = 0; i < MAX_HOST_FRAMES_PER_SECOND; i++) {
    room.sendJson(host, { t: "state", v: PROTOCOL_VERSION, seq: i, s: { hp: 1000 - i } });
  }
  assert.equal(host.lastOfType("error"), null);
  room.sendJson(host, { t: "state", v: PROTOCOL_VERSION, seq: 99, s: { hp: 500 } });
  assert.equal(host.lastOfType("error").code, "RATE_LIMIT");

  // Advancing 1000ms resets the sliding window
  room.advanceTime(1000);
  room.sendJson(host, { t: "state", v: PROTOCOL_VERSION, seq: 100, s: { hp: 400 } });
  assert.equal(peers[1].lastOfType("state").s.hp, 400);

  // Host disconnect clears hostPeerId and notifies remaining peers
  room.close(host);
  assert.equal(peers[1].lastOfType("room_update").hostPeerId, null);
  assert.equal(peers[1].lastOfType("room_update").peers.length, MAX_PEERS_PER_ROOM - 1);
});

test("evicts unjoined zombie sockets so unauthenticated connections cannot DoS a room", () => {
  const room = createRoomHarness();
  const roomId = "MHW-DOS1";

  // Open MAX_PEERS_PER_ROOM connections that NEVER send hello
  const zombies = [];
  for (let i = 0; i < MAX_PEERS_PER_ROOM; i++) {
    const { ws, ok } = room.accept(roomId);
    assert.equal(ok, true);
    zombies.push(ws);
  }

  // Legitimate player connects -> oldest zombie is evicted instead of rejecting the player
  const { ws: legit, ok: legitOk } = room.accept(roomId);
  assert.equal(legitOk, true);
  assert.equal(zombies[0].lastOfType("error").code, "HELLO_TIMEOUT");
  assert.equal(zombies[0].closed?.code, 1008);

  room.sendJson(legit, { t: "hello", v: PROTOCOL_VERSION, room: roomId, name: "RealHunter", role: "host", tok: "secret" }, "secret");
  assert.equal(legit.lastOfType("welcome").hostPeerId, legit.lastOfType("welcome").peerId);
});
