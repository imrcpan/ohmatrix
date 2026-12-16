import { createElement, useEffect, useRef } from "react";
import { isBlankVideoFrame } from "./videoFrame.js";

interface BrowserVideo {
  srcObject: unknown;
  videoWidth: number;
  videoHeight: number;
  readyState: number;
}

interface BrowserCanvasContext {
  drawImage(video: BrowserVideo, x: number, y: number, width: number, height: number): void;
  getImageData(x: number, y: number, width: number, height: number): { data: ArrayLike<number> };
}

interface BrowserCanvas {
  width: number;
  height: number;
  getContext(kind: "2d", options: { willReadFrequently: boolean }): BrowserCanvasContext | null;
}

interface BrowserDocument {
  createElement(tag: "canvas"): BrowserCanvas;
}

/** The browser's own video element (hardware decoding, seeking, full-screen, volume): we only size and start it. */
export function VideoSurface(props: {
  uri: string;
  width: number;
  height: number;
  poster?: string | undefined;
  autoPlay?: boolean;
  onEnded?: (() => void) | undefined;
}) {
  return createElement("video", {
    src: props.uri,
    controls: true,
    autoPlay: !!props.autoPlay,
    playsInline: true,
    preload: "metadata",
    ...(props.poster ? { poster: props.poster } : {}),
    onEnded: props.onEnded,
    style: { width: props.width, height: props.height, background: "#000", display: "block", borderRadius: 4, outline: "none" },
  } as object);
}

/** Live camera preview: shows a MediaStream (mirrored, muted so the microphone does not echo). */
export function LivePreview(props: { stream: unknown; width: number; height: number }) {
  return createElement("video", {
    autoPlay: true,
    muted: true,
    playsInline: true,
    ref: (el: { srcObject: unknown } | null) => {
      if (el) el.srcObject = props.stream;
    },
    style: { width: props.width, height: props.height, background: "#000", display: "block", objectFit: "cover", transform: "scaleX(-1)", borderRadius: 12 },
  } as object);
}

/**
 * A call's picture and sound: plays a MediaStream, filling its box (`mirror` for my own camera). An element plays the sound too, so a voice
 * call (no picture) is heard through the same element; `muted` is for my own stream, which must not be played back to me.
 */
export function StreamView(props: {
  stream: unknown;
  muted?: boolean;
  mirror?: boolean;
  fit?: "cover" | "contain";
  onVideoReady?: () => void;
  onVideoBlack?: () => void;
  onVideoStalled?: () => void;
  onVideoError?: () => void;
}) {
  const ref = useRef<BrowserVideo | null>(null);

  useEffect(() => {
    const video = ref.current;
    if (!video) return;
    if (video.srcObject !== props.stream) video.srcObject = props.stream;

    const document = (globalThis as { document?: BrowserDocument }).document;
    if (!document) {
      props.onVideoError?.();
      return;
    }
    const canvas = document.createElement("canvas");
    canvas.width = 16;
    canvas.height = 16;
    const context = canvas.getContext("2d", { willReadFrequently: true });
    if (!context) {
      props.onVideoError?.();
      return;
    }
    let state: "unknown" | "black" | "visible" = "unknown";
    let blackSince: number | null = null;
    let failed = false;
    const sample = () => {
      if (failed || video.videoWidth === 0 || video.videoHeight === 0 || video.readyState < 2) return;
      try {
        context.drawImage(video, 0, 0, canvas.width, canvas.height);
        const pixels = context.getImageData(0, 0, canvas.width, canvas.height).data;
        const isBlack = isBlankVideoFrame(pixels);
        if (isBlack) {
          blackSince ??= Date.now();
          if (state !== "black" && Date.now() - blackSince >= 1500) {
            state = "black";
            props.onVideoBlack?.();
          }
        } else {
          blackSince = null;
          if (state !== "visible") {
            state = "visible";
            props.onVideoReady?.();
          }
        }
      } catch (error) {
        failed = true;
        console.error("Call video frame inspection failed", error);
        props.onVideoError?.();
      }
    };
    const interval = setInterval(sample, 500);
    return () => clearInterval(interval);
  }, [props.stream, props.onVideoReady, props.onVideoBlack, props.onVideoError]);

  return createElement("video", {
    autoPlay: true,
    muted: !!props.muted,
    playsInline: true,
    onWaiting: props.onVideoStalled,
    onStalled: props.onVideoStalled,
    onError: props.onVideoError,
    ref,
    style: {
      width: "100%",
      height: "100%",
      background: "#000",
      display: "block",
      objectFit: props.fit ?? "cover",
      ...(props.mirror ? { transform: "scaleX(-1)" } : {}),
    },
  } as object);
}

/** The browser draws a stream itself (see StreamView above); only the phone registers a renderer. */
export function setStreamRenderer(_r: unknown): void {}

/** The browser plays a video itself (see VideoSurface above); only the phone registers a player. */
export function setVideoRenderer(_r: unknown): void {}
