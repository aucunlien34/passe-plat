# Passe-Plat

Transferts de fichiers à la maison entre PC Windows et téléphones (iPhone, Android), et téléphone utilisé comme scanner pour le PC. Même principe technique que « Les Baux Kinés » : hôte Windows léger (C# WinForms + WebView2, ~1 Mo), appli mobile servie par le PC et ajoutée à l'écran d'accueil (pas de store).

## Fonctionnement

- **Appareils** : depuis 0.2.0, tous les PC et téléphones Passe-Plat du même réseau Wi-Fi se voient et peuvent s'échanger des fichiers (plus d'identifiant ; chacun se repère au nom des appareils, ex. « iPhone de Marion »). Les annonces portent une valeur de groupe (`Ident.Commun`, ou `Ident.Groupe(code)` avec un code famille) ; l'identifiant envoyé par les anciennes versions est ignoré.
- **Sécurité (0.3.0)** :
  - *Réseaux de confiance* (`Confiance.cs`) : un réseau est reconnu à l'adresse MAC de sa passerelle (box). Connexions TCP, annonces UDP et réponses mDNS ne sont acceptées / émises que sur les réseaux approuvés (sinon connexion fermée sans réponse). Nouveau réseau : bandeau + notification ; les réseaux du moment sont approuvés au premier lancement de la 0.3.0. Loopback toujours accepté.
  - *Code famille* (facultatif) : exigé pour `/api/*` et `/pc/*` (en-tête `X-PP-Cle`, ou `k=` dans l'adresse pour les liens ouverts par Safari ; 401 `{cle:true}` sinon). Normalisé (sans espaces, accents ni majuscules). Il est mis dans le QR code (`?k=`) ; le téléphone le garde en stockage local et dans l'adresse. Les PC d'un autre code ne sont ni affichés ni contactés, et sont signalés dans Paramètres › Sécurité. Le code circule en clair (HTTP) : il écarte les invités et voisins, pas quelqu'un qui espionne le Wi-Fi.
  - Ouverture automatique d'un scan demandé : seulement si extension `.pdf` ET contenu `%PDF-`.
  - Fichiers reçus marqués « Mark of the Web » (flux `Zone.Identifier`, ZoneId=3).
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
