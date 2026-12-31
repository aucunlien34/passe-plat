# Nouveautés de Passe-Plat

## 0.4.1 — scans sans ombres
- Scan, rendu « document » : les **ombres** (main, téléphone, pli, éclairage de côté) sont effacées, le papier devient blanc partout. Les vignettes montrent le rendu envoyé.

## 0.4.0 — renommer les appareils
- **Renommer n’importe quel appareil** depuis un PC : crayon ✏️ à côté du nom, sur sa carte (Appareils). Entrée pour valider, Échap pour annuler. Le nouveau nom s’affiche sur tous les PC et téléphones de la maison.
- Un **téléphone** renommé prend son nouveau nom à sa prochaine ouverture de Passe-Plat (il reste modifiable dans ses Réglages, et le nom choisi sur le téléphone l’emporte s’il est plus récent).
- Un **PC** renommé change aussi son propre réglage (Paramètres › Nom de ce PC) ; il doit être allumé.

## 0.3.0 — sécurité
- **Réseaux de confiance** : Passe-Plat ne répond plus que sur les réseaux autorisés. Ailleurs (hôtel, gare, école, lieu public), le PC est invisible : personne ne peut lui envoyer de fichiers ni récupérer les vôtres. Sur un nouveau réseau, Passe-Plat demande s’il faut l’autoriser (bandeau et notification). Le réseau de la maison est autorisé tout seul lors de cette mise à jour. Liste et choix : Paramètres › Sécurité.
- **Code famille** (facultatif, recommandé) : Paramètres › Sécurité. Avec un code, seuls les appareils qui le connaissent voient vos PC : un invité ou un voisin sur votre Wi-Fi ne peut plus rien faire. Mettez le même code sur tous les PC de la maison ; chaque téléphone le demande une fois (il est aussi dans le QR code de « Ajouter un téléphone »).
- Un scan demandé depuis le PC ne s’ouvre plus automatiquement que s’il s’agit d’un **vrai PDF** (avant, un autre type de fichier envoyé à ce moment-là aurait pu s’ouvrir).
- Les fichiers reçus portent la **marque « venu d’ailleurs »** de Windows, comme un fichier téléchargé : Windows avertit avant de lancer un programme reçu, et Word ou Excel ouvrent les documents reçus en « mode protégé » (bouton « Activer la modification »).

## 0.2.1
- **Effacer le cache** (Paramètres › Espace disque) : liste les fichiers que Passe-Plat garde sur ce PC (copies de fichiers envoyés d’un téléphone à un autre appareil, réceptions interrompues, mises à jour téléchargées), avec leur taille. Rien n’est effacé avant confirmation, et vos fichiers reçus ou envoyés ne sont jamais concernés.
- Un fichier envoyé à un téléphone n’est plus considéré comme récupéré quand Safari ou un lecteur vidéo n’en a lu que la fin : il faut qu’il ait été lu en entier.
- Les réceptions interrompues (PC éteint en plein transfert) laissaient un fichier caché, de la taille du fichier entier : il est maintenant effacé automatiquement au bout de 24 h.

## 0.2.0
- Plus d’identifiant : **tous les PC et téléphones Passe-Plat du même Wi-Fi se voient** et peuvent s’envoyer des fichiers ou servir de scanner, quel que soit leur propriétaire.
- Chaque appareil se reconnaît à son nom : pensez à les nommer clairement (ex. « PC du salon », « iPhone de Marion ») dans Paramètres sur le PC, ou ⚙ sur le téléphone.
- Les autres PC apparaissent dès qu’ils sont eux aussi passés en 0.2.0 (mise à jour automatique).

## 0.1.8
- iPhone / iPad : « Télécharger avec Safari » fonctionne désormais (iOS 17 et plus) : Safari s’ouvre via une petite page relais sécurisée, puis télécharge le fichier depuis le PC de la maison.

## 0.1.7
- iPhone / iPad (appli sur l’écran d’accueil) : « Télécharger » ouvrait une page blanche. Le téléchargement passe maintenant par Safari (fichier rangé dans Fichiers › Téléchargements), avec un bouton 🔗 pour copier le lien si Safari ne s’ouvre pas.

## 0.1.6
- Téléphone : en touchant un appareil pour lui envoyer des fichiers, choix entre « Galerie » (photos et vidéos) et « Fichiers » (tout type de fichier).

## 0.1.5
- Téléphone : l’écran reste allumé pendant les envois de fichiers et sur l’écran du scan (plus de mise en veille qui coupe un transfert).
- Si Passe-Plat passe en arrière-plan pendant un envoi, l’envoi reprend tout seul au retour sur l’appli.

## 0.1.4
- Scan depuis le téléphone : rognage des pages. Bouton ✂ (ou toucher la vignette) pour placer les 4 coins du document ; la page est redressée. Une loupe, affichée dans le coin opposé pour ne pas être cachée par le doigt, permet de viser précisément.

## 0.1.3
- Scan depuis le téléphone : les pages déjà photographiées ne sont plus perdues quand Android ferme le navigateur pendant la prise de vue ; on peut enchaîner plusieurs pages.

## 0.1.2
- Mises à jour automatiques : Passe-Plat vérifie au démarrage puis toutes les 6 heures, s'installe seul quand aucun transfert n'est en cours, et redémarre discrètement.
- Téléphone : avant l'envoi, les fichiers peuvent être renommés ; les noms illisibles donnés par Android (« 07768dca5c….jpg ») deviennent « Photo du 2026-12-11 22h05.jpg ».

## 0.1.1
- Version portable conseillée (l'antivirus Bitdefender bloque l'installateur) : elle se met désormais à jour toute seule et propose de créer les raccourcis Bureau et menu Démarrer.
- Message clair si Passe-Plat est ouvert directement depuis le fichier .zip (au lieu de se fermer sans rien dire).
- Réglage du pare-feu par l'outil standard de Windows (netsh), plus discret pour les antivirus.

## 0.1.0
- Première version : transferts de fichiers entre vos PC et vos téléphones (iPhone et Android) sur le réseau de la maison.
- Un identifiant par personne : chacun ne voit que ses propres appareils.
- PC → PC, PC → téléphone, téléphone → PC et téléphone → téléphone, sans limite de taille.
- Fichiers gardés pour plus tard si le destinataire est éteint ou si l'appli du téléphone est fermée.
- Le téléphone sert de scanner : les pages photographiées deviennent un PDF sur le PC choisi.
