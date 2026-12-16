/**
 * One-to-one calls over Matrix VoIP (`m.call.*`, version 1), the part that the Rust SDK leaves to the app: the SDK sends and receives the
 * events (`Room.sendRaw`, and the call-event subscription of the patched bindings), and the media goes through a WebRTC peer connection. This
 * file is the conversation between them: who invites, who answers, which candidates go where, and when it is over. It knows nothing about
 * React Native or the bindings (both are handed in), so it is run by the unit tests with a peer connection that only records.
 *
 * What it does: place a call, answer one, hang up or reject, and carry ICE candidates both ways (a call whose answer comes before its
 * candidates, or the other way round, is the usual case). It also negotiates again in the middle of a call (`m.call.negotiate`), both when the
 * other side asks and to change the video codec when the one in use does not work (see `watchVideo`). What it leaves out: changing the kind
 * of a call in the middle (voice to video), sharing the screen, putting a call on hold, and several devices of the same account answering the same call (the first answer wins, the
 * others are told with `m.call.select_answer`).
 */

import { orderVideoCodecs, sdpVideoCodecs, VideoWatch } from "@ohmatrix/core";

/** The protocol's version, as the other clients send it. */
const VERSION = "1";
/** How long an invitation lasts: after this the one called no longer rings, and the caller gives up. */
export const INVITE_LIFETIME_MS = 60_000;
/** An invitation that was sent this long ago (or more) is not rung for: it was found by a sync after the call was over. */
const STALE_MS = INVITE_LIFETIME_MS;
/** How long sending the invitation may take: the library's own requests are given days, and a call must not dial with the microphone on. */
const INVITE_SEND_TIMEOUT_MS = 15_000;
/** A call event send must not wait for the SDK's potentially long request timeout. */
const SEND_TIMEOUT_MS = INVITE_SEND_TIMEOUT_MS;
/** ICE candidates are sent together, after this wait from the first of a batch, so one event carries them all. */
const CANDIDATE_BATCH_MS = 150;
/** A batch of candidates that did not go out is tried again after this long, then after twice as long, up to the most below. */
const CANDIDATE_RETRY_MS = 2000;
const CANDIDATE_RETRY_MAX_MS = 30_000;

export interface SessionDescription {
  type: "offer" | "answer";
  sdp: string;
}

export interface IceCandidate {
  candidate: string;
  sdpMid?: string | null;
  sdpMLineIndex?: number | null;
  usernameFragment?: string | null;
}

interface PendingRemoteCandidate {
  partyId: string;
  candidate: IceCandidate;
}

interface RemoteIceUfrags {
  byMid: Record<string, string>;
  byIndex: (string | undefined)[];
}

interface QueuedNegotiation {
  content: Record<string, unknown>;
  resolve: () => void;
}

/** What it needs of a WebRTC peer connection: the same names as the standard, so the real one is passed as it is. */
export interface Peer {
  createOffer(): Promise<SessionDescription>;
  createAnswer(): Promise<SessionDescription>;
  setLocalDescription(d: SessionDescription): Promise<void>;
  setRemoteDescription(d: SessionDescription): Promise<void>;
  addIceCandidate(c: IceCandidate): Promise<void>;
  close(): void;
  /** Called with each candidate this side finds (and with null when it has found them all). */
  onCandidate(cb: (c: IceCandidate | null) => void): void;
  /** Called when the connection is up or has gone down. */
  onConnection(cb: (state: "connected" | "disconnected" | "failed") => void): void;
  /** The video codecs this device can send (not only receive), by name, as the device says: a codec it only decodes is not in it. */
  sendableVideoCodecs?(): string[];
  /** Ask for the video codecs in this order (names): the first is what is sent once the other side agrees. */
  setVideoCodecOrder?(order: string[]): void;
  /** The descriptions now in force (what was set last), for reading which codecs are on offer and which is in use. */
  descriptions?(): { local?: string | undefined; remote?: string | undefined };
  /** What the video's encoder and decoder were doing, in one line for the log (frames, key frames, the implementations). */
  videoDetail?(): Promise<string | undefined>;
  /** What the video has moved so far (frames, or bytes where the device gives no frame count), and the codec it is sent with if that can be told. */
  videoBytes?(): Promise<{ sent: number; received: number; sendingCodec?: string | undefined } | undefined>;
}

/** The microphone and camera, and what the other side sends. */
export interface Media {
  /** Ask for the microphone (and camera, for video) and put them on `peer`; rejects when the person (or the device) says no. */
  start(peer: Peer, video: boolean): Promise<void>;
  setMuted(muted: boolean): void;
  setCameraOff(off: boolean): void;
  /** The id of the local stream, which the other side's SDP names it by (its picture and sound arrive as that stream). */
  streamId?(): string | undefined;
  stop(): void;
}

export interface Transport {
  /** Send a call event into the room. */
  send(roomId: string, type: string, content: Record<string, unknown>): Promise<void>;
  /** A new peer connection with these ICE servers. */
  newPeer(iceServers: IceServer[]): Peer;
  /** The TURN servers the homeserver offers (empty when it offers none). */
  iceServers(): Promise<IceServer[]>;
  media: Media;
  now(): number;
  /** Call `cb` once after `ms`; returns what cancels it. */
  later(cb: () => void, ms: number): () => void;
  /** A fresh id for a call or a session. */
  newId(): string;
  /** A line for the app's log: what the conversation is doing (which event went or came), not what it carries. */
  log?(...a: unknown[]): void;
}

export interface IceServer {
  urls: string[];
  username?: string;
  credential?: string;
}

export type EndReason = "hangup" | "rejected" | "cancelled" | "busy" | "unanswered" | "failed" | "no_media";

/** A failure that worked against the call: what was being done, and what the device or the server said. None is dropped. */
export interface CallIssue {
  /** When it happened (the transport's clock). */
  at: number;
  /** What was being done, like "send m.call.invite", "candidate", "microphone and camera", "turn servers". */
  where: string;
  message: string;
}

export interface CallInfo {
  callId: string;
  roomId: string;
  /** The other person's user id. */
  peer: string;
  video: boolean;
  incoming: boolean;
  phase: "ringing" | "connecting" | "connected" | "ended";
  endReason?: EndReason;
  connectedAt?: number;
  muted: boolean;
  cameraOff: boolean;
  /** The other side said its video camera is on (or this video call has no camera metadata yet). */
  remoteCameraOn: boolean | null;
  /** The ICE connection dropped and has not come back. */
  poor: boolean;
  /** The picture is not coming through: another video codec is being tried, or none is left (see `CallState.videoNotice`). */
  videoNotice?: "switching" | "unavailable";
  /** The last failure that worked against the call, for the log and the screen; kept until another one comes. */
  lastIssue?: CallIssue;
  /** How many failures there were, of every kind. It never goes down, so a failure that repeats is still countable. */
  issues: number;
  /** What the homeserver said of its TURN servers: not asked yet, gave some, has none, or could not be asked. */
  turn: "unknown" | "ok" | "none" | "failed";
}

/** An event of the call kind, as the subscription delivers it. */
export interface CallEvent {
  roomId: string;
  type: string;
  sender: string;
  eventId: string;
  ageMs: number;
  content: Record<string, unknown>;
}

interface Live {
  info: CallInfo;
  peer: Peer | null;
  /** Mine: this session's id for the call (sent in each of my events, so the other side can tell my sessions apart). */
  party: string;
  /** The other side's session id, once it has answered (or, for an incoming call, from its invitation). */
  remoteParty: string | null;
  /** Candidates that came before the remote description was set (they wait for it). */
  pendingRemote: PendingRemoteCandidate[];
  remoteSet: boolean;
  /** Candidates found here, waiting to be sent together. */
  outgoing: IceCandidate[];
  stopBatch: (() => void) | null;
  /** The wait before a batch of candidates that did not go out is tried again (0 until one fails). */
  candidateRetry: number;
  /** The retry that waits out the backoff; separate from the batch, so candidates found meanwhile still go soon. */
  stopRetry: (() => void) | null;
  stopTimer: (() => void) | null;
  /** The invitation, of a call that has come in and not yet been answered. */
  offer: SessionDescription | null;
  /** The invitation's sender and its ICE servers for an incoming call, taken at answer time. */
  inviteLifetime: number;
  /** An offer of mine is out and not answered yet (a second one waits, and an offer of theirs that crosses it is settled by who is polite). */
  makingOffer: boolean;
  /** The watch of the video: stops it. */
  stopWatch: (() => void) | null;
  /** Video codecs that were tried and moved no picture, by direction. */
  failedSend: Set<string>;
  failedReceive: Set<string>;
  /** The last failure written to the log, so that one that repeats each second is written once and counted, not repeated. */
  lastLogged: string | null;
  lastLoggedAt: number;
  /** The call is over: a step that awaited stops before it starts media, touches the peer or sends a late event. */
  ended: boolean;
  /** Which negotiation is the one to finish: a timed-out one is stale, so its late steps are dropped. */
  negotiation: number;
  /** An answer or a negotiation of the other side is being applied: a second one waits for it to finish. */
  processing: boolean;
  /** Negotiations received while a native description operation is settling. */
  negotiationQueue: QueuedNegotiation[];
  negotiationActive: QueuedNegotiation | null;
  negotiationDrain: boolean;
  pendingLocalRenegotiation: boolean;
  remoteUfrags: RemoteIceUfrags;
}

/** The other side's camera state from stream metadata, or unknown when older clients omit it. */
function cameraOnIn(content: Record<string, unknown>): boolean | null {
  const meta = content["org.matrix.msc3077.sdp_stream_metadata"];
  if (!meta || typeof meta !== "object") return null;
  const streams = Object.values(meta as Record<string, { purpose?: string; video_muted?: boolean }>);
  const camera = streams.filter((stream) => stream?.purpose === "m.usermedia");
  if (!camera.length || camera.some((stream) => typeof stream.video_muted !== "boolean")) return null;
  return camera.some((stream) => stream.video_muted === false);
}

/** Whether a value of an event is a description this side can set (an offer or an answer with its SDP). */
function isDescription(d: unknown): d is SessionDescription {
  if (!d || typeof d !== "object") return false;
  const x = d as SessionDescription;
  return typeof x.sdp === "string" && (x.type === "offer" || x.type === "answer");
}

function partyIdOf(content: Record<string, unknown>): string | null {
  const id = content["party_id"];
  return typeof id === "string" && id.length > 0 ? id : null;
}

function remoteIceUfrags(sdp: string): RemoteIceUfrags {
  let sessionUfrag: string | undefined;
  const media: { mid?: string; ufrag?: string }[] = [];
  let current: { mid?: string; ufrag?: string } | null = null;
  for (const line of sdp.split(/\r?\n/)) {
    if (line.startsWith("m=")) {
      current = {};
      media.push(current);
    } else if (line.startsWith("a=ice-ufrag:")) {
      const ufrag = line.slice("a=ice-ufrag:".length).trim();
      if (current) current.ufrag = ufrag;
      else sessionUfrag = ufrag;
    } else if (line.startsWith("a=mid:") && current) current.mid = line.slice("a=mid:".length);
  }
  const byMid: Record<string, string> = {};
  const byIndex = media.map((section) => section.ufrag ?? sessionUfrag);
  media.forEach((section, index) => {
    if (section.mid) {
      const ufrag = byIndex[index];
      if (ufrag) byMid[section.mid] = ufrag;
    }
  });
  return { byMid, byIndex };
}

function candidateUfrag(candidate: IceCandidate): string | undefined {
  if (candidate.usernameFragment) return candidate.usernameFragment;
  return /(?:^|\s)ufrag\s+([^\s]+)/.exec(candidate.candidate)?.[1];
}

/** How often the video of a connected call is looked at. */
const WATCH_MS = 1000;
/** How long an offer of mine may wait for its answer before it is given up (a second one may then be made). */
const OFFER_TIMEOUT_MS = 10_000;
/** How long the handling of a negotiation of the other side may take before it is given up. */
const NEGOTIATE_TIMEOUT_MS = 8000;
/** How long missing video statistics are tolerated before the screen reports video unavailable. */
const VIDEO_STATS_TIMEOUT_MS = 10_000;
/** A failure that repeats (the picture looked at and the connection going) is written again to the log after this long. */
const REPEAT_LOG_MS = 10_000;

/**
 * The state machine. `onChange` is told after each change, with the call as it is now (null once it is gone from the screen).
 * One call at a time: another invitation while one is on is rejected as busy.
 */
export class CallSignalling {
  private call: Live | null = null;

  constructor(
    private readonly t: Transport,
    private readonly me: () => string,
    private readonly onChange: (c: CallInfo | null) => void,
  ) {}

  get current(): CallInfo | null {
    return this.call?.info ?? null;
  }

  private emit() {
    this.onChange(this.call ? { ...this.call.info } : null);
  }

  private content(c: Live, extra: Record<string, unknown>): Record<string, unknown> {
    return { call_id: c.info.callId, party_id: c.party, version: VERSION, ...extra };
  }

  /**
   * One failure, kept and logged: what was being done, what it said, and how many there have been. The same failure repeating
   * (the picture looked at every second on a connection that is going) is written once and then once more every few seconds with its
   * count, so the log shows it without a line a second; the count in the state goes up with every one of them.
   */
  private fail(c: Live | null, where: string, err: unknown): void {
    const message = err instanceof Error ? err.message : String(err);
    const detail = err instanceof Error ? `${err.name}: ${err.message}` : `a value, not an error: ${String(err)}`;
    if (c && (c.ended || c.info.phase === "ended")) {
      this.t.log?.("failed:", where, "-", detail, "(call already ended)");
      return;
    }
    if (c) {
      c.info.issues += 1;
      c.info.lastIssue = { at: this.t.now(), where, message };
      this.emit();
    }
    const key = `${where}: ${message}`;
    const now = this.t.now();
    if (c) {
      // The time of the last line written is kept only when a line is written: a failure that keeps repeating is written again every
      // REPEAT_LOG_MS, not never, while its count in the state goes up with every one of them.
      if (c.lastLogged === key && now - c.lastLoggedAt < REPEAT_LOG_MS) return;
      c.lastLogged = key;
      c.lastLoggedAt = now;
      this.t.log?.("failed:", where, "-", detail, `(failure ${c.info.issues})`);
      return;
    }
    this.t.log?.("failed:", where, "-", detail);
  }

  /** Send one call event with a deadline, observing late completion as well. */
  private async sendEvent(
    roomId: string,
    type: string,
    content: Record<string, unknown>,
    onFailure: (err: unknown) => void,
    onLateSuccess?: () => void,
  ): Promise<boolean> {
    this.t.log?.("send", type);
    let operation: Promise<void>;
    try {
      operation = this.t.send(roomId, type, content);
    } catch (err) {
      onFailure(err);
      return false;
    }
    let stopDeadline = () => {};
    let timedOut = false;
    const deadline = new Promise<never>((_, reject) => {
      stopDeadline = this.t.later(() => {
        timedOut = true;
        reject(new Error(`no answer after ${SEND_TIMEOUT_MS / 1000} s`));
      }, SEND_TIMEOUT_MS);
    });
    try {
      await Promise.race([operation, deadline]);
      return true;
    } catch (err) {
      onFailure(err);
      if (timedOut) {
        void operation.then(
          () => {
            try {
              onLateSuccess?.();
            } catch (lateError) {
              const detail = lateError instanceof Error ? `${lateError.name}: ${lateError.message}` : String(lateError);
              this.t.log?.("failed:", `late send ${type}`, "-", detail);
            }
          },
          (lateError) => {
            const detail = lateError instanceof Error ? `${lateError.name}: ${lateError.message}` : String(lateError);
            this.t.log?.("failed:", `late send ${type}`, "-", detail);
          },
        );
      }
      return false;
    } finally {
      stopDeadline();
    }
  }

  /** Sends one call event; a failed send is reflected in the call state and log. */
  private send(c: Live, type: string, extra: Record<string, unknown>, onLateSuccess?: () => void): Promise<boolean> {
    return this.sendEvent(c.info.roomId, type, this.content(c, extra), (err) => this.fail(c, `send ${type}`, err), onLateSuccess);
  }

  /** Whether this call is still the one on the screen and not over: every step that awaited asks before it goes on. */
  private live(c: Live): boolean {
    return this.call === c && !c.ended;
  }

  /** Compare a candidate generation when both the candidate and active SDP expose its ufrag. */
  private candidateMatchesRemote(c: Live, candidate: IceCandidate): boolean {
    const received = candidateUfrag(candidate);
    if (!received) return true;
    const index = candidate.sdpMLineIndex;
    const expected = candidate.sdpMid ? c.remoteUfrags.byMid[candidate.sdpMid] : undefined;
    const active = expected ?? (typeof index === "number" ? c.remoteUfrags.byIndex[index] : undefined);
    if (!active || active === received) return true;
    this.t.log?.("ignored candidate from an inactive ICE generation", candidate.sdpMid ?? index);
    return false;
  }

  private async drainRemoteCandidates(c: Live): Promise<void> {
    const peer = c.peer;
    if (!peer) return;
    while (this.live(c) && c.remoteSet && c.pendingRemote.length) {
      const batch = c.pendingRemote.splice(0);
      let added = false;
      for (const pending of batch) {
        if (pending.partyId !== c.remoteParty) continue;
        if (!this.candidateMatchesRemote(c, pending.candidate)) {
          c.pendingRemote.push(pending);
          continue;
        }
        added = true;
        await peer.addIceCandidate(pending.candidate).catch((err) => this.fail(c, "candidate", err));
        if (!this.live(c)) return;
      }
      if (!added) return;
    }
  }

  /** The TURN servers, or none, with what asking for them said kept in the state and told to whoever shows it. */
  private async iceServers(c: Live): Promise<IceServer[]> {
    try {
      const servers = await this.t.iceServers();
      if (!this.live(c)) return servers;
      c.info.turn = servers.length ? "ok" : "none";
      this.t.log?.("turn servers:", servers.length ? `${servers.length} from the homeserver` : "none offered");
      this.emit();
      return servers;
    } catch (err) {
      if (!this.live(c)) return [];
      c.info.turn = "failed";
      this.fail(c, "turn servers", err);
      return [];
    }
  }

  private wire(c: Live, peer: Peer) {
    c.peer = peer;
    peer.onCandidate((cand) => {
      if (!cand) return this.flushCandidates(c);
      c.outgoing.push(cand);
      c.stopBatch ??= this.t.later(() => this.flushCandidates(c), CANDIDATE_BATCH_MS);
    });
    peer.onConnection((s) => {
      if (this.call !== c || c.info.phase === "ended") return;
      if (s === "connected") {
        c.info.poor = false;
        if (c.info.phase !== "connected") {
          c.info.phase = "connected";
          c.info.connectedAt = this.t.now();
          c.stopTimer?.();
          c.stopTimer = null;
          this.watchVideo(c);
        }
      } else if (s === "disconnected") c.info.poor = true;
      else this.end(c, "failed", true);
      this.emit();
    });
  }

  private flushCandidates(c: Live) {
    c.stopBatch?.();
    c.stopBatch = null;
    c.stopRetry?.();
    c.stopRetry = null;
    if (!this.live(c)) return;
    // Sent once the other side's session is known (an answer for a call I placed): until then they wait, so none is lost.
    if (!c.outgoing.length || (!c.info.incoming && !c.remoteParty)) return;
    const candidates = c.outgoing.splice(0);
    void this.send(c, "m.call.candidates", {
      candidates: candidates.map((x) => ({
        candidate: x.candidate,
        sdpMid: x.sdpMid ?? "",
        sdpMLineIndex: x.sdpMLineIndex ?? 0,
        ...(x.usernameFragment ? { usernameFragment: x.usernameFragment } : {}),
      })),
    }).then((sent) => {
      if (!this.live(c)) return;
      if (sent) {
        c.candidateRetry = 0;
        return;
      }
      // A batch that could not be sent is put back, and tried again on its own after a wait that grows: candidates are never silently
      // dropped, and a room that is briefly away does not take the rest of the call's candidates with it.
      c.outgoing.unshift(...candidates);
      c.candidateRetry = Math.min(c.candidateRetry ? c.candidateRetry * 2 : CANDIDATE_RETRY_MS, CANDIDATE_RETRY_MAX_MS);
      // The retry has a timer of its own: a candidate found while it waits still goes with the next batch, not only at the end of the wait.
      c.stopRetry = this.t.later(() => this.flushCandidates(c), c.candidateRetry);
    });
  }

  /** Call the other person of a one-to-one room. Rejects with an Error whose message is "busy" when a call is on, "no_media" when the devices are refused. */
  async place(roomId: string, peerUser: string, video: boolean): Promise<void> {
    if (this.call) throw new Error("busy");
    const c = this.make(roomId, peerUser, video, false);
    this.call = c;
    this.emit();
    let peer: Peer;
    try {
      peer = this.t.newPeer(await this.iceServers(c));
    } catch (err) {
      // No connection, no call: the failure is on the screen and in the log before the call is ended.
      if (this.live(c)) {
        this.fail(c, "the connection", err);
        this.end(c, "failed", true);
      }
      throw err;
    }
    // Hung up while the relay servers were asked: the connection that was just made is closed here, since end never saw it.
    if (!this.live(c)) {
      try {
        peer.close();
      } catch (err) {
        this.t.log?.("failed:", "close the connection", "-", err instanceof Error ? `${err.name}: ${err.message}` : String(err));
      }
      return;
    }
    this.wire(c, peer);
    try {
      await this.t.media.start(peer, video);
    } catch (err) {
      // Hung up while the devices were starting: what arrives late is stopped, and the call is over already. A call that has
      // started since is not touched: its media is not this call's to stop.
      if (!this.live(c)) {
        if (this.call === c || !this.call) this.t.media.stop();
        return;
      }
      // The device (or the person) refused: said in the log and the state before the call goes, since the screen is the only place
      // the person can see why it did not start.
      this.fail(c, "microphone and camera", err);
      this.end(c, "no_media", false);
      throw new Error("no_media", { cause: err });
    }
    // Hung up while the devices started: the tracks that arrived late are stopped now (end ran before they existed), and no
    // invitation goes out. A call that has started since is not touched.
    if (!this.live(c)) {
      if (this.call === c || !this.call) this.t.media.stop();
      return;
    }
    let offer: SessionDescription;
    try {
      offer = await peer.createOffer();
      if (this.live(c)) await peer.setLocalDescription(offer);
    } catch (err) {
      // Hung up while the offer was being made: nothing is reported of a call that is over.
      if (!this.live(c)) return;
      // No offer, no call: it is ended here rather than left ringing on the screen.
      this.fail(c, "the offer", err);
      this.end(c, "failed", true);
      throw err;
    }
    if (!this.live(c)) return;
    // Nobody picking up is counted from the moment the call was placed, not from when the room took the invitation.
    c.stopTimer = this.t.later(() => {
      if (this.call === c && c.info.phase === "ringing") {
        void this.send(c, "m.call.hangup", { reason: "invite_timeout" });
        this.end(c, "unanswered", true);
      }
    }, INVITE_LIFETIME_MS);
    const sent = await this.send(
      c,
      "m.call.invite",
      {
        lifetime: INVITE_LIFETIME_MS,
        offer,
        invitee: peerUser,
        ...this.streamMetadata(c),
      },
      () => void this.send(c, "m.call.hangup", { reason: "user_hangup" }),
    );
    if (!this.live(c)) {
      // The invitation went out after the call was hung up here: tell the room so it does not ring for an ended call.
      if (sent) await this.send(c, "m.call.hangup", { reason: "user_hangup" });
      return;
    }
    if (!sent) {
      // The room did not take the invitation before its deadline, so nobody can ring.
      this.end(c, "failed", true);
      throw new Error("the invitation could not be sent");
    }
  }

  private make(roomId: string, peerUser: string, video: boolean, incoming: boolean, callId?: string): Live {
    return {
      info: {
        callId: callId ?? this.t.newId(),
        roomId,
        peer: peerUser,
        video,
        incoming,
        phase: "ringing",
        muted: false,
        cameraOff: !video,
        remoteCameraOn: video ? null : false,
        poor: false,
        issues: 0,
        turn: "unknown",
      },
      peer: null,
      party: this.t.newId(),
      remoteParty: null,
      pendingRemote: [],
      remoteSet: false,
      outgoing: [],
      stopBatch: null,
      candidateRetry: 0,
      stopRetry: null,
      stopTimer: null,
      offer: null,
      inviteLifetime: INVITE_LIFETIME_MS,
      makingOffer: false,
      stopWatch: null,
      failedSend: new Set(),
      failedReceive: new Set(),
      lastLogged: null,
      lastLoggedAt: 0,
      ended: false,
      negotiation: 0,
      processing: false,
      negotiationQueue: [],
      negotiationActive: null,
      negotiationDrain: false,
      pendingLocalRenegotiation: false,
      remoteUfrags: { byMid: {}, byIndex: [] },
    };
  }

  /**
   * What the other client needs to tell my streams apart (MSC3077): without it, matrix-js-sdk ignores a stream it cannot name a purpose for,
   * and shows neither picture nor sound.
   */
  private streamMetadata(c: Live): Record<string, unknown> {
    const id = this.t.media.streamId?.();
    if (!id) return {};
    return {
      "org.matrix.msc3077.sdp_stream_metadata": { [id]: { purpose: "m.usermedia", audio_muted: c.info.muted, video_muted: c.info.cameraOff } },
    };
  }

  /** Pick up the call that is ringing. */
  async answer(video: boolean): Promise<void> {
    const c = this.call;
    if (!c || !c.info.incoming || c.info.phase !== "ringing" || !c.offer) return;
    const offer = c.offer;
    c.stopTimer?.();
    c.stopTimer = null;
    c.info.phase = "connecting";
    this.emit();
    let peer: Peer;
    try {
      peer = this.t.newPeer(await this.iceServers(c));
    } catch (err) {
      if (this.live(c)) {
        this.fail(c, "the connection", err);
        this.end(c, "failed", true);
      }
      return;
    }
    // Hung up while the relay servers were asked: the connection that was just made is closed here.
    if (!this.live(c)) {
      try {
        peer.close();
      } catch (err) {
        this.t.log?.("failed:", "close the connection", "-", err instanceof Error ? `${err.name}: ${err.message}` : String(err));
      }
      return;
    }
    this.wire(c, peer);
    try {
      await this.t.media.start(peer, video && c.info.video);
    } catch (err) {
      // Hung up while the devices were starting: what arrives late is stopped, and nothing of it is reported as a failure. A call
      // that has started since is not touched.
      if (!this.live(c)) {
        if (this.call === c || !this.call) this.t.media.stop();
        return;
      }
      this.fail(c, "microphone and camera", err);
      void this.send(c, "m.call.hangup", { reason: "user_media_failed" });
      this.end(c, "no_media", false);
      return;
    }
    // Hung up while the devices started: the tracks that arrived late are stopped now. A call that has started since is not touched.
    if (!this.live(c)) {
      if (this.call === c || !this.call) this.t.media.stop();
      return;
    }
    c.processing = true;
    try {
      await peer.setRemoteDescription(offer);
      if (!this.live(c)) return;
      c.remoteSet = true;
      c.remoteUfrags = remoteIceUfrags(offer.sdp);
      this.orderVideo(c, offer.sdp);
      await this.drainRemoteCandidates(c);
      const answer = await peer.createAnswer();
      if (!this.live(c)) return;
      await peer.setLocalDescription(answer);
      if (!this.live(c)) return;
      const sent = await this.send(
        c,
        "m.call.answer",
        { answer, ...this.streamMetadata(c) },
        () => void this.send(c, "m.call.hangup", { reason: "user_hangup" }),
      );
      await this.drainRemoteCandidates(c);
      if (!this.live(c)) {
        if (sent) void this.send(c, "m.call.hangup", { reason: "user_hangup" });
        return;
      }
      if (!sent) {
        // The other side never learns the call was picked up: it is ended here, with the failure on the screen.
        if (this.live(c)) this.end(c, "failed", true);
        return;
      }
    } catch (err) {
      // The call cannot be picked up with this offer: the other side is told, and the reason is kept.
      this.fail(c, "the answer", err);
      if (this.live(c)) {
        void this.send(c, "m.call.hangup", { reason: "user_media_failed" });
        this.end(c, "failed", true);
      }
      return;
    } finally {
      c.processing = false;
      this.drainNegotiations(c);
    }
    // The candidates found while the answer was being made go now.
    this.flushCandidates(c);
  }

  /** Put the phone down, or turn a ringing call away. */
  async hangup(): Promise<void> {
    const c = this.call;
    if (!c || c.info.phase === "ended") return;
    const ringingIn = c.info.incoming && c.info.phase === "ringing";
    // The call ends here first — the devices are stopped now, not when the server has taken the event — and the event goes after
    // it, on its own: a slow or lost room must never keep the microphone on.
    const sending = this.send(c, ringingIn ? "m.call.reject" : "m.call.hangup", ringingIn ? {} : { reason: "user_hangup" });
    this.end(c, "hangup", true);
    await sending;
  }

  /**
   * Ends the call here without telling the room: the account is going away, and what is left of the call must not keep the devices.
   */
  abandon(): void {
    const c = this.call;
    if (!c) return;
    this.end(c, "hangup", false);
  }

  setMuted(muted: boolean) {
    const c = this.call;
    if (!c) return;
    c.info.muted = muted;
    try {
      this.t.media.setMuted(muted);
    } catch (err) {
      // The state still says what the person asked for; the device's refusal is kept and logged.
      this.fail(c, "the microphone", err);
    }
    this.emit();
  }

  setCameraOff(off: boolean) {
    const c = this.call;
    if (!c || !c.info.video) return;
    c.info.cameraOff = off;
    try {
      this.t.media.setCameraOff(off);
    } catch (err) {
      this.fail(c, "the camera", err);
    }
    this.emit();
  }

  /** Take an ended call off the screen. */
  dismiss() {
    if (this.call?.info.phase === "ended") {
      this.call = null;
      this.emit();
    }
  }

  /**
   * Asks the peer for its video codecs in the order that suits this device: what the other side offered keeps its order, with the codecs
   * this device cannot send behind the ones it can, and the ones that were tried and moved no picture last (see `orderVideoCodecs`).
   */
  private orderVideo(c: Live, offeredSdp: string | undefined, extraFailed: readonly string[] = []): string[] | null {
    const peer = c.peer;
    if (!peer?.setVideoCodecOrder || !peer.sendableVideoCodecs) return null;
    const order = orderVideoCodecs({
      offered: sdpVideoCodecs(offeredSdp),
      sendable: peer.sendableVideoCodecs(),
      failed: [...c.failedSend, ...c.failedReceive, ...extraFailed],
    });
    if (order.length) peer.setVideoCodecOrder(order);
    this.t.log?.("video codecs, asked in the order:", order.join("+") || "none");
    return order;
  }

  /** Offer the call again, with the codecs as they are now asked for; the answer comes as an `m.call.negotiate` of the other side. */
  private async renegotiate(c: Live): Promise<void> {
    const peer = c.peer;
    if (!peer || c.makingOffer || c.info.phase !== "connected") return;
    if (c.processing || c.negotiationDrain || c.negotiationQueue.length) {
      c.pendingLocalRenegotiation = true;
      this.drainNegotiations(c);
      return;
    }
    c.processing = true;
    c.makingOffer = true;
    try {
      const offer = await peer.createOffer();
      if (!this.live(c)) return;
      await peer.setLocalDescription(offer);
      if (!this.live(c)) return;
      const sent = await this.send(c, "m.call.negotiate", { description: offer, lifetime: OFFER_TIMEOUT_MS, ...this.streamMetadata(c) });
      if (!this.live(c) || !sent) {
        c.makingOffer = false;
        if (this.live(c) && c.info.videoNotice === "switching") this.notice(c, "unavailable");
        return;
      }
      // An answer that does not come must not shut the door on the next try.
      this.t.later(() => {
        if (!this.live(c) || !c.makingOffer) return;
        // No answer to the new codec: the picture will not come, and the person is told that instead of "trying".
        c.makingOffer = false;
        if (c.info.videoNotice === "switching") this.notice(c, "unavailable");
        // The other side does not take part in this (it may not know the event): trying again would meet the same silence.
        c.stopWatch?.();
        c.stopWatch = null;
        this.drainNegotiations(c);
      }, OFFER_TIMEOUT_MS);
    } catch (err) {
      c.makingOffer = false;
      this.fail(c, "negotiate again", err);
    } finally {
      try {
        if (this.live(c) && c.remoteSet && !c.negotiationQueue.length) await this.drainRemoteCandidates(c);
      } catch (err) {
        this.fail(c, "candidate", err);
      }
      c.processing = false;
      this.drainNegotiations(c);
    }
  }

  /**
   * Watches the picture of a connected call, a second at a time. A camera that is on here and a picture that does not leave, or one that is
   * on there and never arrives, is a video codec that does not work on one of the two devices (listed, but with no working encoder). The
   * codec is put last and the call is offered again with the next one; each is tried once. A camera turned off by the other side later is
   * not looked at once its stream metadata says the camera is off.
   */
  private watchVideo(c: Live) {
    const peer = c.peer;
    if (c.stopWatch || !c.info.video) return;
    if (!peer?.videoBytes || !peer.descriptions) return;
    const watch = new VideoWatch();
    let missingStatsSince: number | null = null;
    let missingStatsReported = false;
    let cancel: (() => void) | null = null;
    let stopped = false;
    /** After a codec was changed: what the picture that was missing has moved so far, to see it move again. */
    let waitingFor: { dir: "sent" | "received"; bytes: number } | null = null;
    const tick = async () => {
      if (stopped || this.call !== c || c.info.phase !== "connected") return;
      try {
        // An offer of mine is out and not answered: its codec is being tried, nothing more is to be judged until it is.
        if (c.makingOffer) {
          cancel = this.t.later(() => void tick(), WATCH_MS);
          return;
        }
        const bytes = await peer.videoBytes!();
        if (!bytes && !stopped) {
          missingStatsSince ??= this.t.now();
          if (!missingStatsReported && this.t.now() - missingStatsSince >= VIDEO_STATS_TIMEOUT_MS) {
            missingStatsReported = true;
            this.fail(c, "video statistics", new Error("video statistics are unavailable"));
            this.notice(c, "unavailable");
          }
        } else if (bytes && !stopped) {
          missingStatsSince = null;
          missingStatsReported = false;
          // The picture that was missing is moving: the person is told no more.
          if (waitingFor && bytes[waitingFor.dir] > waitingFor.bytes && c.info.videoNotice === "switching") {
            delete c.info.videoNotice;
            waitingFor = null;
            this.emit();
          }
          const verdict = watch.sample({
            now: this.t.now(),
            sentBytes: bytes.sent,
            receivedBytes: bytes.received,
            sending: !c.info.cameraOff,
            receiving: c.info.remoteCameraOn === true,
          });
          if (verdict !== "ok") {
            const changed = await this.changeCodec(c, verdict, bytes.sendingCodec, watch);
            if (changed)
              waitingFor = { dir: verdict === "send-stalled" ? "sent" : "received", bytes: verdict === "send-stalled" ? bytes.sent : bytes.received };
          }
        }
      } catch (err) {
        // The connection is going away: keep the failure visible while the call remains on screen.
        this.fail(c, "watch the picture", err);
        this.notice(c, "unavailable");
      }
      if (!stopped) cancel = this.t.later(() => void tick(), WATCH_MS);
    };
    cancel = this.t.later(() => void tick(), WATCH_MS);
    c.stopWatch = () => {
      stopped = true;
      cancel?.();
    };
  }

  /** Tells the person (`videoNotice`), so that a black picture is not waited at in silence. */
  private notice(c: Live, n: "switching" | "unavailable" | null) {
    if (n) c.info.videoNotice = n;
    else delete c.info.videoNotice;
    this.emit();
  }

  /** Returns whether another codec was asked for (false: none was left, and the person is told so). */
  private async changeCodec(c: Live, verdict: "send-stalled" | "receive-stalled", sendingCodec: string | undefined, watch: VideoWatch): Promise<boolean> {
    const peer = c.peer!;
    const d = peer.descriptions!();
    // The codec in use is the first of the answer, whichever side made it.
    const answer = c.info.incoming ? d.local : d.remote;
    const inUse = (verdict === "send-stalled" ? sendingCodec?.toUpperCase() : undefined) ?? sdpVideoCodecs(answer)[0];
    if (inUse) (verdict === "send-stalled" ? c.failedSend : c.failedReceive).add(inUse);
    const order = this.orderVideo(c, d.remote);
    this.t.log?.("video", verdict, "with", inUse ?? "?", "| asking for", order?.join("+") ?? "none");
    // What the encoder and decoder were doing when the picture stopped: an encoder with no frames, a decoder with frames missing.
    this.t.log?.(
      "video at the stall:",
      (await peer.videoDetail?.().catch((err) => {
        this.fail(c, "video detail", err);
        return undefined;
      })) ?? "no detail",
    );
    if (!order?.length || !order[0] || order[0] === inUse || c.failedSend.has(order[0]) || c.failedReceive.has(order[0])) {
      this.t.log?.("video: no other codec to try");
      this.notice(c, "unavailable");
      return false;
    }
    this.notice(c, "switching");
    await this.renegotiate(c);
    watch.reset(this.t.now());
    return true;
  }

  /** The other side offers again (`m.call.negotiate` with an offer), or answers an offer of mine. */
  private async negotiated(c: Live, content: Record<string, unknown>, token: number): Promise<SessionDescription | null> {
    const peer = c.peer;
    const d = content["description"];
    if (!peer || !isDescription(d)) {
      if (peer) this.fail(c, "negotiation", new Error("the description cannot be read"));
      return null;
    }
    const current = () => this.live(c) && c.negotiation === token;
    if (d.type === "answer") {
      if (!c.makingOffer) return null;
      c.makingOffer = false;
      await peer.setRemoteDescription(d);
      if (!current()) return null;
      c.remoteSet = true;
      c.remoteUfrags = remoteIceUfrags(d.sdp);
      await this.drainRemoteCandidates(c);
      return null;
    }
    // Both sides offering at once: the one that is polite (the one called) gives way, the other ignores the offer that crossed its own.
    const polite = c.info.incoming;
    if (c.makingOffer && !polite) return null;
    c.makingOffer = false;
    await peer.setRemoteDescription(d);
    if (!current()) return null;
    c.remoteSet = true;
    c.remoteUfrags = remoteIceUfrags(d.sdp);
    this.orderVideo(c, d.sdp);
    await this.drainRemoteCandidates(c);
    if (!current()) return null;
    const answer = await peer.createAnswer();
    if (!current()) return null;
    await peer.setLocalDescription(answer);
    if (!current()) return null;
    return answer;
  }

  private queueNegotiation(c: Live, content: Record<string, unknown>): Promise<void> {
    const cameraOn = cameraOnIn(content);
    if (cameraOn != null && cameraOn !== c.info.remoteCameraOn) {
      c.info.remoteCameraOn = cameraOn;
      this.emit();
    }
    return new Promise((resolve) => {
      c.negotiationQueue.push({ content, resolve });
      this.drainNegotiations(c);
    });
  }

  private drainNegotiations(c: Live): void {
    if (c.negotiationDrain || c.processing) return;
    if (!c.negotiationQueue.length) {
      if (c.pendingLocalRenegotiation && !c.makingOffer && this.live(c)) {
        c.pendingLocalRenegotiation = false;
        void this.renegotiate(c);
      }
      return;
    }
    c.negotiationDrain = true;
    void (async () => {
      try {
        while (this.live(c) && c.negotiationQueue.length) {
          const item = c.negotiationQueue.shift()!;
          c.negotiationActive = item;
          c.processing = true;
          const token = ++c.negotiation;
          const operation = this.negotiated(c, item.content, token);
          let stopDeadline = () => {};
          let timedOut = false;
          const deadline = new Promise<never>((_, reject) => {
            stopDeadline = this.t.later(() => {
              timedOut = true;
              reject(new Error("no end to it after 8 s"));
            }, NEGOTIATE_TIMEOUT_MS);
          });
          try {
            const answer = await Promise.race([operation, deadline]);
            stopDeadline();
            if (answer && this.live(c) && c.negotiation === token) {
              await this.send(c, "m.call.negotiate", { description: answer, lifetime: OFFER_TIMEOUT_MS, ...this.streamMetadata(c) }, () => {
                if (!this.live(c)) void this.send(c, "m.call.hangup", { reason: "user_hangup" });
              });
            }
          } catch (err) {
            c.negotiation += 1;
            this.fail(c, "negotiation", err);
            item.resolve();
            if (timedOut) {
              await operation.catch((lateError) => {
                const detail = lateError instanceof Error ? `${lateError.name}: ${lateError.message}` : String(lateError);
                this.t.log?.("failed:", "late negotiation operation", "-", detail);
              });
            }
          } finally {
            stopDeadline();
            c.processing = false;
            c.negotiationActive = null;
            item.resolve();
          }
        }
      } finally {
        c.negotiationDrain = false;
        if (this.live(c) && !c.processing) this.drainNegotiations(c);
      }
    })();
  }

  private end(c: Live, reason: EndReason, keep: boolean) {
    if (c.info.phase === "ended") return;
    // Every step of this call that is still waiting sees this and stops before it starts media or sends a late event.
    c.ended = true;
    this.t.log?.(
      "end:",
      reason,
      "|",
      c.info.issues ? `${c.info.issues} failure(s), last: ${c.info.lastIssue?.where}: ${c.info.lastIssue?.message}` : "no failure",
    );
    c.info.phase = "ended";
    c.info.endReason = reason;
    c.stopTimer?.();
    c.stopBatch?.();
    c.stopRetry?.();
    c.stopWatch?.();
    c.pendingLocalRenegotiation = false;
    c.negotiationActive?.resolve();
    c.negotiationActive = null;
    for (const item of c.negotiationQueue.splice(0)) item.resolve();
    try {
      c.peer?.close();
    } catch (err) {
      // Tearing down what is already over: said, not thrown.
      this.t.log?.("failed:", "close the connection", "-", err instanceof Error ? `${err.name}: ${err.message}` : String(err));
    }
    try {
      this.t.media.stop();
    } catch (err) {
      this.t.log?.("failed:", "stop the devices", "-", err instanceof Error ? `${err.name}: ${err.message}` : String(err));
    }
    if (this.call === c) {
      if (keep) this.emit();
      else {
        this.call = null;
        this.emit();
      }
    }
  }

  /** A call event arrived (from anyone, in any room). */
  async receive(e: CallEvent): Promise<void> {
    this.t.log?.("receive", e.type, e.sender === this.me() ? "(mine)" : "", `age=${e.ageMs}ms`);
    const callId = typeof e.content["call_id"] === "string" ? (e.content["call_id"] as string) : "";
    if (!callId) return;
    const mine = e.sender === this.me();
    const c = this.call;

    if (e.type === "m.call.invite") {
      if (mine) return; // an invitation of my own other session (or my echo) is not for me
      // An invitation for someone else, or one that has rung out before it was found.
      const invitee = e.content["invitee"];
      if (typeof invitee === "string" && invitee !== this.me()) return;
      const inviteParty = partyIdOf(e.content);
      if (!inviteParty) {
        this.t.log?.("ignored an invitation without a party id", e.eventId);
        return;
      }
      const lifetime = Number(e.content["lifetime"]) || INVITE_LIFETIME_MS;
      if (e.ageMs >= Math.min(lifetime, STALE_MS)) return;
      // A call that has ended and is only still on the screen does not make the line busy: a new invitation takes its place.
      if (c && c.info.phase === "ended") this.call = null;
      if (this.call && this.call.info.callId !== callId) {
        // Busy: another call is on. The caller is told, and nothing rings.
        await this.sendEvent(e.roomId, "m.call.reject", { call_id: callId, party_id: this.t.newId(), version: VERSION, reason: "user_busy" }, (err) =>
          this.fail(null, "reject a second call", err),
        );
        return;
      }
      if (this.call) return; // the same invitation again
      const offer = e.content["offer"];
      if (!isDescription(offer)) {
        this.t.log?.("failed:", "an invitation without an offer", "-", e.eventId);
        return;
      }
      const next = this.make(e.roomId, e.sender, /m=video/.test(offer.sdp), true, callId);
      next.offer = offer;
      next.remoteParty = inviteParty;
      next.remoteUfrags = remoteIceUfrags(offer.sdp);
      next.info.remoteCameraOn = cameraOnIn(e.content);
      next.inviteLifetime = lifetime;
      this.call = next;
      // The call stops ringing when its lifetime has gone by (less the time it took to arrive).
      next.stopTimer = this.t.later(
        () => {
          if (this.call === next && next.info.phase === "ringing") this.end(next, "cancelled", true);
        },
        Math.max(1000, lifetime - e.ageMs),
      );
      this.emit();
      return;
    }

    // Everything else is about the call that is on.
    if (!c || c.info.callId !== callId) return;
    // A call that is over has let its connection go: a late event for it must not touch the peer (a freed one, on Avalonia) or
    // bring it back to a phase that is not ended.
    if (c.info.phase === "ended") return;
    // An event of a call is only of its room and its two people: another member of a room that saw the call id must not move it,
    // and the same call id in another room is not this call.
    if (e.roomId !== c.info.roomId || (!mine && e.sender !== c.info.peer)) {
      this.t.log?.("ignored an event of another room or person", e.type, e.eventId);
      return;
    }

    if (e.type === "m.call.answer") {
      const answerParty = partyIdOf(e.content);
      if (mine) {
        // Another session of mine answered a call I was being rung for: it is no longer mine to answer.
        if (answerParty && answerParty !== c.party && c.info.incoming && c.info.phase === "ringing") this.end(c, "cancelled", true);
        return;
      }
      if (c.info.incoming || c.remoteParty) return; // an answer to a call I did not place, or a second answer: the first one stands
      const answer = e.content["answer"];
      if (!answerParty || !isDescription(answer) || !c.peer) {
        this.fail(c, "the other side's answer", new Error("the answer or its party id cannot be read"));
        this.end(c, "failed", true);
        return;
      }
      if (c.processing) {
        // One description at a time: the peer must not be changed while another answer or negotiation is still being applied.
        this.fail(c, "the other side's answer", new Error("another one is still being applied"));
        return;
      }
      c.remoteParty = answerParty;
      c.pendingRemote = c.pendingRemote.filter((candidate) => candidate.partyId === answerParty);
      c.info.remoteCameraOn = cameraOnIn(e.content);
      c.stopTimer?.();
      c.stopTimer = null;
      c.info.phase = "connecting";
      c.processing = true;
      try {
        await c.peer.setRemoteDescription(answer);
        if (!this.live(c)) return;
        c.remoteSet = true;
        c.remoteUfrags = remoteIceUfrags(answer.sdp);
        await this.drainRemoteCandidates(c);
      } catch (err) {
        this.fail(c, "the other side's answer", err);
        if (this.live(c)) this.end(c, "failed", true);
        return;
      } finally {
        c.processing = false;
        this.drainNegotiations(c);
      }
      // Tell the other side which of its answers is the one used, then send what waited.
      await this.send(c, "m.call.select_answer", { selected_party_id: c.remoteParty });
      this.flushCandidates(c);
      this.emit();
      return;
    }

    if (e.type === "m.call.negotiate") {
      // Only the other side's selected session is in the call, not my own echo or another device.
      if (mine || !c.remoteParty || partyIdOf(e.content) !== c.remoteParty || c.info.phase !== "connected") return;
      // A negotiation found by a sync long after it was sent describes media that no longer is: applying it would overwrite the
      // description in force with an old one.
      const lifetime = Number(e.content["lifetime"]) || INVITE_LIFETIME_MS;
      if (e.ageMs >= Math.min(lifetime, STALE_MS)) {
        this.t.log?.("stale negotiation ignored", e.eventId);
        return;
      }
      await this.queueNegotiation(c, e.content);
      return;
    }

    if (e.type === "m.call.candidates") {
      if (mine) return;
      // Candidates belong to a session, not only to a user. Before the caller receives an answer, keep the party with each candidate
      // so that candidates from the unselected answerers can be discarded once the answer picks one.
      const from = partyIdOf(e.content);
      if (!from) {
        this.t.log?.("ignored candidates without a party id", e.eventId);
        return;
      }
      if (c.remoteParty && from !== c.remoteParty) return;
      const raw = e.content["candidates"];
      const list = Array.isArray(raw) ? raw : [];
      if (!Array.isArray(raw)) this.t.log?.("failed:", "candidates that cannot be read", "-", e.eventId);
      const incoming: PendingRemoteCandidate[] = [];
      for (const x of list) {
        if (!x || typeof x !== "object") continue;
        const o = x as { candidate?: unknown; sdpMid?: unknown; sdpMLineIndex?: unknown; usernameFragment?: unknown };
        // An empty candidate is the end of them.
        if (typeof o.candidate !== "string" || !o.candidate) continue;
        incoming.push({
          partyId: from,
          candidate: {
            candidate: o.candidate,
            sdpMid: typeof o.sdpMid === "string" ? o.sdpMid : null,
            sdpMLineIndex: typeof o.sdpMLineIndex === "number" ? o.sdpMLineIndex : null,
            usernameFragment: typeof o.usernameFragment === "string" ? o.usernameFragment : null,
          },
        });
      }
      if (c.remoteSet && c.peer && !c.processing) {
        c.processing = true;
        try {
          for (const pending of incoming) {
            if (pending.partyId !== c.remoteParty) continue;
            if (!this.candidateMatchesRemote(c, pending.candidate)) {
              if (c.pendingRemote.length < 512) c.pendingRemote.push(pending);
              continue;
            }
            await c.peer.addIceCandidate(pending.candidate).catch((err) => this.fail(c, "candidate", err));
            if (!this.live(c)) return;
          }
          if (!c.negotiationQueue.length) await this.drainRemoteCandidates(c);
        } finally {
          c.processing = false;
          this.drainNegotiations(c);
        }
      } else {
        const available = Math.max(0, 512 - c.pendingRemote.length);
        c.pendingRemote.push(...incoming.slice(0, available));
        if (available < incoming.length) this.t.log?.("dropped excess pending ICE candidates", e.eventId);
      }
      return;
    }

    if (e.type === "m.call.select_answer") {
      if (mine) return;
      // Two sessions of the other person answered, and the caller took one: this one is not in the call any more, and its
      // microphone and camera must not stay on behind a call that looks connected.
      if (!c.remoteParty || partyIdOf(e.content) !== c.remoteParty) return;
      const picked = e.content["selected_party_id"];
      if (typeof picked === "string" && picked !== c.party) {
        this.t.log?.("the call was not selected", c.info.callId);
        this.end(c, "cancelled", true);
      }
      return;
    }

    if (e.type === "m.call.hangup" || e.type === "m.call.reject") {
      const controlParty = partyIdOf(e.content);
      if (!controlParty) {
        this.t.log?.("ignored a control event without a party id", e.type, e.eventId);
        return;
      }
      if (mine) {
        // My other session turned a ringing call away: it stops ringing here too.
        if (controlParty !== c.party && c.info.incoming && c.info.phase === "ringing") this.end(c, "cancelled", true);
        return;
      }
      // Before connection, another session of the target user may reject the invitation. Once connected, only the selected session can end it.
      if (c.info.phase === "connected" && controlParty !== c.remoteParty) return;
      const reason = e.content["reason"];
      const wasRinging = c.info.phase === "ringing";
      this.end(
        c,
        reason === "user_busy" ? "busy" : reason === "invite_timeout" ? "unanswered" : wasRinging ? (c.info.incoming ? "cancelled" : "rejected") : "hangup",
        true,
      );
      return;
    }
  }
}
