# Builds EasyTier's library for Android from its released source. Needed only to
# move to another EasyTier version; the built libraries are kept in the project.
#
#   ./native/build-easytier.ps1 -Ndk C:\path\to\ndk
#
# Needs Rust with the Android targets:
#   rustup target add aarch64-linux-android x86_64-linux-android
param(
    [Parameter(Mandatory)][string]$Ndk,
    [string]$Version = '2.7.2',
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) "easytier-$Version"),
    [string[]]$Abis = @('arm64-v8a', 'x86_64')
)
$ErrorActionPreference = 'Stop'
$targets = @{ 'arm64-v8a' = 'aarch64-linux-android'; 'x86_64' = 'x86_64-linux-android' }
$api = 24 # SupportedOSPlatformVersion in the project file
$bin = Join-Path $Ndk 'toolchains\llvm\prebuilt\windows-x86_64\bin'

if (-not (Test-Path (Join-Path $WorkDir 'Cargo.toml'))) {
    git -c core.longpaths=true clone --depth 1 --branch "v$Version" https://github.com/EasyTier/EasyTier.git $WorkDir
    if ($LASTEXITCODE -ne 0) { throw 'Clone failed.' }
}

# The protobuf compiler, in the version EasyTier's own build uses.
$protoc = Join-Path $WorkDir 'protoc'
if (-not (Test-Path $protoc)) {
    $zip = "$protoc.zip"
    Invoke-WebRequest 'https://github.com/protocolbuffers/protobuf/releases/download/v26.0-rc1/protoc-26.0-rc-1-win64.zip' -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip).Hash -ne '61D80FDD57B9EA1072625085CBAD085DD00310652EA494B8E38C6B76C9EE0516') { throw 'The protobuf compiler is not the expected file.' }
    Expand-Archive $zip $protoc
}
$env:PROTOC = Join-Path $protoc 'bin\protoc.exe'
$env:PROTOC_INCLUDE = Join-Path $protoc 'include'

# Leaves out what a room does not use, such as the KCP and QUIC proxies.
$manifest = Join-Path $WorkDir 'easytier-contrib\easytier-ffi\Cargo.toml'
$full = 'easytier = { workspace = true, default-features = true, features = ["tracing-log"] }'
$small = 'easytier = { workspace = true, default-features = false, features = ["tracing-log", "tun", "smoltcp", "ring-crypto", "zstd", "upnp", "icmp-proxy", "management", "endpoint-discovery", "extended-services", "tcp-hole-punch"] }'
$text = [IO.File]::ReadAllText($manifest)
if (-not $text.Contains($small)) {
    if (-not $text.Contains($full)) { throw "The dependency line in $manifest has changed; update this script." }
    [IO.File]::WriteAllText($manifest, $text.Replace($full, $small))
}

# EasyTier's own release settings optimize everything in one piece, which needs
# many minutes and several GB of memory. In pieces the library is a little larger.
$env:CARGO_PROFILE_RELEASE_LTO = 'off'
$env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS = '8'
$env:CARGO_BUILD_JOBS = '8'

# "powershell -File" passes a list as one text.
foreach ($abi in $Abis -split ",") {
    $target = $targets[$abi]
    $name = $target.Replace('-', '_')
    Set-Item "Env:CC_$name" (Join-Path $bin "$target$api-clang.cmd")
    Set-Item "Env:AR_$name" (Join-Path $bin 'llvm-ar.exe')
    Set-Item "Env:CARGO_TARGET_$($name.ToUpper())_LINKER" (Join-Path $bin "$target$api-clang.cmd")
    # Phones with 16 KB memory pages load only libraries aligned to them.
    Set-Item "Env:CARGO_TARGET_$($name.ToUpper())_RUSTFLAGS" '-C link-arg=-Wl,-z,max-page-size=16384'
    Push-Location $WorkDir
    try { cargo +stable build --release --locked --target $target -p easytier-ffi }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $abi." }

    $out = Join-Path $PSScriptRoot "lib\$abi"
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item (Join-Path $WorkDir "target\$target\release\libeasytier_ffi.so") $out -Force
}
Get-ChildItem (Join-Path $PSScriptRoot 'lib') -Recurse -File | Select-Object FullName, Length
