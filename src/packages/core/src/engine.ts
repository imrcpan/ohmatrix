import type { ListUpdate } from "./diff.js";
import type {
  AttachmentSource,
  HistoryVisibility,
  PowerThresholds,
  DeviceInfo,
  SearchPage,
  MemberRole,
  IncomingNotification,
  RoomDetails,
  SpaceChild,
  MediaKind,
  SharedMediaPage,
  Profile,
  UserSuggestion,
  EventId,
  MxcUri,
  RoomId,
  UserId,
  PublicRoom,
  RoomSummary,
  SecurityState,
  VerificationFlow,
  Session,
  SyncState,
  TimelineItem,
  Sticker,
  StickerGroup,
  CallState,
  CallDevice,
} from "./types.js";

export type Unsubscribe = () => void;
export type Listener<T> = (value: T) => void;

/** The name an OAuth authorization server shows for the app (dynamic client registration's `client_name`). */
export const OAUTH_CLIENT_NAME = "OhMatrix";

/** The app's website, the `client_uri` of OAuth client registration: the one address Matrix servers' dynamic registration needs. */
export const OAUTH_CLIENT_URI = "https://ohmatrix.org";

export interface AuthApi {
  loginWithPassword(homeserver: string, username: string, password: string): Promise<Session>;
  /**
   * Create an account with a username and password and sign in as it. Only servers that need nothing more than that
   * can be registered on (no e-mail address, captcha or terms to accept); on any other it throws `unsupported`, and on a
   * server that has registration closed it throws `forbidden`. A taken username is a `conflict`. A server that creates accounts only with
   * a registration token needs `token` (`token_required` without it, `token_invalid` when it is not valid).
   */
  register(homeserver: string, username: string, password: string, token?: string): Promise<Session>;
  /**
   * Whether the homeserver has an OAuth 2.0 authorization server (the Matrix OAuth API, MSC2961/MSC2965: matrix.org and
   * other Matrix Authentication Service deployments), so the sign-in screen can offer signing in with the browser.
   */
  oauthAvailable(homeserver: string): Promise<boolean>;
  /**
   * Starts an OAuth sign-in through the browser: registers this app with the server's authorization server (dynamic
   * client registration; the app's website is the client URI), and resolves with the URL to open. The server sends the
   * browser back to `redirectUri` with the code to finish with (`oauthComplete`). `create` asks for a new account
   * instead of signing in to an existing one. Throws `unsupported` when the homeserver has no authorization server.
   */
  oauthStart(homeserver: string, redirectUri: string, create?: boolean): Promise<string>;
  /** Finishes the OAuth sign-in with the URL the browser came back to (the one holding `code` and `state`), resolving with the session. */
  oauthComplete(callbackUrl: string): Promise<Session>;
  /** Gives up an OAuth sign-in that did not finish. */
  oauthAbort(): Promise<void>;
  restore(session: Session): Promise<void>;
  logout(): Promise<void>;
}

export interface SyncApi {
  start(): Promise<void>;
  stop(): Promise<void>;
  onState(cb: Listener<SyncState>): Unsubscribe;
}

export interface RoomListApi {
  /** The messages pinned in a room (`m.room.pinned_events`), the newest last: emits now and whenever they change. Follow only the rooms that show them. */
  subscribePins(roomId: RoomId, cb: Listener<EventId[]>): Unsubscribe;
  /** Immediately emits a `reset` with the current list, then incremental updates. */
  subscribe(cb: Listener<ListUpdate<RoomSummary>[]>): Unsubscribe;
  /** Join a room I was invited to. */
  acceptInvite(roomId: RoomId): Promise<void>;
  /** Reject an invitation. */
  declineInvite(roomId: RoomId): Promise<void>;
  setPinned(roomId: RoomId, pinned: boolean): Promise<void>;
  setMarkedUnread(roomId: RoomId, unread: boolean): Promise<void>;
  /** Mark everything read (receipt) and clear a manual unread mark, without opening the chat. */
  markRead(roomId: RoomId): Promise<void>;
  /** Live details for the chat-info panel: emits immediately (once loaded) and on every change. */
  subscribeDetails(roomId: RoomId, cb: Listener<RoomDetails>): Unsubscribe;
  /**
   * Leave a room and drop it from my list. For a one-to-one chat this is "delete chat": it only
   * removes my copy; the other person keeps theirs (Matrix has no remote delete).
   */
  leave(roomId: RoomId): Promise<void>;
  /** Mute or unmute a room (no notifications, no unread badge counted as notifying). */
  setMuted(roomId: RoomId, muted: boolean): Promise<void>;
  /** Open (or reuse) a one-to-one chat with `userId`. Resolves with the room id. */
  createDirect(userId: UserId): Promise<RoomId>;
  /** Create a private group (end-to-end encrypted) and invite `invite`. */
  createGroup(opts: { name: string; invite: UserId[] }): Promise<RoomId>;
  /** Create a space: an unencrypted container that holds other rooms. */
  createSpace(opts: { name: string; topic?: string; invite?: UserId[] }): Promise<RoomId>;
  /** Search the server's public room directory (an empty `term` lists the popular rooms); `next` is passed back as `since` for the following page. `server` asks another server's directory (through the homeserver); omitted, it is the homeserver's own. */
  explore(term: string, since?: string, server?: string): Promise<{ rooms: PublicRoom[]; next?: string }>;
  /** Join by room id (`!x:server`) or alias (`#x:server`). */
  /** `via`: servers to try for a room that is on another server (the homeserver finds out for an alias by itself). */
  joinRoom(idOrAlias: string, via?: string[]): Promise<RoomId>;
}

export interface MediaOptions {
  /** Server-side thumbnail size; omit both to fetch the original file. */
  width?: number;
  height?: number;
  fit?: "crop" | "scale";
  /** Opaque encryption info from the message content (encrypted rooms). */
  encryption?: unknown;
  mimeType?: string | undefined;
}

export interface MediaApi {
  /**
   * Resolves an mxc:// URI to a URL that platform image components can load (the engine handles
   * authenticated media; on web this is a cached blob: URL). Rejects with EngineError on failure.
   */
  resolve(mxc: MxcUri, opts?: MediaOptions): Promise<string>;
  /**
   * A page of the room's media of one kind, newest first, reaching back past what the timeline has loaded. The
   * engine keeps asking the server until it has found `want` items (default 30) or reached the room's beginning,
   * so a kind that is rare does not come back as a series of empty pages. Pass `next` of the last page as `from`.
   */
  /**
   * `scan`: at most this many rounds of the room's history are looked through for the page (a round is a batch the server hands out,
   * or a back-pagination of the timeline). A preview of a few items sets it low, so a room with none of the kind is not read through to
   * its beginning; without it the page keeps going until it is full or the history ends (within the engine's own limit).
   */
  sharedPage(roomId: RoomId, opts: { kind: MediaKind; from?: string; want?: number; scan?: number }): Promise<SharedMediaPage>;
}

/** Spaces: containers that hold other rooms (MSC1772). */
export interface SpacesApi {
  /** Rooms listed in `spaceId`, in the order the space gives them. */
  children(spaceId: RoomId): Promise<SpaceChild[]>;
  /** Emits the children now, and again whenever the space's child list or a child's name or unread count changes. */
  subscribe(spaceId: RoomId, cb: Listener<SpaceChild[]>): Unsubscribe;
  /** List `roomId` in the space. */
  addChild(spaceId: RoomId, roomId: RoomId, via?: string): Promise<void>;
  /** Remove `roomId` from the space (the room itself is untouched). */
  removeChild(spaceId: RoomId, roomId: RoomId): Promise<void>;
  /** Move `roomId` to the start (`to: "first"`) or the end of the space's list. */
  moveChild(spaceId: RoomId, roomId: RoomId, to: "first" | "last"): Promise<void>;
  /** Rooms I am in that are not in this space yet, for "add existing room". */
  candidates(spaceId: RoomId): Promise<SpaceChild[]>;
}

/** My own sticker pack, kept in the account (so it follows me to every device and every client that reads MSC2545 packs). */
export interface StickersApi {
  /** Emits my stickers, oldest added first: immediately, then after every change. */
  subscribe(cb: Listener<Sticker[]>): Unsubscribe;
  /**
   * Upload a picture or animation and add it to the pack; resolves with the name it was given (or the one it already has, when the same
   * picture is in the pack). Rejects with EngineError("unsupported_type") for a kind the pack does not take and "too_large" over STICKER_MAX_BYTES.
   */
  add(file: AttachmentSource, groupId?: string): Promise<string>;
  /** Add a picture that is already on the server (one of a message) to the pack, without downloading it. Resolves with its name, as `add` does. With `groupId` the sticker is put in that group (and in no other) in the same call. */
  addExisting(s: { url: MxcUri; mimeType: string; width?: number; height?: number; size?: number; name?: string }, groupId?: string): Promise<string>;
  /** Emits my sticker groups: immediately, then after every change. */
  subscribeGroups(cb: Listener<StickerGroup[]>): Unsubscribe;
  /** Replace my sticker groups (at most STICKER_GROUPS_MAX; each icon a standard emoji or a picture), kept in the account. */
  setGroups(groups: StickerGroup[]): Promise<void>;
  /** Upload a picture to be a group's icon (the pack's kinds and size limit apply) without adding it to the pack. */
  uploadGroupIcon(file: AttachmentSource): Promise<{ url: MxcUri; mimeType: string }>;
  /** Take these stickers out of the pack, in one save. Those it does not have are ignored. */
  remove(shortcodes: string[]): Promise<void>;
  /** One of the pack's stickers, by its name (to send it with `TimelineHandle.sendSticker`). */
  find(shortcode: string): Promise<Sticker>;
}

/**
 * Calls between two people (Matrix VoIP, `m.call.*`). At most one call is going at a time: a call that comes in while another is on is
 * answered with "busy" by the engine. The engine asks the platform for the microphone and camera itself.
 */
export interface CallsApi {
  /** Whether this device can make and take calls (a browser with WebRTC, a phone with the native library). */
  readonly supported: boolean;
  /** What a call here can do besides talking: show the screen, choose the microphone and camera. The call screen offers only these. */
  readonly features?: { screenShare?: boolean; devices?: boolean; speaker?: boolean };
  /** Emits the call that is going (null when there is none): immediately, then after every change. A call stays on show, ended, until `dismiss`. */
  subscribe(cb: Listener<CallState | null>): Unsubscribe;
  /** Call the other person of a one-to-one room. Rejects with "unsupported" for a room that is not one-to-one and when calls cannot be made here, "conflict" when a call is on already. */
  place(roomId: RoomId, video: boolean): Promise<void>;
  /** Pick up the call that is ringing. With `video` false a video call is answered without sending my camera. */
  answer(video: boolean): Promise<void>;
  /** Turn the ringing call down, or put the phone down on a going one. */
  hangup(): Promise<void>;
  setMuted(muted: boolean): Promise<void>;
  setCameraOff(off: boolean): Promise<void>;
  /** Show my screen to the other side (the browser asks which), or stop. Rejects with "unsupported" where the device cannot. */
  setSharing(on: boolean): Promise<void>;
  /** The microphones and cameras there are, and the ones in use; absent where the platform cannot list them. */
  devices?(): Promise<{ microphones: CallDevice[]; cameras: CallDevice[] }>;
  /** Use another microphone or camera, in the call and in the ones after it. */
  useDevice(kind: "microphone" | "camera", id: string): Promise<void>;
  /** Where the sound comes out: the loudspeaker, or the earpiece (a headset is used whenever one is connected). Phones only. */
  setSpeaker?(on: boolean): Promise<void>;
  /** Take an ended call off the screen. */
  dismiss(): void;
}

/** Actions that span rooms rather than one timeline. */
export interface MessagesApi {
  /** Copy a message's content into another room ("forward"), keeping attachments. */
  forward(params: { fromRoomId: RoomId; eventId: EventId; toRoomId: RoomId }): Promise<void>;
  /** Read some messages of a room by their ids, whether or not the chat has them loaded (the pinned ones). Those that cannot be read are left out. */
  fetch(roomId: RoomId, eventIds: EventId[]): Promise<TimelineItem[]>;
}

export interface SecurityApi {
  state(): Promise<SecurityState>;
  /** Emits when the state may have changed (after sync, key import, ...). Emits the current state first. */
  onState(cb: Listener<SecurityState>): Unsubscribe;
  /** Create cross-signing keys, secret storage and key backup. Returns the recovery key to show the user once. */
  setUp(opts: { password: string }): Promise<{ recoveryKey: string }>;
  /** Unlock secret storage with the recovery key, import cross-signing secrets and restore the key backup. */
  restoreWithRecoveryKey(recoveryKey: string): Promise<void>;
  /**
   * The room keys of this device, encrypted with `passphrase` in the Matrix key export format (the file Element reads). Absent =
   * the engine cannot export them.
   */
  exportKeys?(passphrase: string): Promise<string>;
}

/** Verifying a session of mine, or another person, by comparing pictures on two devices. */
export interface VerificationApi {
  /** Emits the verification in progress (null when there is none): immediately, then on every change. Requests from other devices arrive here. */
  onFlow(cb: Listener<VerificationFlow | null>): Unsubscribe;
  /** Ask another session of mine to verify this one. */
  requestSession(): Promise<void>;
  /** Ask a person to verify each other. */
  requestUser(userId: UserId): Promise<void>;
  /** Accept a request that came in. */
  accept(): Promise<void>;
  /** The pictures are the same on both devices. */
  confirm(): Promise<void>;
  /** The pictures differ. */
  mismatch(): Promise<void>;
  /** Stop it (also how a request that came in is turned down). */
  cancel(): Promise<void>;
  /** Forget a finished verification (done, cancelled or failed) so the screen closes. */
  dismiss(): void;
}

export interface ProfileApi {
  /** Emits my profile (null when signed out): immediately, then on every change. */
  subscribe(cb: Listener<Profile | null>): Unsubscribe;
  setDisplayName(name: string): Promise<void>;
  setAvatar(file: AttachmentSource): Promise<void>;
  /** Set the status line; empty clears it. Rejects with "unsupported" on servers without custom profile fields. */
  setStatus(status: string): Promise<void>;
}

export interface RoomAdminApi {
  setName(roomId: RoomId, name: string): Promise<void>;
  /** Empty clears the topic. */
  setTopic(roomId: RoomId, topic: string): Promise<void>;
  setAvatar(roomId: RoomId, file: AttachmentSource): Promise<void>;
  /** Invite people; fails as a whole with the server's reason if one of them cannot be invited. */
  invite(roomId: RoomId, userIds: UserId[]): Promise<void>;
  /** Remove a member, or withdraw a pending invitation. */
  kick(roomId: RoomId, userId: UserId): Promise<void>;
  setRole(roomId: RoomId, userId: UserId, role: MemberRole): Promise<void>;
  /** Give someone any power level (0..100 are the usual range; a custom level such as 25 is allowed). */
  setPower(roomId: RoomId, userId: UserId, level: number): Promise<void>;
  /** Change what each action requires. Only the given fields change. */
  setThresholds(roomId: RoomId, patch: Partial<PowerThresholds>): Promise<void>;
  /** Ban someone: they are removed and cannot rejoin until unbanned. Works on people who already left. */
  ban(roomId: RoomId, userId: UserId, reason?: string): Promise<void>;
  unban(roomId: RoomId, userId: UserId): Promise<void>;
  setHistoryVisibility(roomId: RoomId, visibility: HistoryVisibility): Promise<void>;
  /** Make the room public (anyone can join) or invite-only. */
  setJoinRule(roomId: RoomId, rule: "public" | "invite"): Promise<void>;
  /**
   * Publish `#localpart:server` for the room (and make it the main address when there is none). Rejects with
   * "conflict" when the address is taken and "forbidden" when the server disallows it.
   */
  addAlias(roomId: RoomId, localpart: string): Promise<string>;
  /**
   * Whether `#localpart:server` (on my server) can be made: "free", "taken" (the server already points it at a room), or "invalid" (empty, or
   * with characters an address cannot have). Asks the server, so it is for checking as the name is typed; it makes nothing.
   */
  checkAlias(localpart: string): Promise<"free" | "taken" | "invalid">;
  /**
   * Stop listing an address and release it. Resolves "released" when the server that owns it freed the name, and "unlisted" when the room no
   * longer lists it but the name is still taken (it belongs to another server, or the server refused to delete it).
   */
  removeAlias(roomId: RoomId, alias: string): Promise<"released" | "unlisted">;
  /** Choose which published address is the main one. */
  setMainAlias(roomId: RoomId, alias: string): Promise<void>;
}

export interface SearchApi {
  /**
   * Search message text, in one room or in all of them, newest first. The server searches the rooms it can
   * read; encrypted rooms are searched on this device, among the messages it has loaded.
   */
  messages(opts: { term: string; roomId?: RoomId; from?: string }): Promise<SearchPage>;
}

export interface DevicesApi {
  /** My sessions, current one first, then most recently active. */
  list(): Promise<DeviceInfo[]>;
  /** Sign out other sessions. Needs the account password; a wrong one rejects with "forbidden". */
  remove(deviceIds: string[], password: string): Promise<void>;
}

export interface UserDirectoryApi {
  /**
   * Find people by name or user id, excluding me. A complete user id (`@name:server`) that the
   * directory does not list is looked up directly, so anyone on the network can be reached.
   */
  search(term: string): Promise<UserSuggestion[]>;
  /** Ignore a person: their messages and invitations no longer reach me (the account's ignored-users list). */
  block(userId: UserId): Promise<void>;
}

export interface NotificationsApi {
  /**
   * Fires for each new message that arrives while synced (never for history, my own messages, or rooms the
   * push rules mute). The consumer decides whether to show it (window focus, user settings).
   */
  subscribe(cb: Listener<IncomingNotification>): Unsubscribe;
  /**
   * Tell the homeserver where to send a push for this account (an HTTP pusher, format `event_id_only`: the push names the room and
   * the event and nothing else). Registering the same `appId` and `pushKey` again replaces it. Rejects with "unsupported" on an engine
   * that cannot (the web ones: the browser has its own).
   */
  registerPush(p: PushRegistration): Promise<void>;
  /** Take a pusher away (signing out, or push turned off). Succeeds when there is none. */
  unregisterPush(p: { appId: string; pushKey: string }): Promise<void>;
}

export interface PushRegistration {
  /** The application id the gateway knows (`org.ohmatrix.app`). */
  appId: string;
  /** The device's token from the push service (FCM). */
  pushKey: string;
  /** The gateway's notify URL. */
  gatewayUrl: string;
  appName: string;
  deviceName: string;
  lang: string;
  /**
   * The text a push shows when the message's own text is not to be shown (the setting "Show message text" is off): the gateway then
   * sends a notification of these words, which the phone shows without the app running. Absent, the push names the room and event.
   */
  plain?: { title: string; body: string };
}

/** A live view of one room. Must be closed to release engine resources. */
export interface TimelineHandle {
  /** First message from someone else that I had not read when the timeline was opened (for the "New messages" divider). */
  readonly firstUnreadEventId: EventId | null;
  /** Immediately emits a `reset` (oldest first), then incremental updates. */
  subscribe(cb: Listener<ListUpdate<TimelineItem>[]>): Unsubscribe;
  paginateBackwards(): Promise<void>;
  /** Send plain text. `mentions` become an `m.mentions` block, so the mentioned people are notified. */
  sendText(body: string, mentions?: UserId[]): Promise<void>;
  /**
   * Send a sticker: a picture that is on the server already (the pack's, or one just uploaded), as an `m.sticker` event. It is in the
   * timeline at once, marked as being sent, like a message (`sendText`).
   */
  sendSticker(sticker: Sticker): Promise<void>;
  /** Tell the room I am (or am no longer) typing. Safe to call on every keystroke: the engine throttles. */
  setTyping(typing: boolean): void;
  /** Names of the people typing right now; emits immediately and on every change. */
  onTyping(cb: Listener<string[]>): Unsubscribe;
  /** Replace the text of one of my messages. */
  edit(eventId: EventId, body: string): Promise<void>;
  /** Delete (redact) one of my messages. */
  redact(eventId: EventId): Promise<void>;
  /**
   * Upload and send a file, image, video or audio (encrypted when the room is encrypted). The upload shows up in
   * the timeline with its progress (`TimelineItem.upload`) until the message exists. Resolves when sent; rejects
   * with EngineError("unknown", "cancelled") if cancelled.
   */
  sendAttachment(file: AttachmentSource): Promise<void>;
  /** Cancel an upload in progress, or dismiss one that failed. `id` is the item's `transactionId`. */
  cancelUpload(id: string): void;
  /**
   * Send a message again that could not be sent (its status is `failed`). `id` is the item's `transactionId`. A file
   * that failed to upload is uploaded again from the copy the engine kept.
   */
  resend(id: string): Promise<void>;
  /** Drop a message that could not be sent, or dismiss a file that failed to upload. `id` is the item's `transactionId`. */
  discard(id: string): void;
  /** Send `body` as a reply to `eventId`. */
  reply(eventId: EventId, body: string, mentions?: UserId[]): Promise<void>;
  /** Pin or unpin a message in the room (needs power to send m.room.pinned_events). */
  pin(eventId: EventId, pinned: boolean): Promise<void>;
  /** Toggle my reaction `key` (an emoji) on an event. */
  react(eventId: EventId, key: string): Promise<void>;
  markRead(): Promise<void>;
  close(): void;
}

/**
 * The single boundary between UI/state and a Matrix implementation.
 * Grouped by feature so it can grow (e.g. `verification`, `media`, `spaces`, `calls`) without
 * one giant method list. New groups should be optional until every engine supports them;
 * engines throw EngineError("unsupported") for what they lack. All errors are EngineError.
 *
 * Implementations: matrix-js-sdk (web/desktop), matrix-rust-sdk (native), mock (dev/tests).
 */
export interface MatrixEngine {
  readonly auth: AuthApi;
  readonly sync: SyncApi;
  readonly rooms: RoomListApi;
  readonly media: MediaApi;
  readonly messages: MessagesApi;
  /** Absent in an engine that has no sticker packs. */
  readonly stickers?: StickersApi;
  /** Absent in an engine that cannot call. */
  readonly calls?: CallsApi;
  readonly spaces: SpacesApi;
  readonly security: SecurityApi;
  /** Absent in an engine that cannot verify yet. */
  readonly verification?: VerificationApi;
  readonly profile: ProfileApi;
  readonly devices: DevicesApi;
  readonly roomAdmin: RoomAdminApi;
  readonly search: SearchApi;
  readonly users: UserDirectoryApi;
  readonly notifications: NotificationsApi;
  openTimeline(roomId: RoomId): TimelineHandle;
}
