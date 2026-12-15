# Guide testeurs — AgenStart 0.5 (préversion)

Merci de tester AgenStart. Ce guide prend 10 à 20 minutes.

## 1. Installer

1. Télécharger `AgenStart-v0.5.0-win-x64.exe` depuis la page
   [Releases](https://github.com/EagleFox31/AgenStart/releases).
2. Facultatif : vérifier l'empreinte avec le fichier `.sha256.txt` publié à côté :
   `Get-FileHash .\AgenStart-v0.5.0-win-x64.exe -Algorithm SHA256`.
3. Windows affiche « Windows a protégé votre ordinateur » (SmartScreen) : l'application
   n'est pas encore signée. Cliquer **Informations complémentaires**, puis **Exécuter quand même**.

Configuration visée : Windows 10 ou 11, 64 bits.

## 2. Ce qu'il faut tester

| Parcours | À vérifier |
|---|---|
| Premier lancement | L'accueil guidé est clair ; la langue (FR/EN) et le thème se changent. |
| Profil | Choisir un ou plusieurs profils ; les recommandations correspondent à votre usage. |
| Analyse de la machine | Les informations affichées (RAM, disque, Windows) sont justes. |
| Installation | Installer 1 ou 2 petites applications ; la progression (téléchargement, phase, attente) est compréhensible. |
| Désinstallation | L'onglet liste vos programmes ; le plan de désinstallation est lisible. Par défaut, rien n'est supprimé. |

**Ne pas activer** *Paramètres → Expérimental → Désinstallation officielle*, sauf sur une
machine de test : cette option supprime réellement des logiciels.

## 3. Signaler un problème

Ouvrir une [issue « Bug report »](https://github.com/EagleFox31/AgenStart/issues/new?template=bug_report.md)
et indiquer :

- la version de Windows (`winver`) et la version d'AgenStart ;
- les étapes pour reproduire, ce qui était attendu, ce qui s'est passé ;
- une capture d'écran.

Les données locales d'AgenStart sont dans `%LOCALAPPDATA%\AgenStart` ; ne les joignez
que si on vous les demande, elles décrivent votre machine.

Un avis général (ce qui plaît, ce qui gêne, ce qui manque) est aussi utile : utilisez
le modèle « Feature » ou répondez directement à la personne qui vous a invité.
