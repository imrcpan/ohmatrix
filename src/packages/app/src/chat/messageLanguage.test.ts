import { expect, test } from "vitest";
import { isInLanguage } from "./messageLanguage.js";

test("letters of the target script are in the language", () => {
  expect(isInLanguage("你好，世界", "zh-CN")).toBe(true);
  expect(isInLanguage("ホーム画面を開く", "ja")).toBe(true);
  expect(isInLanguage("안녕하세요", "ko")).toBe(true);
  expect(isInLanguage("привет", "ru")).toBe(true);
  expect(isInLanguage("नमस्ते", "hi")).toBe(true);
  expect(isInLanguage("হ্যালো", "bn")).toBe(true);
});

test("punctuation, emoji and digits are not letters and do not count", () => {
  expect(isInLanguage("你好，世界！ 123 😀", "zh-CN")).toBe(true);
  expect(isInLanguage("привет, мир! 42 🎉 … —", "ru")).toBe(true);
});

test("a letter of another script makes it another language", () => {
  expect(isInLanguage("Hello 中文", "zh-CN")).toBe(false);
  expect(isInLanguage("Привет 世界", "ru")).toBe(false);
  expect(isInLanguage("我开了一扇门", "ja")).toBe(true);
  expect(isInLanguage("hello", "zh-CN")).toBe(false);
});

test("a text without letters is not judged to be in the language", () => {
  expect(isInLanguage("", "zh-CN")).toBe(false);
  expect(isInLanguage("123 !!! 😀", "ja")).toBe(false);
});

test("a language the letters cannot tell apart gets no answer", () => {
  // English, French and Spanish are made of the same letters: the provider says the text is the same when it is.
  expect(isInLanguage("hello there", "en")).toBe(false);
  expect(isInLanguage("hello there", "fr")).toBe(false);
  expect(isInLanguage("Olá", "pt-BR")).toBe(false);
  expect(isInLanguage("hello", "")).toBe(false);
  expect(isInLanguage("hello", "xx")).toBe(false);
});
