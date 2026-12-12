# scripts/

Build, sign and check scripts. Each script's options are described in the comment at its top; this page is the map.

| Script                   | What it does                                                                                                                                             |
| ------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `build-web.sh`           | Builds the web app into `~/release/web`.                                                                                                                 |
| `build-android-<abi>.sh` | Builds the Android app for one ABI (`arm64-v8a`, `armeabi-v7a`, `x86_64`), one script each, into `~/release/android`. Signed with the debug key.         |
| `build-linux-<arch>.sh`  | Builds the desktop app (`src/avalonia`, Native AOT) for Linux (`x86_64`, `aarch64`, one script each) as .deb, .rpm and AppImage, into `~/release/linux`. |
| `build-win-<arch>.ps1`   | Builds the desktop app for Windows (`x86_64`, `aarch64`) as a per-user Inno Setup installer, into `~/release/win` (PowerShell 7, on Windows).            |
| `build-mac-<arch>.sh`    | Builds the desktop app for macOS (`x86_64`, `aarch64`) as a .dmg, into `~/release/mac` (on a Mac; not signed with a developer certificate).              |
| `sign-android.sh`        | Signs built APKs with the release key, after the build.                                                                                                  |
| `release-notes.sh`       | Prints one version's notes from `CHANGELOG.md` (what the publish workflow puts in the release).                                                          |
| `verify/docker.sh`       | Runs the build scripts in a bare Debian container, to see that they need nothing from the machine.                                                       |

`lib/` and `setup/` are what the scripts share and what they install (system packages, Node, pnpm, a JDK, Rust, the Android SDK and NDK, the packages Native AOT and the packaging tools need). They are not run by hand.

## Building

```
scripts/build-web.sh     --version 1.2.3
scripts/build-android-arm64-v8a.sh --version 1.2.3
scripts/build-linux-x86_64.sh --version 1.2.3
```

- `--version` is required. It is shown in Settings, and each ABI gets its own version code from it. There is one script for each ABI or architecture: to build several, run several, one after the other.
- On a bare Debian each is one command: it installs what is missing, then builds. What is already there is used as it is.
- CPU and memory are not fixed: the compile settings follow what the machine (or container) has. For the Android build the lower limit is about 6 GB of memory.
- `--check` only reports what is missing and whether the machine is big enough; `--skip-setup` installs nothing; `--jobs N` overrides the parallel jobs.
- The result goes to `~/release` (`--release-dir`), with names like `OhMatrix_android_1.2.3_arm64-v8a.apk` and `OhMatrix_linux_1.2.3_x86_64.deb`, `OhMatrix_win_1.2.3_x86_64.exe` and `OhMatrix_mac_1.2.3_aarch64.dmg`.
- The desktop app is made with Native AOT, which does not cross build for Linux: `x86_64` is built on x86_64, `aarch64` on arm64. The Windows and macOS ones can be cross built (the other CPU of the same system). The .NET SDK 11 is not installed by the scripts: it has to be there (the workflow sets it up). Each build makes the Matrix SDK library (`src/rust/build-native.sh`, several GB of memory for its last link) and publishes the app with it. An Android release build is smaller and slower to build (the Rust library is built with the `dist` profile and one codegen unit).
- Push (FCM, Android) is built in from `src/apps/mobile/google-services.json`; `--google-services FILE` builds with another file. A file that is named and missing is an error. Without any file the app builds with no push and works as before.
- Environment: `OHM_TOOLS` (where tools are installed, default `~/.ohmatrix-tools`), `OHM_OUT` (caches and logs), `OHM_RELEASE_DIR`, `EXPO_PUBLIC_DEFAULT_HOMESERVER` / `VITE_DEFAULT_HOMESERVER` (the server offered on the sign-in screen).

## Signing (Android)

The commands, from making the key to checking a published APK, are in [sign.md](sign.md).

The build-android scripts never see the release key. APKs come out signed with the debug key, which is fine for installing on your own phone and not for publishing. Sign them afterwards:

```
OHM_KEYSTORE_PASSWORD=... \
scripts/sign-android.sh --keystore FILE --key-alias ALIAS \
    --expect-sha256 <SHA-256 of the release certificate> APK...
```

- The password is read from the environment, never from an option (options show in the process list). `OHM_KEY_PASSWORD` is the key's password if it differs from the keystore's.
- Each APK is aligned (`zipalign`), then signed (`apksigner`, schemes v2 and v3). Whatever signature it had is replaced.
- The signed APK's certificate must have the SHA-256 you give. If it does not, or it is the debug key, the script fails and writes nothing for that APK. Take the fingerprint from the key as you recorded it (`keytool -list -v`), not from the APK that was just signed.
- Nothing is overwritten: the signed files go to `signed/` next to each APK, or to `--out-dir`.
- There is no fallback to the debug key: a missing keystore, alias or fingerprint is an error.
- The keystore and its password are kept outside the repository, and never in a commit, a log or a reply. The key is the app's identity: an update is accepted only if it is signed by the same key, so a lost key means every user has to reinstall.

## Verifying in a container

```
scripts/verify/docker.sh [--entry web|android-arm64-v8a|linux-x86_64|...|both] [--version A.B.C] [--cpus N] [--memory SIZE] [--keep DIR]
```

It runs the scripts in a bare `debian:bookworm-slim` (no cache, none of the tools), checks that `--check` names what is missing, builds, and checks again. If they get through there, a CI runner needs nothing special. `--keep DIR` keeps the built files on the host.

## Not covered here

- Native changes (the app icon module, Firebase) need a full build; quick JavaScript-only deploys to a phone are done by tools outside this repository.
- `sign-android.sh` was tried with a throwaway key and the debug tools, not yet with the release key or on a CI runner.
