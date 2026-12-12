#!/usr/bin/env bash
# Builds the desktop app (src/avalonia, Native AOT) for macOS Apple silicon (aarch64): a .dmg, into ~/release/mac.
# It must run on a Mac (the disk image is made by macOS tools). The Mac may be of either CPU: the other is a cross build (the Matrix SDK
# library with a Rust target added, the app with the runtime id). Without --skip-setup it installs what is missing (Node, pnpm and Rust
# into OHM_TOOLS); Xcode's command line tools it cannot install and asks for (`xcode-select --install`), and the .NET SDK 11 has to be there.
# The app is not signed with a developer certificate or notarized (it has an ad hoc signature): macOS asks the person to allow it the
# first time (System Settings > Privacy & Security). One script for each CPU.
#
#   scripts/build-mac-aarch64.sh --version a.b.c [--release-dir DIR] [--check] [--skip-setup] [--jobs N]
#
#   --version     the version of this build, like 1.2.3 (required, except with --check); Settings shows it
#   --release-dir where the result goes: DIR/mac/OhMatrix_mac_<version>_aarch64.dmg (default ~/release)
#   --check       only report what is missing; install and build nothing
#   --skip-setup  do not install anything, use what is on the machine
#   --jobs N      parallel compile jobs, instead of what the machine's CPUs allow
#
# Environment: OHM_TOOLS (where tools are installed, default ~/.ohmatrix-tools), OHM_OUT (caches and logs, default build-out),
# OHM_RELEASE_DIR (default ~/release).
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ARCH=aarch64
# shellcheck source=lib/mac-build.sh
source "$here/lib/mac-build.sh"
