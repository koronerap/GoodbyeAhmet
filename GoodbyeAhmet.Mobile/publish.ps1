# Builds the signed release package. The in-app updater looks for exactly this
# file name, and Android installs an update only if it carries the same
# signature as the installed copy, so always sign with the same key.
#
#   ./publish.ps1 -Keystore C:\path\goodbyeahmet.keystore
#
# The password is asked for and is not saved.
param(
    [Parameter(Mandatory)][string]$Keystore,
    [string]$Alias = 'goodbyeahmet',
    [string]$AndroidSdk = 'C:\Android\sdk',
    [string]$Jdk = (Get-ChildItem 'C:\Program Files\Microsoft\jdk-21*' -Directory | Select-Object -Last 1).FullName
)
$ErrorActionPreference = 'Stop'
$Keystore = (Resolve-Path $Keystore).Path
$project = Join-Path $PSScriptRoot 'GoodbyeAhmet.Mobile.csproj'
$version = ([xml](Get-Content $project)).SelectSingleNode('//ApplicationDisplayVersion').InnerText
$out = Join-Path $PSScriptRoot 'publish'
$apk = Join-Path $out "GoodbyeAhmet-Android-v$version.apk"
# Never pick up a package signed earlier with another key.
Remove-Item (Join-Path $PSScriptRoot 'bin\Release\net10.0-android\*-Signed.apk'), (Join-Path $out 'build\*.apk') -ErrorAction SilentlyContinue
$secure = Read-Host 'Keystore password' -AsSecureString
$env:GA_KEY_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))

# global.json, which picks the SDK that has the Android workload, is found from the current folder.
Push-Location $PSScriptRoot
try {
    dotnet publish $project -c Release -o (Join-Path $out 'build') -p:AndroidSdkDirectory=$AndroidSdk "-p:JavaSdkDirectory=$Jdk" `
        -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$Keystore -p:AndroidSigningKeyAlias=$Alias `
        -p:AndroidSigningStorePass=env:GA_KEY_PASSWORD -p:AndroidSigningKeyPass=env:GA_KEY_PASSWORD
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
}
finally { Pop-Location; Remove-Item Env:GA_KEY_PASSWORD }

Copy-Item (Join-Path $out 'build\com.goodbyeahmet.dpi-Signed.apk') $apk -Force
$env:JAVA_HOME = $Jdk
$apksigner = Get-ChildItem (Join-Path $AndroidSdk 'build-tools\*\apksigner.bat') | Select-Object -Last 1
$certs = & $apksigner.FullName verify --print-certs $apk
if ($LASTEXITCODE -ne 0 -or ($certs -match 'CN=Android Debug')) { Remove-Item $apk; throw 'The package is not signed with the release key.' }
$certs | Select-String 'certificate (DN|SHA-256)'
Write-Host "`nPackage: $apk"
Write-Host "Publish it with: gh release create android-v$version `"$apk`" --title `"GoodbyeAhmet Android v$version`" --latest=false"
