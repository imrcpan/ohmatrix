import type { TranslationProvider } from "@ohmatrix/core";

/**
 * The system prompt for LLM-based translation: tells the model to output only
 * the translated text and to leave Matrix-specific markup alone.
 */
/** What the model answers when the message needs no translation. */
const SAME = "[[SAME]]";

const llmSystem = (target: string) =>
  `Translate the following message to ${target}. ` +
  `If the message is already written in that language, output exactly ${SAME} and nothing else. ` +
  `Otherwise output only the translated text, with no introduction, explanation, or quotation marks around it. ` +
  `Preserve markdown formatting (bold, italic, code spans, code blocks), URLs, ` +
  `and Matrix user mentions such as @alice:matrix.org exactly as they appear in the input.`;

/** A base address as people type it: `token.xdm.one`, `https://host/`, `https://host/v1` all become `https://host`. */
export function normalizeBase(raw: string | null | undefined, fallback: string): string {
  let b = (raw ?? "").trim();
  if (b === "") return fallback;
  if (!/^https?:\/\//i.test(b)) b = `https://${b}`;
  return b.replace(/\/+$/, "").replace(/\/v1$/, "");
}

/** The browser blocked the request: the server does not allow this page's origin (CORS). Only a browser can say so, and it does not tell it apart from being offline. */
export class TranslationCorsError extends Error {
  constructor(readonly host: string) {
    super(`CORS: ${host}`);
  }
}

/** `fetch` that logs a network failure (no response at all: offline, DNS, TLS, or a browser blocking it for CORS) with where it went. */
async function send(name: string, url: string, init: RequestInit): Promise<Response> {
  try {
    return await fetch(url, init);
  } catch (e) {
    const err = e as { name?: string; message?: string; cause?: unknown };
    const origin = (globalThis as { location?: { origin?: string } }).location?.origin;
    const web = origin ? `; origin=${origin} (a browser needs the server to allow CORS)` : "";
    console.warn(
      `Translation request did not reach the server: ${name} ${init.method} ${url}; ${err.name ?? "Error"}: ${err.message ?? String(e)}; cause=${String(err.cause ?? "none")}${web}`,
    );
    if (origin) throw new TranslationCorsError(new URL(url).host);
    throw new Error(`${name}: cannot reach ${new URL(url).host}`, { cause: e });
  }
}

/** Logs what the server answered (no stack: an HTTP error is an expected failure) and throws the short reason shown to the person. */
async function failed(res: Response, name: string, url: string): Promise<never> {
  const body = await res.text().catch(() => "");
  console.warn(`Translation request failed: ${name} POST ${url} -> ${res.status} ${res.statusText}; body: ${body.slice(0, 500)}`);
  throw new Error(`${name}: HTTP ${res.status}`);
}

/** Translate `text` with the given provider into `targetLanguage` (natural name or code). */
export async function translateMessage(text: string, provider: TranslationProvider, targetLanguage: string): Promise<string | null> {
  const out = await request(text, provider, targetLanguage);
  // Null: the message is already in the target language, so there is no translation to show.
  return out.includes(SAME) || out.trim() === text.trim() ? null : out;
}

function request(text: string, provider: TranslationProvider, targetLanguage: string): Promise<string> {
  switch (provider.kind) {
    case "openai-chat":
      return openaiChat(text, provider, targetLanguage);
    case "openai-responses":
      return openaiResponses(text, provider, targetLanguage);
    case "anthropic-messages":
      return anthropic(text, provider, targetLanguage);
  }
}

async function openaiChat(text: string, p: TranslationProvider, target: string): Promise<string> {
  const url = `${normalizeBase(p.baseUrl, "https://api.openai.com")}/v1/chat/completions`;
  const res = await send("OpenAI Chat", url, {
    method: "POST",
    headers: { Authorization: `Bearer ${p.apiKey}`, "Content-Type": "application/json" },
    body: JSON.stringify({
      model: p.model ?? "gpt-4o-mini",
      messages: [
        { role: "system", content: llmSystem(target) },
        { role: "user", content: text },
      ],
      max_tokens: 2048,
    }),
  });
  if (!res.ok) return failed(res, "OpenAI Chat", url);
  const data = (await res.json()) as { choices: { message: { content: string } }[] };
  const out = data.choices[0]?.message.content?.trim();
  if (!out) throw new Error("empty OpenAI Chat response");
  return out;
}

async function openaiResponses(text: string, p: TranslationProvider, target: string): Promise<string> {
  const url = `${normalizeBase(p.baseUrl, "https://api.openai.com")}/v1/responses`;
  const res = await send("OpenAI Responses", url, {
    method: "POST",
    headers: { Authorization: `Bearer ${p.apiKey}`, "Content-Type": "application/json" },
    body: JSON.stringify({
      model: p.model ?? "gpt-4o-mini",
      instructions: llmSystem(target),
      input: text,
      max_output_tokens: 2048,
    }),
  });
  if (!res.ok) return failed(res, "OpenAI Responses", url);
  const data = (await res.json()) as {
    output: { type: string; content: { type: string; text: string }[] }[];
  };
  const msg = data.output?.find((o) => o.type === "message");
  const out = msg?.content?.find((c) => c.type === "output_text")?.text?.trim();
  if (!out) throw new Error("empty OpenAI Responses response");
  return out;
}

async function anthropic(text: string, p: TranslationProvider, target: string): Promise<string> {
  const url = `${normalizeBase(p.baseUrl, "https://api.anthropic.com")}/v1/messages`;
  const res = await send("Anthropic", url, {
    method: "POST",
    headers: {
      "x-api-key": p.apiKey,
      "anthropic-version": "2023-06-01",
      "content-type": "application/json",
    },
    body: JSON.stringify({
      model: p.model ?? "[REDACTED]",
      max_tokens: 2048,
      system: llmSystem(target),
      messages: [{ role: "user", content: text }],
    }),
  });
  if (!res.ok) return failed(res, "Anthropic", url);
  const data = (await res.json()) as { content: { type: string; text: string }[] };
  const out = data.content?.find((c) => c.type === "text")?.text?.trim();
  if (!out) throw new Error("empty Anthropic response");
  return out;
}
