import { expect, test } from "vitest";
import { applicationTypeOf, codeOfCallback, deviceIdOfScope, randomState } from "./oauth.js";

test("a callback URL's scheme decides whether the client is registered as a web or a native app", () => {
  expect(applicationTypeOf("https://app.example/oauth-callback.html")).toBe("web");
  expect(applicationTypeOf("http://127.0.0.1:8080/callback")).toBe("native");
  expect(applicationTypeOf("org.ohmatrix.app:/oauth/callback")).toBe("native");
});

test("the callback's code is taken only when its state is the one the sign-in started with", () => {
  expect(codeOfCallback("https://app.example/cb?code=abc&state=s1", "s1")).toBe("abc");
  expect(() => codeOfCallback("https://app.example/cb?code=abc&state=other", "s1")).toThrow(/does not belong/);
  expect(() => codeOfCallback("https://app.example/cb?state=s1", "s1")).toThrow(/no code/);
  expect(() => codeOfCallback("https://app.example/cb?error=access_denied&error_description=Nope&state=s1", "s1")).toThrow(/Nope/);
  expect(() => codeOfCallback("not a url", "s1")).toThrow(/not valid/);
});

test("the device id is read from the scope the server granted; a scope without one has none", () => {
  expect(deviceIdOfScope("urn:matrix:client:api:* urn:matrix:client:device:ABCDEF")).toBe("ABCDEF");
  expect(deviceIdOfScope("urn:matrix:client:api:*")).toBeUndefined();
  expect(deviceIdOfScope(undefined)).toBeUndefined();
});

test("random state values are 32 hex digits and differ", () => {
  const a = randomState();
  expect(a).toMatch(/^[0-9a-f]{32}$/);
  expect(a).not.toBe(randomState());
});
