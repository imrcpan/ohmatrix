/**
 * Whether a message is already written in the language a translation would turn it into. The letters of the text, without its
 * punctuation, emoji, digits and marks, must all be of the script of that language: the letters of one script are shared by its
 * languages (Chinese and Japanese both write the ideographs), so this answers of the script, not of the language, which is enough to
 * spare a translation that would give back the same text. It is asked each time a translation is, and never kept.
 *
 * A language written in the Latin alphabet gets no answer: English, French and Spanish are made of the same letters, and a message in
 * one of them is one in each by this test. Those go to the provider, which answers that the text is the same when it is.
 */

type Script = "han" | "kana" | "hangul" | "cyrillic" | "bengali" | "devanagari";

/** The scripts a target language is written in, by the id of the language ("zh-CN", "ja", ...); none for a language the letters cannot tell apart. */
function scriptsOf(target: string): readonly Script[] {
  switch (target.toLowerCase().split("-")[0]) {
    case "zh":
      return ["han"];
    case "ja":
      return ["han", "kana"];
    case "ko":
      return ["hangul"];
    case "ru":
      return ["cyrillic"];
    case "hi":
      return ["devanagari"];
    case "bn":
      return ["bengali"];
    default:
      return [];
  }
}

/** Whether a code point is a letter of the script: the blocks it writes its letters in. */
function inScript(code: number, script: Script): boolean {
  switch (script) {
    case "han":
      return (
        (code >= 0x3005 && code <= 0x3007) ||
        (code >= 0x3400 && code <= 0x4dbf) ||
        (code >= 0x4e00 && code <= 0x9fff) ||
        (code >= 0xf900 && code <= 0xfaff) ||
        (code >= 0x20000 && code <= 0x3ffff)
      );
    case "kana":
      return (
        (code >= 0x3040 && code <= 0x30ff) || (code >= 0x31f0 && code <= 0x31ff) || (code >= 0x1b000 && code <= 0x1b16f) || (code >= 0xff66 && code <= 0xff9d)
      );
    case "hangul":
      return (
        (code >= 0x1100 && code <= 0x11ff) ||
        (code >= 0x3130 && code <= 0x318f) ||
        (code >= 0xa960 && code <= 0xa97f) ||
        (code >= 0xac00 && code <= 0xd7af) ||
        (code >= 0xffa0 && code <= 0xffdc)
      );
    case "cyrillic":
      return (code >= 0x400 && code <= 0x52f) || (code >= 0x1c80 && code <= 0x1c8f) || (code >= 0x2de0 && code <= 0x2dff) || (code >= 0xa640 && code <= 0xa69f);
    case "bengali":
      return code >= 0x980 && code <= 0x9ff;
    case "devanagari":
      return (code >= 0x900 && code <= 0x97f) || (code >= 0xa8e0 && code <= 0xa8ff);
  }
}

const LETTER = /\p{L}/u;

/** Whether every letter of `text` belongs to the language `target` writes in; false when it has no letter, or when its letters cannot say. */
export function isInLanguage(text: string, target: string): boolean {
  const scripts = scriptsOf(target);
  if (scripts.length === 0) return false;
  let letters = false;
  for (const char of text) {
    if (!LETTER.test(char)) continue;
    letters = true;
    const code = char.codePointAt(0) ?? 0;
    if (!scripts.some((script) => inScript(code, script))) return false;
  }
  return letters;
}
