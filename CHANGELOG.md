# Changelog

All notable changes to OhMatrix are written here, newest first. The text of a version is what its GitHub release says (the publish workflow
takes the section whose heading is `## [x.y.z]`; a version with no section gets the notes GitHub generates from the commits).
A version lists what changed since the version before it.

## [1.5.2] - 2026.12.24

- Support matrix.org OAuth login.
- Update version of expo and some other packages.

## [1.5.1] - 2026.12.17

Use Satori GC for desktop.

## [1.5.0] - 2026.12.16

- Improve error handling for audio and video calls.
- Fix sometimes image preview cannot exit.
- Optimize animation speed for double-tap action in image preview.
- Fix the marked as read for contacts which is already selected.
- Target language message will not be translated anymore.
- Fix login page spinner animation position abnormal.
- Fix font glyph fallback error under JP and CJK.
- Fix inconsistent font weight in mixed language text.
- Fix escaping errors in font names.
- Auto complete input method env value under X11.
- Support Wayland, use native Wayland when checked.

## [1.4.3] - 2026.12.14

Fix failure in font selection when using localized font names.

## [1.4.2] - 2026.12.14

- Fix unexpected timeout where joining a large room.
- Fix the display of read status markers.

## [1.4.1] - 2026.12.14

- Fix the animation for the font selection menu on desktop.
- Fix text chosen of translation on desktop.
- Fix system default fonts chosen on linux.

## [1.4.0] - 2026.12.13

OhMatrix native desktop now available!

## [1.3.0] - 2026-12-12

Translation available! You can now add your own LLM API to translate chat messages with a single click.

## [1.2.5] - 2026-11-20

- When message content display is disabled on Android, push notifications are handled entirely by FCM without waking up the app, thereby avoiding any reliance on "auto-start" permissions.
- Optimization for read status in chat lists: No longer waiting for a full network request to complete.
- Optimized the accepted invite under server's slow response.

## [1.2.4] - 2026-11-15

- Optimized the experience of sending stickers.
- Improved the display style in the connection.

## [1.2.3] - 2026-11-14

Better and smoother animation effects.

## [1.2.2] - 2026-11-13

- Fix abnormal display of transparent avatars.
- Optimized the style of voice message bubbles.

## [1.2.1] - 2026-11-11

Fix video preview on Android.

## [1.2.0] - 2026-11-06

OhMatrix is now available on Windows, Linux, macOS.

## [1.1.1] - 2026-11-04

Android: OhMatrix is a target of the system share sheet. Pictures, files and text shared from other apps open a page to choose the chats they are for.

## [1.1.0] - 2026-11-03

- Chat list now switches to a compact view when dragged narrow in landscape mode.
- Improved the layout of your profile and its settings in landscape mode.
- Links to a person now open their profile in the app instead of the web.
- Improved loading performance and interactions.
