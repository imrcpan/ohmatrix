import type { KeyValueStore } from "@ohmatrix/core";

/** The cache is keyed by the original text, within the target language (the same text has one translation per language). */
const key = (text: string, target: string) => `translation.${target}.${text}`;

/** What was translated before, or null. Meant for automatic translation; a manual translation never reads it. */
export async function cachedTranslation(kv: KeyValueStore | undefined, text: string, target: string): Promise<string | null> {
  try {
    return (await kv?.get(key(text, target))) ?? null;
  } catch {
    return null;
  }
}

/** Remember a translation, replacing the one there was. A failing store only means it is not cached. */
export async function cacheTranslation(kv: KeyValueStore | undefined, text: string, target: string, translation: string): Promise<void> {
  try {
    await kv?.set(key(text, target), translation);
  } catch {
    // not cached
  }
}
