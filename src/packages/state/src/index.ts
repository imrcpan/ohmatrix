import { createStore, type StoreApi } from "zustand/vanilla";
import {
  applyUpdates,
  DEFAULT_PREFERENCES,
  type RoomDetails,
  EngineError,
  type EngineErrorCode,
  type Preferences,
  type EventId,
  type AttachmentSource,
  type DeviceInfo,
  type IncomingNotification,
  type SearchPage,
  type MatrixEngine,
  type RoomAdminApi,
  type MediaOptions,
  type Profile,
  type UserSuggestion,
  describeError,
  logWhole,
  type PublicRoom,
  type MxcUri,
  type OAuthSignal,
  type PlatformServices,
  type Session,
  type RoomId,
  type RoomSummary,
  type SpaceChild,
  type Sticker,
  type CallState,
  type CallDevice,
  type StickerGroup,
  type MediaKind,
  type SharedMediaPage,
  type SecurityState,
  type SyncState,
  type TimelineItem,
  type UserId,
  type VerificationFlow,
} from "@ohmatrix/core";

/** A page that slides in over the chat info: the shared media, all the members, all the banned people. */
/** The person whose page is open over the chat info, and where it was opened from (the way back: the chat itself, the list of members, or the chat info). */
export interface ViewedMember {
  userId: UserId;
  name: string;
  from: "chat" | "members" | null;
}

export type InfoPage = "media" | "members" | "banned" | "member" | "pinned";

export type SidebarPage = "chats" | "profile" | "settings" | "sessions" | "translation" | "accounts" | "theme" | "appIcon" | "advanced" | "encryption" | "logs";

/** The page a sidebar page was opened from, which is where back goes. */
const sidebarParent = (page: SidebarPage): SidebarPage =>
  page === "logs"
    ? "advanced"
    : page === "sessions" || page === "translation" || page === "theme" || page === "appIcon" || page === "advanced"
      ? "settings"
      : page === "settings" || page === "accounts" || page === "encryption"
        ? "profile"
        : "chats";

export type AuthStatus = "booting" | "signedOut" | "signingIn" | "signedIn";

export interface AppState {
  auth: AuthStatus;
  authError: string | null;
  /** Why sign-in failed, so the screen can word it in the user's language. */
  authErrorCode: EngineErrorCode | null;
  /** Whether the homeserver typed on the sign-in screen offers OAuth sign-in (the screen then shows signing in with the browser). */
  oauthAvailable: boolean;
  /** An OAuth sign-in is waiting for the person in the browser. */
  oauthWaiting: boolean;
  userId: UserId | null;
  homeserver: string | null;
  syncState: SyncState;
  security: SecurityState;
  /** The verification in progress (a request from another device arrives here too), if any. */
  verification: VerificationFlow | null;
  profile: Profile | null;
  rooms: RoomSummary[];
  /** The chat list has finished its first load after start: before that rooms are still arriving and the list would jump about. */
  roomsSettled: boolean;
  timelines: Record<RoomId, TimelineItem[]>;
  /** Navigation state shared by all layouts; platform shells may mirror it to the URL/back stack. */
  selectedRoomId: RoomId | null;
  /** The space whose room list is open over the chat list; null = the main list. */
  spaceId: RoomId | null;
  /** The info panel of the open space (members, settings) is showing. It is independent of the selected chat. */
  spaceInfoOpen: boolean;
  prefs: Preferences;
  /**
   * A zoom being tried: the interface is drawn at `to` while Settings asks to keep it, and it goes back to `from` when `until` (ms) comes.
   * It is here, not in a page, because drawing at another size rebuilds the screens, and a trial held by one of them would be lost with it.
   * It is not a preference: it is never saved, and no other account takes it over; `prefs.uiScale` stays what is kept.
   */
  zoomTrial: { from: number; to: number; until: number } | null;
  /** What the left pane shows: the chat list, my profile, or settings (settings sits above profile). */
  sidebarPage: SidebarPage;
  /** Chat-info panel of the selected room is open (slides in from the right). */
  roomInfoOpen: boolean;
  /** The page that slides in over the open room's chat info, if one is open. It closes with the info panel and with the room. */
  infoPage: InfoPage | null;
  /** Whose page `infoPage === "member"` shows. Kept after the page is closed, so it can slide out with its content. */
  member: ViewedMember | null;
  /** A message to scroll to once its chat is open (set by search results). */
  focusEvent: { roomId: RoomId; eventId: string } | null;
}

/** Handle for an open room; `close()` releases the engine timeline. */
export interface OpenRoom {
  /** Where the "New messages" divider goes; fixed at open time. */
  firstUnreadEventId: EventId | null;
  sendText(body: string, mentions?: UserId[]): Promise<void>;
  setTyping(typing: boolean): void;
  onTyping(cb: (names: string[]) => void): () => void;
  paginateBackwards(): Promise<void>;
  sendAttachment(file: AttachmentSource): Promise<void>;
  cancelUpload(id: string): void;
  resend(id: string): Promise<void>;
  discard(id: string): void;
  edit(eventId: EventId, body: string): Promise<void>;
  redact(eventId: EventId): Promise<void>;
  reply(eventId: EventId, body: string, mentions?: UserId[]): Promise<void>;
  react(eventId: EventId, key: string): Promise<void>;
  /** Pin or unpin a message in the room. */
  pin(eventId: EventId, pinned: boolean): Promise<void>;
  markRead(): Promise<void>;
  close(): void;
}

/**
 * Controller for ONE account/engine. Multi-account = one controller per account (no globals here).
 * Framework-agnostic: UIs subscribe to `store` (e.g. zustand's `useStore`).
 */
export interface AppController {
  store: StoreApi<AppState>;
  /** Restore a saved session, if any. Call once at startup. */
  bootstrap(): Promise<void>;
  login(homeserver: string, username: string, password: string): Promise<void>;
  /** Create an account on the server and sign in as it (see `AuthApi.register`). */
  register(homeserver: string, username: string, password: string, token?: string): Promise<void>;
  /** Check whether the homeserver offers OAuth sign-in; sets `oauthAvailable` for the screen. */
  checkOAuth(homeserver: string): Promise<void>;
  /** Sign in through the server's OAuth authorization server in the browser (see `PlatformServices.oauth`); `create` opens account creation. */
  oauthLogin(homeserver: string, create?: boolean): Promise<void>;
  /** Give up the OAuth sign-in that is waiting for the browser. */
  cancelOAuth(): void;
  logout(): Promise<void>;
  /** Update and persist preferences (theme, language, sidebar width...). */
  setPreferences(patch: Partial<Preferences>): void;
  /** Draw the interface at `scale` without keeping it: it goes back by itself after ZOOM_TRIAL_MS unless `keepZoom` is called. The size already kept ends any trial. */
  tryZoom(scale: number): void;
  /** Keep the size being tried: saved as the preference. */
  keepZoom(): void;
  /** Go back to the size that was kept. */
  revertZoom(): void;
  setDisplayName(name: string): Promise<void>;
  setStatus(status: string): Promise<void>;
  listDevices(): Promise<DeviceInfo[]>;
  /** Sign out other sessions (needs the password). */
  removeDevices(ids: string[], password: string): Promise<void>;
  setAvatar(file: AttachmentSource): Promise<void>;
  openSidebarPage(page: SidebarPage): void;
  /** Open a space's room list (slides over the chat list); null closes it. */
  openSpace(spaceId: RoomId | null): void;
  /** Show or hide the open space's info panel, without selecting the space as a chat. */
  openSpaceInfo(open: boolean): void;
  /** One level up: settings → profile → chats. */
  sidebarBack(): void;
  /**
   * Step back one layer, the topmost first: a space's info page, a chat's info panel, the open chat, a profile or
   * settings page, a space. Returns false when there is nothing left to step back from, which is when the platform's
   * own back (leaving the app) should happen.
   */
  back(): boolean;
  openRoomInfo(open: boolean): void;
  /** Open a page over the open room's chat info, or close it with null; there is one only while the chat info is open. */
  openInfoPage(page: InfoPage | null): void;
  /** Open a person's page over the chat info (opening the chat info if it is closed). */
  openMember(member: ViewedMember): void;
  /** Leave a person's page, back to where it was opened from. */
  closeMember(): void;
  selectRoom(roomId: RoomId | null): void;
  acceptInvite(roomId: RoomId): Promise<void>;
  declineInvite(roomId: RoomId): Promise<void>;
  setPinned(roomId: RoomId, pinned: boolean): Promise<void>;
  setMarkedUnread(roomId: RoomId, unread: boolean): Promise<void>;
  markRoomRead(roomId: RoomId): Promise<void>;
  /** Search messages (see `SearchApi`). */
  searchMessages(opts: { term: string; roomId?: RoomId; from?: string }): Promise<SearchPage>;
  /** Open a chat and scroll to one of its messages (loading older history if needed). */
  openMessage(roomId: RoomId, eventId: string): void;
  /** Some messages of a room by id, loaded or not (the pinned ones). */
  fetchMessages(roomId: RoomId, eventIds: EventId[]): Promise<TimelineItem[]>;
  clearFocusEvent(): void;
  /** Room administration (name, topic, avatar, invitations, removal, roles). */
  roomAdmin: RoomAdminApi;
  /** Load older messages of an open room (e.g. to find more shared media). */
  paginateRoom(roomId: RoomId): Promise<void>;
  /** Fires for each new message that should notify (see `NotificationsApi`). */
  subscribeNotifications(cb: (n: IncomingNotification) => void): () => void;
  /** Mute or unmute a room. */
  setRoomMuted(roomId: RoomId, muted: boolean): Promise<void>;
  /** Search the user directory (also resolves a full user id). */
  searchUsers(term: string): Promise<UserSuggestion[]>;
  /** Ignore a person (the account's ignored-users list). */
  blockUser(userId: string): Promise<void>;
  /** Subscribe to the chat-info data of a room. */
  subscribeRoomDetails(roomId: RoomId, cb: (d: RoomDetails) => void): () => void;
  /** The messages pinned in a room, the newest last: now, and on every change. Only a room that shows them should be followed. */
  subscribePins(roomId: RoomId, cb: (ids: EventId[]) => void): () => void;
  /** My stickers: now, and after every change. */
  subscribeStickers(cb: (stickers: Sticker[]) => void): () => void;
  /** Upload a picture or animation into my pack (refused over 3 MB). */
  addSticker(file: AttachmentSource, groupId?: string): Promise<string>;
  /** Put a picture of a message into my pack. */
  addStickerFrom(s: { url: MxcUri; mimeType: string; width?: number; height?: number; size?: number; name?: string }, groupId?: string): Promise<string>;
  /** My sticker groups: now, and after every change. */
  subscribeStickerGroups(cb: (groups: StickerGroup[]) => void): () => void;
  setStickerGroups(groups: StickerGroup[]): Promise<void>;
  /** Upload a picture to be a group's icon. */
  uploadStickerGroupIcon(file: AttachmentSource): Promise<{ url: MxcUri; mimeType: string }>;
  removeStickers(shortcodes: string[]): Promise<void>;
  sendSticker(roomId: RoomId, shortcode: string): Promise<void>;
  /**
   * Send a picture that is not in my pack (a bundled one) as a sticker: it is uploaded the first time (once for each `file.name` while
   * this account is on), and sent by the address the server gave. The size and kind are those of the pack's.
   */
  sendStickerFile(roomId: RoomId, file: AttachmentSource): Promise<void>;
  /** Whether calls can be made on this device. */
  readonly callsSupported: boolean;
  /** What a call can do here besides talking (the buttons the call screen shows). */
  readonly callFeatures: { screenShare: boolean; devices: boolean; speaker: boolean };
  /** The call that is going (null when none): now, and after every change. */
  subscribeCall(cb: (call: CallState | null) => void): () => void;
  placeCall(roomId: RoomId, video: boolean): Promise<void>;
  answerCall(video: boolean): Promise<void>;
  hangupCall(): Promise<void>;
  setCallMuted(muted: boolean): Promise<void>;
  setCallCameraOff(off: boolean): Promise<void>;
  setCallSharing(on: boolean): Promise<void>;
  setCallSpeaker(on: boolean): Promise<void>;
  callDevices(): Promise<{ microphones: CallDevice[]; cameras: CallDevice[] }>;
  useCallDevice(kind: "microphone" | "camera", id: string): Promise<void>;
  dismissCall(): void;
  /** Leave (or delete, for one-to-one chats) a room and deselect it. */
  leaveRoom(roomId: RoomId): Promise<void>;
  /** Start (or reopen) a chat with a user, then select it. */
  startDirectChat(userId: string): Promise<void>;
  /** `inSpace`: also list the new room in that space (and do not leave the space's list). */
  createGroup(name: string, invite: string[], inSpace?: RoomId | null): Promise<void>;
  /** Create a space and open its room list. */
  createSpace(name: string, invite?: string[]): Promise<void>;
  /** Rooms listed in a space, in the space's own order. Emits once and on every change. */
  subscribeSpace(spaceId: RoomId, cb: (children: SpaceChild[]) => void): () => void;
  /** Rooms I could add to this space. */
  spaceCandidates(spaceId: RoomId): Promise<SpaceChild[]>;
  addSpaceChild(spaceId: RoomId, roomId: RoomId): Promise<void>;
  removeSpaceChild(spaceId: RoomId, roomId: RoomId): Promise<void>;
  moveSpaceChild(spaceId: RoomId, roomId: RoomId, to: "first" | "last"): Promise<void>;
  /** Pull to refresh: starts the sync again when it is not running (offline, failed); a live sync is already as fresh as it gets. */
  refresh(): Promise<void>;
  /** The public rooms of the homeserver matching `term` (all, most popular first, when empty); `since` is the previous page's `next`. */
  exploreRooms(term: string, since?: string, server?: string): Promise<{ rooms: PublicRoom[]; next?: string }>;
  /** Join a room by id or alias, then select it. */
  joinRoom(idOrAlias: string, via?: string[]): Promise<void>;
  /** Create encryption keys; resolves with the recovery key to show the user exactly once. */
  /** Whether this engine can verify sessions and people. */
  canVerify: boolean;
  /** Whether the engine keeps a sticker pack for me. */
  canStickers: boolean;
  /** Ask another session of mine to verify this one. */
  verifySession(): Promise<void>;
  /** Ask a person to verify each other. */
  verifyUser(userId: UserId): Promise<void>;
  /** Accept a verification request that came in. */
  acceptVerification(): Promise<void>;
  /** The pictures are the same on both devices / they differ. */
  confirmVerification(): Promise<void>;
  mismatchVerification(): Promise<void>;
  /** Stop the verification, or turn a request down. */
  cancelVerification(): Promise<void>;
  /** Close a finished verification. */
  dismissVerification(): void;
  setUpEncryption(password: string): Promise<string>;
  restoreWithRecoveryKey(recoveryKey: string): Promise<void>;
  /** Whether this engine can export the room keys (see SecurityApi.exportKeys). */
  canExportKeys: boolean;
  exportEncryptionKeys(passphrase: string): Promise<string>;
  openRoom(roomId: RoomId): OpenRoom;
  /** A page of the room's shared media of one kind, newest first (see MediaApi.sharedPage). */
  sharedMedia(roomId: RoomId, opts: { kind: MediaKind; from?: string; want?: number; scan?: number }): Promise<SharedMediaPage>;
  /** Forward a message into another room, copying text, mentions and attachments. */
  forwardMessage(fromRoomId: RoomId, eventId: EventId, toRoomId: RoomId): Promise<void>;
  /** Send what another app shared (its text, then its files) into a room, as a forward does: the room need not be the open one. */
  sendShared(roomId: RoomId, content: { text?: string | undefined; files: readonly AttachmentSource[] }): Promise<void>;
  /** Resolve an mxc:// URI to a loadable image URL (cached by the engine). */
  resolveMedia(mxc: MxcUri, opts?: MediaOptions): Promise<string>;
  dispose(): void;
}

const messageOf = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** How long a new zoom is tried before it goes back by itself. */
export const ZOOM_TRIAL_MS = 15000;

/** The platform's timers (this package knows no platform, so they are reached through `globalThis`). */
const timers = globalThis as unknown as { setTimeout(fn: () => void, ms: number): unknown; clearTimeout(id: unknown): void };

export function createAppController(engine: MatrixEngine, services: PlatformServices): AppController {
  const store = createStore<AppState>(() => ({
    auth: "booting",
    authError: null,
    authErrorCode: null,
    oauthAvailable: false,
    oauthWaiting: false,
    userId: null,
    homeserver: null,
    syncState: "stopped",
    security: "unavailable",
    verification: null,
    profile: null,
    rooms: [],
    roomsSettled: false,
    timelines: {},
    selectedRoomId: null,
    prefs: DEFAULT_PREFERENCES,
    zoomTrial: null,
    sidebarPage: "chats",
    roomInfoOpen: false,
    infoPage: null,
    member: null,
    focusEvent: null,
    spaceId: null,
    spaceInfoOpen: false,
  }));
  const set = store.setState;
  const leaveMember = () => {
    const from = store.getState().member?.from ?? null;
    if (from === "chat") set({ roomInfoOpen: false, infoPage: null });
    else set({ infoPage: from });
  };
  const needVerification = () => {
    if (!engine.verification) throw new EngineError("unsupported", "this app cannot verify yet");
    return engine.verification;
  };
  // The first load is over when the list has been still for a moment once syncing, or after a while at most.
  let quiet: unknown;
  let cap: unknown;
  const settle = () => {
    timers.clearTimeout(quiet);
    timers.clearTimeout(cap);
    cap = undefined;
    set({ roomsSettled: true });
  };
  const unsettle = () => {
    timers.clearTimeout(quiet);
    timers.clearTimeout(cap);
    cap = undefined;
    set({ roomsSettled: false });
  };
  // The rooms read here, with the id of their last message when they were read. Until a new message comes, or the server agrees, the room
  // list keeps them read: the server's room list has the read receipt only after a sync, and it would bring the count back meanwhile.
  const readRooms = new Map<RoomId, string | undefined>();
  const keepRead = (rooms: RoomSummary[]): RoomSummary[] => {
    if (readRooms.size === 0) return rooms;
    return rooms.map((r) => {
      if (!readRooms.has(r.id)) return r;
      const agreed = r.unreadCount === 0 && r.highlightCount === 0 && !r.markedUnread;
      const last = r.lastMessage?.id;
      if (agreed || (last !== undefined && last !== readRooms.get(r.id))) {
        readRooms.delete(r.id);
        return r;
      }
      return r.unreadCount === 0 && r.highlightCount === 0 && !r.markedUnread ? r : { ...r, unreadCount: 0, highlightCount: 0, markedUnread: false };
    });
  };
  const offs = [
    () => {
      timers.clearTimeout(quiet);
      timers.clearTimeout(cap);
    },
    engine.sync.onState((syncState) => {
      set({ syncState });
      if (syncState === "syncing" && !store.getState().roomsSettled) {
        timers.clearTimeout(quiet);
        quiet = timers.setTimeout(settle, 700);
        cap ??= timers.setTimeout(settle, 6000);
      }
    }),
    engine.security.onState((security) => set({ security })),
    ...(engine.verification ? [engine.verification.onFlow((verification) => set({ verification }))] : []),
    engine.profile.subscribe((profile) => {
      set({ profile });
      // Kept for the next start. A profile that arrives with no name yet (the server has not given it) does not replace what is kept.
      const userId = store.getState().userId;
      if (profile?.displayName && userId) void services.profileCache?.save(userId, profile).catch(() => {});
    }),
    engine.rooms.subscribe((updates) => {
      set((s) => ({ rooms: keepRead(applyUpdates(s.rooms, updates)) }));
      const { syncState, roomsSettled } = store.getState();
      if (syncState === "syncing" && !roomsSettled) {
        timers.clearTimeout(quiet);
        quiet = timers.setTimeout(settle, 700);
      }
    }),
  ];

  // Opening a chat closes the space's info panel: the one panel on the right belongs to what is on screen.
  const select = (selectedRoomId: RoomId | null) =>
    set((s) =>
      s.selectedRoomId === selectedRoomId ? { spaceInfoOpen: false } : { selectedRoomId, roomInfoOpen: false, infoPage: null, spaceInfoOpen: false },
    );

  // A room that is read is read at once here: its counts and marks go in the list now, not when the server has the read receipt and
  // the room list comes back with them (which takes a sync). The list's next update is the server's, and it agrees.
  const clearUnread = (roomId: RoomId) =>
    set((s) => {
      const i = s.rooms.findIndex((r) => r.id === roomId);
      const room = s.rooms[i];
      if (!room) return {};
      readRooms.set(roomId, room.lastMessage?.id);
      if (room.unreadCount === 0 && room.highlightCount === 0 && !room.markedUnread) return {};
      const rooms = s.rooms.slice();
      rooms[i] = { ...room, unreadCount: 0, highlightCount: 0, markedUnread: false };
      return { rooms };
    });
  const handles = new Map<RoomId, ReturnType<MatrixEngine["openTimeline"]>>(); // the timeline each open room uses
  // A sticker goes through the room's timeline, as a message does, so it is shown at once and marked as being sent. A room that is not
  // open gets one for the send.
  const withTimeline = async <T>(roomId: RoomId, run: (tl: ReturnType<MatrixEngine["openTimeline"]>) => Promise<T>): Promise<T> => {
    const open = handles.get(roomId);
    if (open) return run(open);
    const tl = engine.openTimeline(roomId);
    try {
      return await run(tl);
    } finally {
      tl.close();
    }
  };
  const packOf = () => {
    const stickers = engine.stickers;
    if (!stickers) throw new EngineError("unsupported", "No sticker pack here");
    return stickers;
  };

  const signedOut = (authError: string | null = null, authErrorCode: EngineErrorCode | null = null) => {
    unsettle();
    set({
      auth: "signedOut",
      authError,
      authErrorCode,
      userId: null,
      homeserver: null,
      rooms: [],
      timelines: {},
      selectedRoomId: null,
      sidebarPage: "chats",
      roomInfoOpen: false,
      infoPage: null,
      oauthWaiting: false,
    });
  };

  const rememberHomeserver = (homeserver: string) => {
    // Offered again the next time the sign-in screen is shown (after signing out, or on another account).
    const typed = homeserver.trim();
    if (store.getState().prefs.lastHomeserver !== typed) {
      set((s) => ({ prefs: { ...s.prefs, lastHomeserver: typed } }));
      void services.preferences?.save(store.getState().prefs).catch(() => {});
    }
  };

  /** Signing in and registering end the same way: keep the session, remember the server, start syncing. */
  const signIn = async (homeserver: string, start: () => Promise<Session>) => {
    set({ auth: "signingIn", authError: null, authErrorCode: null });
    try {
      const session = await start();
      await services.sessionStore.save(session);
      set({ auth: "signedIn", userId: session.userId, homeserver: session.homeserver });
      rememberHomeserver(homeserver);
      await engine.sync.start();
      void syncPush();
    } catch (e) {
      signedOut(messageOf(e), e instanceof EngineError ? e.code : null);
    }
  };

  /** One OAuth sign-in at a time: cancelling tells the platform to stop waiting for the browser. */
  type OAuthRun = { signal: OAuthSignal; abort(): void; aborted(): boolean };
  const oauthSignal = (): OAuthRun => {
    let aborted = false;
    const listeners = new Set<() => void>();
    return {
      signal: {
        get aborted() {
          return aborted;
        },
        addEventListener: (_type: "abort", listener: () => void) => {
          listeners.add(listener);
        },
        removeEventListener: (_type: "abort", listener: () => void) => {
          listeners.delete(listener);
        },
      },
      abort() {
        if (aborted) return;
        aborted = true;
        for (const l of [...listeners]) l();
        listeners.clear();
      },
      aborted: () => aborted,
    };
  };
  let oauthRun: OAuthRun | null = null;
  let oauthCheck = 0;

  /** Asks the engine whether the server has an OAuth authorization server; only the latest check counts (the address is being typed). */
  const checkOAuth = async (homeserver: string) => {
    const seq = ++oauthCheck;
    const typed = homeserver.trim();
    if (!services.oauth || !typed) {
      set({ oauthAvailable: false });
      return;
    }
    const ok = await engine.auth.oauthAvailable(typed).catch(() => false);
    if (seq === oauthCheck) set({ oauthAvailable: ok });
  };

  const oauthLogin = async (homeserver: string, create = false) => {
    const oauth = services.oauth;
    if (!oauth) return;
    oauthRun?.abort();
    const run = oauthSignal();
    oauthRun = run;
    set({ auth: "signingIn", authError: null, authErrorCode: null, oauthWaiting: true });
    try {
      const callback = await oauth.authorize(() => engine.auth.oauthStart(homeserver.trim(), oauth.redirectUri, create), run.signal);
      if (run.aborted()) return;
      const session = await engine.auth.oauthComplete(callback);
      await services.sessionStore.save(session);
      set({ auth: "signedIn", userId: session.userId, homeserver: session.homeserver, oauthWaiting: false });
      rememberHomeserver(homeserver);
      await engine.sync.start();
      void syncPush();
    } catch (e) {
      await engine.auth.oauthAbort().catch(() => {});
      if (run.aborted()) {
        // The person cancelled: back to the sign-in screen without a word of error.
        set({ auth: "signedOut", authError: null, authErrorCode: null, oauthWaiting: false });
      } else {
        signedOut(messageOf(e), e instanceof EngineError ? e.code : null);
        set({ oauthWaiting: false });
      }
    } finally {
      if (oauthRun === run) oauthRun = null;
    }
  };

  let zoomTimer: unknown;

  // Push: the pusher this account has on its homeserver is the one for the device's current token, while signed in and the preference is on.
  let pushKey: string | undefined;
  let pushRun: Promise<void> = Promise.resolve();
  const syncPush = () =>
    (pushRun = pushRun.then(async () => {
      const push = services.push;
      if (!push) return;
      try {
        const { auth, prefs } = store.getState();
        if (auth === "signedIn" && prefs.pushEnabled) {
          const key = await push.token();
          if (pushKey && pushKey !== key) await engine.notifications.unregisterPush({ appId: push.appId, pushKey }).catch(() => {});
          const lang = store.getState().prefs.locale ?? "en";
          // With the message's text not to be shown, the push carries only the words of the phone's language, not the event.
          const plain = prefs.notificationPreview ? undefined : push.plainText?.(lang);
          await engine.notifications.registerPush({
            appId: push.appId,
            pushKey: key,
            gatewayUrl: push.gatewayUrl,
            appName: "OhMatrix",
            deviceName: push.deviceName,
            lang,
            ...(plain && { plain }),
          });
          pushKey = key;
        } else if (pushKey) {
          await engine.notifications.unregisterPush({ appId: push.appId, pushKey });
          pushKey = undefined;
        }
      } catch (e) {
        // No token (no Google services on the phone, no network) or the server said no: the app works without push, and the next
        // change (sign-in, the toggle, a new token) tries again. The reason goes to the log (never the token itself).
        const log = (globalThis as unknown as { console?: { warn(...a: unknown[]): void } }).console;
        log?.warn("push: not registered:", e instanceof Error ? e.message : String(e));
      }
    }));
  const offToken = services.push?.onToken(() => void syncPush());

  // The bundled stickers this account has uploaded, by name: sent again, they are not uploaded again.
  const uploadedStickers = new Map<string, Promise<{ url: MxcUri; mimeType: string }>>();
  const controller: AppController = {
    store,
    async bootstrap() {
      try {
        const saved = await services.preferences?.load().catch(() => ({}));
        set((s) => ({ prefs: { ...s.prefs, ...saved } }));
        const session = await services.sessionStore.load();
        if (!session) return signedOut();
        // What was seen last time stands in until the server answers (which with no network is not at all): shown at once, and replaced by
        // the real profile when it comes.
        void services.profileCache
          ?.load(session.userId)
          .then((cached) => {
            if (cached && !store.getState().profile) set({ profile: cached });
          })
          .catch(() => {});
        await engine.auth.restore(session);
        set({ auth: "signedIn", userId: session.userId, homeserver: session.homeserver });
        // The saved session is trusted until the server says otherwise: with no network the chats show from the cache,
        // and the sync state says offline. Only an answer from the server (a dead token) sends the user to sign in.
        await engine.sync.start().catch((e) => {
          if (e instanceof EngineError && (e.code === "unauthorized" || e.code === "keys_lost")) throw e;
        });
        void syncPush();
      } catch (e) {
        const forced = e instanceof EngineError && (e.code === "unauthorized" || e.code === "keys_lost");
        if (forced) await services.sessionStore.clear();
        signedOut(e instanceof EngineError && e.code === "unauthorized" ? null : messageOf(e));
      }
    },
    login: (homeserver, username, password) => signIn(homeserver, () => engine.auth.loginWithPassword(homeserver, username, password)),
    register: (homeserver, username, password, token) => signIn(homeserver, () => engine.auth.register(homeserver, username, password, token)),
    checkOAuth,
    oauthLogin,
    cancelOAuth: () => oauthRun?.abort(),
    async logout() {
      try {
        // The pusher goes first, while the session still works; a failure must not keep the user from signing out.
        const push = services.push;
        if (push && pushKey) await engine.notifications.unregisterPush({ appId: push.appId, pushKey }).catch(() => {});
        pushKey = undefined;
        await engine.auth.logout();
      } finally {
        await services.sessionStore.clear();
        signedOut();
      }
    },
    tryZoom(to) {
      const from = store.getState().prefs.uiScale;
      timers.clearTimeout(zoomTimer);
      if (to === from) return set({ zoomTrial: null });
      set({ zoomTrial: { from, to, until: Date.now() + ZOOM_TRIAL_MS } });
      zoomTimer = timers.setTimeout(() => set({ zoomTrial: null }), ZOOM_TRIAL_MS);
    },
    keepZoom() {
      const trial = store.getState().zoomTrial;
      if (!trial) return;
      timers.clearTimeout(zoomTimer);
      set({ zoomTrial: null });
      controller.setPreferences({ uiScale: trial.to });
    },
    revertZoom() {
      timers.clearTimeout(zoomTimer);
      set({ zoomTrial: null });
    },
    setPreferences(patch) {
      const before = store.getState().prefs;
      set((s) => ({ prefs: { ...s.prefs, ...patch } }));
      const after = store.getState().prefs;
      // The pusher carries what a push shows (the text, or the plain words): a change of either, or of the language, is sent to the server.
      if (after.pushEnabled !== before.pushEnabled || after.notificationPreview !== before.notificationPreview || after.locale !== before.locale)
        void syncPush();
      void services.preferences?.save(store.getState().prefs).catch(() => {});
    },
    setDisplayName: (name) => engine.profile.setDisplayName(name.trim()),
    setStatus: (status) => engine.profile.setStatus(status),
    listDevices: () => engine.devices.list(),
    removeDevices: (ids, password) => engine.devices.remove(ids, password),
    setAvatar: (file) => engine.profile.setAvatar(file),
    openSidebarPage: (sidebarPage) => set({ sidebarPage }),
    openSpace: (spaceId) => set({ spaceId, spaceInfoOpen: false }),
    openSpaceInfo: (open) => set((s) => ({ spaceInfoOpen: open && s.spaceId !== null, ...(open ? { roomInfoOpen: false, infoPage: null } : {}) })),
    back() {
      const s = store.getState();
      if (s.spaceInfoOpen) set({ spaceInfoOpen: false });
      else if (s.infoPage === "member") leaveMember();
      else if (s.infoPage) set({ infoPage: null });
      else if (s.roomInfoOpen) set({ roomInfoOpen: false });
      else if (s.selectedRoomId !== null) select(null);
      else if (s.sidebarPage !== "chats") set({ sidebarPage: sidebarParent(s.sidebarPage) });
      else if (s.spaceId !== null) set({ spaceId: null, spaceInfoOpen: false });
      else return false;
      return true;
    },
    sidebarBack: () => set((s) => ({ sidebarPage: sidebarParent(s.sidebarPage) })),
    openRoomInfo: (roomInfoOpen) =>
      set((s) => ({
        roomInfoOpen: roomInfoOpen && s.selectedRoomId !== null,
        ...(roomInfoOpen ? { spaceInfoOpen: false } : { infoPage: null }),
      })),
    openMember: (member) => set((s) => (s.selectedRoomId === null ? {} : { member, roomInfoOpen: true, spaceInfoOpen: false, infoPage: "member" })),
    closeMember: () => leaveMember(),
    openInfoPage: (infoPage) => set((s) => ({ infoPage: s.roomInfoOpen ? infoPage : null })),
    selectRoom: select,
    async acceptInvite(roomId) {
      await engine.rooms.acceptInvite(roomId);
      select(roomId);
    },
    setPinned: (roomId, pinned) => engine.rooms.setPinned(roomId, pinned),
    setMarkedUnread: (roomId, unread) => {
      readRooms.delete(roomId);
      return engine.rooms.setMarkedUnread(roomId, unread);
    },
    markRoomRead: (roomId) => {
      clearUnread(roomId);
      return engine.rooms.markRead(roomId);
    },
    searchMessages: (opts) => engine.search.messages(opts),
    openMessage(roomId, eventId) {
      select(roomId);
      set({ focusEvent: { roomId, eventId } });
    },
    fetchMessages: (roomId, eventIds) => engine.messages.fetch(roomId, eventIds),
    clearFocusEvent: () => set({ focusEvent: null }),
    roomAdmin: engine.roomAdmin,
    paginateRoom: async (roomId) => {
      await handles.get(roomId)?.paginateBackwards();
    },
    subscribeNotifications: (cb) => engine.notifications.subscribe(cb),
    setRoomMuted: (roomId, muted) => engine.rooms.setMuted(roomId, muted),
    searchUsers: (term) => engine.users.search(term),
    blockUser: (userId) => engine.users.block(userId),
    subscribeRoomDetails: (roomId, cb) => engine.rooms.subscribeDetails(roomId, cb),
    subscribePins: (roomId, cb) => engine.rooms.subscribePins(roomId, cb),
    get callsSupported() {
      return !!engine.calls?.supported;
    },
    get callFeatures() {
      const f = engine.calls?.features;
      return { screenShare: !!f?.screenShare, devices: !!f?.devices, speaker: !!f?.speaker };
    },
    subscribeCall: (cb) => engine.calls?.subscribe(cb) ?? (cb(null), () => {}),
    placeCall: (roomId, video) => (engine.calls ? engine.calls.place(roomId, video) : Promise.reject(new EngineError("unsupported", "No calls here"))),
    answerCall: (video) => engine.calls?.answer(video) ?? Promise.resolve(),
    hangupCall: () => engine.calls?.hangup() ?? Promise.resolve(),
    setCallMuted: (muted) => engine.calls?.setMuted(muted) ?? Promise.resolve(),
    setCallCameraOff: (off) => engine.calls?.setCameraOff(off) ?? Promise.resolve(),
    setCallSharing: (on) => engine.calls?.setSharing(on) ?? Promise.resolve(),
    setCallSpeaker: (on) => engine.calls?.setSpeaker?.(on) ?? Promise.resolve(),
    callDevices: () => engine.calls?.devices?.() ?? Promise.resolve({ microphones: [], cameras: [] }),
    useCallDevice: (kind, id) => engine.calls?.useDevice(kind, id) ?? Promise.resolve(),
    dismissCall: () => engine.calls?.dismiss(),
    subscribeStickers: (cb) => engine.stickers?.subscribe(cb) ?? (cb([]), () => {}),
    addSticker: (file, groupId) =>
      engine.stickers ? engine.stickers.add(file, groupId) : Promise.reject(new EngineError("unsupported", "No sticker pack here")),
    addStickerFrom: (x, groupId) =>
      engine.stickers ? engine.stickers.addExisting(x, groupId) : Promise.reject(new EngineError("unsupported", "No sticker pack here")),
    subscribeStickerGroups: (cb) => engine.stickers?.subscribeGroups(cb) ?? (cb([]), () => {}),
    setStickerGroups: (groups) =>
      engine.stickers ? engine.stickers.setGroups(groups) : Promise.reject(new EngineError("unsupported", "No sticker pack here")),
    uploadStickerGroupIcon: (file) =>
      engine.stickers ? engine.stickers.uploadGroupIcon(file) : Promise.reject(new EngineError("unsupported", "No sticker pack here")),
    removeStickers: (codes) => (engine.stickers ? engine.stickers.remove(codes) : Promise.reject(new EngineError("unsupported", "No sticker pack here"))),
    sendSticker: (roomId, code) => withTimeline(roomId, async (tl) => tl.sendSticker(await packOf().find(code))),
    sendStickerFile: async (roomId, file) => {
      const stickers = packOf();
      let up = uploadedStickers.get(file.name);
      if (!up) {
        up = stickers.uploadGroupIcon(file);
        uploadedStickers.set(file.name, up);
        // A failure is not kept: the next ask uploads again.
        up.catch(() => uploadedStickers.delete(file.name));
      }
      const { url, mimeType } = await up;
      await withTimeline(roomId, (tl) =>
        tl.sendSticker({
          shortcode: file.name.replace(/\.[^.]+$/, ""),
          url,
          mimeType,
          size: file.size,
          ...(file.width !== undefined && { width: file.width }),
          ...(file.height !== undefined && { height: file.height }),
        }),
      );
    },
    async leaveRoom(roomId) {
      await engine.rooms.leave(roomId);
      set((s) => ({
        ...(s.selectedRoomId === roomId ? { selectedRoomId: null, roomInfoOpen: false, infoPage: null } : {}),
        // Leaving the space that is open closes it (and its info panel) rather than leaving a pane for a room that is gone.
        ...(s.spaceId === roomId ? { spaceId: null, spaceInfoOpen: false } : {}),
      }));
    },
    declineInvite: (roomId) => engine.rooms.declineInvite(roomId),
    async startDirectChat(userId) {
      select(await engine.rooms.createDirect(userId.trim()));
    },
    async createGroup(name, invite, inSpace) {
      const id = await engine.rooms.createGroup({ name: name.trim(), invite });
      // Created from inside a space: list it there too, and stay on the space's list instead of jumping to the chat.
      if (inSpace) await engine.spaces.addChild(inSpace, id);
      else select(id);
    },
    async createSpace(name, invite) {
      const id = await engine.rooms.createSpace({ name: name.trim(), ...(invite?.length ? { invite } : {}) });
      set({ spaceId: id });
    },
    subscribeSpace: (spaceId, cb) => engine.spaces.subscribe(spaceId, cb),
    spaceCandidates: (spaceId) => engine.spaces.candidates(spaceId),
    addSpaceChild: (spaceId, roomId) => engine.spaces.addChild(spaceId, roomId),
    removeSpaceChild: (spaceId, roomId) => engine.spaces.removeChild(spaceId, roomId),
    moveSpaceChild: (spaceId, roomId, to) => engine.spaces.moveChild(spaceId, roomId, to),
    async refresh() {
      if (store.getState().syncState === "syncing") return;
      await engine.sync.start().catch(() => {});
    },
    exploreRooms: (term, since, server) => engine.rooms.explore(term, since, server),
    async joinRoom(idOrAlias, via) {
      try {
        select(await engine.rooms.joinRoom(idOrAlias, via));
      } catch (e) {
        // Kept for good: why a join failed is hard to learn afterwards (the server's answer, or that it never answered).
        logWhole(
          "error",
          `join room failed: target=${idOrAlias} via=${JSON.stringify(via ?? [])} homeserver=${store.getState().homeserver ?? "?"}\n${describeError(e)}`,
        );
        throw e;
      }
    },
    canVerify: !!engine.verification,
    canStickers: !!engine.stickers,
    verifySession: () => needVerification().requestSession(),
    verifyUser: (userId) => needVerification().requestUser(userId),
    acceptVerification: () => needVerification().accept(),
    confirmVerification: () => needVerification().confirm(),
    mismatchVerification: () => needVerification().mismatch(),
    cancelVerification: () => needVerification().cancel(),
    dismissVerification: () => engine.verification?.dismiss(),
    setUpEncryption: async (password) => (await engine.security.setUp({ password })).recoveryKey,
    restoreWithRecoveryKey: (key) => engine.security.restoreWithRecoveryKey(key),
    canExportKeys: !!engine.security.exportKeys,
    exportEncryptionKeys: (passphrase) => {
      const exportKeys = engine.security.exportKeys;
      if (!exportKeys) return Promise.reject(new EngineError("unsupported", "this engine cannot export the keys"));
      return exportKeys.call(engine.security, passphrase);
    },
    forwardMessage: (fromRoomId, eventId, toRoomId) => engine.messages.forward({ fromRoomId, eventId, toRoomId }),
    async sendShared(roomId, content) {
      const tl = engine.openTimeline(roomId);
      try {
        if (content.text) await tl.sendText(content.text);
        for (const file of content.files) await tl.sendAttachment(file);
      } finally {
        tl.close();
      }
    },
    resolveMedia: (mxc, opts) => engine.media.resolve(mxc, opts),
    sharedMedia: (roomId, opts) => engine.media.sharedPage(roomId, opts),
    openRoom(roomId) {
      const tl = engine.openTimeline(roomId);
      handles.set(roomId, tl);
      const off = tl.subscribe((updates) => set((s) => ({ timelines: { ...s.timelines, [roomId]: applyUpdates(s.timelines[roomId] ?? [], updates) } })));
      clearUnread(roomId);
      void tl.markRead().catch(() => {});
      return {
        firstUnreadEventId: tl.firstUnreadEventId,
        sendText: (body, mentions) => tl.sendText(body, mentions),
        setTyping: (typing) => tl.setTyping(typing),
        onTyping: (cb) => tl.onTyping(cb),
        paginateBackwards: () => tl.paginateBackwards(),
        sendAttachment: (file) => tl.sendAttachment(file),
        cancelUpload: (id) => tl.cancelUpload(id),
        resend: (id) => tl.resend(id),
        discard: (id) => tl.discard(id),
        edit: (eventId, body) => tl.edit(eventId, body),
        redact: (eventId) => tl.redact(eventId),
        reply: (eventId, body, mentions) => tl.reply(eventId, body, mentions),
        react: (eventId, key) => tl.react(eventId, key),
        pin: (eventId, pinned) => tl.pin(eventId, pinned),
        markRead: () => tl.markRead(),
        close: () => {
          off();
          tl.close();
          if (handles.get(roomId) === tl) handles.delete(roomId);
        },
      };
    },
    dispose: () => {
      timers.clearTimeout(zoomTimer);
      offToken?.();
      offs.forEach((off) => off());
    },
  };
  return controller;
}

/** Unread badge total across chats: counts of notifying chats, a manual "unread" mark counts as one; muted chats and invites are skipped. */
export function totalUnread(rooms: readonly RoomSummary[]): number {
  let n = 0;
  for (const r of rooms) {
    if (r.invite || r.muted) continue;
    n += r.unreadCount > 0 ? r.unreadCount : r.markedUnread ? 1 : 0;
  }
  return n;
}

export * from "./accounts.js";
