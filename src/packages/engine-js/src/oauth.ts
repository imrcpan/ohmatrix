import { EngineError } from "@ohmatrix/core";

/** What kind of client an OAuth registration is: a page of a web app (https redirect), or a native app (its own scheme or loopback). */
export function applicationTypeOf(redirectUri: string): "web" | "native" {
  try {
    const URL_ = new URL(redirectUri);
    if (URL_.protocol !== "https:") return "native"; // a custom scheme, or http on the loopback of a native app
    return "web";
  } catch {
    return /^https:/i.test(redirectUri) ? "web" : "native";
  }
}

/**
 * The code in the URL the authorization server sent the browser back to, when the callback belongs to the sign-in that
 * was started with `expectedState`. The error the server may have sent (`error`/`error_description`) becomes an EngineError.
 */
export function codeOfCallback(callbackUrl: string, expectedState: string): string {
  let url: URL;
  try {
    url = new URL(callbackUrl);
  } catch {
    throw new EngineError("unknown", "The sign-in callback address is not valid.");
  }
  const error = url.searchParams.get("error");
  if (error) throw new EngineError("forbidden", url.searchParams.get("error_description") || error);
  if (url.searchParams.get("state") !== expectedState) {
    throw new EngineError("unknown", "The sign-in callback does not belong to this sign-in.");
  }
  const code = url.searchParams.get("code");
  if (!code) throw new EngineError("unknown", "The sign-in callback has no code.");
  return code;
}

/** The device id the sign-in asked for, from the token's scope (`urn:matrix:client:device:<id>`). */
export function deviceIdOfScope(scope: string | undefined): string | undefined {
  return /(?:^|\s)urn:matrix:client:device:(\S+)/.exec(scope ?? "")?.[1];
}

/** A random value for the OAuth `state` parameter. */
export function randomState(): string {
  const bytes = new Uint8Array(16);
  globalThis.crypto.getRandomValues(bytes);
  return [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
}
