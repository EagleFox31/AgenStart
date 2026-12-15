# Conception — module « Optimisation de Windows »

- **Date** : 2026-12-11
- **Statut** : proposition (P0, conception seule, aucun code produit)
- **Portée** : application desktop Windows (Avalonia 12, .NET 10), Windows 10 22H2 et Windows 11
- **ADR** : ADR-0008 (catalogue déclaratif, restauration par instantané, frontière de privilège)
- **Modèles suivis** : `docs/design/2026-11-18-uninstall-module.md`, ADR-0002, ADR-0004 à ADR-0007

## 1. Problème

Windows est livré avec des réglages pensés pour la moyenne des usages, et ce réglage moyen dessert
presque tout le monde.

**Actif par défaut, souvent inutile :**

- données de diagnostic facultatives, expériences personnalisées, identifiant publicitaire ;
- suggestions et publicités : menu Démarrer, Paramètres, écran de verrouillage, recherche Bing ;
- Widgets, Copilot, applications lancées au démarrage, OneDrive au démarrage ;
- enregistrement en arrière-plan des jeux (Game DVR) ;
- animations, transparence et ombres, coûteuses sur une machine modeste ;
- indexation étendue de tout le disque, très coûteuse sur un disque dur.

**Désactivé par défaut, utile selon l'usage :**

- Mode développeur, WSL, plateforme de machine virtuelle, Hyper-V, Windows Sandbox ;
- chemins longs, extensions de fichiers visibles, fichiers cachés visibles ;
- Mode Jeu, planification GPU accélérée par le matériel (HAGS) ;
- Assistant Stockage sur un disque presque plein ;
- contrôle parental (Microsoft Family Safety).

Aujourd'hui l'utilisateur doit trouver ces réglages un par un, ou lancer un script de « debloat » qu'il ne
comprend pas. Ces scripts sont souvent irréversibles : ils suppriment des applications ou désactivent
des services, et certains coupent même Windows Update ou Defender.

Le cas le plus pénible est la **machine ancienne**. Elle rame en usage normal, et les conseils trouvés
en ligne renvoient vers `msconfig` (« démarrage sélectif »), le mode sans échec ou la désactivation de
services en masse. AgenStart vise une machine fluide **en démarrage normal**.

## 2. Objectif et positionnement

AgenStart **recommande** des réglages selon deux entrées :

1. le **profil** de l'utilisateur (`docs/product/profiles.json`) ;
2. la **puissance** de la machine (inventaire `src/AgenStart.Core/Machine/`).

L'utilisateur coche, AgenStart applique, vérifie, et peut **tout restaurer** à l'identique.

Ce qui distingue AgenStart des outils de « debloat » :

- chaque réglage est expliqué en une phrase, avec la raison liée au profil ;
- l'état actuel est affiché avant toute action, et un réglage déjà conforme ne fait rien ;
- la restauration remet la **valeur d'origine de la machine**, y compris « absente ». Elle ne remet
  pas une valeur par défaut supposée ;
- aucune suppression d'application, de service ni de composant de sécurité ;
- le catalogue est ouvert, versionné et validé par schéma.

### Non-objectifs (v1)

- Désactiver des services Windows, en masse ou un par un.
- Supprimer des applications (Appx, Edge, OneDrive, Copilot). Le module de désinstallation s'en
  charge, application par application.
- Nettoyeur de registre, « optimiseur » réseau ou TCP, réglages du fichier d'échange.
- Toucher à Defender, Windows Update, SmartScreen, au pare-feu, au Contrôle de compte d'utilisateur,
  à BitLocker, à l'intégrité de la mémoire (VBS/HVCI) ou aux atténuations CPU (voir §7).
- Overclocking, réglages de pilotes, mises à jour de BIOS.
- Gestion de parc (Intune, GPO de domaine). Une machine gérée est affichée en lecture seule (§7).

## 3. Reuse-first

Les quatre références ont été étudiées le 2026-12-11 : dépôts GitHub pour les trois projets ouverts,
documentation publique du produit pour O&O ShutUp10++.

| Outil | Licence, forme | Ce qui est bon | Ce qui est rejeté | Décision |
|---|---|---|---|---|
| **WinUtil** (ChrisTitusTech/winutil, MIT, ~67 k étoiles) | PowerShell + WPF ; `config/tweaks.json`, 69 réglages | Catalogue **déclaratif** en JSON : `registry[]` (`Path`, `Name`, `Value`, `Type`, `OriginalValue`) et `service[]` (`StartupType`, `OriginalType`). Catégories par niveau de prudence (« Essential », « Advanced - CAUTION ») | `OriginalValue` est une **valeur par défaut codée en dur**, pas l'état lu sur la machine. Si l'utilisateur avait déjà changé la valeur, « Undo » ne le rétablit pas. Des réglages passent par un `InvokeScript` PowerShell libre (27 sur 69), et 22 seulement ont un `UndoScript`. Le réglage « point de restauration » modifie `SystemRestorePointCreationFrequency` pour contourner la limite de Windows. Il existe des réglages destructifs : suppression d'Edge et de OneDrive, désactivation de BitLocker et d'IPv6 | **Learn** : forme du catalogue et liste de candidats |
| **Win11Debloat** (Raphire/Win11Debloat, MIT, ~65 k étoiles) | PowerShell ; un `.reg` par réglage dans `Regfiles/`, plus `Regfiles/Undo/` | Un réglage = un fichier lisible, avec son inverse dans `Undo/`. Bon inventaire des clés pour Widgets, Copilot, suggestions, Game DVR et animations | L'inverse **écrit** la valeur « activée » (par exemple `AllowGameDVR=1` sous `HKLM\SOFTWARE\Policies`). Il ne **supprime** pas la stratégie qui n'existait pas avant. Après « Undo », la machine porte une stratégie qu'elle n'avait pas, et Paramètres affiche « géré par votre organisation ». Suppression d'applications Appx par défaut | **Learn** : clés et paires appliquer/annuler, à revérifier une par une |
| **Sophia Script** (farag2/Sophia-Script-for-Windows, MIT, ~10 k étoiles) | Module PowerShell, 119 fonctions, une variante par version de Windows | Chaque fonction a deux sens explicites (`-Disable` / `-Enable` ou `-Minimal` / `-Default`). Il tient compte de l'**édition** : `AllowTelemetry=0` seulement sur Enterprise et Education, `1` ailleurs. Il retire aussi la stratégie avant d'en écrire une autre. Un point de restauration est créé en tête de script | Le sens « Default » remet la valeur par défaut de Windows, pas celle de la machine. Tout passe par PowerShell, ce que ADR-0002 §3 interdit. Le périmètre inclut des réglages agressifs (services, tâches planifiées, Appx) | **Learn** : gestion des éditions, retrait de la stratégie avant écriture |
| **O&O ShutUp10++** (freeware fermé) | Application native | Chaque réglage a trois niveaux : recommandé, limité, déconseillé. Une phrase d'explication par réglage. Point de restauration proposé. Export et import de la configuration | Code fermé, donc ni réutilisable ni vérifiable. Centré sur la confidentialité, rien sur la performance ni l'usage. Aucun lien avec un profil | **Learn** : les niveaux de risque et l'explication en une phrase |
| **Microsoft WinGet Configuration / DSC** (`Microsoft.Windows.Developer` : mode développeur, chemins longs, extensions visibles…) | DSC v3, ressources PowerShell | Ressources officielles pour plusieurs réglages « développeur » | ADR-0003 a déjà rejeté ce format : il décrit un état cible, sans recommandation expliquée, et il peut porter des scripts. Pas d'instantané ni de restauration | **Learn** : les ressources servent de référence pour les clés « développeur » |

**Décision : Build**, sur le modèle déjà adopté pour la désinstallation :

- un catalogue déclaratif propre à AgenStart (§5) ;
- un petit nombre de **mécanismes typés** en C# (§5.2), sans PowerShell ni `cmd` (ADR-0002 §3) ;
- une restauration par **instantané lu sur la machine** (§7).

Ce que l'on reprend :

- la **liste des candidats** (WinUtil, Win11Debloat), chaque clé étant vérifiée sur une source
  Microsoft (§5.3) ;
- la **forme déclarative** (WinUtil) ;
- les **niveaux de risque** et l'explication en une phrase (O&O) ;
- la **gestion des éditions** et le retrait de la stratégie avant écriture (Sophia).

Ce que l'on rejette :

- toute action irréversible ;
- les scripts libres ;
- les « valeurs d'origine » codées en dur ;
- le contournement de la limite des points de restauration.

## 4. Mode « machine modeste »

### 4.1 Détection

Le palier de la machine est calculé depuis le `MachineSnapshot` existant. Les seuils sont dans le
catalogue (`machineTiers`), pas dans le code.

| Palier | Condition (première qui s'applique) | Effet |
|---|---|---|
| `modest` | RAM ≤ 4 Gio, **ou** disque système de type disque dur et RAM ≤ 8 Gio, **ou** ≤ 2 processeurs logiques | Les réglages de fluidité sont proposés **pré-cochés**, et les logiciels légers passent en tête |
| `standard` | Tout le reste, dont un palier inconnu | Les réglages de fluidité sont proposés **non cochés** |

**Règle de prudence :** une donnée inconnue (`null`, `Unknown`) ne classe jamais une machine en
`modest`. On ne ralentit pas l'expérience d'une machine puissante sur une supposition.

### 4.2 Lacune de l'inventaire actuel

Le brief cite « `StorageKind` HDD/SSD ». **Cette information n'existe pas aujourd'hui.**
`StorageKind` vaut `Fixed`, `Removable` ou `Network` et vient de `DriveInfo.DriveType`
(`WindowsMachineInventoryProvider`). Le mode modeste a besoin de deux ajouts **additifs** :

| Ajout | Source documentée | Compatibilité |
|---|---|---|
| `StorageSnapshot.MediaKind` : `Unknown`, `Hdd`, `Ssd` | WMI `root\Microsoft\Windows\Storage`, classe `MSFT_PhysicalDisk.MediaType` (3 = HDD, 4 = SSD), reliée au volume système par `MSFT_Partition` | Nouveau paramètre **optionnel**, valeur par défaut `Unknown` : les appels existants compilent sans changement |
| `PowerSnapshot.HasBattery` | `GetSystemPowerStatus` (Win32) | Nouveau membre optionnel du snapshot |

Le diagnostic `InventoryDiagnostic` existant signale un échec de lecture. Le palier retombe alors sur
`standard`.

### 4.3 Réglages de fluidité (palier `modest`)

Tous sont réversibles, en portée utilisateur sauf mention contraire. Aucun n'exige le mode sans échec
ni `msconfig`.

| Réglage | Mécanisme | Effet attendu |
|---|---|---|
| Effets visuels « meilleures performances » : animations, ombres, lissage du glissement | `SystemParametersInfo` (`SPI_SETCLIENTAREAANIMATION`, `SPI_SETDROPSHADOW`, `SPI_SETUIEFFECTS`…) | Interface réactive sur un GPU intégré ancien |
| Transparence désactivée | Valeur lue par Paramètres > Personnalisation > Couleurs (`EnableTransparency`) | Moins de composition DWM |
| Applications au démarrage triées (dont OneDrive) | Même mécanisme que le Gestionnaire des tâches : état « désactivé » dans `StartupApproved`. **L'entrée n'est pas supprimée** | Démarrage plus court. C'est l'équivalent sûr du « démarrage sélectif » |
| Indexation en mode « Classique » (bibliothèques et bureau seulement) | À instruire (§9, question ouverte) | Moins d'accès disque, surtout sur disque dur |
| Applications en arrière-plan refusées par défaut | Stratégie documentée `Privacy/LetAppsRunInBackground` | Moins de mémoire occupée. **Risque moyen** : certaines notifications d'applications s'arrêtent, donc jamais pré-coché |
| Mode d'alimentation « Performances élevées » | `PowerSetActiveScheme` avec le GUID documenté. **PC de bureau seulement** (`HasBattery = false`) | CPU moins bridé |
| Widgets et suggestions masqués | Voir le catalogue (§5.4) | Moins de processus en arrière-plan |
| Assistant Stockage activé si le disque système a moins de 10 % libre | Paramètre documenté de l'Assistant Stockage | Évite la saturation du disque |

Aucun **service** n'est désactivé, pas même SysMain ou WSearch. Les gains réels sont faibles et
contestés, et les effets de bord sont réels. Voir les non-objectifs (§2).

### 4.4 Logiciels légers

On réutilise ce qui existe : `requirements.recommended.minRamMiB` du catalogue de logiciels, et l'avis
`capability.ram-below-recommended` déjà produit par `RecommendationEngine`.

Sur le palier `modest`, cet avis devient un **déclassement**. Une entrée dont la RAM recommandée
dépasse celle de la machine passe de « recommandé » à « optionnel ». Les entrées de la même catégorie
qui tiennent dans la machine remontent : par exemple SumatraPDF (`recommended.minRamMiB` 2048) pour la
lecture de PDF.

Aucun champ nouveau dans le catalogue de logiciels en v1. Une relation explicite
`lighterAlternativeTo` n'est ajoutée que si le déclassement ne suffit pas (§9). Le test de
non-régression des plans de recommandation (golden test d'ADR-0003) reste identique pour le palier
`standard`.

### 4.5 Conseil matériel

Un conseil matériel n'apparaît que si le goulot est **mesuré**. Il n'y a jamais de lien commercial.

- Disque système `Hdd` : « Remplacer le disque dur par un SSD est le gain le plus visible sur ce
  PC. »
- RAM ≤ 4 Gio **et** mémoire disponible < 15 % au moment de l'inventaire : « Ajouter de la mémoire
  réduirait les ralentissements. »
- `Unknown` ou aucun goulot : rien.

## 5. Catalogue déclaratif

### 5.1 Fichiers

- `docs/product/windows-tuning.json`, validé par `docs/product/windows-tuning.schema.json`.
- Le catalogue est embarqué comme le catalogue de logiciels (Content + EmbeddedResource).
- Il porte un `schemaVersion` et un `catalogueVersion`.
- Le chargeur suit le patron de `SoftwareCatalogueLoader` et **échoue fermé** dans ces cas :
  - champ ou mécanisme inconnu ;
  - ruche hors liste ;
  - cible présente dans le plancher de sécurité (§7.2).

  Sans catalogue valide, le module ne propose rien.

### 5.2 Mécanismes (liste fermée, en C#)

| `method` | Lecture | Écriture | Restauration | Élévation |
|---|---|---|---|---|
| `registry-value` | Valeur et type, ou `absent` | `RegSetValueEx` | Réécrire la valeur d'origine, ou **supprimer** si elle était `absent` | `HKCU` : non. `HKLM` : oui (helper) |
| `policy-value` | Comme `registry-value`, sous `…\Policies\…` | Idem. On n'écrit **que** si aucune stratégie extérieure n'est présente (§7.3) | Idem | Selon la ruche |
| `system-parameter` | `SystemParametersInfo(SPI_GET…)` | `SPI_SET…` avec `SPIF_UPDATEINIFILE \| SPIF_SENDCHANGE` | `SPI_SET…` avec la valeur d'origine | Non |
| `startup-approval` | Entrées `Run` et `StartupApproved` de l'utilisateur et de la machine | Marquer « désactivé » | Remettre l'octet d'état d'origine | `HKLM` : oui |
| `optional-feature` | API DISM (`DismGetFeatureInfo`) | `DismEnableFeature` (**activation seulement**) | `DismDisableFeature` si elle était désactivée à l'origine | Oui, avec redémarrage annoncé |
| `power-scheme` | `PowerGetActiveScheme` | `PowerSetActiveScheme` | Schéma d'origine | Non |
| `guide` | Rien | Rien : AgenStart montre un texte et un lien Microsoft (contrôle parental, compte Microsoft) | Rien | Non |

Il n'y a **aucun** mécanisme de service, de tâche planifiée, d'Appx, de fichier `hosts`, de pare-feu
ni de script. Ajouter un mécanisme demande un ADR.

### 5.3 Provenance exigée

Chaque cible porte une `source`. Le chargeur refuse une entrée sans source.

- `policy-documented` : stratégie décrite dans la documentation Microsoft (ADMX ou Policy CSP). On
  garde l'URL.
- `settings-backing` : valeur que Windows écrit lui-même quand l'utilisateur bascule l'interrupteur
  dans Paramètres. Elle a été vérifiée par lecture avant et après sur un build de référence, qui est
  noté dans `verifiedOn`. Ce n'est pas une API contractuelle, d'où un test de vérification par build
  (§8).
- `api-documented` : appel Win32 ou DISM documenté.

Toute clé connue seulement par des forums ou des scripts tiers est **refusée**.

### 5.4 Exemple

```json
{
  "schemaVersion": 1,
  "catalogueVersion": "2026.12.0",
  "machineTiers": {
    "modest": { "maxRamMiB": 4096, "hddMaxRamMiB": 8192, "maxLogicalProcessors": 2 }
  },
  "settings": [
    {
      "id": "explorer.show-file-extensions",
      "titleKey": "tuning.explorer.show-file-extensions.title",
      "explanationKey": "tuning.explorer.show-file-extensions.why",
      "risk": "low",
      "restartRequired": "none",
      "recommendations": [
        { "profile": "development", "level": "recommended", "reasonKey": "tuning.reason.dev-file-types" },
        { "profile": "cybersecurity", "level": "essential", "reasonKey": "tuning.reason.spot-fake-extensions" },
        { "profile": "personal", "level": "optional", "reasonKey": "tuning.reason.spot-fake-extensions" }
      ],
      "applicability": { "platforms": ["windows"], "minBuild": 19045 },
      "targets": [
        {
          "method": "registry-value",
          "hive": "HKCU",
          "path": "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced",
          "name": "HideFileExt",
          "type": "dword",
          "desired": 0,
          "source": { "kind": "settings-backing", "verifiedOn": ["19045", "26100"] }
        }
      ]
    },
    {
      "id": "filesystem.long-paths",
      "risk": "low",
      "restartRequired": "none",
      "recommendations": [
        { "profile": "development", "level": "recommended", "reasonKey": "tuning.reason.long-paths" },
        { "profile": "data-ai", "level": "recommended", "reasonKey": "tuning.reason.long-paths" }
      ],
      "targets": [
        {
          "method": "registry-value",
          "hive": "HKLM",
          "path": "SYSTEM\\CurrentControlSet\\Control\\FileSystem",
          "name": "LongPathsEnabled",
          "type": "dword",
          "desired": 1,
          "source": { "kind": "policy-documented", "url": "https://learn.microsoft.com/windows/win32/fileio/maximum-file-path-limitation" }
        }
      ]
    },
    {
      "id": "features.wsl",
      "risk": "medium",
      "restartRequired": "reboot",
      "recommendations": [
        { "profile": "development", "level": "recommended", "reasonKey": "tuning.reason.linux-tools" },
        { "profile": "cloud-devops", "level": "essential", "reasonKey": "tuning.reason.linux-tools" }
      ],
      "applicability": { "requiresVirtualization": true },
      "targets": [
        { "method": "optional-feature", "feature": "Microsoft-Windows-Subsystem-Linux", "desired": "enabled", "source": { "kind": "api-documented" } },
        { "method": "optional-feature", "feature": "VirtualMachinePlatform", "desired": "enabled", "source": { "kind": "api-documented" } }
      ]
    },
    {
      "id": "visual.performance-effects",
      "risk": "low",
      "restartRequired": "none",
      "tiers": ["modest"],
      "recommendations": [],
      "targets": [
        { "method": "system-parameter", "action": "SPI_SETCLIENTAREAANIMATION", "desired": false, "source": { "kind": "api-documented" } },
        { "method": "system-parameter", "action": "SPI_SETDROPSHADOW", "desired": false, "source": { "kind": "api-documented" } }
      ]
    }
  ]
}
```

Notes sur le format :

- `recommendations` reprend les niveaux et les `reasonKey` du catalogue de logiciels.
- `tiers` ajoute une recommandation liée à la machine, quel que soit le profil.
- Les textes passent par des clés fr/en, à parité, comme le reste de l'interface.
- `risk` vaut `low`, `medium` ou `high`. **`high` n'est jamais pré-coché** et demande une
  confirmation dédiée. Une entrée `high` sans justification dans la PR qui l'ajoute est refusée en
  revue.

### 5.5 Premiers candidats

Chaque clé est à revérifier en P1 contre la source indiquée.

| Id | Mécanisme | Portée | Risque | Profils ou palier |
|---|---|---|---|---|
| `explorer.show-file-extensions` | registry (settings-backing) | HKCU | faible | development, it-*, cybersecurity ; optionnel pour tous |
| `explorer.show-hidden-files` | registry (settings-backing) | HKCU | faible | development, it-admin, cybersecurity |
| `dev.developer-mode` | registry `AppModelUnlock` (documenté) | HKLM | moyen | development, it-student, data-ai |
| `filesystem.long-paths` | registry (documenté) | HKLM | faible | development, data-ai, cloud-devops |
| `features.wsl` | optional-feature | machine | moyen, redémarrage | development, cloud-devops, data-ai, cybersecurity |
| `features.hyper-v` | optional-feature, éditions Pro/Enterprise/Education | machine | moyen, redémarrage | it-admin, cloud-devops, cybersecurity |
| `features.sandbox` | optional-feature `Containers-DisposableClientVM`, Pro et plus | machine | faible, redémarrage | cybersecurity, it-admin, family (essai de logiciels) |
| `gaming.game-mode` | registry (settings-backing) | HKCU | faible | gaming (souvent déjà actif, donc no-op) |
| `gaming.background-recording-off` | registry (settings-backing) `GameDVR` | HKCU | faible | gaming ; palier modest |
| `gaming.hags` | registry `HwSchMode` (exposé dans Paramètres > Affichage > Graphiques) | HKLM | moyen, redémarrage | gaming, creative, si GPU dédié présent |
| `privacy.optional-diagnostics-off` | policy-documented `AllowTelemetry` (valeur selon l'édition, comme Sophia) | HKLM | faible | tous, optionnel |
| `privacy.tailored-experiences-off` | registry (settings-backing) | HKCU | faible | tous |
| `privacy.advertising-id-off` | registry (settings-backing) | HKCU | faible | tous |
| `ads.start-and-settings-suggestions-off` | registry (settings-backing) `ContentDeliveryManager` | HKCU | faible | tous |
| `ads.lockscreen-tips-off` | registry (settings-backing) | HKCU | faible | tous |
| `search.web-results-off` | policy-documented `DisableSearchBoxSuggestions` | HKCU | faible | business, family, palier modest |
| `shell.widgets-off` | policy-documented `AllowNewsAndInterests` | HKLM | faible | palier modest ; optionnel pour tous |
| `shell.copilot` | **à instruire** : Copilot est désormais une application du Store | — | — | sortie probable vers le module de désinstallation |
| `startup.review` | startup-approval, **liste dynamique** des entrées présentes | HKCU / HKLM | faible | palier modest (pré-coché sauf sécurité et pilotes) ; optionnel pour tous |
| `delivery-optimization.no-internet-peers` | policy-documented `DODownloadMode` | HKLM | faible | tous, optionnel. **Ne coupe pas** Windows Update |
| `storage.storage-sense` | settings-backing ou policy | HKCU | faible | palier modest ou disque < 10 % libre |
| `visual.performance-effects` | system-parameter | utilisateur | faible | palier modest |
| `visual.transparency-off` | registry (settings-backing) | HKCU | faible | palier modest |
| `power.high-performance` | power-scheme, bureau seulement | utilisateur | faible | palier modest, gaming, creative |
| `apps.background-deny` | policy-documented `LetAppsRunInBackground` | HKLM | **moyen** | palier modest, jamais pré-coché |
| `family.parental-controls` | guide (Microsoft Family Safety) | — | — | family |

`startup.review` est le seul réglage **dynamique**. Il n'a pas de cible fixe : une ligne est créée
par entrée de démarrage détectée. Les entrées de sécurité (antivirus) et de pilotes (audio, pavé
tactile, GPU) sont reconnues par une liste d'éditeurs et de chemins dans le catalogue. Elles ne sont
jamais pré-cochées.

## 6. Parcours utilisateur

Même flux que pour les logiciels : **recommander → cocher → appliquer → vérifier**. Le module occupe
un onglet « Optimisation de Windows », à côté de l'installation et de la désinstallation.

1. **Constat.** Le palier de la machine est affiché en une ligne, avec la raison. Exemple : « PC
   modeste : 4 Go de mémoire, disque dur. » Le conseil matériel apparaît ici, s'il y en a un (§4.5).
2. **Liste.** Les réglages sont regroupés : Confidentialité, Publicités et suggestions, Fluidité,
   Outils pour votre profil, Famille. Chaque ligne montre :
   - le titre et **une phrase** d'explication ;
   - la raison liée au profil ou au palier ;
   - l'état actuel (« Actuellement : activé ») ;
   - l'état recommandé ;
   - le risque, et « redémarrage nécessaire » si c'est le cas.

   Une ligne déjà conforme est affichée « Déjà réglé », sans case à cocher. Une ligne gérée par
   l'organisation est affichée « Géré par votre organisation » et ne peut pas être cochée.
3. **Sélection.**
   - Pré-coché : les réglages `essential` et `recommended` de risque faible.
   - Non coché : tout le reste.
   - Jamais coché d'office : un risque `high`.
4. **Récapitulatif.** Ce qui va changer, ce qui demande les droits administrateur (**une seule**
   invite UAC pour tout le lot), et ce qui demande un redémarrage.
5. **Application.**
   1. Instantané de l'état d'origine (§7.1).
   2. Point de restauration système (§7.4).
   3. Application des réglages un par un.
   4. Relecture de chacun après écriture.
6. **Vérification.** Chaque ligne passe à « Appliqué et vérifié », « Appliqué, effectif après
   redémarrage » ou « Échec : <raison> ». Un échec n'arrête pas le lot.
7. **Restauration.** Le bouton « Restaurer l'état d'origine » est disponible à tout moment, dans
   l'onglet et dans l'historique. On peut restaurer un réglage seul ou tout le lot.

## 7. Garde-fous

### 7.1 Réversibilité par instantané

- Avant toute écriture, AgenStart lit et **enregistre** la valeur brute d'origine de chaque cible : la
  valeur et son type, ou `absent`, ou l'état de la fonctionnalité ou du schéma.
- L'instantané est écrit et relu **avant** la première modification. Son format suit les principes de
  ADR-0007 : journal versionné, énumérations persistées par chaînes explicites, reprise après
  interruption. Il est stocké sous `%LOCALAPPDATA%\AgenStart\tuning\`.
- La restauration réécrit la valeur d'origine exacte. Une valeur qui était absente est **supprimée** ;
  on n'écrit pas une valeur « par défaut ». C'est la différence avec WinUtil, Win11Debloat et Sophia
  (§3).
- **Dérive.** Avant de restaurer, AgenStart compare la valeur actuelle à celle qu'il avait écrite. Si
  elles diffèrent, l'utilisateur ou un autre outil a changé la valeur depuis. AgenStart n'écrase pas :
  il signale « modifié depuis » et laisse le choix à l'utilisateur.

### 7.2 Plancher de sécurité codé en dur

Comme `PathSafetyPolicy` (ADR-0006), une liste **dans le code** refuse toute cible qui touche :

- Defender ;
- Windows Update (`wuauserv`, `UsoSvc`, stratégies `WindowsUpdate`) ;
- SmartScreen ;
- le pare-feu ;
- le Contrôle de compte d'utilisateur (`EnableLUA`, `ConsentPromptBehavior*`) ;
- BitLocker et le chiffrement de l'appareil ;
- VBS, HVCI et l'intégrité de la mémoire ;
- les atténuations CPU ;
- le fichier d'échange ;
- l'environnement de récupération (WinRE) ;
- la limite de fréquence des points de restauration.

Le catalogue ne peut pas lever ce plancher. Le chargeur et l'exécutable élevé le vérifient chacun de
leur côté.

### 7.3 Machine gérée et stratégies existantes

- Une stratégie présente sous `…\Policies\…` et **absente de l'instantané d'AgenStart** a été posée
  par quelqu'un d'autre : l'organisation, un autre outil ou l'utilisateur. AgenStart l'affiche « Géré
  par votre organisation » et n'y touche pas.
- Une machine jointe à un domaine ou inscrite à une gestion MDM (lecture `NetGetJoinInformation` et
  inscription MDM) passe tout le module **en lecture seule**.

### 7.4 Point de restauration système

- Avant un lot qui contient au moins une cible machine, l'exécutable élevé crée un point de
  restauration (`SRSetRestorePoint`, documenté).
- Windows limite la création à un point par 24 h. **AgenStart ne contourne pas cette limite.** Si
  aucun point n'est créé (protection désactivée, limite atteinte), l'utilisateur en est informé avant
  de continuer. L'instantané d'AgenStart suffit à restaurer ce qu'AgenStart a changé.
- La protection du système n'est jamais activée en silence. AgenStart peut la proposer comme une case
  distincte.

### 7.5 Idempotence

- Le plan est calculé ainsi : état lu → état désiré → différence. Un réglage déjà conforme ne produit
  aucune écriture, aucun instantané et aucune invite UAC.
- Un second « Appliquer » sur une machine déjà convergée ne produit **aucune écriture** (test).
- Une restauration rejouée après une interruption reprend depuis le journal.

### 7.6 Privilège

On applique ADR-0002 §7 et le modèle d'ADR-0004 §5 :

- les cibles de portée utilisateur (`HKCU`, `SystemParametersInfo`, schéma d'alimentation) s'écrivent
  dans le processus normal ;
- les cibles de portée machine (`HKLM`, DISM, point de restauration, démarrage machine) passent par un
  exécutable élevé ponctuel, avec **une seule** invite par lot ;
- cet exécutable reçoit une requête typée (ids de réglages, cibles, valeurs attendues) ;
- il **refuse toute cible `HKCU`** (piège du « compte administrateur différent ») ;
- il recharge le catalogue et le plancher de sécurité, et revalide chaque cible avant d'écrire.

La décision de mutualiser cet exécutable avec `AgenStart.Uninstall.Elevated` ou d'en créer un second
est consignée dans ADR-0008.

## 8. Tranches de livraison

Chaque tranche doit passer :

- le build ;
- le gate de format (LL-006) ;
- les tests, avec un nombre de tests découverts supérieur à 0 (LL-001) ;
- le démarrage de 15 s (LL-008) ;
- une vérification sur l'état commité (LL-004).

Un workflow `windows-tuning-tests.yml`, calqué sur `uninstall-tests.yml`, filtre les chemins du module
(exécution proportionnée à la surface).

### P0 — Conception (ce document et ADR-0008)

Aucun code produit.

### P1 — Lecture seule : état actuel comparé au recommandé

- **Livrables :**
  - schéma et catalogue (§5) ;
  - chargeur qui échoue fermé ;
  - `MediaKind` et `HasBattery` dans l'inventaire (§4.2), en ajout seulement ;
  - calcul du palier ;
  - lecteurs de chaque mécanisme (§5.2) ;
  - onglet en lecture seule : liste, état actuel, état recommandé, « Déjà réglé », « Géré par votre
    organisation », conseil matériel.
- **Critères d'acceptation :**
  - **aucun port d'écriture enregistré** dans l'injection de dépendances (test, comme en P1 de la
    désinstallation) ;
  - les tests `MachineSnapshot` et le golden test des recommandations restent verts ;
  - le palier est correct sur au moins 3 machines réelles, dont une à disque dur ;
  - les états lus correspondent à ceux affichés par Paramètres ;
  - les clés fr/en sont à parité.
- **Tests :**
  - registre en mémoire : valeur présente, absente, de mauvais type, illisible (résultat `Unknown`) ;
  - stratégie extérieure détectée ;
  - palier avec des données inconnues (résultat `standard`) ;
  - le chargeur refuse une cible du plancher de sécurité, une source manquante, un mécanisme inconnu.

### P2 — Application et restauration de portée utilisateur, derrière `ExperimentalWindowsTuning`

- **Réglage expérimental.** `DesktopSettings.ExperimentalWindowsTuning`, désactivé par défaut, sur le
  modèle d'`ExperimentalUninstall`. **LL-009** : un fichier de réglages d'une version précédente,
  sans ce champ, se charge à `false`. Un test charge un fichier de la version précédente **avant**
  d'écrire la fonctionnalité.
- **Livrables :**
  - instantané et journal ;
  - écriture et relecture des mécanismes `HKCU`, `system-parameter`, `power-scheme` et
    `startup-approval` utilisateur ;
  - restauration, avec détection de la dérive.
- **Critères d'acceptation :**
  - aller-retour appliquer → restaurer qui rend un état identique à l'instantané, **y compris pour une
    valeur absente** ;
  - second « Appliquer » sans aucune écriture ;
  - une dérive n'est jamais écrasée.

### P3 — Portée machine (helper élevé, point de restauration, fonctionnalités facultatives)

- Exécutable élevé (ADR-0008), point de restauration, mécanismes `HKLM`, `optional-feature` et
  `startup-approval` machine.
- Annonce du redémarrage, et reprise après redémarrage depuis le journal.
- Critères :
  - une seule invite UAC par lot ;
  - le helper refuse une cible `HKCU` et une cible du plancher de sécurité (tests) ;
  - vérification sur une VM jetable (Windows Sandbox ou VM Hyper-V), **jamais sur le poste de
    développement**.

### P4 — Machine modeste et logiciels légers

- Déclassement par `requirements.recommended` (§4.4), et pré-cochage selon le palier.
- Mesure avant/après sur une machine modeste réelle : temps jusqu'au bureau utilisable, mémoire
  occupée au repos.
- Le réglage expérimental est retiré seulement quand P2 à P4 sont stables.

### Vérification continue des clés `settings-backing`

Un test d'intégration manuel (ou sur un runner Windows) bascule chaque interrupteur dans une VM et
compare la valeur écrite avec le catalogue. Il est rejoué à chaque nouvelle version de Windows
(24H2, 25H2…), et le champ `verifiedOn` est mis à jour.

## 9. Risques et questions ouvertes

### Risques

| Risque | Parade |
|---|---|
| Une clé `settings-backing` change avec une mise à jour de Windows | `verifiedOn` par build, test de vérification, lecture après écriture : un écart donne « Échec », sans fausse réussite |
| Microsoft protège certaines valeurs (par exemple le pilote UCPD sur des associations et certains réglages de barre des tâches) | L'écriture refusée est détectée par la relecture et signalée. Une stratégie documentée est préférée quand elle existe |
| Une stratégie posée par AgenStart affiche « Géré par votre organisation » dans Paramètres | Expliqué dans la phrase du réglage. On préfère `settings-backing` quand l'interrupteur existe. La restauration **supprime** la stratégie |
| Faux palier `modest` sur une machine puissante | Une donnée inconnue donne `standard`. Les seuils sont dans le catalogue, et la raison est affichée |
| Désactiver un programme de démarrage utile (pilote, sécurité) | Liste de protection dans le catalogue, jamais pré-coché, réversible en un clic |
| Dérive entre l'application et la restauration | Comparaison avec la valeur écrite, pas d'écrasement (§7.1) |

### Questions ouvertes

1. **Indexation « Classique » ou « Améliorée »** : quelle source documentée permet de lire et d'écrire
   ce mode ? Sinon, on se limite à un `guide` vers Paramètres > Rechercher dans Windows.
2. **Copilot** : c'est maintenant une application du Store, et l'ancienne stratégie
   `TurnOffWindowsCopilot` ne vaut plus pour elle. Faut-il la sortir du module vers la désinstallation ?
3. **Exécutable élevé** : mutualiser avec `AgenStart.Uninstall.Elevated` ou en créer un second ?
   ADR-0008 propose une réponse ; à confirmer à l'implémentation de P3.
4. **`lighterAlternativeTo`** : faut-il une relation explicite si le déclassement (§4.4) ne fait pas
   remonter le bon logiciel ?
5. **Machines Arm64** : vérifier chaque fonctionnalité facultative (Hyper-V et Sandbox y sont
   disponibles selon le build) avant de la proposer.

## 10. Revue RAIDER

| Principe | Couverture |
|---|---|
| **R** Reusable | Catalogue déclaratif, mécanismes génériques en liste fermée ; mêmes niveaux et `reasonKey` que le catalogue de logiciels ; patron de chargeur et journal repris de l'existant |
| **A** Agnostic | Éditions, builds et architectures découverts, jamais supposés ; seuils de palier configurables ; cœur pur séparé des adaptateurs Windows |
| **I** Idempotent | Lu → désiré → différence ; réglage conforme = no-op ; second « Appliquer » = zéro écriture ; reprise depuis le journal |
| **D** Durable | Ajouts additifs à `MachineSnapshot` (paramètres optionnels) ; golden test des recommandations inchangé pour `standard` ; réglage expérimental lu correctement depuis les anciens fichiers (LL-009) |
| **Failure memory** | LL-001, LL-004, LL-006, LL-008 et LL-009 repris dans les critères des tranches. Les défauts relevés chez WinUtil, Win11Debloat et Sophia (restauration vers une valeur supposée, stratégie laissée en place) sont des exigences testées |
| **E** Engineering-grade | `plan → revue → application`, moindre privilège (une invite, helper ponctuel), plancher de sécurité codé en dur, provenance exigée par cible, comparatif reuse-first (§3) |
| **Scoped execution** | `windows-tuning-tests.yml`, avec un filtre de chemins limité au module |
| **R** Retroactive | Instantané de l'existant ; stratégies extérieures et machines gérées non touchées ; restauration à l'identique ; aucune suppression |
