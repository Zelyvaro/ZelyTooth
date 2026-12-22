# ZelyTooth

Le téléphone branché en USB sert de « clé Bluetooth » au PC : les manettes, claviers et souris Bluetooth connectés au téléphone sont relayés au PC (manette → Xbox 360 virtuelle via ViGEmBus, clavier / souris → SendInput).

## Fonctionnement
- `apps/android` (Java, sans dépendance) : un seul APK `com.primesyntax.zelytooth` qui contient
  - l'appli compagnon (état PC + appareils Bluetooth) ;
  - le service `server/Server.java`, lancé **par le PC** via `adb shell CLASSPATH=/data/local/tmp/zelytooth.apk app_process / com.primesyntax.zelytooth.server.Server <version>`. Droits « shell » d'ADB : lecture de `/dev/input/event*` sans root, `getevent -i` pour décrire les appareils, `EVIOCGRAB` (via `Os.ioctlInt` par réflexion) pour l'exclusivité. Pas de R8 (la classe doit rester intacte).
  - Le service écoute `localabstract:zelytooth`, une session puis il s'arrête. Il prévient l'appli par `am broadcast` (permission DUMP).
- `apps/windows/ZelyTooth` (WPF .NET 8) : boucle ADB → push de l'APK → lancement du service → `adb forward tcp:0` → lecture du flux. Les paquets sont appliqués sur le fil réseau (pas d'interface au milieu). Protocole décrit en tête de `Session.java`.
- Manette Xbox en Bluetooth sur le Redmi (045e:0b13, hid-generic) : boutons 0x130-0x13e, stick droit Z/RZ, gâchettes BRAKE/GAS 0-1023, 0xa7 = Partage.

## Releases
- Dépôt public `PrimeSyntaxTiktok/ZelyTooth`. Chaque mise à jour : `release-notes/vX.Y.Z.md` puis `python scripts/release.py X.Y.Z` (compile tout en local, commit, tag, push, release avec `ZelyTooth-Windows-x64-Setup.exe` + `ZelyTooth-Android.apk`).
- Le logiciel installé se met à jour seul (`Updater.cs`) : vérifie l'empreinte SHA-256 donnée par GitHub et n'installe que lorsqu'aucun appareil n'est relayé.

## Poste local
- Compilation APK : `JAVA_HOME=%USERPROFILE%\dev-tools\jdk17`, `apps/android/gradlew.bat assembleRelease` puis copie dans `dist/payload/zelytooth.apk` (le csproj l'embarque avec `dist/payload/adb/`).
- Installeur : `powershell -File scripts/package-windows.ps1` → `artifacts/ZelyTooth-Windows-x64-Setup.exe` (Inno Setup 6 installé par winget dans `%LOCALAPPDATA%\Programs\Inno Setup 6`, installation par utilisateur dans `%LOCALAPPDATA%\Programs\ZelyTooth`, démarrage avec Windows coché par défaut).
- `signing/` (hors dépôt) : `relais-release.jks` (alias `relais`, noms d'avant le renommage, à garder) + `android.properties`, créés le 2026-12-22. Ne jamais régénérer.
- Le Redmi refuse `adb install` (« Installer via USB » désactivé) : le logiciel dépose alors l'APK dans `Download/ZelyTooth.apk`.
- ViGEmBus est déjà installé sur le PC.
