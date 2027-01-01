# Builds the two files of a release. New users get the installer; the in-app
# updater downloads the zip and looks for exactly its name, so both are needed.
# The version and the installer id come from GoodbyeAhmetWPF.csproj.
# Needs Inno Setup 6: winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'GoodbyeAhmetWPF.csproj'
$settings = [xml](Get-Content $project)
$version = $settings.SelectSingleNode('//Version').InnerText
$installerId = $settings.SelectSingleNode('//InstallerId').InnerText
$compiler = "$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles |
    ForEach-Object { Join-Path $_ 'Inno Setup 6\ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { throw 'Inno Setup 6 was not found.' }
$out = Join-Path $PSScriptRoot 'publish'
$files = Join-Path $out "GoodbyeAhmet-WPF-v$version-win-x64"
$zip = "$files.zip"
$setup = Join-Path $out "GoodbyeAhmet-Setup-v$version.exe"

foreach ($old in $files, $zip, $setup) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $files `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Compress-Archive -Path (Join-Path $files '*') -DestinationPath $zip

& $compiler /Qp "/DVersion=$version" "/DInstallerId=$installerId" "/DFiles=$files" (Join-Path $PSScriptRoot 'installer\setup.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be built.' }

Write-Host "`nPackages:`n  $setup`n  $zip"
Write-Host "Publish it with: gh release create v$version `"$setup`" `"$zip`" --title `"GoodbyeAhmet WPF v$version`""
