# ZelyTooth

Le téléphone branché en USB sert de « clé Bluetooth » au PC : les manettes, claviers et souris Bluetooth connectés au téléphone sont relayés au PC (manette → Xbox 360 virtuelle via ViGEmBus, clavier / souris → SendInput).

## Fonctionnement
- `apps/android` (Java, sans dépendance) : un seul APK `com.primesyntax.zelytooth` qui contient
  - l'appli compagnon (état PC + appareils Bluetooth) ;
  - le service `server/Server.java`, lancé **par le PC** via `adb shell CLASSPATH=/data/local/tmp/zelytooth.apk app_process / com.primesyntax.zelytooth.server.Server <version>`. Droits « shell » d'ADB : lecture de `/dev/input/event*` sans root, `getevent -i` pour décrire les appareils, `EVIOCGRAB` (via `Os.ioctlInt` par réflexion) pour l'exclusivité. Pas de R8 (la classe doit rester intacte).
  - Le service écoute `localabstract:zelytooth`, une session puis il s'arrête. Il prévient l'appli par `am broadcast` (permission DUMP).
- `apps/windows/ZelyTooth` (WPF .NET 8) : boucle ADB → push de l'APK → lancement du service → `adb forward tcp:0` → lecture du flux. Les paquets sont appliqués sur le fil réseau (pas d'interface au milieu). Protocole décrit en tête de `Session.java`.
- Réglages par manette : le PC est la référence (`%LOCALAPPDATA%\ZelyTooth\manettes.json`, clé `vendor:product:uniq`). L'appli écrit ses changements dans `Android/data/com.primesyntax.zelytooth/files/edits/`, le service les lit et les envoie au PC (EDIT), qui renvoie les réglages complets (SETTINGS) ; l'appli les reçoit par le broadcast (`pads`).
- Batterie : `InputDevice.getBatteryState()` (DualShock, DualSense…) sinon la pile Bluetooth (`BtBattery.java` : `ActivityThread.initializeMainlineModules()` + boucle principale + `BluetoothAdapter.createAdapter` au nom de `com.android.shell`, puis `getBatteryLevel`). Indispensable pour la manette Xbox Series en Bluetooth basse consommation (pas de batterie côté noyau). Lumières : `LightsManager` (pas de lumière pilotable sur les Xbox).
- Diagnostic sur le téléphone : `adb shell CLASSPATH=<apk> app_process / com.primesyntax.zelytooth.server.Server --probe`.
- Logo ZT (grille 100 × 100, Z en dégradé + T blanc qui partagent la barre du haut) : `scripts/make-icons.py` pour les icônes PC, `drawable/ic_zelytooth(_mono).xml` pour Android. Animation de démarrage : `Logo.cs` + `Splash.cs` (PC) et `SplashView.java` (téléphone), mêmes temps des deux côtés.
- Manette Xbox en Bluetooth sur le Redmi (045e:0b13, hid-generic) : boutons 0x130-0x13e, stick droit Z/RZ, gâchettes BRAKE/GAS 0-1023, 0xa7 = Partage.

## Releases
- Dépôt public `PrimeSyntaxTiktok/ZelyTooth`. Chaque mise à jour : `release-notes/vX.Y.Z.md` puis `python scripts/release.py X.Y.Z` (compile tout en local, commit, tag, push, release avec `ZelyTooth-Windows-x64-Setup.exe` + `ZelyTooth-Android.apk`, plus le même installeur sous le nom `Relais-Windows-x64-Setup.exe` pour les Relais 0.1.0 encore installés). Dépôt renommé de Relais en ZelyTooth le 2026-12-22 (GitHub redirige l'ancien nom).
- Le logiciel installé se met à jour seul (`Updater.cs`) : vérifie l'empreinte SHA-256 donnée par GitHub et n'installe que lorsqu'aucun appareil n'est relayé.

## Poste local
- Compilation APK : `JAVA_HOME=%USERPROFILE%\dev-tools\jdk17`, `apps/android/gradlew.bat assembleRelease` puis copie dans `dist/payload/zelytooth.apk` (le csproj l'embarque avec `dist/payload/adb/`).
- Installeur : `powershell -File scripts/package-windows.ps1` → `artifacts/ZelyTooth-Windows-x64-Setup.exe` (Inno Setup 6 installé par winget dans `%LOCALAPPDATA%\Programs\Inno Setup 6`, installation par utilisateur dans `%LOCALAPPDATA%\Programs\ZelyTooth`, démarrage avec Windows coché par défaut).
- `signing/` (hors dépôt) : `relais-release.jks` (alias `relais`, noms d'avant le renommage, à garder) + `android.properties`, créés le 2026-12-22. Ne jamais régénérer.
- `adb install` marche maintenant sur le Redmi ; si un téléphone le refuse, le logiciel dépose l'APK dans `Download/ZelyTooth.apk`.
- Tester : quitter d'abord le ZelyTooth installé (sinon deux logiciels prennent la manette), lancer `apps/windows/ZelyTooth/bin/Release/.../ZelyTooth.exe` et n'arrêter que son PID.
- ViGEmBus est déjà installé sur le PC.
