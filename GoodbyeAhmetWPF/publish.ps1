# Builds the release package. The in-app updater looks for exactly this file
# name, and for the version set in GoodbyeAhmetWPF.csproj.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'GoodbyeAhmetWPF.csproj'
$version = ([xml](Get-Content $project)).SelectSingleNode('//Version').InnerText
$out = Join-Path $PSScriptRoot 'publish'
$files = Join-Path $out "GoodbyeAhmet-WPF-v$version-win-x64"
$zip = "$files.zip"

foreach ($old in $files, $zip) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $files `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Compress-Archive -Path (Join-Path $files '*') -DestinationPath $zip
Write-Host "`nPackage: $zip"
Write-Host "Publish it with: gh release create v$version `"$zip`" --title `"GoodbyeAhmet WPF v$version`""
