# shellcheck shell=bash disable=SC2034
# Every pinned version of the build tools, in one place. Change a version here and nowhere else.

NODE_VERSION=24.18.0
NODE_MIN_MAJOR=22 # package.json "engines"; an installed Node at or above this is reused, not replaced
PNPM_VERSION=10.33.0 # package.json "packageManager"

JDK_MIN_MAJOR=17 # what Gradle and the React Native plugin need; an installed JDK from this up to JDK_MAX_MAJOR is reused
JDK_MAX_MAJOR=25
JDK_INSTALL_MAJOR=21 # what is installed (apt, or Temurin) when there is none

RUST_TOOLCHAIN=1.99.1
# How a release build compiles the Matrix SDK library (the biggest part of an APK). Measured on arm64-v8a, the library as it is in the APK:
#   cargo "release" profile                      84.5 MB
#   "dist" (a profile of the SDK's own Cargo.toml: link time optimisation, optimised for size)           58.1 MB
#   "dist" with one codegen unit                 42.1 MB  (the whole crate is optimised at once, not in parts: slower to build, same behaviour)
# Tried and left out: panic=abort (41.5 MB on its own, but uniffi relies on catching a panic so that a Rust error does not take the app
# down), --icf=all (-1.1 MB), and building the SDK without its search feature (-0.1 MB).
RUST_RELEASE_PROFILE=dist
# One codegen unit is a setting of the profile, not a compiler flag: it is given as cargo's CARGO_PROFILE_<NAME>_CODEGEN_UNITS, which gets
# through ubrn and cargo-ndk to cargo. (CARGO_TARGET_<triple>_RUSTFLAGS does not: ubrn sets that one itself and overwrites it.)
RUST_RELEASE_CODEGEN_UNITS=1
CARGO_NDK_VERSION=4.1.2

# Android command line tools, from https://developer.android.com/studio (the checksum is the one published there).
ANDROID_CMDLINE_TOOLS=15859902
ANDROID_CMDLINE_TOOLS_SHA256=4e4c464f145a7512b57d088ac6c278c03c9eea610886b35a5e0804e74eedf583
# The NDK React Native asks for (node_modules/react-native/gradle/libs.versions.toml). The build-android scripts check this against it:
# with a different one here, Gradle would download the one it wants on its own, a second NDK of 1.5 GB.
ANDROID_NDK=27.1.12297006
ANDROID_PLATFORM=35
ANDROID_BUILD_TOOLS=35.0.0

# Packages from the distribution. Every build needs the first group; the Android side needs the second, the desktop app on Linux the third.
APT_BASE=(ca-certificates curl git unzip xz-utils)
APT_ANDROID=(build-essential cmake pkg-config zip protobuf-compiler libssl-dev python3 perl clang lld ninja-build)
# The desktop app on Linux: what Native AOT links with (clang, zlib), what the Matrix SDK library is built with (the compiler, cmake,
# protobuf, openssl), and what the packages are made with (dpkg-deb, rpmbuild, file for the AppImage).
APT_DESKTOP=(build-essential clang zlib1g-dev cmake pkg-config protobuf-compiler libssl-dev perl python3 dpkg-dev fakeroot rpm file desktop-file-utils)
# What makes an AppImage, from its release page (https://github.com/AppImage/appimagetool/releases): the same file name for each CPU.
APPIMAGETOOL_VERSION=1.9.0
APPIMAGETOOL_SHA256_x86_64=46fdd785094c7f6e545b61afcfb0f3d98d8eab243f644b4b17698c01d06083d1
APPIMAGETOOL_SHA256_aarch64=04f45ea45b5aa07bb2b071aed9dbf7a5185d3953b11b47358c1311f11ea94a96

# ABI (as the Android build and ubrn.yaml name it) -> Rust target.
rust_target_of() {
  case "$1" in
    arm64-v8a) echo aarch64-linux-android ;;
    x86_64) echo x86_64-linux-android ;;
    armeabi-v7a) echo armv7-linux-androideabi ;;
    x86) echo i686-linux-android ;;
    *) return 1 ;;
  esac
}

# Linux CPU (what `uname -m` says) -> Rust target of the desktop app and its .NET runtime id. Native AOT does not cross build on Linux, so
# the app is built on a machine of its own architecture.
desktop_rust_target_of() {
  case "$1" in
    x86_64) echo x86_64-unknown-linux-gnu ;;
    aarch64) echo aarch64-unknown-linux-gnu ;;
    *) return 1 ;;
  esac
}
desktop_rid_of() {
  case "$1" in
    x86_64) echo linux-x64 ;;
    aarch64) echo linux-arm64 ;;
    *) return 1 ;;
  esac
}
