# shellcheck shell=bash disable=SC2154
# The steps of the desktop app (src/avalonia) that Linux and macOS share. Source it after common.sh, versions.sh and the setup of the
# platform; it needs OHM_ROOT, OHM_OUT, OHM_VERSION, OHM_JOBS and, set by the entry script, ARCH (x86_64 or aarch64).
#
# What the app is made of: the Matrix SDK library (src/rust/build-native.sh), and the program, published with Native AOT (one machine
# code file, no .NET to install). The icons are drawn from the logo by the script of the old window, which needs only resvg.

# The directory the published program is put in, and the one the icons are made in.
AVALONIA_PUBLISH_DIR="${AVALONIA_PUBLISH_DIR:-$OHM_OUT/avalonia-publish-$ARCH}"
AVALONIA_ICON_DIR="${AVALONIA_ICON_DIR:-$OHM_OUT/icons}"

# avalonia_icons: icon.png (512), 32x32.png, 128x128.png, icon.ico and icon.icns in AVALONIA_ICON_DIR.
avalonia_icons() {
  (cd "$OHM_ROOT" && pnpm install --frozen-lockfile --filter '@ohmatrix/tauri...')
  (cd "$OHM_ROOT" && node src/apps/tauri/scripts/makeIcons.mjs "$AVALONIA_ICON_DIR")
}

# avalonia_native RUST_TARGET: the library of the SDK for the target, and the bindings, into src/avalonia/OhMatrix.MatrixSdk/native. What a
# build for another target left there is taken away first: the project copies every library it finds.
avalonia_native() {
  local native="$OHM_ROOT/src/avalonia/OhMatrix.MatrixSdk/native"
  rm -f "$native"/*.so "$native"/*.dylib "$native"/*.dll
  "$OHM_ROOT/src/rust/build-native.sh" --profile "$RUST_RELEASE_PROFILE" --target "$1" --work "$OHM_OUT/sdk-native-$ARCH"
}

# avalonia_publish RID: the program for the .NET runtime id RID (linux-x64, osx-arm64, ...) in AVALONIA_PUBLISH_DIR.
avalonia_publish() {
  rm -rf "$AVALONIA_PUBLISH_DIR"
  # The version is the one Settings shows (the version of the assembly). The symbols and the documentation are not shipped.
  (cd "$OHM_ROOT/src/avalonia" && dotnet publish OhMatrix.Desktop -c Release -r "$1" -p:Version="$OHM_VERSION" \
    -p:DebugType=none -p:GenerateDocumentationFile=false -o "$AVALONIA_PUBLISH_DIR")
  [ -x "$AVALONIA_PUBLISH_DIR/OhMatrix.Desktop" ] || die "dotnet publish finished but there is no program in $AVALONIA_PUBLISH_DIR"
  # What belongs in the package: the program and its libraries, not the symbol files.
  find "$AVALONIA_PUBLISH_DIR" -maxdepth 1 -type f \( -name '*.dbg' -o -name '*.pdb' -o -name '*.xml' \) -delete
  # macOS keeps the symbols in a folder (OhMatrix.Desktop.dSYM), not a file.
  find "$AVALONIA_PUBLISH_DIR" -maxdepth 1 -type d -name '*.dSYM' -exec rm -rf {} +
  [ -f "$AVALONIA_PUBLISH_DIR/libmatrix_sdk_ffi.so" ] || [ -f "$AVALONIA_PUBLISH_DIR/libmatrix_sdk_ffi.dylib" ] ||
    die "the Matrix SDK library is not in $AVALONIA_PUBLISH_DIR"
}
