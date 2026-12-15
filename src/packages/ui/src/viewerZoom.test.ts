import { expect, test } from "vitest";
import { pinchedScale, takesDrag } from "./viewerMath.js";

test("a pinch scales by how far the fingers moved apart, within the limits", () => {
  expect(pinchedScale(1, 100, 200)).toBe(2);
  expect(pinchedScale(2, 200, 100)).toBe(1);
  expect(pinchedScale(1, 100, 100)).toBe(1);
  expect(pinchedScale(4, 100, 1000)).toBe(8);
  expect(pinchedScale(1, 100, 1)).toBe(0.25);
  expect(pinchedScale(3, 0, 50)).toBe(3);
});

test("a one-finger drag is taken only once it has really moved, so taps and buttons keep their press", () => {
  // At fit, one finger never drags: taps, the close button and the toolbar all work.
  expect(takesDrag(1, 1, 40, 0)).toBe(false);
  // Zoomed in, a tiny movement (the jitter of a click) is still a press, not a drag.
  expect(takesDrag(2, 1, 3, 4)).toBe(false);
  // Past the slop it is a drag.
  expect(takesDrag(2, 1, 7, 7)).toBe(true);
  // Two fingers pinch at once, whatever the distance.
  expect(takesDrag(1, 2, 0, 0)).toBe(true);
});
