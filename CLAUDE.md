# Relais

Le téléphone branché en USB sert de « clé Bluetooth » au PC : les manettes, claviers et souris Bluetooth connectés au téléphone sont relayés au PC (manette → Xbox 360 virtuelle via ViGEmBus, clavier / souris → SendInput).

## Fonctionnement
- `apps/android` (Java, sans dépendance) : un seul APK `com.primesyntax.relais` qui contient
  - l'appli compagnon (état PC + appareils Bluetooth) ;
  - le service `server/Server.java`, lancé **par le PC** via `adb shell CLASSPATH=/data/local/tmp/relais.apk app_process / com.primesyntax.relais.server.Server <version>`. Droits « shell » d'ADB : lecture de `/dev/input/event*` sans root, `getevent -i` pour décrire les appareils, `EVIOCGRAB` (via `Os.ioctlInt` par réflexion) pour l'exclusivité. Pas de R8 (la classe doit rester intacte).
  - Le service écoute `localabstract:relais`, une session puis il s'arrête. Il prévient l'appli par `am broadcast` (permission DUMP).
- `apps/windows/Relais` (WPF .NET 8) : boucle ADB → push de l'APK → lancement du service → `adb forward tcp:0` → lecture du flux. Les paquets sont appliqués sur le fil réseau (pas d'interface au milieu). Protocole décrit en tête de `Session.java`.
- Manette Xbox en Bluetooth sur le Redmi (045e:0b13, hid-generic) : boutons 0x130-0x13e, stick droit Z/RZ, gâchettes BRAKE/GAS 0-1023, 0xa7 = Partage.

## Poste local
- Compilation APK : `JAVA_HOME=%USERPROFILE%\dev-tools\jdk17`, `apps/android/gradlew.bat assembleRelease` puis copie dans `dist/payload/relais.apk` (le csproj l'embarque avec `dist/payload/adb/`).
- Installeur : `powershell -File scripts/package-windows.ps1` → `artifacts/Relais-Windows-x64-Setup.exe` (Inno Setup 6 installé par winget dans `%LOCALAPPDATA%\Programs\Inno Setup 6`, installation par utilisateur dans `%LOCALAPPDATA%\Programs\Relais`, démarrage avec Windows coché par défaut).
- `signing/` (hors dépôt) : `relais-release.jks` + `android.properties`, créés le 2026-12-22. Ne jamais régénérer.
- Le Redmi refuse `adb install` (« Installer via USB » désactivé) : le logiciel dépose alors l'APK dans `Download/Relais.apk`.
- ViGEmBus est déjà installé sur le PC.
