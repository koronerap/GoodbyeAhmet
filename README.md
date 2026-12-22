<h1>Goodbye Ahmet</h1>

This application works using the GoodbyeDPI application. Its main purpose is to hide the GoodbyeDPI application interface from the taskbar and make it a Tray icon.

<h2>How to use?</h2>
<ol>
<li>Download <b>GoodbyeAhmet-WPF-v*-win-x64.zip</b> from <a href="https://github.com/koronerap/GoodbyeAhmet/releases">Releases</a> and extract it. .NET does not need to be installed.</li>
<li>Run <b>GoodbyeAhmetWPF.exe</b> and accept the administrator prompt.</li>
<li>Press the power button. If some sites do not open, press <b>Find best</b> to test every profile on your connection.</li>
</ol>

<h2>Android</h2>
<ol>
<li>Download <b>GoodbyeAhmet-Android-v*.apk</b> from <a href="https://github.com/koronerap/GoodbyeAhmet/releases">Releases</a> on the phone and open it. Android asks once for permission to install apps from this source. Android 7.0 or newer is needed.</li>
<li>If version 1.0.0 is installed, uninstall it first: it was signed with a different key.</li>
<li>Press the power button and accept the VPN request. If some sites do not open, press <b>Find best</b>.</li>
</ol>

The app uses Android's VPN interface on the phone itself; there is no VPN server. If a banking app refuses to work while a VPN is on, add it under Settings, <b>Apps that skip the VPN</b>. New versions are installed from GitHub Releases; on Android 12 and newer this can happen in the background.

<h2>Releasing (Windows)</h2>

Raise <code>Version</code> in <code>GoodbyeAhmetWPF/GoodbyeAhmetWPF.csproj</code>, run <code>GoodbyeAhmetWPF/publish.ps1</code>, and attach the zip to a GitHub release without renaming it. Installed copies update themselves from there.

<h2>Releasing (Android)</h2>

Raise <code>ApplicationDisplayVersion</code> and <code>ApplicationVersion</code> in <code>GoodbyeAhmet.Mobile/GoodbyeAhmet.Mobile.csproj</code>, run <code>GoodbyeAhmet.Mobile/publish.ps1 -Keystore path</code>, and attach the APK to a GitHub release without renaming it. Always sign with the same key: Android refuses an update signed with another one.

<h2>Credits</h2>

GoodbyeDPI GitHub: https://github.com/ValdikSS/GoodbyeDPI

Project Logo: Ainul Muttakin.
