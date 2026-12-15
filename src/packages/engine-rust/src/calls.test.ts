import { describe, expect, it, vi } from "vitest";
import type { CallState } from "@ohmatrix/core";
import { RustCalls, type CallPlatform } from "./calls.js";
import type { IceCandidate, Peer, SessionDescription } from "./callSignalling.js";
import type { Fetch } from "./devices.js";
import type { RawCallEvent, SdkClient } from "./sdk.js";

class Peer1 implements Peer {
  async createOffer(): Promise<SessionDescription> {
    return { type: "offer", sdp: "v=0 m=audio" };
  }
  async createAnswer(): Promise<SessionDescription> {
    return { type: "answer", sdp: "x" };
  }
  async setLocalDescription() {}
  async setRemoteDescription() {}
  async addIceCandidate(_c: IceCandidate) {}
  close() {}
  onCandidate() {}
  onConnection() {}
}

function setup(
  opts: {
    supported?: boolean;
    members?: { userId: string; membership: string }[];
    /** What the homeserver does when asked for its TURN servers. */
    turn?: "ok" | "none" | "http" | "hang";
    /** Holds the name lookup, as a slow homeserver does. */
    profileGate?: Promise<void>;
  } = {},
) {
  const sent: { room: string; type: string; content: Record<string, unknown> }[] = [];
  let push: (e: RawCallEvent) => void = () => {};
  const media = { start: async () => {}, setMuted() {}, setCameraOff() {}, stop() {} };
  let streamsChanged = () => {};
  let streams: { remote?: unknown; local?: unknown } = {};
  const platform: CallPlatform = {
    newPeer: () => new Peer1(),
    media,
    streams: () => streams,
    onStreams: (cb) => (streamsChanged = cb),
    newId: (() => {
      let n = 0;
      return () => `id${++n}`;
    })(),
  };
  const client = {
    userId: () => "@me:s",
    session: () => ({ homeserverUrl: "https://s", accessToken: "t", userId: "@me:s", deviceId: "D", slidingSyncVersion: null }),
    room: (id: string) => ({ sendRaw: async (type: string, content: string) => void sent.push({ room: id, type, content: JSON.parse(content) }) }),
    ...(opts.supported === false ? {} : { onCallEvents: (cb: (e: RawCallEvent) => void) => ((push = cb), { cancel: () => (push = () => {}) }) }),
  } as unknown as SdkClient;
  const fetch: Fetch = async (_url, init) => {
    const kind = opts.turn ?? "ok";
    if (kind === "hang") {
      // A homeserver that holds the request open until the caller gives up.
      return await new Promise((_, reject) => {
        init?.signal?.addEventListener("abort", () => reject(new Error("aborted")));
      });
    }
    if (kind === "none") return { ok: true, status: 200, json: async () => ({}) };
    if (kind === "http") return { ok: false, status: 403, json: async () => ({}) };
    return { ok: true, status: 200, json: async () => ({ uris: ["turn:t:3478"], username: "u", password: "p" }) };
  };
  const calls = new RustCalls(
    platform,
    () => fetch,
    async (u) => {
      if (opts.profileGate) await opts.profileGate;
      return { name: u === "@you:s" ? "You" : u };
    },
    async () => (opts.members ? opts.members.find((m) => m.userId !== "@me:s")?.userId : "@you:s"),
  );
  calls.attach(client);
  const states: (CallState | null)[] = [];
  calls.subscribe((c) => states.push(c));
  return {
    calls,
    sent,
    push: (e: Partial<RawCallEvent>) => push({ roomId: "!r:s", type: "m.call.invite", sender: "@you:s", eventId: "$e", ageMs: 0, contentJson: "{}", ...e }),
    states,
    setStreams: (s: typeof streams) => ((streams = s), streamsChanged()),
  };
}

const tick = () => new Promise((r) => setTimeout(r, 5));

describe("calls on the phone", () => {
  it("is supported only with the platform's WebRTC and a library that has the call events", () => {
    expect(setup().calls.supported).toBe(true);
    expect(setup({ supported: false }).calls.supported).toBe(false);
  });

  it("rings with the caller's name for an invitation that arrives, and sends the answer into the same room", async () => {
    const h = setup();
    h.push({
      contentJson: JSON.stringify({
        call_id: "c1",
        party_id: "p",
        version: "1",
        lifetime: 60000,
        invitee: "@me:s",
        offer: { type: "offer", sdp: "v=0 m=audio m=video" },
      }),
    });
    await tick();
    expect(h.states.at(-1)).toMatchObject({ incoming: true, phase: "ringing", video: true, peer: { userId: "@you:s", name: "You" } });
    await h.calls.answer(true);
    await tick();
    expect(h.sent.find((x) => x.type === "m.call.answer")).toMatchObject({ room: "!r:s", content: { call_id: "c1", version: "1" } });
  });

  it("calls the other person of a one-to-one chat, and refuses a chat that has no single other person", async () => {
    const h = setup();
    await h.calls.place("!r:s", false);
    expect(h.sent[0]).toMatchObject({ room: "!r:s", type: "m.call.invite", content: { invitee: "@you:s" } });
    expect(h.states.at(-1)).toMatchObject({ incoming: false, phase: "ringing", peer: { name: "You" } });
    const g = setup({ members: [] });
    await expect(g.calls.place("!r:s", false)).rejects.toMatchObject({ code: "unsupported" });
  });

  it("gives up asking the homeserver for TURN servers after ten seconds, and the call goes on without them", async () => {
    vi.useFakeTimers();
    try {
      const h = setup({ turn: "hang" });
      const placing = h.calls.place("!r:s", false);
      await vi.advanceTimersByTimeAsync(10_000);
      await placing;
      expect(h.states.at(-1)).toMatchObject({ turn: "failed", issues: 1 });
      expect(h.states.at(-1)!.lastIssue).toMatchObject({
        where: "turn servers",
        message: "the homeserver's TURN servers could not be asked: no answer after 10 s",
      });
      expect(h.sent.some((x) => x.type === "m.call.invite")).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it("says whether the homeserver gave relay servers, had none, or refused to say", async () => {
    const ok = setup();
    await ok.calls.place("!r:s", false);
    await tick();
    expect(ok.states.at(-1)).toMatchObject({ turn: "ok", issues: 0 });

    const none = setup({ turn: "none" });
    await none.calls.place("!r:s", false);
    await tick();
    expect(none.states.at(-1)).toMatchObject({ turn: "none", issues: 0 });

    const http = setup({ turn: "http" });
    await http.calls.place("!r:s", false);
    await tick();
    expect(http.states.at(-1)).toMatchObject({ turn: "failed", issues: 1 });
  });

  it("gives the screen the other side's picture when the platform has one", async () => {
    const h = setup();
    await h.calls.place("!r:s", true);
    const remote = { id: "stream" };
    h.setStreams({ remote });
    await tick();
    expect(h.states.at(-1)).toMatchObject({ remote, remoteCameraOff: false });
  });

  it("does not put a call back on the screen after the account is gone", async () => {
    let release = () => {};
    const gate = new Promise<void>((r) => {
      release = r;
    });
    const h = setup({ profileGate: gate });
    h.push({
      contentJson: JSON.stringify({
        call_id: "c1",
        party_id: "p",
        version: "1",
        lifetime: 60000,
        invitee: "@me:s",
        offer: { type: "offer", sdp: "v=0 m=audio" },
      }),
    });
    await tick();
    // The name of the caller is still being looked up when the account goes.
    h.calls.detach();
    expect(h.states.at(-1)).toBeNull();
    release();
    await tick();
    expect(h.states.at(-1)).toBeNull();
  });

  it("says unsupported for sharing the screen, and is quiet after it is detached", async () => {
    const h = setup();
    await expect(h.calls.setSharing()).rejects.toMatchObject({ code: "unsupported" });
    h.calls.detach();
    expect(h.states.at(-1)).toBeNull();
  });
});
