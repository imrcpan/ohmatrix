import { createRoot } from "react-dom/client";
import { installLog, type AppServices, type AttachmentSource, type Preferences, type Profile } from "@ohmatrix/core";
import { JsSdkEngine } from "@ohmatrix/engine-js";
import { createAccountManager } from "@ohmatrix/state";
import { App } from "@ohmatrix/app";
import logoSvg from "../../../../logo/colorful/1.svg?raw";
import { createCryptoKeyProvider } from "./cryptoKeys.js";
import { createSecureBox } from "./secureBox.js";
import { createSecureAccountStore, createSecureSessionStore } from "./secureSession.js";
import { createWebNotifications } from "./notifications.js";
import { createWebCallSounds } from "./callSounds.js";
import { receiveFiles } from "./receiveFiles.js";
import { openRecorder } from "./recorder.js";
import { installRouter } from "./router.js";

/**
 * Starts the app in the page: the browser's own services, and any of them replaced by `overrides` (another platform that shows this same
 * page in its own window, with what the browser does not do there).
 */
export async function startWeb(overrides: Omit<Partial<AppServices>, "oauth"> & { oauth?: AppServices["oauth"] | null } = {}): Promise<void> {
  // The session (access token) is encrypted with a non-extractable WebCrypto key before it is stored.
  const secureBox = createSecureBox();
  const accounts = createSecureAccountStore(secureBox);
  const legacySessions = createSecureSessionStore(secureBox); // the one session saved before there were several accounts

  const PREFS_KEY = "ohmatrix.prefs.v1";
  const preferences = {
    load: async (): Promise<Partial<Preferences>> => {
      try {
        return JSON.parse(localStorage.getItem(PREFS_KEY) ?? "{}") as Partial<Preferences>;
      } catch {
        return {};
      }
    },
    save: async (p: Preferences) => localStorage.setItem(PREFS_KEY, JSON.stringify(p)),
  };

  // A cache of what can be made again (translations); a full or blocked storage just means no caching.
  const kv = {
    get: async (key: string): Promise<string | null> => {
      try {
        return localStorage.getItem(`ohmatrix.kv.v1.${key}`);
      } catch {
        return null;
      }
    },
    set: async (key: string, value: string): Promise<void> => {
      try {
        localStorage.setItem(`ohmatrix.kv.v1.${key}`, value);
      } catch {
        // full or blocked: the value is only not cached
      }
    },
  };

  // The name and picture of each account as last seen, kept in this browser (not secret: it is what is on the screen).
  const profileCache = {
    load: async (userId: string): Promise<Profile | null> => {
      try {
        const p = JSON.parse(localStorage.getItem(`ohmatrix.profile.v1.${userId}`) ?? "null") as Profile | null;
        return p && typeof p.displayName === "string" ? p : null;
      } catch {
        return null;
      }
    },
    save: async (userId: string, p: Profile) => {
      try {
        localStorage.setItem(`ohmatrix.profile.v1.${userId}`, JSON.stringify(p));
      } catch {
        /* private mode: the next start shows the skeleton until the server answers */
      }
    },
  };

  // The log the app shows in Settings > Advanced options starts here.
  installLog();

  // A page of this app hands the callback URL back to the window that opened it (see public/oauth-callback.html).
  const defaultOAuth: AppServices["oauth"] = {
    redirectUri: new URL("/oauth-callback.html", location.origin).href,
    authorize: (start, signal) =>
      new Promise<string>((resolve, reject) => {
        // Opened at once, while the click still counts: the browser then lets the window open. The address comes when the
        // client is registered with the server and the URL is built.
        const win = window.open("", "_blank", "popup,width=520,height=720");
        if (!win) {
          reject(new Error("The browser blocked the sign-in window."));
          return;
        }
        const redirect = new URL("/oauth-callback.html", location.origin).href;
        let done = false;
        const poll: { id?: ReturnType<typeof setInterval> } = {};
        const finish = (url?: string, error?: Error) => {
          if (done) return;
          done = true;
          window.removeEventListener("message", onMessage);
          signal.removeEventListener("abort", onAbort);
          if (poll.id !== undefined) clearInterval(poll.id);
          if (!win.closed) win.close();
          if (url) resolve(url);
          else reject(error ?? new Error("OAuth cancelled"));
        };
        const onMessage = (e: MessageEvent) => {
          if (e.origin !== location.origin) return;
          const data = e.data as { source?: unknown; url?: unknown } | null;
          if (data?.source === "ohmatrix-oauth" && typeof data.url === "string" && data.url.startsWith(redirect)) finish(data.url);
        };
        const onAbort = () => finish(undefined, new Error("OAuth cancelled"));
        poll.id = setInterval(() => {
          if (win.closed) finish(undefined, new Error("OAuth cancelled"));
        }, 400);
        window.addEventListener("message", onMessage);
        signal.addEventListener("abort", onAbort);
        if (signal.aborted) {
          onAbort();
          return;
        }
        void start().then(
          (url) => {
            if (!done) win.location.href = url;
          },
          (e) => finish(undefined, e instanceof Error ? e : new Error(String(e))),
        );
      }),
  };

  // A shell that has no browser window of its own for the callback passes oauth: null and gets no browser sign-in.
  const { oauth: oauthOverride, ...overridesRest } = overrides;
  const services: AppServices = {
    // The sign-in screen draws the page's own icon, logo/colorful/1.svg (the same file as the favicon).
    appLogo: () => logoSvg,
    // Set by the build (scripts/build-web.sh --version a.b.c); a development server has none.
    ...(import.meta.env.VITE_APP_VERSION ? { appVersion: import.meta.env.VITE_APP_VERSION as string } : {}),
    preferences,
    kv,
    profileCache,
    notifications: createWebNotifications(),
    callSounds: createWebCallSounds(),
    recordMedia: openRecorder,
    // The input bar offers voice messages only; a video is sent as a file.
    recordKinds: ["audio"],
    openLink: (url) => void window.open(url, "_blank", "noopener,noreferrer"),
    ...(oauthOverride === null ? {} : { oauth: oauthOverride ?? defaultOAuth }),
    receiveFiles,
    copyText: (text) => navigator.clipboard.writeText(text),
    pickFiles: () =>
      new Promise<AttachmentSource[]>((resolve) => {
        const input = document.createElement("input");
        input.type = "file";
        input.multiple = true;
        input.onchange = () =>
          resolve([...(input.files ?? [])].map((f) => ({ name: f.name, mimeType: f.type || "application/octet-stream", size: f.size, data: f })));
        input.oncancel = () => resolve([]);
        input.click();
      }),
    saveFile: async ({ url, name }) => {
      // A name with no extension (an avatar has none): the file's own type says what to add.
      let filename = name;
      if (!/\.[A-Za-z0-9]{2,5}$/.test(name)) {
        const type = await fetch(url).then(
          async (r) => (await r.blob()).type,
          () => "",
        );
        const ext = ({ "image/png": "png", "image/jpeg": "jpg", "image/gif": "gif", "image/webp": "webp" } as Record<string, string>)[type];
        if (ext) filename = `${name}.${ext}`;
      }
      const a = document.createElement("a");
      a.href = url;
      a.download = filename;
      a.click();
    },
    ...overridesRest,
  };
  /** Prefilled on the sign-in screen. Override at build time with VITE_DEFAULT_HOMESERVER (e.g. a local test server). */
  const DEFAULT_HOMESERVER = "matrix.org";

  // One engine per account: the browser databases it uses are named after the account and device, so they never meet.
  const manager = createAccountManager({
    accounts,
    legacySessions,
    services,
    makeEngine: () =>
      new JsSdkEngine({
        storageKey: createCryptoKeyProvider(secureBox),
        // A refreshed OAuth token replaces the saved session of its account (upsert keeps the account in place).
        onSessionChanged: (session) => void accounts.upsert({ session }).catch(() => {}),
      }),
  });

  // Development only: lets tests and the console poke the running app (`controller` is always the one on screen).
  if (import.meta.env.DEV)
    (window as unknown as { __ohmatrix: unknown }).__ohmatrix = {
      manager,
      get controller() {
        return manager.current();
      },
    };
  if (import.meta.env.DEV)
    (window as unknown as { __ohmatrix_root: string }).__ohmatrix_root = new URL("../../../../", import.meta.url).pathname.replace(
      /\/$/,
      "",
    ); /* e.g. /@fs/home/.../repo in dev */

  await manager.start();
  installRouter(manager);

  createRoot(document.getElementById("root")!).render(
    <App
      manager={manager}
      services={services}
      onReload={() => location.reload()}
      defaultHomeserver={import.meta.env.VITE_DEFAULT_HOMESERVER ?? DEFAULT_HOMESERVER}
    />,
  );
}
