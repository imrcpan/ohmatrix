# shellcheck shell=bash disable=SC2154,SC2153
# Sourced by build-mac-<arch>.sh, which sets `here` (this folder) and `ARCH` (the CPU the script builds for). Runs on macOS with its
# own tools (bash 3.2, BSD utilities), so it uses none of the Linux-only helpers (/proc, apt, sha256sum).
set -euo pipefail
# shellcheck source=lib/common.sh
source "$here/lib/common.sh"
source "$here/lib/versions.sh"
source "$here/lib/release.sh"
source "$here/lib/args.sh"
source "$here/lib/avalonia.sh"

# macOS has shasum, not sha256sum.
have sha256sum || sha256sum() { shasum -a 256 "$@"; }

ohm_parse_common "$@"
[ ${#OHM_REST[@]} -eq 0 ] || die "unknown option: ${OHM_REST[0]} (see the top of $0)"
require_version
[ "$(uname -s)" = Darwin ] || die "this builds the macOS app and must run on a Mac (this is $(uname -s))"
case "$ARCH" in
  aarch64) rust_target=aarch64-apple-darwin rid=osx-arm64 ;;
  x86_64) rust_target=x86_64-apple-darwin rid=osx-x64 ;;
  *) die "unknown architecture '$ARCH'" ;;
esac
OHM_JOBS="${OHM_JOBS:-$(sysctl -n hw.ncpu)}"

step "tools"
have xcrun && xcrun --find clang >/dev/null 2>&1 && ok "Xcode command line tools" || missing "Xcode command line tools (run: xcode-select --install)"
path_add "$OHM_TOOLS/cargo/bin"

# The .NET SDK builds the app with Native AOT (which is a cross build for the other CPU of a Mac: the SDK does it with the runtime id).
if have dotnet && version_ge "$(dotnet --version)" 11.0.0; then
  ok "dotnet $(dotnet --version)"
else
  missing "the .NET SDK 11 (https://dotnet.microsoft.com/download/dotnet/11.0; not installed by this script)"
fi

# Node: one that is installed and new enough is reused, or the pinned one is unpacked into the tools folder (the Mac's own CPU: it runs the build).
host=$([ "$(uname -m)" = arm64 ] && echo arm64 || echo x64)
node_dir="$OHM_TOOLS/node-$NODE_VERSION"
if [ -x "$node_dir/bin/node" ]; then
  path_add "$node_dir/bin"
  ok "node $(node -v) (in $node_dir)"
elif have node && [ "$(node -p 'process.versions.node.split(".")[0]')" -ge "$NODE_MIN_MAJOR" ]; then
  ok "node $(node -v) (found)"
elif [ "$OHM_SKIP_SETUP" = 1 ] || [ "$OHM_CHECK" = 1 ]; then
  missing "node >= $NODE_MIN_MAJOR (would install $NODE_VERSION)"
else
  file="node-v$NODE_VERSION-darwin-$host.tar.gz"
  note "installing node $NODE_VERSION"
  sums=$(mktemp)
  download "https://nodejs.org/dist/v$NODE_VERSION/SHASUMS256.txt" "$sums"
  sum=$(awk -v f="$file" '$2 == f {print $1}' "$sums")
  rm -f "$sums"
  [ -n "$sum" ] || die "no checksum for $file in nodejs.org's list"
  mkdir -p "$node_dir"
  download "https://nodejs.org/dist/v$NODE_VERSION/$file" "$node_dir/$file"
  [ "$(shasum -a 256 "$node_dir/$file" | cut -d' ' -f1)" = "$sum" ] || die "checksum of $file does not match (wanted $sum)"
  tar -xzf "$node_dir/$file" -C "$node_dir" --strip-components=1
  rm -f "$node_dir/$file"
  path_add "$node_dir/bin"
  ok "node $(node -v)"
fi

# pnpm: the pinned version, from npm into the tools folder when the installed one is another.
pnpm_dir="$OHM_TOOLS/pnpm-$PNPM_VERSION"
if [ -x "$pnpm_dir/bin/pnpm" ]; then
  path_add "$pnpm_dir/bin"
  ok "pnpm $(pnpm -v) (in $pnpm_dir)"
elif have pnpm && [ "$(pnpm -v 2>/dev/null | cut -d. -f1)" = "${PNPM_VERSION%%.*}" ]; then
  ok "pnpm $(pnpm -v) (found)"
elif [ "$OHM_SKIP_SETUP" = 1 ] || [ "$OHM_CHECK" = 1 ]; then
  missing "pnpm ${PNPM_VERSION%%.*}.x (would install $PNPM_VERSION)"
else
  have npm || die "pnpm needs npm, which comes with node"
  npm install --global --silent --prefix "$pnpm_dir" "pnpm@$PNPM_VERSION"
  path_add "$pnpm_dir/bin"
  ok "pnpm $(pnpm -v)"
fi

# Rust: the pinned toolchain with the target of the CPU asked for (the other CPU of a Mac is a cross build).
if [ -x "$OHM_TOOLS/cargo/bin/rustup" ]; then
  export RUSTUP_HOME="$OHM_TOOLS/rustup" CARGO_HOME="$OHM_TOOLS/cargo"
elif ! have rustup; then
  if [ "$OHM_SKIP_SETUP" = 1 ] || [ "$OHM_CHECK" = 1 ]; then
    missing "rustup, rust $RUST_TOOLCHAIN, target $rust_target"
  else
    note "installing rustup and rust $RUST_TOOLCHAIN"
    export RUSTUP_HOME="$OHM_TOOLS/rustup" CARGO_HOME="$OHM_TOOLS/cargo"
    curl --proto '=https' --tlsv1.2 -fsSL --retry 5 https://sh.rustup.rs | sh -s -- -y --profile minimal --default-toolchain "$RUST_TOOLCHAIN" --no-modify-path >/dev/null
    path_add "$CARGO_HOME/bin"
  fi
fi
if have rustup; then
  export RUSTUP_TOOLCHAIN="$RUST_TOOLCHAIN"
  if ! rustup toolchain list | grep -q "^$RUST_TOOLCHAIN"; then
    if [ "$OHM_SKIP_SETUP" = 1 ] || [ "$OHM_CHECK" = 1 ]; then missing "rust toolchain $RUST_TOOLCHAIN"; else rustup toolchain install "$RUST_TOOLCHAIN" --profile minimal >/dev/null 2>&1; fi
  fi
  if rustup target list --installed 2>/dev/null | grep -qx "$rust_target"; then
    ok "rust $RUST_TOOLCHAIN for $rust_target"
  elif [ "$OHM_SKIP_SETUP" = 1 ] || [ "$OHM_CHECK" = 1 ]; then
    missing "rust target $rust_target"
  else
    rustup target add "$rust_target" >/dev/null 2>&1
    ok "rust $RUST_TOOLCHAIN for $rust_target"
  fi
fi

if [ "$OHM_CHECK" = 1 ]; then
  step "result"
  if [ "$OHM_MISSING" -eq 0 ]; then
    ok "everything is in place"
    exit 0
  fi
  log "  $OHM_MISSING thing(s) missing: run without --check to install them"
  exit 1
fi
[ "$OHM_MISSING" -eq 0 ] || die "$OHM_MISSING thing(s) missing (run without --skip-setup to install them)"
for tool in node pnpm cargo dotnet; do have "$tool" || die "$tool is needed (run without --skip-setup)"; done

cd "$OHM_ROOT"
export CARGO_BUILD_JOBS="$OHM_JOBS" CARGO_TARGET_DIR="${CARGO_TARGET_DIR:-$OHM_OUT/cargo-target-desktop}"
# One codegen unit, as for the Android library: the whole crate is optimised at once, so the library is smaller.
export CARGO_PROFILE_DIST_CODEGEN_UNITS="$RUST_RELEASE_CODEGEN_UNITS"

run() {
  step "$1"
  shift
  "$@"
}
run "app icon from logo/colorful/1.svg" avalonia_icons
run "Matrix SDK library ($ARCH, $RUST_RELEASE_PROFILE)" avalonia_native "$rust_target"
run "publish the app ($rid, Native AOT)" avalonia_publish "$rid"

step "the app bundle"
# The program has to be for the CPU asked for.
cpu=$([ "$ARCH" = aarch64 ] && echo arm64 || echo x86_64)
lipo -archs "$AVALONIA_PUBLISH_DIR/OhMatrix.Desktop" | grep -qw "$cpu" || die "OhMatrix.Desktop is for $(lipo -archs "$AVALONIA_PUBLISH_DIR/OhMatrix.Desktop"), not for $ARCH"
lipo -archs "$AVALONIA_PUBLISH_DIR/libmatrix_sdk_ffi.dylib" | grep -qw "$cpu" || die "libmatrix_sdk_ffi.dylib is for $(lipo -archs "$AVALONIA_PUBLISH_DIR/libmatrix_sdk_ffi.dylib"), not for $ARCH"
ok "the program and the Matrix SDK library are $ARCH"
work="$OHM_OUT/mac-package-$ARCH"
rm -rf "$work"
app="$work/dmg/OhMatrix.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$AVALONIA_PUBLISH_DIR"/* "$app/Contents/MacOS/"
chmod 755 "$app/Contents/MacOS/OhMatrix.Desktop"
cp "$AVALONIA_ICON_DIR/icon.icns" "$app/Contents/Resources/OhMatrix.icns"
cat >"$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>OhMatrix</string>
  <key>CFBundleDisplayName</key><string>OhMatrix</string>
  <key>CFBundleIdentifier</key><string>one.xdm.ohmatrix</string>
  <key>CFBundleExecutable</key><string>OhMatrix.Desktop</string>
  <key>CFBundleIconFile</key><string>OhMatrix</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>$OHM_VERSION</string>
  <key>CFBundleShortVersionString</key><string>$OHM_VERSION</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.social-networking</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>OhMatrix uses the microphone for calls and voice messages.</string>
  <key>NSCameraUsageDescription</key><string>OhMatrix uses the camera for video calls.</string>
</dict>
</plist>
PLIST
# Not signed with a developer certificate, but ad hoc: an arm64 program does not start without a signature of some kind.
codesign --force --deep --sign - "$app"
ln -s /Applications "$work/dmg/Applications"

step "collect the result"
dir="$OHM_RELEASE_DIR/mac"
mkdir -p "$dir"
name="OhMatrix_mac_${OHM_VERSION}_${ARCH}.dmg"
rm -f "$dir/$name"
hdiutil create -volname "OhMatrix $OHM_VERSION" -srcfolder "$work/dmg" -ov -format UDZO "$dir/$name" >/dev/null
ok "$dir/$name ($(du -h "$dir/$name" | cut -f1), sha256 $(shasum -a 256 "$dir/$name" | cut -d' ' -f1))"
step "done"
