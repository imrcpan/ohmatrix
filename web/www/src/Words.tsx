import type { ReactNode } from "react";

/** A piece of a text, cut where the letters change from Latin to other scripts. */
export interface TextRun {
  text: string;
  latin: boolean;
}

function kindOf(character: string): "latin" | "other" | "none" {
  if (!/\p{L}/u.test(character)) return "none";
  return /\p{Script=Latin}/u.test(character) ? "latin" : "other";
}

/**
 * A text cut into its pieces of one kind of letter (the rule of Fonts.Piece in the Avalonia app): a piece runs up to the first
 * letter of the other kind, and what is not a letter goes with the letter before it, or with the first letter after it at the
 * start. A text without a letter is English.
 */
export function runs(text: string): TextRun[] {
  const chars = Array.from(text);
  const kinds = chars.map(kindOf);
  const first = kinds.find((k) => k !== "none");
  if (first === undefined) return [{ text, latin: true }];
  const out: TextRun[] = [];
  let kind = first;
  let start = 0;
  for (let i = 0; i < chars.length; i++) {
    const k = kinds[i]!;
    if (k !== "none" && k !== kind) {
      out.push({ text: chars.slice(start, i).join(""), latin: kind === "latin" });
      kind = k;
      start = i;
    }
  }
  out.push({ text: chars.slice(start).join(""), latin: kind === "latin" });
  return out;
}

/**
 * The text, each piece with the language of the font it should take: a Latin piece is English whatever the language of the page.
 * A browser told to ignore the fonts of the page (Firefox can be) draws text in the font of its language, and without this the
 * English letters of a page in Japanese or Chinese are drawn with the font of those languages.
 */
export function Words({ text, lang }: { text: string; lang: string }): ReactNode {
  return (
    <>
      {runs(text).map((run, i) => (
        <span key={i} lang={run.latin ? "en" : lang}>
          {run.text}
        </span>
      ))}
    </>
  );
}
