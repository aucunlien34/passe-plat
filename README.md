# Passe-Plat

Transferts de fichiers à la maison entre PC Windows et téléphones (iPhone, Android), et téléphone utilisé comme scanner pour le PC. Même principe technique que « Les Baux Kinés » : hôte Windows léger (C# WinForms + WebView2, ~1 Mo), appli mobile servie par le PC et ajoutée à l'écran d'accueil (pas de store).

## Fonctionnement

- **Comptes** : chaque personne choisit un identifiant (son prénom par ex.), le même sur tous ses appareils. Les appareils s'annoncent avec une empreinte (SHA-256) de l'identifiant ; on ne voit que les appareils du même identifiant (casse, accents et espaces ignorés). Pas de mot de passe : contexte familial.
- **Découverte des PC** : annonce UDP en diffusion, port 47829, toutes les 30 s.
- **Échanges** : HTTP sur le port TCP 47830 (même port pour l'appli mobile et entre PC). Les fichiers circulent **en flux** dans les deux sens : aucune limite de taille (testé à 4,3 Gio, contenu vérifié par SHA-256), rien n'est chargé en mémoire, espace disque vérifié avant réception, fichier partiel caché supprimé si la connexion coupe, reprise par plages (`Range`) pour les téléchargements.
- **N'importe quel PC sert de relais** au téléphone, même celui d'un autre membre de la famille : il interroge les autres PC (`/pc/presence`) et relaie envois et téléchargements.
- **Boîte d'envoi** : un fichier pour un téléphone attend sur un PC (de préférence un PC du même compte) jusqu'à ce que le téléphone le récupère ; un fichier pour un PC éteint lui est poussé dès qu'il réapparaît. Nettoyage : 1 jour après récupération, 7 jours sans récupération.
- **Scan** : pages photographiées (rendu « document » optionnel) → PDF assemblé par le PC (JPEG intégrés tels quels), déposé dans le dossier des scans (Bureau par défaut). Le PC peut demander un scan : la demande s'affiche sur les téléphones du compte, le PDF s'ouvre à l'arrivée.
- **Nom fixe** `passe-plat.local` (mDNS) pour les téléphones ; adresse IP en secours (certains Android).
- Fermer la fenêtre laisse Passe-Plat dans la zone de notification (pour recevoir) ; lancement avec Windows en option (`/fond`).

## Construire

```
powershell -ExecutionPolicy Bypass -File host\build.ps1
```
Version dans `host/VERSION`. `PP_APP_ONLY=1` : application seule (sans installateur), `PP_DIST` : dossier de sortie.

## Publier

Changer `host/VERSION`, ajouter la section dans `CHANGELOG.md`, commiter, puis `host\release.ps1` (tag + push) : GitHub Actions construit l'installateur et l'archive portable et publie la release. Les applis installées proposent la mise à jour (archive portable, contrôle SHA-256).

## Tests

Variables : `PP_DATA_DIR` (instance isolée, écoute sur 127.0.0.1 seulement), `PP_TCP`, `PP_UDP`, `PP_ANNOUNCE` (« 127.0.0.1:port,… »), `PP_DOWNLOADS`, `PP_DESKTOP`, `PP_MDNS_NAME`, `PP_TEST_HORS_ECRAN=1` (fenêtre hors écran pour les captures), `PP_UPDATE_URL`.
