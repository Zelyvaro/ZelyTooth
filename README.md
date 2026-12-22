<p align="center"><img src="assets/zelytooth-256.png" width="128" alt="ZelyTooth"></p>

# ZelyTooth

Ton téléphone Android branché en USB devient la clé Bluetooth de ton PC : les manettes, claviers et souris connectés en Bluetooth au téléphone sont utilisables sur le PC, avec une latence minimale.

- **Manettes** → manette Xbox 360 virtuelle (pilote [ViGEmBus](https://github.com/nefarius/ViGEmBus)), reconnue par tous les jeux.
- **Chaque modèle reconnu** (Xbox, PlayStation, Switch, 8BitDo, GameSir…), toutes les touches, vibrations comprises.
- **Réglages par manette** sur le PC et dans l'appli du téléphone : vibrations, zones mortes, A/B, couleur et luminosité, LED joueur, batterie avec alerte.
- **Claviers et souris** → clavier et souris Windows.
- Aucun root : le logiciel Windows lance un petit service sur le téléphone par ADB (débogage USB).

## Installation
1. Télécharger `ZelyTooth-Windows-x64-Setup.exe` dans les [releases](https://github.com/PrimeSyntaxTiktok/ZelyTooth/releases/latest).
2. Activer le débogage USB sur le téléphone, le brancher et accepter l'autorisation.
3. Connecter la manette au téléphone en Bluetooth.

## Structure
- `apps/android` : appli du téléphone (Java) et service lancé par ADB.
- `apps/windows/ZelyTooth` : logiciel Windows (WPF, .NET 8).
- `packaging/windows` : installeur (Inno Setup).
