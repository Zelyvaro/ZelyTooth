<p align="center"><img src="assets/zelytooth-256.png" width="128" alt="ZelyTooth"></p>

# ZelyTooth

Ton téléphone Android, branché en USB ou sur le même Wi-Fi, devient la clé Bluetooth de ton PC : les manettes, claviers et souris connectés en Bluetooth au téléphone sont utilisables sur le PC, avec une latence minimale.

- **Manettes** → manette Xbox 360 virtuelle (pilote [ViGEmBus](https://github.com/nefarius/ViGEmBus)), reconnue par tous les jeux.
- **Chaque modèle reconnu** (Xbox, PlayStation, Switch, 8BitDo, GameSir…), toutes les touches, vibrations comprises.
- **Réglages par manette** sur le PC et dans l'appli du téléphone : vibrations, zones mortes, A/B, couleur et luminosité, LED joueur, batterie avec alerte.
- **Claviers et souris** → clavier et souris Windows.
- **Enceintes Bluetooth** : une enceinte ou un casque connecté au téléphone reçoit le son du PC (la sortie du PC se coupe pendant ce temps, ses touches de volume règlent l'enceinte).
- **Sans câble** : sur le même réseau, le PC passe par le Wi-Fi (débogage sans fil d'Android) ; l'USB reprend la main dès qu'il est branché. Le mode Wi-Fi demande une bonne connexion (signal fort, 5 GHz si possible) ; sinon, garder le câble.
- Aucun root : le logiciel Windows lance un petit service sur le téléphone par ADB (débogage USB ou sans fil).

## Installation
1. Télécharger `ZelyTooth-Windows-x64-Setup.exe` dans les [releases](https://github.com/PrimeSyntaxTiktok/ZelyTooth/releases/latest).
2. Activer le débogage USB sur le téléphone, le brancher et accepter l'autorisation.
3. Connecter la manette au téléphone en Bluetooth.
4. Sans câble : après un premier branchement en USB, accepter « Autoriser le débogage sans fil sur ce réseau » sur le téléphone, puis débrancher. Il faut une bonne connexion Wi-Fi.

## Structure
- `apps/android` : appli du téléphone (Java) et service lancé par ADB.
- `apps/windows/ZelyTooth` : logiciel Windows (WPF, .NET 8).
- `packaging/windows` : installeur (Inno Setup).
