<h1>Goodbye Ahmet</h1>

This application works using the GoodbyeDPI application. Its main purpose is to hide the GoodbyeDPI application interface from the taskbar and make it a Tray icon.

<h2>How to use?</h2>
<ol>
<li>Download <b>GoodbyeAhmet-Setup-v*.exe</b> from <a href="https://github.com/koronerap/GoodbyeAhmet/releases">Releases</a> and run it. Windows may show a warning because it is not signed. .NET does not need to be installed.</li>
<li>Accept the administrator prompt, finish the setup and start the app.</li>
<li>Press the power button. If some sites do not open, press <b>Find best</b> to test every profile on your connection.</li>
</ol>

<h2>Android</h2>
<ol>
<li>Download <b>GoodbyeAhmet-Android-v*.apk</b> from <a href="https://github.com/koronerap/GoodbyeAhmet/releases">Releases</a> on the phone and open it. Android asks once for permission to install apps from this source. Android 7.0 or newer is needed.</li>
<li>If version 1.1.0 or older is installed, uninstall it first: it was signed with a different key.</li>
<li>Press the power button and accept the VPN request. If some sites do not open, press <b>Find best</b>.</li>
</ol>

The app uses Android's VPN interface on the phone itself; the bypass uses no VPN server. If a banking app refuses to work while a VPN is on, add it under Settings, <b>Apps that skip the VPN</b>. New versions are installed from GitHub Releases; on Android 12 and newer this can happen in the background.

<h2>Game rooms</h2>

Friends in the same room can play over the internet as if they were on one local network. Create a room, send its code to friends you trust, and use the address shown next to a player in the game. Windows and Android can share a room.

Members connect to each other directly when possible (green dot). Otherwise encrypted traffic passes through the project's relay server (orange dot), which adds latency.

<h2>Releasing (Windows)</h2>

Raise <code>Version</code> in <code>GoodbyeAhmetWPF/GoodbyeAhmetWPF.csproj</code>, run <code>GoodbyeAhmetWPF/publish.ps1</code>, and attach both the installer and the zip to a GitHub release without renaming them. The website links to the installer; installed copies update themselves from the zip. The script needs Inno Setup 6.

<h2>Releasing (Android)</h2>

Raise <code>ApplicationDisplayVersion</code> and <code>ApplicationVersion</code> in <code>GoodbyeAhmet.Mobile/GoodbyeAhmet.Mobile.csproj</code>, run <code>GoodbyeAhmet.Mobile/publish.ps1 -Keystore path</code>, and attach the APK to a GitHub release without renaming it. Always sign with the same key: Android refuses an update signed with another one.

<h2>Website</h2>

The source of <a href="https://goodbyeahmet.com">goodbyeahmet.com</a> is in <code>website</code>. Texts are in <code>website/locales</code>, one file per language. <code>node website/build.mjs</code> builds it into <code>website/dist</code>. GitHub Pages publishes it after a push to main and after every release, so the download links always lead to the newest version.

<h2>Credits</h2>

EasyTier (LGPL 3.0), used for game rooms: https://github.com/EasyTier/EasyTier

GoodbyeDPI GitHub: https://github.com/ValdikSS/GoodbyeDPI

Project Logo: Ainul Muttakin.
