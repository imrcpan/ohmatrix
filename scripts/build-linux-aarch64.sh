#!/usr/bin/env bash
# Builds the desktop app (src/avalonia, Native AOT) for Linux aarch64: a .deb, an .rpm and an AppImage, into ~/release/linux.
# On a bare Debian this is one command: it installs what is missing (system packages, Node, pnpm, Rust, the packaging tools), then
# builds. What is already there is used as it is. The .NET SDK (the version of src/avalonia, 11) is not installed by it: it has to be there.
# It must run on a aarch64 machine: Native AOT does not cross build for Linux. One script for each architecture.
#
#   scripts/build-linux-aarch64.sh --version a.b.c [--release-dir DIR] [--check] [--skip-setup] [--jobs N]
#
#   --version     the version of this build, like 1.2.3 (required, except with --check); Settings shows it
#   --release-dir where the result goes: DIR/linux/OhMatrix_linux_<version>_aarch64.{deb,rpm,AppImage} (default ~/release)
#   --check       only report what is missing (and whether the machine is big enough); install and build nothing
#   --skip-setup  do not install anything, use what is on the machine
#   --jobs N      parallel compile jobs, instead of what the machine's CPUs and memory allow
#
# Environment: OHM_TOOLS (where tools are installed, default ~/.ohmatrix-tools), OHM_OUT (caches and logs, default build-out),
# OHM_RELEASE_DIR (default ~/release).
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ARCH=aarch64
# shellcheck source=lib/linux-build.sh
source "$here/lib/linux-build.sh"
