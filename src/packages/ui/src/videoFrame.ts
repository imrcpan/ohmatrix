/** Whether a sampled RGBA video frame is near-black or a nearly uniform dark blank. */
export function isBlankVideoFrame(pixels: ArrayLike<number>): boolean {
  if (pixels.length === 0 || pixels.length % 4 !== 0) return false;
  let nearBlack = 0;
  let red = 0;
  let green = 0;
  let blue = 0;
  let luminance = 0;
  let luminanceSquared = 0;
  const total = pixels.length / 4;
  for (let i = 0; i < pixels.length; i += 4) {
    const r = pixels[i]!;
    const g = pixels[i + 1]!;
    const b = pixels[i + 2]!;
    if (r <= 12 && g <= 12 && b <= 12) nearBlack += 1;
    red += r;
    green += g;
    blue += b;
    const y = (r + g + b) / 3;
    luminance += y;
    luminanceSquared += y * y;
  }
  if (nearBlack >= total * 0.99) return true;
  const average = luminance / total;
  const variance = luminanceSquared / total - average * average;
  const channelSpread = Math.max(red, green, blue) / total - Math.min(red, green, blue) / total;
  return average < 112 && variance < 16 && channelSpread < 5;
}
