# shellcheck shell=bash disable=SC2154,SC2153
# Sourced by build-linux-<arch>.sh, which sets `here` (this folder) and `ARCH` (the CPU the script builds for).
set -euo pipefail
# shellcheck source=lib/common.sh
source "$here/lib/common.sh"
source "$here/lib/versions.sh"
source "$here/lib/privilege.sh"
source "$here/lib/resources.sh"
source "$here/lib/release.sh"
source "$here/lib/args.sh"
source "$here/lib/avalonia.sh"
source "$here/setup/apt.sh"
source "$here/setup/node.sh"
source "$here/setup/rust.sh"

ohm_parse_common "$@"
[ ${#OHM_REST[@]} -eq 0 ] || die "unknown option: ${OHM_REST[0]} (see the top of $0)"
require_version
rust_target=$(desktop_rust_target_of "$ARCH") || die "unknown architecture '$ARCH'"
rid=$(desktop_rid_of "$ARCH")
[ "$(uname -m)" = "$ARCH" ] || die "this builds for $ARCH and must run on a $ARCH machine (this one is $(uname -m)): Native AOT does not cross build for Linux"

resources_init
resources_summary
# The Matrix SDK library is the heavy part: its last link takes several GB of memory.
resources_require desktop 6144 12 20

if [ "$OHM_SKIP_SETUP" = 0 ]; then
  step "tools"
  setup_apt "${APT_BASE[@]}" "${APT_DESKTOP[@]}"
  setup_node
  setup_pnpm
  setup_rust "$rust_target"
fi
have dotnet && ok "dotnet $(dotnet --version)" || missing "the .NET SDK 11 (https://dotnet.microsoft.com/download/dotnet/11.0; not installed by this script)"
have dotnet && ! version_ge "$(dotnet --version)" 11.0.0 && missing "the .NET SDK is $(dotnet --version), 11 or newer is needed"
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
for tool in node pnpm cargo dotnet clang; do have "$tool" || die "$tool is needed (run without --skip-setup)"; done

cd "$OHM_ROOT"
export CARGO_BUILD_JOBS="$OHM_JOBS" CARGO_TARGET_DIR="${CARGO_TARGET_DIR:-$OHM_OUT/cargo-target-desktop}" NODE_OPTIONS="--max-old-space-size=$OHM_NODE_HEAP_MB"
# One codegen unit, as for the Android library: the whole crate is optimised at once, so the library is smaller.
export CARGO_PROFILE_DIST_CODEGEN_UNITS="$RUST_RELEASE_CODEGEN_UNITS"

run_step "app icon from logo/colorful/1.svg" avalonia_icons
run_step "Matrix SDK library ($ARCH, $RUST_RELEASE_PROFILE)" avalonia_native "$rust_target"
run_step "publish the app ($rid, Native AOT)" avalonia_publish "$rid"

# ---- the packages -------------------------------------------------------------------------------------------------------------------------
# What every package holds: the program and its libraries in /opt/ohmatrix, `ohmatrix` in the path, a menu entry and the icon.
APP_ID=one.xdm.ohmatrix
deb_arch=$([ "$ARCH" = x86_64 ] && echo amd64 || echo arm64)

# stage_files ROOT: lays the files of the package out under ROOT.
stage_files() {
  local root=$1 size
  mkdir -p "$root/opt/ohmatrix" "$root/usr/bin" "$root/usr/share/applications"
  cp "$AVALONIA_PUBLISH_DIR"/* "$root/opt/ohmatrix/"
  chmod 755 "$root/opt/ohmatrix/OhMatrix.Desktop"
  chmod 644 "$root"/opt/ohmatrix/*.so
  ln -s /opt/ohmatrix/OhMatrix.Desktop "$root/usr/bin/ohmatrix"
  for size in 32 128 512; do
    mkdir -p "$root/usr/share/icons/hicolor/${size}x${size}/apps"
  done
  cp "$AVALONIA_ICON_DIR/32x32.png" "$root/usr/share/icons/hicolor/32x32/apps/ohmatrix.png"
  cp "$AVALONIA_ICON_DIR/128x128.png" "$root/usr/share/icons/hicolor/128x128/apps/ohmatrix.png"
  cp "$AVALONIA_ICON_DIR/icon.png" "$root/usr/share/icons/hicolor/512x512/apps/ohmatrix.png"
  desktop_entry ohmatrix >"$root/usr/share/applications/ohmatrix.desktop"
}

# desktop_entry EXEC: the menu entry; EXEC is what starts the app.
desktop_entry() {
  cat <<ENTRY
[Desktop Entry]
Type=Application
Name=OhMatrix
Comment=A Matrix client
Exec=$1 %U
Icon=ohmatrix
Terminal=false
Categories=Network;InstantMessaging;Chat;
StartupWMClass=OhMatrix.Desktop
ENTRY
}

dir="$OHM_RELEASE_DIR/linux"
mkdir -p "$dir"
work="$OHM_OUT/linux-package-$ARCH"
rm -rf "$work"
mkdir -p "$work"

make_deb() {
  local root="$work/deb" name="$dir/OhMatrix_linux_${OHM_VERSION}_${ARCH}.deb" installed
  stage_files "$root"
  installed=$(du -sk "$root" | cut -f1)
  mkdir -p "$root/DEBIAN"
  # Recommends, not Depends: the call and media features are off where their libraries are missing, and the app starts without them.
  cat >"$root/DEBIAN/control" <<CONTROL
Package: ohmatrix
Version: $OHM_VERSION
Section: net
Priority: optional
Architecture: $deb_arch
Installed-Size: $installed
Maintainer: OhMatrix <imrcpan@gmail.com>
Depends: libc6, libfontconfig1, libx11-6, libicu-dev | libicu72 | libicu74 | libicu76 | libicu78
Recommends: libvlc5, vlc-plugin-base, gstreamer1.0-plugins-good, gstreamer1.0-plugins-bad, gstreamer1.0-nice, libopus0
Description: A Matrix client
 OhMatrix is a client for Matrix, the open protocol for chat.
CONTROL
  fakeroot dpkg-deb --build --root-owner-group -Zxz "$root" "$name" >/dev/null
  ok "$name ($(du -h "$name" | cut -f1), sha256 $(sha256sum "$name" | cut -d' ' -f1))"
}

make_rpm() {
  local top="$work/rpm" root="$work/rpm-root" built name="$dir/OhMatrix_linux_${OHM_VERSION}_${ARCH}.rpm"
  stage_files "$root"
  mkdir -p "$top"/{BUILD,RPMS,SOURCES,SPECS,SRPMS}
  # The files are laid out already: the spec only lists them. No stripping and no dependency scan (the program is one file made by
  # Native AOT, which is not to be touched, and the libraries are those of the system it finds at run time).
  cat >"$top/SPECS/ohmatrix.spec" <<SPEC
Name: ohmatrix
Version: $OHM_VERSION
Release: 1
Summary: A Matrix client
License: Proprietary
BuildArch: $ARCH
AutoReqProv: no
Requires: fontconfig, libX11, libicu
Recommends: vlc-libs, gstreamer1-plugins-good, gstreamer1-plugins-bad-free, libnice-gstreamer1, opus
%global debug_package %{nil}
%global __os_install_post %{nil}
%define _build_id_links none

%description
OhMatrix is a client for Matrix, the open protocol for chat.

%install
mkdir -p %{buildroot}
cp -a $root/. %{buildroot}/

%files
/opt/ohmatrix
/usr/bin/ohmatrix
/usr/share/applications/ohmatrix.desktop
/usr/share/icons/hicolor/*/apps/ohmatrix.png
SPEC
  rpmbuild --quiet --define "_topdir $top" --target "$ARCH" -bb "$top/SPECS/ohmatrix.spec"
  built=$(find "$top/RPMS" -name '*.rpm' -type f | head -n1)
  [ -n "$built" ] || die "rpmbuild finished but there is no .rpm"
  cp "$built" "$name"
  ok "$name ($(du -h "$name" | cut -f1), sha256 $(sha256sum "$name" | cut -d' ' -f1))"
}

make_appimage() {
  local app="$work/OhMatrix.AppDir" tool="$OHM_TOOLS/appimagetool-$APPIMAGETOOL_VERSION-$ARCH.AppImage" sum name="$dir/OhMatrix_linux_${OHM_VERSION}_${ARCH}.AppImage"
  sum=APPIMAGETOOL_SHA256_$ARCH
  if [ ! -x "$tool" ]; then
    download "https://github.com/AppImage/appimagetool/releases/download/$APPIMAGETOOL_VERSION/appimagetool-$ARCH.AppImage" "$tool" "${!sum}"
    chmod +x "$tool"
  fi
  mkdir -p "$app/usr/bin"
  cp "$AVALONIA_PUBLISH_DIR"/* "$app/usr/bin/"
  chmod 755 "$app/usr/bin/OhMatrix.Desktop"
  cp "$AVALONIA_ICON_DIR/icon.png" "$app/ohmatrix.png"
  desktop_entry OhMatrix.Desktop >"$app/ohmatrix.desktop"
  # The program finds its libraries next to itself, so it needs no environment: AppRun only starts it.
  cat >"$app/AppRun" <<'RUN'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
exec "$here/usr/bin/OhMatrix.Desktop" "$@"
RUN
  chmod 755 "$app/AppRun"
  # No FUSE is needed to make it (a container has none): the tool unpacks itself and runs.
  ARCH=$ARCH APPIMAGE_EXTRACT_AND_RUN=1 "$tool" --no-appstream "$app" "$name" >"$OHM_OUT/logs/appimagetool.log" 2>&1 ||
    { tail -n 30 "$OHM_OUT/logs/appimagetool.log" >&2; die "appimagetool failed"; }
  ok "$name ($(du -h "$name" | cut -f1), sha256 $(sha256sum "$name" | cut -d' ' -f1))"
}

mkdir -p "$OHM_OUT/logs"
step "packages"
make_deb
make_rpm
make_appimage
step "done"
