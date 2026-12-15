export const MIN = 0.25;
export const MAX = 8;
export const clamp = (n: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, n));

/** How far one finger must move before a drag takes the touch from a press (px). */
export const DRAG_SLOP = 8;

/**
 * Whether a touch that is moving should be taken by the viewer's drag instead of the press under it: two fingers (a pinch)
 * at once, one finger only when the picture is zoomed in and has really moved. Taking it on the first pixel turned the small
 * movement of a tap (or of a press on a button) into a drag, and the press was cancelled, so a zoomed picture could be neither
 * tapped nor closed.
 */
export function takesDrag(scale: number, touches: number, dx: number, dy: number) {
  return touches >= 2 || (scale > 1 && dx * dx + dy * dy > DRAG_SLOP * DRAG_SLOP);
}

/** The zoom after a pinch: it follows how far the two fingers have moved apart (or together) since they landed. */
export function pinchedScale(startScale: number, startDistance: number, distance: number) {
  if (!(startDistance > 0)) return startScale;
  return clamp((startScale * distance) / startDistance, MIN, MAX);
}
