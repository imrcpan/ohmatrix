import { expect, test, vi } from "vitest";
import { EngineError, type Preferences, type Profile, type Session, type SessionStore } from "@ohmatrix/core";
import { MockEngine } from "@ohmatrix/engine-mock";
import { createAppController, totalUnread, ZOOM_TRIAL_MS } from "./index.js";

const memoryStore = (): SessionStore & { saved: Session | null } => {
  const s = {
    saved: null as Session | null,
    load: async () => s.saved,
    save: async (x: Session) => {
      s.saved = x;
    },
    clear: async () => {
      s.saved = null;
    },
  };
  return s;
};

test("bootstrap without session → signedOut; login → signedIn and persists session", async () => {
  const store = memoryStore();
  const app = createAppController(new MockEngine(), { sessionStore: store });
  await app.bootstrap();
  expect(app.store.getState().auth).toBe("signedOut");
  await app.login("http://localhost:8008", "test", "123456");
  expect(app.store.getState().auth).toBe("signedIn");
  expect(store.saved?.userId).toBe("@test:localhost:8008");
  await app.logout();
  expect(app.store.getState().auth).toBe("signedOut");
  expect(store.saved).toBeNull();
});

test("the server signed in to is remembered, by signing in or by registering, and only saved when it changes", async () => {
  let saved: Preferences | null = null;
  let saves = 0;
  const app = createAppController(new MockEngine(), {
    sessionStore: memoryStore(),
    preferences: {
      load: async () => ({}),
      save: async (p) => {
        saved = p;
        saves++;
      },
    },
  });
  await app.bootstrap();
  expect(app.store.getState().prefs.lastHomeserver).toBeNull();
  await app.login(" chat.example.org ", "test", "123456");
  expect(app.store.getState().prefs.lastHomeserver).toBe("chat.example.org");
  await app.logout();
  expect(app.store.getState().prefs.lastHomeserver).toBe("chat.example.org"); // it outlives the session
  await app.register("chat.example.org", "newbie", "123456");
  expect(app.store.getState().auth).toBe("signedIn");
  expect(app.store.getState().userId).toBe("@newbie:chat.example.org");
  expect(saves).toBe(1);
  expect(saved!.lastHomeserver).toBe("chat.example.org");
  await app.logout();
  await app.register("other.example.org", "newbie", "123456");
  expect(saved!.lastHomeserver).toBe("other.example.org");
});

test("a failed registration leaves the user signed out with the server's reason, and the server is not remembered", async () => {
  const engine = new MockEngine();
  engine.auth.register = async () => {
    throw new EngineError("forbidden", "Registration has been disabled");
  };
  const app = createAppController(engine, { sessionStore: memoryStore() });
  await app.bootstrap();
  await app.register("closed.example.org", "x", "123456");
  const s = app.store.getState();
  expect(s.auth).toBe("signedOut");
  expect(s.authErrorCode).toBe("forbidden");
  expect(s.prefs.lastHomeserver).toBeNull();
});

test("push: the device's pusher is registered after sign-in, follows a new token and the preference, and goes when signing out", async () => {
  const engine = new MockEngine();
  const calls: string[] = [];
  engine.notifications.registerPush = async (p) => void calls.push(`add ${p.pushKey} ${p.appId} ${p.gatewayUrl}`);
  engine.notifications.unregisterPush = async (p) => void calls.push(`remove ${p.pushKey}`);
  let token = "t1";
  let renew: (t: string) => void = () => {};
  const timer = globalThis as unknown as { setTimeout(fn: () => void, ms: number): unknown };
  const flush = () => new Promise<void>((r) => void timer.setTimeout(r, 0));
  const app = createAppController(engine, {
    sessionStore: memoryStore(),
    push: {
      appId: "org.ohmatrix.app",
      gatewayUrl: "https://push.example/notify",
      deviceName: "Phone",
      token: async () => token,
      onToken: (cb) => {
        renew = cb;
        return () => {};
      },
    },
  });
  await app.bootstrap();
  await flush();
  expect(calls).toEqual([]); // signed out: nothing to register
  await app.login("http://localhost:8008", "test", "123456");
  await flush();
  expect(calls).toEqual(["add t1 org.ohmatrix.app https://push.example/notify"]);

  token = "t2"; // the push service changed the token: the old pusher is replaced
  renew("t2");
  await flush();
  expect(calls.slice(1)).toEqual(["remove t1", "add t2 org.ohmatrix.app https://push.example/notify"]);

  app.setPreferences({ pushEnabled: false });
  await flush();
  expect(calls.at(-1)).toBe("remove t2");
  app.setPreferences({ pushEnabled: true });
  await flush();
  expect(calls.at(-1)).toBe("add t2 org.ohmatrix.app https://push.example/notify");

  await app.logout();
  expect(calls.at(-1)).toBe("remove t2");
});

test("push: no token (no Google services) or a refusing server never breaks signing in", async () => {
  const engine = new MockEngine(); // its registerPush says "unsupported"
  const app = createAppController(engine, {
    sessionStore: memoryStore(),
    push: {
      appId: "a",
      gatewayUrl: "g",
      deviceName: "d",
      token: async () => {
        throw new Error("no token");
      },
      onToken: () => () => {},
    },
  });
  await app.bootstrap();
  await app.login("http://localhost:8008", "test", "123456");
  expect(app.store.getState().auth).toBe("signedIn");
  await app.logout();
  expect(app.store.getState().auth).toBe("signedOut");
});

test("sent message shows up in timeline and room list", async () => {
  const engine = new MockEngine();
  const app = createAppController(engine, { sessionStore: memoryStore() });
  await engine.sync.start();
  const room = app.openRoom("!dev:example.org");
  await room.sendText("hi");
  const s = app.store.getState();
  expect(s.timelines["!dev:example.org"]).toHaveLength(1);
  expect(s.rooms[0]?.id).toBe("!dev:example.org");
  room.close();
  app.dispose();
});

test("preferences load on bootstrap and persist on change", async () => {
  let saved: unknown = { theme: "sakura", locale: "zh-CN" };
  const app = createAppController(new MockEngine(), {
    sessionStore: memoryStore(),
    preferences: {
      load: async () => saved as never,
      save: async (p) => {
        saved = p;
      },
    },
  });
  await app.bootstrap();
  expect(app.store.getState().prefs).toEqual({
    theme: "sakura",
    locale: "zh-CN",
    sidebarWidth: null,
    uiScale: 1,
    notifications: false,
    notificationPreview: true,
    ownBubbleAccent: true,
    pushEnabled: true,
    pullToRefresh: false,
    lastHomeserver: null,
    exploreServers: [],
    font: null,
    stickerGroup: null,
  });
  app.setPreferences({ sidebarWidth: 400 });
  await Promise.resolve();
  await Promise.resolve();
  expect(saved).toEqual({
    theme: "sakura",
    locale: "zh-CN",
    sidebarWidth: 400,
    uiScale: 1,
    notifications: false,
    notificationPreview: true,
    ownBubbleAccent: true,
    pushEnabled: true,
    pullToRefresh: false,
    lastHomeserver: null,
    exploreServers: [],
    font: null,
    stickerGroup: null,
  });
});

test("totalUnread counts notifying chats, manual marks once, and skips muted chats and invites", () => {
  const r = (o: Partial<import("@ohmatrix/core").RoomSummary>) => ({
    id: "!x",
    name: "x",
    isDirect: false,
    memberCount: 2,
    unreadCount: 0,
    highlightCount: 0,
    lastActivityTs: 0,
    ...o,
  });
  expect(totalUnread([])).toBe(0);
  expect(
    totalUnread([
      r({ unreadCount: 3 }),
      r({ unreadCount: 2, muted: true }),
      r({ markedUnread: true }),
      r({ unreadCount: 5, invite: { inviter: "a" } }),
      r({ unreadCount: 4, markedUnread: true }),
    ]),
  ).toBe(3 + 1 + 4);
});

test("back steps out of one layer at a time, topmost first, and says when there is nothing left", async () => {
  const app = createAppController(new MockEngine(), { sessionStore: memoryStore() });
  await app.bootstrap();
  await app.login("http://localhost:8008", "test", "123456");
  const st = () => app.store.getState();

  // Nothing is open: the app is at its first screen.
  expect(app.back()).toBe(false);

  // A chat with its info panel open: the panel closes first, then the chat.
  app.selectRoom("!general:example.org");
  app.openRoomInfo(true);
  expect(app.back()).toBe(true);
  expect(st()).toMatchObject({ roomInfoOpen: false, selectedRoomId: "!general:example.org" });
  expect(app.back()).toBe(true);
  expect(st().selectedRoomId).toBeNull();
  expect(app.back()).toBe(false);

  // Settings are reached through the profile and are left the same way, one page at a time.
  app.openSidebarPage("sessions");
  expect(app.back()).toBe(true);
  expect(st().sidebarPage).toBe("settings");
  expect(app.back()).toBe(true);
  expect(st().sidebarPage).toBe("profile");
  expect(app.back()).toBe(true);
  expect(st().sidebarPage).toBe("chats");
  expect(app.back()).toBe(false);

  // A space, with its info page over it, and a chat opened from inside it: chat, then info, then space.
  app.openSpace("!dev:example.org");
  app.openSpaceInfo(true);
  expect(st()).toMatchObject({ spaceId: "!dev:example.org", spaceInfoOpen: true });
  expect(app.back()).toBe(true);
  expect(st()).toMatchObject({ spaceInfoOpen: false, spaceId: "!dev:example.org" });
  app.selectRoom("!general:example.org");
  expect(app.back()).toBe(true);
  expect(st()).toMatchObject({ selectedRoomId: null, spaceId: "!dev:example.org" });
  expect(app.back()).toBe(true);
  expect(st().spaceId).toBeNull();
  expect(app.back()).toBe(false);
});

test("a person's page opens over the chat info from the chat, the members or the info itself, and leads back to where it came from", async () => {
  const app = createAppController(new MockEngine(), { sessionStore: memoryStore() });
  await app.bootstrap();
  await app.login("http://localhost:8008", "test", "123456");
  const st = () => app.store.getState();
  const bob = { userId: "@bob:example.org", name: "Bob" };

  // From a picture in the chat: the info opens with the page on top, and leaving goes back to the chat, not to the info.
  app.selectRoom("!general:example.org");
  app.openMember({ ...bob, from: "chat" });
  expect(st()).toMatchObject({ roomInfoOpen: true, infoPage: "member", member: { userId: bob.userId } });
  expect(app.back()).toBe(true);
  expect(st()).toMatchObject({ roomInfoOpen: false, infoPage: null, selectedRoomId: "!general:example.org" });

  // From the list of members: back to the list, then to the info, then the chat.
  app.openRoomInfo(true);
  app.openInfoPage("members");
  app.openMember({ ...bob, from: "members" });
  app.closeMember();
  expect(st().infoPage).toBe("members");
  app.openMember({ ...bob, from: "members" });
  expect(app.back()).toBe(true);
  expect(st().infoPage).toBe("members");
  expect(app.back()).toBe(true);
  expect(st()).toMatchObject({ infoPage: null, roomInfoOpen: true });

  // From the info itself: back to the info.
  app.openMember({ ...bob, from: null });
  app.closeMember();
  expect(st()).toMatchObject({ infoPage: null, roomInfoOpen: true });

  // With no chat open there is nothing to open it over.
  app.selectRoom(null);
  app.openMember({ ...bob, from: "chat" });
  expect(st().infoPage).toBeNull();
});

const savedSession: Session = { homeserver: "https://chat.example.org", userId: "@test:chat.example.org", deviceId: "D", accessToken: "t" };

test("with no network a saved session stays signed in and the sync state tells; the cache is shown", async () => {
  const engine = new MockEngine();
  engine.sync.start = async () => {
    throw new EngineError("network", "error sending request");
  };
  const store = memoryStore();
  store.saved = savedSession;
  const app = createAppController(engine, { sessionStore: store });
  await app.bootstrap();
  expect(app.store.getState().auth).toBe("signedIn");
  expect(store.saved).not.toBeNull();
});

test("only the server's own refusal sends a saved session back to sign-in, and clears it", async () => {
  const engine = new MockEngine();
  engine.sync.start = async () => {
    throw new EngineError("unauthorized", "Unknown token");
  };
  const store = memoryStore();
  store.saved = savedSession;
  const app = createAppController(engine, { sessionStore: store });
  await app.bootstrap();
  expect(app.store.getState().auth).toBe("signedOut");
  expect(store.saved).toBeNull();
});

test("a zoom being tried is not a preference: never saved, undone by itself, and kept only when kept", async () => {
  vi.useFakeTimers();
  try {
    const saves: Preferences[] = [];
    const app = createAppController(new MockEngine(), {
      sessionStore: memoryStore(),
      preferences: { load: async () => ({}), save: async (p) => void saves.push(p) },
    });
    await app.bootstrap();
    app.tryZoom(2);
    expect(app.store.getState().zoomTrial).toMatchObject({ from: 1, to: 2 });
    expect(app.store.getState().prefs.uiScale).toBe(1); // what is kept is untouched
    // Anything else saved meanwhile (the server remembered at sign-in, a language) does not carry the trial with it.
    app.setPreferences({ locale: "zh-CN" });
    await vi.advanceTimersByTimeAsync(0);
    expect(saves.map((p) => p.uiScale)).toEqual([1]);
    // Not kept: it goes back by itself when the time is up, and nothing was written.
    await vi.advanceTimersByTimeAsync(ZOOM_TRIAL_MS + 10);
    expect(app.store.getState().zoomTrial).toBeNull();
    expect(saves).toHaveLength(1);
    // Kept: saved, and the timer no longer ends anything.
    app.tryZoom(1.5);
    app.keepZoom();
    await vi.advanceTimersByTimeAsync(0);
    expect(app.store.getState().zoomTrial).toBeNull();
    expect(app.store.getState().prefs.uiScale).toBe(1.5);
    expect(saves.at(-1)?.uiScale).toBe(1.5);
    // Choosing the size that is kept ends a trial; going back does too.
    app.tryZoom(2);
    app.tryZoom(1.5);
    expect(app.store.getState().zoomTrial).toBeNull();
    app.tryZoom(2);
    app.revertZoom();
    expect(app.store.getState().zoomTrial).toBeNull();
    expect(app.store.getState().prefs.uiScale).toBe(1.5);
  } finally {
    vi.useRealTimers();
  }
});

test("the profile kept from last time is shown at once, and what the engine gives is kept for the next", async () => {
  const kept = new Map<string, Profile>([["@test:localhost:8008", { userId: "@test:localhost:8008", displayName: "Kept Name", avatar: "mxc://a/b" }]]);
  const sessions = memoryStore();
  sessions.saved = { userId: "@test:localhost:8008", homeserver: "http://localhost:8008", accessToken: "t", deviceId: "d" } as Session;
  // An engine whose profile has not come yet (the server has not answered): it gives it when the test says so.
  const engine = new MockEngine();
  let give: (p: Profile | null) => void = () => {};
  (engine as unknown as { profile: unknown }).profile = {
    ...engine.profile,
    subscribe: (cb: (p: Profile | null) => void) => {
      give = cb;
      return () => {};
    },
  };
  const app = createAppController(engine, {
    sessionStore: sessions,
    profileCache: {
      load: async (id) => kept.get(id) ?? null,
      save: async (id, p) => void kept.set(id, p),
    },
  });
  await app.bootstrap();
  await vi.waitFor(() => expect(app.store.getState().profile?.displayName).toBe("Kept Name"));
  // The engine's own replaces it and is kept; one with no name yet changes nothing that is kept.
  give({ userId: "@test:localhost:8008", displayName: "Real Name" });
  expect(app.store.getState().profile?.displayName).toBe("Real Name");
  await vi.waitFor(() => expect(kept.get("@test:localhost:8008")?.displayName).toBe("Real Name"));
  give({ userId: "@test:localhost:8008", displayName: "" });
  expect(kept.get("@test:localhost:8008")?.displayName).toBe("Real Name");
  app.dispose();
});

test("a room that is read is read in the list at once, and stays read until a new message or the server's own count", async () => {
  const engine = new MockEngine();
  let push: ((u: unknown[]) => void) | undefined;
  const subscribe = engine.rooms.subscribe;
  engine.rooms.subscribe = (cb) => {
    push = cb as (u: unknown[]) => void;
    return subscribe(cb);
  };
  // The server answers the read later: the mock's answer at once would be the server's count, which is not what this checks.
  const openTimeline = engine.openTimeline.bind(engine);
  engine.openTimeline = (roomId) => ({ ...openTimeline(roomId), markRead: async () => {} });
  const app = createAppController(engine, { sessionStore: memoryStore() });
  await engine.sync.start();
  const id = "!dev:example.org";
  const room = (last: string, unread: number) =>
    ({
      id,
      name: "Dev",
      unreadCount: unread,
      highlightCount: 0,
      lastActivityTs: 1,
      lastMessage: { id: last },
    }) as unknown as import("@ohmatrix/core").RoomSummary;
  push!([{ op: "reset", items: [room("$1", 2)] }]);
  expect(app.store.getState().rooms[0]?.unreadCount).toBe(2);
  // Read here: the list shows it read now, before anything has gone to the server.
  const open = app.openRoom(id);
  expect(app.store.getState().rooms[0]?.unreadCount).toBe(0);
  // The room list from the server, before it has the receipt: still read.
  push!([{ op: "set", index: 0, item: room("$1", 2) }]);
  expect(app.store.getState().rooms[0]?.unreadCount).toBe(0);
  // A new message: unread again, as the server says.
  push!([{ op: "set", index: 0, item: room("$2", 1) }]);
  expect(app.store.getState().rooms[0]?.unreadCount).toBe(1);
  open.close();
  app.dispose();
});

test("push: with the message text hidden, the pusher carries the plain words of the language; showing the text again takes them away", async () => {
  const engine = new MockEngine();
  const seen: Array<{ lang: string; plain?: { title: string; body: string } }> = [];
  engine.notifications.registerPush = async (p) => void seen.push({ lang: p.lang, ...(p.plain && { plain: p.plain }) });
  engine.notifications.unregisterPush = async () => {};
  const timer = globalThis as unknown as { setTimeout(fn: () => void, ms: number): unknown };
  const flush = () => new Promise<void>((r) => void timer.setTimeout(r, 0));
  const app = createAppController(engine, {
    sessionStore: memoryStore(),
    push: {
      appId: "org.ohmatrix.app",
      gatewayUrl: "https://push.example/notify",
      deviceName: "Phone",
      token: async () => "t1",
      onToken: () => () => {},
      plainText: (lang) => ({ title: "OhMatrix", body: `words in ${lang}` }),
    },
  });
  await app.bootstrap();
  await app.login("http://localhost:8008", "test", "123456");
  await flush();
  expect(seen.at(-1)).toEqual({ lang: "en" }); // the text is shown: nothing plain is sent

  app.setPreferences({ notificationPreview: false });
  await flush();
  expect(seen.at(-1)).toEqual({ lang: "en", plain: { title: "OhMatrix", body: "words in en" } });

  app.setPreferences({ notificationPreview: true });
  await flush();
  expect(seen.at(-1)).toEqual({ lang: "en" });
  app.dispose();
});

test("browser sign-in: the server offers it only where the platform has a browser, and the callback's session is saved like a password login", async () => {
  const engine = new MockEngine();
  let started: [string, string, boolean | undefined] | null = null;
  const session: Session = { homeserver: "https://m.example", userId: "@me:m.example", deviceId: "DEV", accessToken: "tok" };
  engine.auth.oauthAvailable = async (h) => h === "m.example";
  engine.auth.oauthStart = async (h, redirect, create) => {
    started = [h, redirect, create];
    return "https://auth.example/authorize";
  };
  engine.auth.oauthComplete = async (url) => {
    expect(url).toBe("https://app.example/oauth-callback.html?code=c&state=s");
    return session;
  };
  const store = memoryStore();
  const opened: string[] = [];
  const oauth = {
    redirectUri: "https://app.example/oauth-callback.html",
    authorize: async (start: () => Promise<string>) => {
      opened.push(await start());
      return "https://app.example/oauth-callback.html?code=c&state=s";
    },
  };
  const app = createAppController(engine, { sessionStore: store, oauth });
  await app.bootstrap();
  await app.checkOAuth("m.example");
  expect(app.store.getState().oauthAvailable).toBe(true);
  await app.checkOAuth("other.example");
  expect(app.store.getState().oauthAvailable).toBe(false);
  await app.oauthLogin("m.example");
  expect(app.store.getState()).toMatchObject({ auth: "signedIn", userId: "@me:m.example", homeserver: "https://m.example", oauthWaiting: false });
  expect(started).toEqual(["m.example", "https://app.example/oauth-callback.html", false]);
  expect(opened).toEqual(["https://auth.example/authorize"]);
  expect(store.saved).toEqual(session);
  expect(app.store.getState().prefs.lastHomeserver).toBe("m.example");

  // Without the platform's browser there is nothing to offer.
  const plain = createAppController(new MockEngine(), { sessionStore: memoryStore() });
  await plain.bootstrap();
  await plain.checkOAuth("m.example");
  expect(plain.store.getState().oauthAvailable).toBe(false);
});

test("browser sign-in can cancel silently, and a failed sign-in says why and tells the engine to give it up", async () => {
  const engine = new MockEngine();
  let aborts = 0;
  engine.auth.oauthStart = async () => "https://auth.example/authorize";
  engine.auth.oauthAbort = async () => void aborts++;
  const app = createAppController(engine, {
    sessionStore: memoryStore(),
    oauth: {
      redirectUri: "org.ohmatrix.app:/oauth/callback",
      authorize: (start, signal) =>
        new Promise<string>((resolve, reject) => {
          void start();
          signal.addEventListener("abort", () => reject(new Error("cancelled")));
        }),
    },
  });
  await app.bootstrap();
  const pending = app.oauthLogin("m.example", true);
  expect(app.store.getState()).toMatchObject({ auth: "signingIn", oauthWaiting: true });
  app.cancelOAuth();
  await pending;
  expect(app.store.getState()).toMatchObject({ auth: "signedOut", authError: null, authErrorCode: null, oauthWaiting: false });
  expect(aborts).toBe(1);

  engine.auth.oauthComplete = async () => {
    throw new EngineError("forbidden", "Account creation is disabled");
  };
  const failed = createAppController(engine, {
    sessionStore: memoryStore(),
    oauth: { redirectUri: "x:/cb", authorize: async () => "x:/cb?code=1&state=2" },
  });
  await failed.bootstrap();
  await failed.oauthLogin("m.example");
  expect(failed.store.getState()).toMatchObject({
    auth: "signedOut",
    authError: "Account creation is disabled",
    authErrorCode: "forbidden",
    oauthWaiting: false,
  });
});
