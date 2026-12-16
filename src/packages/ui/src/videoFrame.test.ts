import { describe, expect, it } from "vitest";
import { isBlankVideoFrame } from "./videoFrame.js";

const pixels = (color: readonly [number, number, number]) => {
  const data = new Uint8ClampedArray(16 * 16 * 4);
  for (let i = 0; i < data.length; i += 4) {
    data[i] = color[0];
    data[i + 1] = color[1];
    data[i + 2] = color[2];
    data[i + 3] = 255;
  }
  return data;
};

describe("isBlankVideoFrame", () => {
  it("accepts a black frame with a few compression artifacts", () => {
    const frame = pixels([0, 0, 0]);
    frame[0] = 40;
    frame[1] = 40;
    frame[2] = 40;
    expect(isBlankVideoFrame(frame)).toBe(true);
  });

  it("accepts a blank dark-gray frame", () => {
    expect(isBlankVideoFrame(pixels([80, 81, 80]))).toBe(true);
  });

  it("rejects dark scenes with visible contrast", () => {
    const frame = pixels([15, 15, 15]);
    for (let i = 0; i < frame.length; i += 4) {
      const shade = (i / 4) % 3 === 0 ? 15 : (i / 4) % 3 === 1 ? 40 : 70;
      frame[i] = shade;
      frame[i + 1] = shade;
      frame[i + 2] = shade;
    }
    expect(isBlankVideoFrame(frame)).toBe(false);
  });

  it("rejects a sample with several visible pixels", () => {
    const frame = pixels([0, 0, 0]);
    for (let i = 0; i < 4; i += 1) {
      frame[i * 4] = 80;
      frame[i * 4 + 1] = 80;
      frame[i * 4 + 2] = 80;
    }
    expect(isBlankVideoFrame(frame)).toBe(false);
  });

  it("rejects empty or malformed pixel arrays", () => {
    expect(isBlankVideoFrame([])).toBe(false);
    expect(isBlankVideoFrame([0, 0, 0])).toBe(false);
  });
});
