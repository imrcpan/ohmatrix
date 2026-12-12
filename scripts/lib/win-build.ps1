#Requires -Version 7
# Run by build-win-<arch>.ps1, which gives the CPU the installer is for. The build itself is on a x64 machine for both: Rust, Native AOT and
# the MSVC tools build for the other CPU as well (a cross build), and the Inno Setup installer is made the same way for each. The result is
# checked: the program inside has to be for the CPU asked for.
param(
  [Parameter(Mandatory)][ValidateSet("x86_64", "aarch64")][string]$Arch,
  [string]$Version,
  [string]$ReleaseDir,
  [switch]$Check,
  [switch]$SkipSetup
)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$out = if ($env:OHM_OUT) { $env:OHM_OUT } else { Join-Path $root "build-out" }
$tools = if ($env:OHM_TOOLS) { $env:OHM_TOOLS } else { Join-Path $HOME ".ohmatrix-tools" }
if (-not $ReleaseDir) { $ReleaseDir = if ($env:OHM_RELEASE_DIR) { $env:OHM_RELEASE_DIR } else { Join-Path $HOME "release" } }

function Step($text) { [Console]::Error.WriteLine("`n==> $text [$(Get-Date -Format HH:mm:ss)]") }
function Ok($text) { [Console]::Error.WriteLine("  ok       $text") }
function Note($text) { [Console]::Error.WriteLine("  ..       $text") }
function Warn($text) { [Console]::Error.WriteLine("  warning  $text") }
function Die($text) { [Console]::Error.WriteLine("  error    $text"); exit 1 }
$missing = 0
function Missing($text) { $script:missing++; [Console]::Error.WriteLine("  missing  $text") }
function Have($name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }
function AddPath($dir) { if (Test-Path $dir) { $env:PATH = "$dir$([IO.Path]::PathSeparator)$env:PATH" } }

# The versions are the ones of lib/versions.sh (one place for them).
$pinned = @{}
foreach ($line in Get-Content (Join-Path $PSScriptRoot "versions.sh")) {
  if ($line -match '^([A-Z_]+)=([^\s#]+)') { $pinned[$Matches[1]] = $Matches[2] }
}
foreach ($k in "NODE_VERSION", "NODE_MIN_MAJOR", "PNPM_VERSION", "RUST_TOOLCHAIN", "RUST_RELEASE_PROFILE", "RUST_RELEASE_CODEGEN_UNITS") { if (-not $pinned[$k]) { Die "$k is not in lib/versions.sh" } }

if (-not $IsWindows) { Die "this builds the Windows installer and must run on Windows (this is $([Environment]::OSVersion.Platform))" }
if (-not $Check) {
  if (-not $Version) { Die "-Version is needed (like -Version 1.2.3)" }
  if ($Version -notmatch '^\d+\.\d+\.\d+$') { Die "the version must look like 1.2.3, not '$Version'" }
}
$triple = @{ x86_64 = "x86_64-pc-windows-msvc"; aarch64 = "aarch64-pc-windows-msvc" }[$Arch]
$rid = @{ x86_64 = "win-x64"; aarch64 = "win-arm64" }[$Arch]
$machine = @{ x86_64 = 0x8664; aarch64 = 0xAA64 }[$Arch] # the CPU field of a program's header
$hostCpu = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "x64" }
$hostTriple = if ($hostCpu -eq "arm64") { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" }
New-Item -ItemType Directory -Force $out, $tools | Out-Null

# Visual Studio's C++ tools: Rust links with them. A cross build for ARM64 needs the ARM64 ones as well.
function Find-VisualStudio([string]$component) {
  $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/Installer/vswhere.exe"
  if (-not (Test-Path $vswhere)) { return $null }
  $found = & $vswhere -latest -products * -requires $component -property installationPath
  if ($found) { return ($found | Select-Object -First 1) }
  return $null
}
$msvcComponents = @("Microsoft.VisualStudio.Component.VC.Tools.x86.x64")
if ($Arch -eq "aarch64") { $msvcComponents += "Microsoft.VisualStudio.Component.VC.Tools.ARM64" }

Step "resources"
Note "building for $Arch ($triple) on a $hostCpu machine; the build output goes to $out"

Step "tools"
if (-not $SkipSetup) { AddPath (Join-Path $tools "node"); AddPath (Join-Path $tools "pnpm") }
AddPath (Join-Path $HOME ".cargo/bin")
$env:PNPM_HOME = Join-Path $tools "pnpm"

# Node: one that is installed and new enough is reused, or the pinned one is unpacked into the tools folder.
$nodeMajor = if (Have node) { [int](((node -v) -replace '^v', '').Split('.')[0]) } else { 0 }
if ($nodeMajor -ge [int]$pinned.NODE_MIN_MAJOR) { Ok "node $(node -v)" }
elseif ($SkipSetup -or $Check) { Missing "node $($pinned.NODE_MIN_MAJOR) or newer" }
else {
  $zip = Join-Path $tools "node.zip"; $name = "node-v$($pinned.NODE_VERSION)-win-$hostCpu"
  Invoke-WebRequest "https://nodejs.org/dist/v$($pinned.NODE_VERSION)/$name.zip" -OutFile $zip -UseBasicParsing
  Remove-Item (Join-Path $tools "node") -Recurse -Force -ErrorAction SilentlyContinue
  Expand-Archive $zip $tools -Force; Rename-Item (Join-Path $tools $name) (Join-Path $tools "node"); Remove-Item $zip
  AddPath (Join-Path $tools "node"); Ok "node $(node -v) (in $tools)"
}

# pnpm: the pinned version, from npm into the tools folder when the installed one is another.
$pnpmNow = if (Have pnpm) { (pnpm -v) } else { "" }
if ($pnpmNow -eq $pinned.PNPM_VERSION) { Ok "pnpm $pnpmNow" }
elseif ($SkipSetup -or $Check) { if ($pnpmNow) { Note "pnpm $pnpmNow is installed, $($pinned.PNPM_VERSION) is the pinned one" } else { Missing "pnpm $($pinned.PNPM_VERSION)" } }
elseif (Have node) {
  npm install -g "pnpm@$($pinned.PNPM_VERSION)" --prefix (Join-Path $tools "pnpm") --no-audit --no-fund | Out-Null
  if ($LASTEXITCODE -ne 0) { Die "could not install pnpm" }
  AddPath (Join-Path $tools "pnpm"); Ok "pnpm $(pnpm -v) (in $tools)"
}

# Rust: the pinned toolchain, with the standard library of the CPU asked for.
if (-not (Have rustup)) {
  if ($SkipSetup -or $Check) { Missing "rustup" }
  else {
    $init = Join-Path $tools "rustup-init.exe"
    Invoke-WebRequest "https://static.rust-lang.org/rustup/dist/$hostTriple/rustup-init.exe" -OutFile $init -UseBasicParsing
    & $init -y --default-toolchain none --profile minimal --no-modify-path
    if ($LASTEXITCODE -ne 0) { Die "could not install rustup" }
    AddPath (Join-Path $HOME ".cargo/bin")
  }
}
if (Have rustup) {
  $installed = (rustup toolchain list) -join "`n"
  $targets = if ($installed -match [regex]::Escape($pinned.RUST_TOOLCHAIN)) { (rustup target list --installed --toolchain $pinned.RUST_TOOLCHAIN) -join "`n" } else { "" }
  if ($targets -match [regex]::Escape($triple)) { Ok "rust $($pinned.RUST_TOOLCHAIN) for $triple" }
  elseif ($SkipSetup -or $Check) { Missing "rust $($pinned.RUST_TOOLCHAIN) with the target $triple" }
  else {
    rustup toolchain install $pinned.RUST_TOOLCHAIN --profile minimal --target $triple --no-self-update
    if ($LASTEXITCODE -ne 0) { Die "could not install the Rust toolchain" }
    Ok "rust $($pinned.RUST_TOOLCHAIN) for $triple"
  }
}

foreach ($component in $msvcComponents) {
  $at = Find-VisualStudio $component
  if ($at) { Ok "Visual Studio C++ tools ($($component.Split('.')[-1])) in $at"; continue }
  if ($SkipSetup -or $Check) { Missing "the Visual Studio component $component"; continue }
  # With no ARM64 tools the cross build cannot link: they are added to the Visual Studio there is (it takes a few minutes).
  $any = Find-VisualStudio "Microsoft.VisualStudio.Component.VC.Tools.x86.x64"
  $installer = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/Installer/setup.exe"
  if (-not $any -or -not (Test-Path $installer)) { Die "Visual Studio with the C++ tools is needed (the workload 'Desktop development with C++'); $component is missing" }
  Note "adding $component to Visual Studio"
  $p = Start-Process $installer -ArgumentList "modify", "--installPath", "`"$any`"", "--add", $component, "--quiet", "--norestart", "--noUpdateInstaller" -Wait -PassThru
  if ($p.ExitCode -notin 0, 3010) { Die "Visual Studio did not add $component (exit code $($p.ExitCode))" }
  if (-not (Find-VisualStudio $component)) { Die "$component is still missing after the installer ran" }
  Ok "added $component"
}

# The .NET SDK builds the app (Native AOT); it is not installed here.
$dotnetOk = $false
if (Have dotnet) { $dotnetOk = [version](((dotnet --version) -split '-')[0]) -ge [version]"11.0.0" }
if ($dotnetOk) { Ok "dotnet $(dotnet --version)" } else { Missing "the .NET SDK 11 (https://dotnet.microsoft.com/download/dotnet/11.0; not installed by this script)" }

# bash (the one of Git for Windows) runs src/rust/build-native.sh, which builds the Matrix SDK library.
$bash = (Get-Command bash -ErrorAction SilentlyContinue).Source
foreach ($candidate in @("$env:ProgramFiles/Git/bin/bash.exe", "$env:ProgramFiles/Git/usr/bin/bash.exe")) { if (-not $bash -and (Test-Path $candidate)) { $bash = $candidate } }
if ($bash) { Ok "bash ($bash)" } else { Missing "bash (Git for Windows)" }

# Inno Setup makes the installer. A machine that has none gets it from Chocolatey (the runners of GitHub have it).
function Find-Inno {
  $found = Get-Command iscc -ErrorAction SilentlyContinue
  if ($found) { return $found.Source }
  foreach ($dir in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA/Programs")) {
    $candidate = Join-Path $dir "Inno Setup 6/ISCC.exe"
    if (Test-Path $candidate) { return $candidate }
  }
  return $null
}
$iscc = Find-Inno
if (-not $iscc -and -not $SkipSetup -and -not $Check -and (Have choco)) {
  Note "installing Inno Setup"
  choco install innosetup -y --no-progress | Out-Null
  $iscc = Find-Inno
}
if ($iscc) { Ok "Inno Setup ($iscc)" } else { Missing "Inno Setup (choco install innosetup)" }

if ($Check) {
  Step "result"
  if ($missing -eq 0) { Ok "everything is in place"; exit 0 }
  [Console]::Error.WriteLine("  $missing thing(s) missing: run without -Check to install them")
  exit 1
}
if ($missing -gt 0) { Die "$missing thing(s) missing (run without -SkipSetup to install them)" }
foreach ($tool in "node", "pnpm", "cargo", "dotnet") { if (-not (Have $tool)) { Die "$tool is needed (run without -SkipSetup)" } }

function Run([string]$label, [scriptblock]$block) {
  Step $label
  $global:LASTEXITCODE = 0
  & $block
  if ($LASTEXITCODE -ne 0) { Die "$label failed (exit code $LASTEXITCODE)" }
}

Set-Location $root
$env:RUSTUP_TOOLCHAIN = $pinned.RUST_TOOLCHAIN
$env:CARGO_TARGET_DIR = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $out "cargo-target-desktop" }
# One codegen unit, as for the Android library: the whole crate is optimised at once, so the library is smaller.
$env:CARGO_PROFILE_DIST_CODEGEN_UNITS = $pinned.RUST_RELEASE_CODEGEN_UNITS
$icons = Join-Path $out "icons"
$publish = Join-Path $out "avalonia-publish-$Arch"

Run "install dependencies" { pnpm install --frozen-lockfile --filter '@ohmatrix/tauri...' }
Run "app icon from logo/colorful/1.svg" { node src/apps/tauri/scripts/makeIcons.mjs $icons }

# The library of the SDK for the target, and its bindings, into src/avalonia/OhMatrix.MatrixSdk/native. What an earlier build for another
# target left there is taken away first: the project copies every library it finds.
$native = Join-Path $root "src/avalonia/OhMatrix.MatrixSdk/native"
Get-ChildItem $native -Include "*.so", "*.dylib", "*.dll" -File -ErrorAction SilentlyContinue | Remove-Item -Force
Run "Matrix SDK library ($Arch, $($pinned.RUST_RELEASE_PROFILE))" {
  & $bash (Join-Path $root "src/rust/build-native.sh").Replace("\", "/") --profile $pinned.RUST_RELEASE_PROFILE --target $triple --work (Join-Path $out "sdk-native-$Arch").Replace("\", "/")
}

Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
Run "publish the app ($rid, Native AOT)" {
  Push-Location (Join-Path $root "src/avalonia")
  try { dotnet publish OhMatrix.Desktop -c Release -r $rid "-p:Version=$Version" -p:DebugType=none -p:GenerateDocumentationFile=false -o $publish }
  finally { Pop-Location }
}
Get-ChildItem $publish -File | Where-Object { $_.Extension -in ".pdb", ".xml" } | Remove-Item -Force
$exe = Join-Path $publish "OhMatrix.Desktop.exe"
if (-not (Test-Path $exe)) { Die "dotnet publish finished but there is no program in $publish" }
if (-not (Test-Path (Join-Path $publish "matrix_sdk_ffi.dll"))) { Die "the Matrix SDK library is not in $publish" }

# The program has to be for the CPU asked for (its header says which: a PE file's machine field).
function Machine-Of([string]$file) {
  $bytes = [IO.File]::ReadAllBytes($file)
  return [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 4)
}
foreach ($file in "OhMatrix.Desktop.exe", "matrix_sdk_ffi.dll") {
  $cpu = Machine-Of (Join-Path $publish $file)
  if ($cpu -ne $machine) { Die ("$file is for CPU 0x{0:X4}, not for $Arch (0x{1:X4})" -f $cpu, $machine) }
}
Ok "the program and the Matrix SDK library are $Arch programs"

Step "the installer"
$dir = Join-Path $ReleaseDir "win"
New-Item -ItemType Directory -Force $dir | Out-Null
$base = "OhMatrix_win_${Version}_$Arch"
$allowed = if ($Arch -eq "aarch64") { "arm64" } else { "x64compatible" }
$script = Join-Path $out "ohmatrix-$Arch.iss"
# Per user, as the old installer was: no administrator is asked for, and the program goes to the person's own Programs folder.
@"
[Setup]
AppId={{B6A2D3C4-5E1F-4A7B-9C8D-0E1F2A3B4C5D}
AppName=OhMatrix
AppVersion=$Version
AppPublisher=OhMatrix
DefaultDirName={autopf}\OhMatrix
DefaultGroupName=OhMatrix
PrivilegesRequired=lowest
ArchitecturesAllowed=$allowed
ArchitecturesInstallIn64BitMode=$allowed
OutputDir=$dir
OutputBaseFilename=$base
SetupIconFile=$icons\icon.ico
UninstallDisplayIcon={app}\OhMatrix.Desktop.exe
Compression=lzma2
SolidCompression=yes
DisableProgramGroupPage=yes
WizardStyle=modern

[Files]
Source: "$publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\OhMatrix"; Filename: "{app}\OhMatrix.Desktop.exe"
Name: "{autodesktop}\OhMatrix"; Filename: "{app}\OhMatrix.Desktop.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop icon"; Flags: unchecked

[Run]
Filename: "{app}\OhMatrix.Desktop.exe"; Description: "Start OhMatrix"; Flags: nowait postinstall skipifsilent
"@ | Set-Content -Path $script -Encoding utf8
Run "Inno Setup ($Arch)" { & $iscc /Q $script }
$target = Join-Path $dir "$base.exe"
if (-not (Test-Path $target)) { Die "Inno Setup finished but there is no $target" }
Ok ("{0} ({1:N1} MB, sha256 {2})" -f $target, ((Get-Item $target).Length / 1MB), (Get-FileHash $target -Algorithm SHA256).Hash.ToLower())
Step "done"
exit 0
