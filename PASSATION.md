# Passation — Refonte frontend AgenStart.Desktop

## Objectif en cours
Passe 9 (optionnelle) : rebinder les DataContext XAML directement sur les
sous-VM pour retirer les passe-plats de `MainWindowViewModel`.

## Fait (committé 57d93eb)
- Passe 8 terminée. MWVM 737 → 400 lignes, devient coordinateur mince.
- `AnalyzeAsync` + `IsBusy` dans
  [OverviewViewModel.cs](src/AgenStart.Desktop/ViewModels/Steps/OverviewViewModel.cs)
  (ctor `(IMachineInventoryProvider, ISessionState)`, écrit
  `_session.SetSnapshot`).
- `BuildAsync` + `SelectEssentialsOnly` + `ClearRows` + event
  `SelectionChanged` + `IsBusy` dans
  [RecommendationsViewModel.cs](src/AgenStart.Desktop/ViewModels/Steps/RecommendationsViewModel.cs)
  (ctor avec `IInstalledSoftwareInventoryProvider`, `SoftwareStateResolver`,
  `RecommendationEngine`, `SoftwareCatalogueLoader`, `ISessionState`).
- Orchestrateur/session + dispatcher UI + `StartAsync`/`Cancel`/`RetryAsync`
  + events `Starting`/`Completed` + `IDisposable` dans
  [InstallationViewModel.cs](src/AgenStart.Desktop/ViewModels/Steps/InstallationViewModel.cs)
  (ctor `(ISessionState, IUiDispatcher, IInstalledSoftwareInventoryProvider,
  SoftwareStateResolver)` ; setter `IsInstalling` relaie à `ISessionState`).
- [MainWindowViewModel.cs](src/AgenStart.Desktop/ViewModels/MainWindowViewModel.cs)
  réécrit en façade (délègue AnalyzeAsync, BuildRecommendationsAsync,
  SelectEssentialsOnly, StartInstallationAsync, CancelInstallation,
  RetryInstallationAsync). Garde `PrepareReview`, `RemoveFromReview`,
  `SelectProfile`, `ClearRecommendations` (cross-cut). `IsBusy` composite.
- `MainWindow.MultiProfiles.cs` supprimé, contenu fusionné dans
  [MainWindow.axaml.cs](src/AgenStart.Desktop/Views/MainWindow.axaml.cs)
  (`InstallMultiProfileExperience` appelé depuis `OnOpened`).

## Décisions prises
- **MWVM reste façade** : vues continuent de lire `_viewModel.X` via
  passe-plats, pas de rebind XAML dans cette passe → minimise la surface
  de régression.
- **`ISessionState` comme bus partagé** : porte `Snapshot`, `Catalogue`,
  `LastReport`, `IsInstalling`. Les sous-VM lisent via session, pas via MWVM.
- **Events sortants d'InstallationVM** (`Starting`/`Completed`) : évitent
  à InstallationVM de connaître `ReportViewModel`. MWVM relaie à Report.
- **`RecommendationsVM.SelectionChanged`** : MWVM écoute pour appeler
  `ResetReviewOnly()` sans fuite de dépendance Recommendations → Review.
- **`IsBusy = Overview.IsBusy || Recommendations.IsBusy`** : composite
  calculé, pas de champ sur MWVM. Relayé par `OnPropertyChanged(nameof(IsBusy))`
  sur signal des sous-VM.

## Reste à faire (ordre)
1. **Passe 9 (optionnelle)** — rebinder DataContext des sous-vues
   directement sur les sous-VM, puis supprimer les passe-plats de MWVM
   (StatusTitle, OperatingSystem, HasReview, ReportProcessedCount, …).
   Risque : chaque XAML à relire.
2. **Pattern DI** — remonter la composition dans `App.axaml.cs` ou un
   container minimal plutôt que `new ...()` dans `MainWindow` ctor.
3. ~~Commit de la passe 8~~ fait (57d93eb).

## Pièges / contexte
- Build : `dotnet build src/AgenStart.Desktop/AgenStart.Desktop.csproj -v q`.
  Fermer l'app avant rebuild (lock DLL). Pas de .sln à la racine.
- `dotnet test` → exit 5 "zéro test" (préexistant, ignorer).
- WIP non committée à préserver : untracked `site/assets/generated-brand/`,
  `site/assets/generated-logos/`. Toujours `git status --short` avant
  `git add` ; stager fichier par fichier.
- `InstallationViewModel.IsInstalling` écrit maintenant à `ISessionState`
  via son setter — ne pas court-circuiter avec `_session.SetIsInstalling`
  séparément.
- `BuildInitials` dupliqué dans InstallationVM (statique privé). Rangement
  possible plus tard dans un helper si réutilisé.
- Commits / PR **sans attribution** (règle globale).
- Git identity locale : `EagleFox31 / lawrynnjennifer@gmail.com`.

## 2026-11-05 15:48 — Passe 9 : sous-vues liées directement aux VM d'étape

Branche `refactor/desktop-bind-step-viewmodels` (depuis `main` à dda5ae1).

## Fait
- Les 6 vues d'étape ont un `x:DataType` sur leur VM d'étape (`steps:OverviewViewModel` pour
  Overview et YourPc, puis Recommendations, Review, Installation, Report).
- `MainWindow.axaml` : chaque vue est emballée dans un `<Panel IsVisible="{Binding IsX}">` et
  reçoit `DataContext="{Binding <SousVM>}"`. Le Panel évite le piège LL-005 : un `IsVisible` sur
  l'élément qui porte le nouveau DataContext serait résolu contre le sous-VM.
- Les règles transverses vont dans les sous-VM, via `ISessionState.IsInstallingChanged` :
  `RecommendationsViewModel.CanReview` et `ReviewViewModel.CanStartInstallation`.
  `ReviewViewModel` prend maintenant `ISessionState` dans son constructeur.
- `InstallationViewModel.HasReport` reflète `ReportViewModel.HasReport` (synchronisé par MWVM),
  pour le bouton « View report » sans dépendance Installation → Report.
- `MainWindowViewModel` : suppression de tous les passe-plats (propriétés et méthodes triviales),
  de `RelayChildPropertyChanged` et du `IsBusy` composite. Il reste la navigation, les sous-VM
  et l'orchestration transverse (`SelectProfile`, `BuildRecommendationsAsync`, `PrepareReview`,
  `RemoveFromReview`, `StartInstallationAsync`, rapport en fin d'installation).
- `MainWindow.axaml.cs` lit `_viewModel.<SousVM>.X` et abonne `ViewModel_OnPropertyChanged`
  aux sous-VM Review, Installation, Report et RecommendationsStep (les noms de propriétés
  gérés ne se recouvrent pas).

## Vérification
- `dotnet build src/AgenStart.Desktop/AgenStart.Desktop.csproj` : 0 erreur, 0 avertissement.
  Les bindings compilés sont actifs par défaut (`AvaloniaUseCompiledBindingsByDefault`) sans
  aucune exception, donc chaque binding des vues est vérifié contre son VM d'étape.
- **Pas fait** : passage visuel de chaque étape avec capture (prévention LL-005). Le pilotage
  automatique par UI Automation a été refusé dans cette session. À faire à la main : Overview →
  Analyse → Your PC → Usage profile → Build → Recommendations → Confirm (vérifier qu'une
  seule étape est visible à la fois et que les boutons Confirm et Start installation
  s'activent correctement).

## Reste à faire
1. Vérification visuelle ci-dessus, puis fusionner la PR.
2. Composition DI dans `App.axaml.cs` (inchangé).

## 2026-11-05 16:06 — PR #117 : correctif CI + passe de fumée + refonte thème décidée

- **CI #117** : l'étape `Verify formatting` échouait (espace manquante, `RecommendationsViewModel.cs`). Corrigé dans 98c1f09, avec la leçon LL-006 (lancer `dotnet format ... --verify-no-changes` avant chaque push). La CI repasse.
- **Passe de fumée** : script UIA hors dépôt (scratchpad de session, `smoke.ps1`), lancé par l'utilisateur dans son terminal, parce que le mode auto bloque son exécution par l'agent. Il ne clique jamais sur « Start installation ». Premier essai : Overview seul visible, puis plantage `E_UNEXPECTED` (élément UIA périmé), corrigé par une nouvelle recherche des éléments. Second essai en cours.
- **Décision (utilisateur)** : après la fusion de #117, refonte du thème d'AgenStart dans le style de `claude-account-manager` (jetons Apple). Clair uniquement, sans sombre. Trois thèmes au choix : Apple, Google (Material 3) et AgenStart (actuel).
  - Plan : jetons dans des `ThemeDictionaries` ; 184 `StaticResource` (12 vues) passent en `DynamicResource` ; sélecteur dans Settings (aujourd'hui désactivé) ; préférence enregistrée localement.
- **Prochaine étape** : résultat de la passe de fumée → CI verte → fusion de #117 par l'utilisateur → branche depuis `main` pour le thème.

## 2026-11-05 17:08 — Refonte graphique : thèmes clairs au choix (branche empilée)
- **Branche** : `feat/desktop-selectable-themes` (a56fda0, poussée), empilée sur `refactor/desktop-bind-step-viewmodels` (PR #117, CI verte, pas encore fusionnée). Aucune PR ouverte pour les thèmes.
- **Fait** :
  - 3 palettes claires dans `src/AgenStart.Desktop/Styles/Palettes/` (AgenStart, Apple, Google), avec les mêmes clés partout : couleurs, `AgenFontFamily`, rayons, marges de navigation.
  - `Services/ThemeService.cs` (`AppThemes`, `AvaloniaThemeService`) change le dictionnaire fusionné à chaud et règle l'accent Fluent.
  - Les vues passent toutes en `DynamicResource` ; plus aucune couleur codée en dur.
  - Choix du thème dans Settings (ComboBox), enregistré dans `DesktopSettings.Theme`, qui reste compatible avec les anciens fichiers. `App.Initialize` applique le thème enregistré avant l'ouverture de la fenêtre.
  - Barre de progression indéterminée + « Scanning… » pendant l'inventaire.
- **Vérifié** : build 0 erreur 0 avertissement, `dotnet format --verify-no-changes` OK.
- **Non vérifié** : le rendu visuel. Les captures automatiques ont été refusées par le classifieur. L'utilisateur teste les 3 thèmes à la main.
- **Prochaine étape** : retours visuels → retouches → PR (base #117, ou `main` après fusion) avec la section « RAIDER review », sans mention d'IA.

## 2026-11-05 17:35 — Refonte graphique complète desktop (inset grouped)

- Branche `feat/desktop-selectable-themes`, commit `269fa38` : sidebar claire, cartes groupées, lignes séparées, tuiles de stats et hero sur toutes les étapes (Overview → Report, History, Settings). Les palettes Apple / Google / AgenStart pilotent aussi rayons, ombres, bordures et métriques de navigation.
- Contrats conservés : `x:Name`, handlers, bindings, textes de boutons du smoke test, libellés « History » / « Settings » (FindNavigationButton).
- Preuves : build 0 erreur / 0 avertissement, `dotnet format --verify-no-changes` OK, tests 132/132 (`dotnet test --project <csproj> -c Release` ; sans `--project` sous MTP → 0 test, code 5).
- Reste : contrôle visuel des 3 thèmes dans l'app (fermer l'instance en cours avant `dotnet run`), PR à revoir, re-vérifier la CI de #117.

## 2026-11-05 17:37 — En attente du test visuel utilisateur

- État : PR #118 (brouillon, `feat/desktop-selectable-themes`, HEAD `a28df7f`) ; #117 CI verte, fusion = décision utilisateur.
- Verrou : instance AgenStart ouverte bloque `bin\Debug` → la fermer avant `dotnet run`, ou builder avec `-p:OutDir=<scratchpad>`.
- Prochaine étape : appliquer les retours visuels (Apple / Google / AgenStart), puis sortir #118 du brouillon.

## 2026-11-05 18:10 — Correctif crash au démarrage (logo PNG)

- `dotnet run` sortait sans fenêtre : le PNG `agenstart-app-icon.png` (palette 8 bits) n'est pas décodable par Skia. Remplacé par une pastille vectorielle thémée (MainWindow + Settings). LL-008 consigné.
- Preuve : exe lancé 15 s sans exception (exit 124), build 0/0, format OK.
- Prochaine étape : test visuel utilisateur des 3 thèmes, puis sortir #118 du brouillon.

## 2026-11-05 18:22 — Thème Dark + bascule cartes/liste (Recommendations)

- Commit b274176 poussé sur `feat/desktop-selectable-themes` (PR #118, brouillon).
- Thème **Dark** ajouté (4ᵉ choix dans Paramètres). Chaque palette déclare `AgenThemeVariant` ;
  `AvaloniaThemeService` règle `RequestedThemeVariant` et l'accent Fluent à partir de cette clé.
- Générateur de palettes versionné : `python tools/generate-desktop-palettes.py` (sortie par défaut
  `src/AgenStart.Desktop/Styles/Palettes`, idempotent, 128 clés identiques par palette).
- Recommendations : bascule Liste / Cartes (`IsCardLayout`, présentation seule, non persistée).
- Preuves : build 0/0, `dotnet format` OK, tests 132/132, exe lancé 15 s sans exception (thème enregistré).
- Non vérifié : rendu visuel du Dark et des cartes (à tester par l'utilisateur) ; les pastilles de statut
  (couleurs codées dans `RecommendationRowViewModel`) restent claires en Dark.

## 2026-11-05 18:28 — Logo restauré, cartes alignées ; onboarding + onglets en conception

- Commit 6579fc0 poussé (PR #118) : `agenstart-app-icon.png` régénéré depuis la frame 64 px de l'.ico
  (l'ancien PNG était corrompu, LL-008 mis à jour) ; vrai logo dans la barre et « À propos » ; cartes
  Recommendations sur 3 colonnes alignées avec les tuiles. Build 0/0, exe 15 s OK.
- Demande en cours : onboarding guidé (loader → langue FR/EN → usage → scan → recommandations) et
  onglets en haut à la place de la barre latérale. Plan demandé à l'agent architecte ; implémentation
  ensuite par phases (chaque phase build + exe 15 s + tests + format).

## 2026-11-05 19:28 — Onglets en haut + onboarding guidé (PR #118)

- P3 (`f12cef8`) : barre latérale remplacée par des onglets en haut (`FlowTabs` + `UtilityTabs`
  dans `MainWindowViewModel`, verrouillage par `NavigationGate`, onglet courant toujours actif).
  Corrige au passage Historique/Paramètres restés grisés en FR (recherche par libellé anglais).
- P4 (`38a6181`) : `ViewModels/Onboarding/OnboardingViewModel.cs` (machine à états Splash → Langue →
  Usages → Scan → Recommandations), `ShellOnboardingActions` (scan/build via le shell),
  `Views/Onboarding/OnboardingView.axaml` en surcouche de `ShellRoot`. Fin d'onboarding enregistrée
  une seule fois (recos prêtes, ou « Aller à l'accueil » après un scan raté) ; quitter avant → reprise
  à la langue. Utilisateur connu : splash 600 ms puis accueil + `AnalyzeOnStartup` inchangé.
- Vérifs : build Release des 5 projets de tests, 201 tests OK (Desktop 69), `dotnet format` propre,
  lancement exe 12 s en premier run (FR) et utilisateur connu (dark/EN) sans crash, settings intacts.
- Non vérifié visuellement : rendu de l'onboarding et largeur des onglets FR à 1040 px → à tester
  par le PO. Raisons catalogue/moteur restent en anglais (par conception).
- Chaînes : 21 clés `Onboarding.*` via `p4.py` + `genstrings.py` (scratchpad, non versionnés).

## 2026-11-05 19:33 — Correctif rétroactif onboarding (PR #118)

- Corrige l'entrée précédente : un `settings.json` d'une version publiée (sans `onboardingCompleted`)
  aurait relancé l'onboarding pour tous les utilisateurs existants. `1644946` : champ absent → déjà
  onboardé ; `false` explicite → reprise. Consigné en LL-009, couvert par `DesktopSettingsTests`.
- Vérifs : Desktop.Tests Release 70/70 (total 202), format propre, lancement avec fichier ancien format OK.

## 2026-11-18 08:27 — Idée module de désinstallation (issue #119)

- **État** : branche `feat/desktop-selectable-themes`, PR #118 (thèmes, onglets en haut, onboarding guidé) poussée, en attente du test visuel et de la décision de fusion du propriétaire. Dernier commit `0a92963`.
- **Test en cours** : app lancée avec `AGENSTART_DATA_DIR=C:\tmp\agenstart-firstrun-1105` (dossier vide → onboarding). Commande PowerShell (pas bash) : `$env:AGENSTART_DATA_DIR = '...'; dotnet run --project src\AgenStart.Desktop\AgenStart.Desktop.csproj -c Release`.
- **Nouveau** : issue #119 « module de désinstallation propre » (inventaire registre/Appx, désinstallation silencieuse winget/Inno/NSIS/MSI, restes en config déclarative, plan avant action, données utilisateur protégées par défaut, idempotent). Non validée pour implémentation ; maquette montrée : onglet « Désinstaller », liste à gauche, plan en 3 sections à droite.
- **Prochaine étape** : retour visuel du propriétaire sur #118 ; pour #119, document de conception puis version lecture seule avant toute suppression.

## 2026-11-18 08:37 — Conception du module de désinstallation (PR #120)

- **État** : document de conception P0 `docs/design/2026-11-18-uninstall-module.md` sur la branche `docs/uninstall-module-design` (partie de `main`, worktree `C:\tmp\agenstart-uninstall-design`), PR brouillon #120, commentée sur l'issue #119. Aucun code produit.
- **Décisions clés** : BCU en Learn (méthode de score, pas de code), winget CLI en Adapt (`BuildUninstall`), MSI / Restart Manager / IFileOperation via l'OS ; cœur `AgenStart.Uninstall` pur avec ports de lecture sans écriture ; capacité optionnelle `IPackageUninstallProvider` (contrats existants inchangés) ; règles de restes en JSON avec plancher de sécurité codé ; corbeille par défaut, journal en ajout seulement.
- **Verrous** : P1 dépend de la fusion de #118 (onglets, LL-006 à LL-009). Cinq questions ouvertes et six ADR listés au §8 du document.
- **Prochaine étape** : relecture de #120 par le propriétaire ; puis ADR 1-4 et P1 (inventaire lecture seule). #118 toujours en attente du test visuel.

## 2026-11-18 08:41 — ADR du module de désinstallation (PR #120)

- **État** : ADR-0004 à 0007 (statut Proposed) ajoutés sur `docs/uninstall-module-design` (commit `be34513`), liés depuis le §8 du document de conception ; PR brouillon #120 mise à jour (5 fichiers, `docs/` uniquement).
- **Point nouveau** : ADR-0004 traite le conflit avec ADR-0002 §3-§4 : les chaînes `UninstallString` du registre sont analysées (`CommandLineToArgvW`), jamais passées à un shell ; hôtes de script refusés ; exécutable hors `InstallLocation` / `Program Files` / `%WINDIR%\Installer` refusé ; MSI réécrit en `msiexec /x {GUID}`.
- **Verrous** : acceptation des ADR et relecture de #120 par le propriétaire ; P1 attend la fusion de #118.
- **Prochaine étape** : sur accord, passer les ADR en Accepted puis démarrer P1 (inventaire lecture seule).

## 2026-11-18 08:45 — ADR désinstallation acceptés (PR #120)

- **État** : le propriétaire a accepté ADR-0004 à 0007 ; statut passé à Accepted (commit `71593b5` sur `docs/uninstall-module-design`), PR brouillon #120 mise à jour. Fusion de #120 : décision du propriétaire.
- **Verrous** : P1 attend la fusion de #118 (onglets, LL-006 à LL-009).
- **Prochaine étape** : P1, inventaire en lecture seule (extraction `UninstallRegistryReader` sans changer la sortie du collecteur, `IInstalledProgramInventory`, onglet « Désinstaller » + liste), sur une branche partie de `main` après fusion de #118.

## 2026-11-18 08:52 — PR #120 fusionnée (conception désinstallation)

- **État** : #120 fusionnée dans `main` sur demande du propriétaire (merge commit `a4277d0`) : document de conception + ADR-0004 à 0007 (Accepted). Worktree `C:\tmp\agenstart-uninstall-design` et branche `docs/uninstall-module-design` supprimés. Issue #119 reste ouverte (implémentation à venir).
- **Verrous** : P1 attend la fusion de #118 ; #118 attend le test visuel du propriétaire.
- **Prochaine étape** : après fusion de #118, P1 (inventaire lecture seule) sur une branche partie de `main`.

## 2026-11-18 08:59 — PR #118 fusionnée (thèmes, onglets, onboarding)

- **État** : #118 fusionnée dans `main` sur demande du propriétaire (merge commit `42b38ca`), après #120 (`a4277d0`). Checkout principal repassé sur `main` à jour. Branche `feat/desktop-selectable-themes` conservée (suppression refusée par le garde-fou, à faire par le propriétaire s'il le souhaite). Entrée non commitée : elle partira avec la prochaine branche de travail (pas de push direct sur `main`).
- **Verrous** : aucun. Fichiers non suivis du propriétaire laissés intacts.
- **Prochaine étape** : P1 du module de désinstallation (#119, ADR-0004 à 0007) : inventaire en lecture seule sur une branche partie de `main`.

## 2026-11-18 09:42 — P1 désinstallation : inventaire en lecture seule (PR #121, brouillon)

- **État** : branche `feat/uninstall-inventory` (worktree `C:\tmp\agenstart-uninstall-p1`) poussée, PR brouillon #121. Elle contient :
  - le cœur `src/AgenStart.Uninstall` ;
  - `UninstallRegistryReader`, partagé par le collecteur, dont la sortie est restée identique ;
  - l'onglet « Désinstaller » en lecture seule ;
  - le workflow `uninstall-tests.yml` ;
  - LL-010 et LL-011.
- **Vérification sur l'état commité** :
  - 269 tests en Release, sur 6 suites, aucun échec ;
  - format OK sur les projets modifiés ;
  - test de démarrage de 15 s OK.
- **Non fait** : parcours manuel de l'onglet, à faire par le propriétaire. Restent pour la P2 : la corrélation winget et MSIX, le port d'écriture et l'exécution.
- **Verrous** : aucun. Pour fusionner #121, il faut le test visuel du propriétaire.
- **Prochaine étape** : test visuel de l'onglet, fusion, puis P2 (plan et exécution, ADR-0004 et 0005).

## 2026-11-18 09:46 — PR #121 fusionnée (P1 désinstallation, inventaire en lecture seule)

- **État** :
  - #121 fusionnée dans `main` à la demande du propriétaire (merge commit `ead8cea`), après une CI verte : build, tests et Vercel.
  - Le checkout principal est sur `main`, à jour.
  - Le worktree `C:\tmp\agenstart-uninstall-p1` est supprimé.
  - La branche `feat/uninstall-inventory` est conservée ; sa suppression est à faire par le propriétaire.
  - L'issue #119 reste ouverte pour P2 et la suite.
- **Non fait** : parcours manuel de l'onglet « Désinstaller » (fusion demandée avant le test visuel).
- **Verrous** : aucun.
  - Cette entrée n'est pas commitée ; elle partira avec la prochaine branche (pas de push direct sur `main`).
  - Les fichiers non suivis du propriétaire sont intacts.
- **Prochaine étape** : P2.
  - Plan et exécution de la désinstallation (ADR-0004, ordre winget → msiexec → QuietUninstallString → interactif, aide élevée ponctuelle).
  - Corrélation winget et liste MSIX.
  - Journal JSONL (ADR-0007).

## 2026-11-18 11:22 — P2 désinstallation : plan affiché sans action (PR #122, brouillon)

- **État** : la branche `feat/uninstall-plan` (worktree `C:\tmp\agenstart-uninstall-p2`) est poussée en PR brouillon #122. Elle contient :
  - les règles JSON et leur schéma ;
  - `PathSafetyPolicy`, `ConfidenceScorer` et `UninstallPlanner` ;
  - les sondes Windows en lecture seule ;
  - le plan en 3 sections dans l'onglet ;
  - l'export JSON ;
  - LL-012 et LL-013.
- **Vérification sur l'état commité** :
  - 617 tests, aucun échec (Desktop 102, Platform.Windows 81, Uninstall 330) ;
  - format OK ;
  - test de démarrage de 15 s OK, sans instance laissée ouverte.
- **Non fait** : parcours manuel de « Préparer le plan ».
- **Verrous** : la fusion attend l'accord du propriétaire.
- **Prochaine étape** : P3, la désinstallation officielle derrière un drapeau expérimental.
  - Stratégies de l'ADR-0004, Restart Manager, `UninstallSession` et journal (ADR-0007).
  - Tests sur machine jetable (Windows Sandbox ou job `workflow_dispatch`), jamais sur le poste du propriétaire.

## 2026-11-18 12:51 — PR #122 fusionnée (P2 désinstallation, plan sans action)

- **État** :
  - #122 fusionnée dans `main` à la demande du propriétaire (merge commit `d2b698f`), après une CI verte : build, tests et Vercel.
  - Le checkout principal est sur `main`, à jour.
  - Le worktree est désinscrit, mais le dossier `C:\tmp\agenstart-uninstall-p2` reste. Il est verrouillé par l'instance de test du propriétaire (AgenStart.Desktop lancée à 12:50), qui n'a pas été fermée ; il faudra le supprimer une fois l'application fermée.
  - Les branches `feat/uninstall-inventory` et `feat/uninstall-plan` sont conservées.
- **Verrous** : aucun.
  - Cette entrée n'est pas commitée ; elle partira avec la prochaine branche (pas de push direct sur `main`).
  - Les fichiers non suivis du propriétaire sont intacts.
- **Prochaine étape** : P3, la désinstallation officielle derrière un drapeau expérimental.
  - Stratégies de l'ADR-0004 et Restart Manager.
  - `UninstallSession` et journal JSONL (ADR-0007).
  - Tests sur machine jetable uniquement (Windows Sandbox ou job `workflow_dispatch`), jamais sur le poste du propriétaire.

## 2026-11-18 13:42 — P3 désinstallation officielle (branche `feat/uninstall-official`)

- **État** : 8 commits sur `feat/uninstall-official` (depuis `d2b698f`), PR brouillon ouverte.
  - Désinstallation officielle derrière le réglage `ExperimentalUninstall` (désactivé par défaut, pris en compte au démarrage suivant).
  - Stratégies MSI, QuietUninstallString, Silent-flags ; WinGet prête mais jamais choisie (l'inventaire ne renseigne pas `WinGetPackageId`).
  - Journal JSONL (ADR-0007), normalisation des codes de sortie, détection Restart Manager, fermeture des applis seulement avec consentement, jamais forcée.
  - Campagne sur machine jetable écrite (Windows Sandbox `.wsb`, workflow `workflow_dispatch` avec confirmation tapée) mais **jamais exécutée**.
- **Preuves** : tests Application 53, Catalogue 26, Desktop 123, Platform.Windows 121, Recommendations 24, Uninstall 359, tous verts ; format OK ; smoke 15 s réglage désactivé OK (0 processus restant).
- **Leçons** : LL-014 (récidive LL-012, remplacements à zéro correspondance) et LL-015 (suite non relancée entre commits, pipe qui masque un code de sortie).
- **Branche à part** : `claude/sweet-mclean-1db86e` (commit `844b81a`, non poussé) affiche la progression des téléchargements et installations ; indépendante de P3.
- **Prochaine étape (P4)** : exécuter la campagne sur machine jetable et corriger ; renseigner `WinGetPackageId` ; supprimer la composition dupliquée du harnais ; rafraîchir la liste après désinstallation ; restes utilisateur vers la corbeille.

## 2026-11-18 13:13 — Progression visible pendant le téléchargement et l'installation

- **Fait** (branche `claude/sweet-mclean-1db86e`) :
  - `WinGetProcessRunner` : surcharge optionnelle `onOutputLine` (méthode par défaut d'interface, appels existants inchangés), stdout découpé sur `\r` et `\n` (`WinGetOutputLines.PumpAsync`).
  - `WinGetProgressParser` (pur) : octets B/KB/MB/GB (et Ko/Mo/Go), pourcentages, ANSI retirés ; `WinGetProgressThrottle` 250 ms, ignore un recul dans le même transfert.
  - `WinGetProvider.PrepareAsync` relaie la progression via `IProgress<PackagePreparationProgress>`.
  - Desktop : barre déterminée si la taille est connue, sinon indéterminée ; temps écoulé par phase ; en-tête « Téléchargement de X » / « Installation de X (installeur silencieux) » ; « Prêt — en attente de X » (`InstallationQueueStatus`, pur et testé).
  - Ordre d'installation inchangé et documenté dans `InstallationOrchestrator` (téléchargements en parallèle, installeurs un par un dans l'ordre de la file).
- **Preuves** : tests Application 34, Catalogue 26, Desktop 123, Platform.Windows 112, Recommendations 24, Uninstall 330, tous verts ; `dotnet format --verify-no-changes` OK ; smoke 15 s avec `AGENSTART_DATA_DIR` temporaire, stderr vide, arrêt par PID.
- **Limites** : progression en pourcentage seul → barre indéterminée (les contrats Application ne portent pas de fraction). Non vérifié : que winget émette ses lignes `\r` quand stdout est redirigé ; sinon temps écoulé et barre indéterminée montrent quand même l'activité.
- **Prochaine étape** : vérifier en réel sur un poste jetable qu'un téléchargement winget affiche des octets.

## 2026-11-18 13:53 — PR #123 fusionnée (P3 désinstallation officielle)

- **État** : `main` = `7bf30c2` (merge de #123), CI verte (11 checks). Worktree P3 supprimé.
- **Branche à part** : `claude/sweet-mclean-1db86e` (`844b81a`, non poussée, worktree `.claude/worktrees/sweet-mclean-1db86e`) : progression visible des téléchargements/installations ; à relire, pousser et ouvrir en PR.
- **Branches restantes** : `feat/desktop-selectable-themes`, `feat/uninstall-inventory`, `feat/uninstall-plan`, `feat/uninstall-official` ; suppression laissée au propriétaire. Dossier `C:\tmp\agenstart-uninstall-p2` à supprimer une fois l'appli fermée.
- **Prochaine étape (P4)** : exécuter la campagne sur machine jetable, renseigner `WinGetPackageId`, rafraîchir la liste après désinstallation, restes utilisateur vers la corbeille.

## 2026-11-18 14:45 — PR #124 fusionnée (progression visible des installations)

- **État** : `main` = `4c8a191` (merge de #124), CI verte. Désinstallation P1-P3 et progression des installations sont dans `main`.
- **Verrous** : aucun. Cette entrée n'est pas commitée ; elle partira avec la prochaine branche.
- **À vérifier en réel** : qu'un téléchargement winget affiche des octets dans l'onglet Installation (stdout redirigé).
- **Ménage laissé au propriétaire** : branches fusionnées (`feat/desktop-selectable-themes`, `feat/uninstall-*`, `feat/install-progress-feedback`, `claude/sweet-mclean-1db86e`), dossier `C:\tmp\agenstart-uninstall-p2`, worktree de la session progression (`.claude/worktrees/sweet-mclean-1db86e`).
- **Prochaine étape** : P4 désinstallation (campagne sur machine jetable, `WinGetPackageId`, rafraîchissement de la liste, restes vers la corbeille).

## 2026-11-18 18:05 — Nettoyage des branches et JDownloader au catalogue

- Nettoyage : worktree sweet-mclean, dossier C:\tmp\agenstart-uninstall-p2, 6 branches locales et 74 branches distantes fusionnées supprimées. Restent sur origin : main, release-please (PR #109 ouverte) et 4 branches sans PR à trancher (feat/guided-desktop-mvp, feat/installed-software-detection, feat/landing-fr-language-toggle, test/appfactory-oauth-broker).
- Catalogue 0.4.0 : ajout de JDownloader 2 (AppWork.JDownloader, x64/arm64/x86), personal = gem, entertainment = optional. Pas de logo packagé : la ligne affiche les initiales.
- Suites : Application 53, Catalogue 26, Desktop 144, Platform.Windows 152, Recommendations 24, Uninstall 359, toutes vertes.

## 2026-12-11 12:20 — Optimisation Windows P1 : inventaire en lecture seule

- Branche `feat/windows-tuning-inventory` (PR draft). Sources : design `docs/design/2026-12-11-windows-tuning-module.md` et ADR 0008 (PR #127).
- Nouveau projet `src/AgenStart.Tuning` : catalogue déclaratif strict (`docs/product/windows-tuning.json`, plancher de sécurité refusé au chargement), palier « machine modeste », évaluateur (déjà réglé / diffère / géré par l'organisation / inconnu / guide).
- Lecture seule : `WindowsTuningStateReader` (registre, SPI, schéma d'alimentation, domaine). Aucune écriture, application ni restauration.
- Desktop : onglet utilitaire « Optimisation de Windows » avant Désinstaller ; textes FR/EN.
- Tests : Tuning 28 (nouveau), Desktop 150 ; autres suites inchangées et vertes.
- Reporté : détection HDD (MediaKind), MDM, fonctionnalités facultatives sans élévation, startup-approval (statut inconnu).
- Prochaine étape : P2 (application réversible avec journal de restauration, cf. ADR 0008).

## 2026-12-12 14:48 — Optimisation Windows P1 : les quatre reports levés (PR #128)

- **Branche :** `feat/windows-tuning-inventory`, PR #128 toujours en brouillon.
- **Ce qui est fait, en lecture seule partout :**
  - **HDD :** `StorageSnapshot.Media`, lu par seek penalty `IOCTL_STORAGE_QUERY_PROPERTY`. Il alimente le palier « machine modeste ».
  - **MDM :**
    - `TuningTarget.MdmArea/MdmPolicy`, bloc `mdm` dans le catalogue et le schéma ;
    - statut « géré par l'organisation » si `PolicyManager\current\device\<area>` porte la valeur ;
    - `IsMdmEnrolled` via `Enrollments` ;
    - l'avis de la page couvre domaine ou MDM.
  - **Fonctionnalités facultatives :** lues sans admin via WMI `Win32_OptionalFeature`. Les états sont activé, désactivé, non proposé par l'édition, ou illisible avec la raison affichée.
  - **Démarrage :**
    - sources lues : Run/RunOnce HKCU/HKLM/WOW6432Node, dossiers Démarrage utilisateur et commun, état `StartupApproved` ;
    - la liste s'affiche dans une section de la page ;
    - `null` est renvoyé seulement si toutes les sources échouent.
- **Vérifié :**
  - 7 suites vertes : Application 53, Catalogue 26, Desktop 154, Platform.Windows 152, Recommendations 24, Tuning 44, Uninstall 359 ;
  - `dotnet format` propre ;
  - `--icon-smoke` exit 0 ;
  - sonde réelle sur ce PC : WSL désactivé, VMP activé, 11 entrées de démarrage, disque SSD.
- **Limite connue :** les politiques MDM à portée utilisateur (`PolicyManager\current\<SID>`) ne sont pas lues ; seule la portée appareil l'est.
- **Leçon :** LL-017, un report exige une dépendance nommée et une condition de déclenchement.

## 2026-12-12 17:09 — Optimisation Windows P2 (application / restauration, expérimental)

- PR brouillon #129 (`feat/windows-tuning-apply`, base `feat/windows-tuning-inventory` = #128). Commit P2 poussé.
- Contenu : `TuningApplier` + journal versionné (`%AGENSTART_DATA_DIR%/tuning/journal.json`), writer Windows limité à HKCU DWORD + SPI connus, réglage « Expérimental » désactivé par défaut (lu au démarrage).
- Vérifs : 7 suites vertes (exit 0 ; Desktop 156, Tuning 63), `dotnet format` propre, publish win-x64 + `--icon-smoke` exit 0 avec data dir temporaire. Aucun réglage réel modifié (writer factice en test).
- Différé (LL-017) : P3 (HKLM, helper élevé, point de restauration, DISM) — dépend d'une VM jetable ; écritures plan d'alimentation / startup-approval — déclencheur : cible ajoutée au catalogue ; P4 mode machine modeste — dépend de P3.
- Suite : phase 5 (export/import de profil) sur une branche depuis `origin/main`.

## 2026-12-12 17:15 — Phase 5 : export/import de profil (LL-003)

- **Fait** (branche `feat/setup-profile-export`, PR brouillon #130 vers main) : `SetupProfileSelection` (Application) remplace `ToProfileId`/`TryParseProfileId` ; export v2 `profileIds` pour toute la sélection, import v1/v2 avec alias, multi-profils et Gaming ; historique enregistre `ProfileIds` (anciens : résolus par libellé). 16 tests de round-trip. LL-003 marqué corrigé, ADR-0003 étape 4 annotée.
- **Vérifié** : 7 suites vertes (Application 69, Catalogue 26, Desktop 144, Platform.Windows 152, Recommendations 24, Uninstall 359), format propre, publish + `--icon-smoke` exit 0 (AGENSTART_DATA_DIR temporaire).
- **Reste** : suppression de l'enum `UserProfile`/liste radio héritée (déclencheur : prochain changement de la sélection de profils). Tuning P3 (VM jetable) et P4 (dépend de P3) — voir PR #129.

## 2026-12-12 21:02 — Windows tuning P3 (elevated machine scope) and P4 (modest machine)

- Branch `feat/windows-tuning-elevated` (stacked on `feat/windows-tuning-apply`), draft PR #131. Still behind `ExperimentalWindowsTuning`.
- P3: `--tuning-elevated` helper (`ElevatedTuning.Run`, `Program.RunElevatedTuning`) with one UAC prompt per batch. The restore point comes first; exit code 3 means none was made, and the batch then waits for consent. The machine journal sits in `%ProgramData%\AgenStart\tuning` behind a protected ACL. Restores are checked against the catalogue.
- P4: `ModestMachine` in the recommendation request moves heavy Recommended and Gem entries down to Optional.
- Verified with fakes only. No real elevation, HKLM write, DISM run or restore point was made on the dev machine.
- Still to do: an end-to-end run on a Windows VM, a real check on a machine with 8 GB or less, "restore anyway" for machine settings, the machine-wide StartupApproved list, and removing the flag.

## 2026-12-14 11:25 — Windows tuning: "Restore anyway" for machine settings (#131)

- Commit b397c7d on `feat/windows-tuning-elevated`, pushed. PR #131 is still a draft and its body is updated.
- The helper takes `--overwrite-drift` (restore only) and returns `Drifted = 4`. On the page, a drifted machine row offers "Restore anyway", which runs the helper once more.
- Checks: Tuning 81/81 and Desktop 159/159 pass, format is clean, the Release build has 0 errors. The publish and `--icon-smoke` were not run again.
- Startup programs (`startup.review`, user and machine): not done. No `StartupApproved` writer exists for either scope, and the page needs one row per program. This is a separate PR. Trigger: #131 is reviewed.
- Parallel installation: `main` already prepares downloads in parallel with a limit (#60), and installs are sequential on purpose. No branch or PR is open on this.

## 2026-12-15 08:31 — Windows tuning: startup programs (startup.review)

- Commit 99ba642 on `feat/windows-tuning-startup` (stacked on `feat/windows-tuning-elevated`, #131), pushed; draft PR opened against #131's branch.
- Each startup entry is its own setting `startup.review.<base64url(location|name)>`, rebuilt from the id alone (`StartupTuning.FromId`), so the elevated helper needs no catalogue entry and restore works after the program left its Run key. RunOnce entries get no row action.
- Writes the `StartupApproved` flag (`03 00…` off) like Task Manager, HKCU in place, HKLM through the elevated batch. New journal mechanism `startup-approval` keeps the original bytes; restore writes them back or deletes the value if it was absent. Any odd first byte counts as already off.
- All-users rows are never pre-ticked (no security/driver detection needed); organisation-managed entries get no action.
- Checks: Tuning 96/96, Desktop 160/160, Platform.Windows 164/164 pass, format is clean, builds have 0 errors. Not run on a real machine (no registry write was made); the app UI was not opened.

## 2026-12-15 08:46 — Windows tuning merged into main (#128, #129, #131, #133, #130)

- Review before merge: batch now attempts every machine setting, DISM timeout and refused feature names count as Failed, the page no longer stays loading after an unexpected fault (commit 1811ee9, 1 new test).
- Merged with merge commits in stack order, then #130 after resolving a PASSATION-only conflict (both entries kept, chronological).
- main: all 7 test projects green (900 tests), Desktop builds, whitespace format clean.
- Open: issue #135 (WSL restore before the DISM reboot: needs a real-machine check of WMI while the enable is pending, before the first release that ships features.wsl; machine folder DACL; HKLM registry view). Real-machine test of the tuning page still to do.

## 2026-12-15 08:51 — Windows tuning: candidate settings from an external optimiser script

- Branch feat/windows-tuning-more-settings: catalogue 2026.12.15-p1 adds four HKCU settings (visual.shell-animations, visual.transparency, gaming.background-recording, suggestions.windows-tips), en/fr strings, one applier test per setting (apply then restore every value).
- verifiedOn is 26300 only: values read, never written, on this machine. Read them on 19045 and 26100 before claiming those builds.
- Policies (B) not added: policy-value is not writable and any present policy reads as managed; see issue #137. Services #138, scheduled tasks #139, power plan and hibernation #140.
- Sorting of every candidate (added, deferred with trigger, refused): docs/design/2026-12-15-windows-tuning-candidates.md.
- Checks: all 7 test suites green (Tuning 101), whitespace format clean. Nothing applied on the real machine.

## 2026-12-15 08:54 — Windows tuning candidates merged

- PR #141 merged into main (c213213): catalogue 2026.12.15-p1 with visual.shell-animations, visual.transparency, gaming.background-recording, suggestions.windows-tips.
- Review fix before merge: the game recording explanation no longer claims manual recording (Win+Alt+R) still works; that was not verified.
- Next: read the new values on 19045 and 26100 before adding them to verifiedOn; issues #137 (policy writes), #138 (services), #139 (scheduled tasks), #140 (power plan, hibernation); #135 still open.

## 2026-12-11 11:09 — Conception du module « Optimisation de Windows »

- Branche `docs/windows-tuning-design` : note `docs/design/2026-12-11-windows-tuning-module.md` et ADR-0008 (Proposed), sans code et sans aucun réglage modifié sur la machine.
- Décisions : catalogue déclaratif `windows-tuning.json` avec une provenance obligatoire par cible, une liste fermée de mécanismes typés (aucun service, script ni AppX) et une restauration par instantané de l'état réel (une valeur absente est supprimée, une dérive n'est pas écrasée). Plancher de sécurité codé en dur (Defender, Windows Update, UAC…). Les cibles machine passent par l'exécutable élevé existant.
- Lacune relevée : `StorageKind` ne distingue pas HDD et SSD. P1 ajoute `MediaKind` (MSFT_PhysicalDisk) et `HasBattery`, en ajout seulement.
- Reuse-first : WinUtil, Win11Debloat, Sophia et O&O → Learn. Toutes ces restaurations écrivent une valeur par défaut supposée au lieu de l'état d'origine. Décision : Build.
- Prochaine étape : revue de la PR en brouillon, puis P1 en lecture seule.

## 2026-12-04 13:24 — Gestionnaire de téléchargement dans l'installation

- **Branche** : `feat/download-manager` (non poussée). Ajoute aux téléchargements de l'étape Installation : file avec pause/reprise par ligne et « tout mettre en pause / tout reprendre », relance automatique après coupure réseau (`DownloadRetryPolicy.Default` 5/15/45 s, statuts transitoires seulement), vitesse et temps restant (`DownloadRateEstimator`).
- **Limites winget assumées** : pas de reprise HTTP Range (une reprise ou une relance repart de zéro, et l'UI le dit), pas de limite de débit, pas de cache entre deux lancements. Documenté dans `docs/architecture/installation-orchestrator.md` (section Download manager).
- **Suites** : Application 70, Catalogue 26, Desktop 153, Platform.Windows 152, Recommendations 24, Uninstall 359, toutes vertes ; `dotnet format --verify-no-changes` propre.
- **À vérifier en réel** : pause et reprise sur un vrai téléchargement winget (annulation du processus, la ligne passe « En pause », la reprise relance) ; affichage de la vitesse.
- **Prochaine étape possible** : cache inter-lancements des installateurs vérifiés ; téléchargeur HTTP propre avec Range et limite de débit, sous ADR (règle « pas d'URL d'installateur arbitraire »).

## 2026-12-04 14:10 — Gestionnaire de téléchargement : passe visuelle

- **Branche** : `feat/download-manager` (worktree `vigilant-bose-8ede27`), deux commits locaux, **non poussés**, pas de PR.
- **Fait** : en-tête « Débit total » avec gros chiffre et graphe ; par ligne : graphe de vitesse (`SpeedSparkline`, historique borné `SpeedHistory`), point d'état animé, fond coloré selon l'état (téléchargement, pause, relance), barre plus épaisse et animée, couleur avertissement en pause ; boutons pause et reprise en icônes avec infobulle et nom accessible.
- **Preuves** : Desktop 158 tests verts (5 nouveaux dans `DownloadSpeedGraphTests`) ; `dotnet format --verify-no-changes` propre ; vue rendue avec de faux téléchargements (harnais hors dépôt, sans winget), en palette claire et sombre.
- **À vérifier en réel** : rendu pendant un vrai téléchargement winget (le graphe se remplit à 1 point par seconde).
- **Prochaine étape** : push et PR sur accord de l'utilisateur.

## 2026-12-04 14:20 — Étude critique du gestionnaire de téléchargement
- **Branche** : `feat/download-manager`, toujours non poussée ; aucun code modifié par cette étude.
- **Constat principal** : la progression vient du polling de la taille du fichier (`WinGetPreparedPackage.cs`), la taille totale n'est connue qu'à la fin (`WinGetProvider.cs`, `BytesRequired = BytesDownloaded`), d'où une barre souvent indéterminée et un temps restant impossible.
- **Pistes priorisées** : 1) API COM `Microsoft.Management.Deployment` (vrais BytesRequired) ; 2) diagnostic `network.downloader` (Delivery Optimization / wininet) ; 3) temps restant lissé et arrondi ; 4) animation infinie du point d'état à rendre conforme WCAG 2.2.2 ; 5) cache vérifié entre lancements ; 6) téléchargeur HTTP propre (Range, segments) sous ADR seulement.
- **Non vérifié** : défaut réel de `network.downloader`, signature exacte de `DownloadPackageAsync` (source non officielle).
- **Prochaine étape** : choix de l'utilisateur sur la première piste ; push et PR toujours sur accord.

## 2026-12-04 14:36 — Correction de l'étude, lancement de l'API COM WinGet
- **Correction** : l'entrée précédente se trompait. La taille totale est déjà connue en direct : `WinGetProgressParser` lit « X MB / Y MB » sur la sortie de winget. Le seul vrai trou : un pourcentage seul (« 42% ») est perdu en route (le `Fraction` de `PackagePreparationProgress` ne va pas jusqu'à l'instantané), donc la barre devient indéterminée.
- **Décision de l'utilisateur** : migrer quand même le téléchargement vers l'API COM `Microsoft.Management.Deployment`, en connaissant le coût (TFM Windows, activation COM, contre-raisons de l'ADR-0004).
- **Réutilisation** : NuGet `Microsoft.WindowsPackageManager.ComInterop` (stable 1.29.380, winget local 1.30.310). Implémentation de référence : `microsoft/winget-cli` `src/PowerShell/Microsoft.WinGet.Client.Engine` (`PackageManagerWrapper`, `DownloadCommand`, `ManagementDeploymentFactory`).
- **Prochaine étape** : conception par l'architecte, puis un adaptateur COM avec repli sur la CLI, un nouvel ADR et des tests sans téléchargement réel. Branche `feat/download-manager`, non poussée.

## 2026-12-07 14:58 — Téléchargement WinGet par l'API COM, avec repli sur la CLI
- **Fait** : ADR-0008. Le Desktop télécharge via `DownloadPackageAsync` (progression typée : file d'attente, octets, taille totale). Le repli sur `winget download` ne se fait que pour une panne COM : absente, contrat trop ancien, session élevée, catalogue injoignable ou serveur perdu. Il repart d'un dossier vidé. Les trois premiers cas coupent COM pour tout le processus.
- **Code** :
  - adaptateur `src/AgenStart.Platform.Windows.WinGetCom` (TFM Windows, NuGet ComInterop 1.29.380, activation hors processus par CLSID) ;
  - contrat `IWinGetComClient`, `WinGetComOutcomeMapper` et `WinGetProviderOptions` dans Platform.Windows ;
  - `WinGetProviderFactory` dans le Desktop ;
  - variable `AGENSTART_WINGET_DOWNLOAD_BACKEND=auto|com|cli`.
- **Preuves** : 856 tests verts (Platform.Windows 211, Desktop 166, Uninstall 359, Application 70, Catalogue 26, Recommendations 24). `dotnet format` est propre. Aucun test ne touche le vrai WinGet (faux `IWinGetComClient`).
- **Non vérifié** : le vrai téléchargement COM. Test manuel à faire : `AGENSTART_WINGET_DOWNLOAD_BACKEND=com` sur un petit paquet.
- **Attention** : le disque C: est plein (~0,8 Go libre). Les anciennes sorties `bin/obj` en `net10.0` du Desktop ont été supprimées pour pouvoir compiler.
- **Prochaine étape** : test manuel COM, puis push et PR sur accord. Branche `feat/download-manager`, non poussée.

## 2026-12-07 16:34 — PR du gestionnaire de téléchargement

- Branche `feat/download-manager` poussée, PR https://github.com/EagleFox31/AgenStart/pull/126 vers `main`.
- Vérification Vercel en échec : « Account is blocked » côté compte Vercel, sans lien avec le code (les PR précédentes passaient).
- Reste à faire : test manuel d'un vrai téléchargement COM (`AGENSTART_WINGET_DOWNLOAD_BACKEND=com`, petit paquet), puis revue et fusion.

## 2026-12-15 09:00 — Course entre pause et reprise rapide du téléchargement

- Fusion de `origin/main` dans `feat/download-manager` (seul conflit : PASSATION.md, entrées de main d'abord).
- Bug produit (signalé par un test intermittent) : après une pause, si l'utilisateur reprend avant que l'orchestrateur ait vu la fin de la tentative, le drapeau de pause est déjà effacé. Le résultat « Cancelled » (ou l'exception d'annulation) était alors pris pour une annulation définitive, et l'élément finissait Cancelled ou Failed.
- Cause racine : la décision « arrêt par pause » lisait un état modifiable (`PauseRequested`) au lieu d'un fait figé de la tentative.
- Correctif : `InstallationOrchestrator` teste `attempt.IsCancellationRequested` (seule la pause annule ce jeton, hors annulation de l'appelant).
- Prévention : test déterministe `ResumeBeforeThePausedAttemptReturns_StillRestartsTheDownload` (échoue sans le correctif, dans les deux variantes) ; 40 passages de `DownloadManagerTests` sans échec.
- Leçon : pour savoir pourquoi une opération s'est arrêtée, lire le jeton de cette opération, pas un drapeau que l'utilisateur peut changer entre-temps.

## 2026-12-15 09:22 — Optimisation Windows : #135 et #137 livrées

- #135 : PR #143 fusionnée. La vue registre 64 bits est forcée, le dossier machine est refusé s'il est inscriptible par les utilisateurs standard (DACL), et la restauration réécrit toujours les fonctionnalités optionnelles.
- #137 : PR #146 fusionnée. L'assistant élevé écrit les valeurs `policy-value` HKLM. Une stratégie présente reste « gérée par l'organisation » sauf si le journal machine prouve qu'AgenStart a écrit cette valeur précise (`TuningApplier.Owns`). Le format du journal ne change pas (`registry-value`, Original null : la restauration supprime la valeur). Une ligne posée en stratégie affiche une mention en/fr.
- Suites vertes : Tuning 108, Desktop 183, Platform.Windows 229.
- Reporté : les entrées de catalogue (Search, Feeds, Activity, DODownloadMode, Edge). Elles dépendent d'URL Microsoft Learn vérifiées et se feront dans une PR dédiée, où l'on décidera aussi de la présélection (`IsPreselected`) des stratégies. Restent ouvertes : #140, #139, #138, #119, #15.

## 2026-12-15 09:14 — UX lot 1 : note de recherche et guide SmartScreen

- Branche `feat/ux-research-smartscreen` (depuis `origin/main` e85e904).
- Note `docs/research/2026-12-15-ux-ui-cx-recommendations.md` : recommandations, sources, statut par lot, hors périmètre.
- Guide « Windows a protégé votre PC » : README (section distribution) et site (bloc repliable dans la carte de fin, textes FR dans `app.js`). Les versions publient un `.exe.sha256.txt` (vérifié sur v0.4.1).
- Preuves : `node --check site/app.js`, `build-assets.mjs` sans modification de `index.html`.
- Pas de CLAUDE.md ni AGENTS.md dans le dépôt.
- Suite : lots 2 (accessibilité), 3 (retour d'installation), 4 (clarté), une PR chacun.

## 2026-12-15 09:17 — UX lot 2 : accessibilité

- Branche `feat/ux-accessibility` (depuis `origin/main` e85e904).
- `AutomationProperties.LiveSetting="Polite"` (propriété vérifiée dans Avalonia 12.1.2) sur :
  - l'état et l'élément en cours de l'installation ;
  - le titre et le message de fin d'analyse (Aperçu, Votre PC) ;
  - l'avis d'erreur et le résultat de la désinstallation.
- Cibles : les cases à cocher sans libellé passent de `MinWidth="0"` à `24` (Recommandations, Réglages). Les boutons font déjà 28 px ou plus.
- Contraste : le gris « muted » Apple passe de #6E6E73 à #636368 (générateur et palette). Avant : 4,40:1 sur le fond SoftTeal et 3,85:1 sur Fill posé sur ce fond. Après : 5,19:1 et 4,54:1. Les palettes AgenStart, Google et Dark étaient déjà à 4,5:1 ou plus.
- Couleur seule : rien à corriger. Les badges, les statuts « Échec » et les tuiles ont tous un texte ou une icône.
- Bouclier : ajouté sur « Désinstaller » et sur sa confirmation quand `ShowElevationNote` est vrai. C'est le seul view-model qui connaît l'élévation.
- Preuves : 1004 tests verts sur 7 projets. `dotnet format` Desktop propre.

## 2026-12-15 09:21 — UX lot 3 : retour d'installation

- Branche `feat/ux-install-feedback` (depuis `origin/main` a02dfdf).
- Progression numérotée :
  - « Application 3 sur 12 » sous « Tâche en cours » (`InstallationQueueStatus.Position`) ;
  - le nom et la phase existaient déjà (#124/#126).
- Échecs en langage clair : `InstallationQueueStatus.FailureHint` traduit le statut normalisé (`PackageOperationStatus`, issu de `WinGetResultNormalizer`) en cause et action :
  - réseau ;
  - droits ou stratégie ;
  - application introuvable ;
  - contrat refusé ;
  - WinGet absent ;
  - vérification ;
  - message générique.
  Sans statut, il se rabat sur le code d'orchestration. Le message brut et le code passent dans un `Expander` « Détails techniques » replié.
- Espace disque : non fait. Aucune taille de paquet n'est connue avant l'installation : le catalogue n'a pas de champ taille, et WinGet ne donne `BytesRequired` qu'au téléchargement. Bloqueur : il faudrait une source de taille, par exemple l'en-tête HTTP de l'installeur à la résolution.
- Preuves : 1025 tests verts sur 7 projets, dont 14 nouveaux. `dotnet format` propre (Desktop et Desktop.Tests).

## 2026-12-15 09:24 — UX lot 4 : clarté

- Branche `feat/ux-clarity` (depuis `origin/main` a02dfdf).
- Recommandations : la raison passe à la ligne au lieu d'être tronquée (liste compacte, ligne 46 de `RecommendationsView`).
- Historique : l'état vide dépend de `ShowHistoryEmptyState` (vrai seulement une fois l'historique lu) ; il ne s'affiche donc plus pendant le chargement. Le texte dit quoi faire.
- Désinstallation : « aucun programme » et « aucun résultat » indiquent l'action (Actualiser, ou corriger/effacer la recherche).
- Rapport : bouton « Signaler un problème ».
  - Il ouvre un ticket GitHub prérempli via `ReportIssueLink` : version, Windows, compteurs, puis id catalogue + état + statut + code des éléments non réussis.
  - Pas de message moteur, qui peut contenir un chemin ou un nom de compte.
  - Constante `ReportIssueLink.RepositoryUrl` ajoutée : le C# n'en avait pas, la seule occurrence était dans `site/app.js`.
- Libellés « paquets » → « applications » : `Review.AllowWinGetToAcceptRequired` et `Settings.PackageAgreements`.
- Non fait : `ExportThisSetup`, déjà livré (#130).
- Preuves : 1013 tests verts, dont 2 nouveaux. `dotnet format` propre.

## 2026-12-15 09:40 — Vérification visuelle des écrans UX (#144 à #149)

- Rendu hors écran (Avalonia.Headless + Skia, projet jetable hors dépôt) des écrans Installation, Rapport, Historique, Recommandations et Désinstallation, en clair et en sombre.
- Corrigé : l'Expander « Détails techniques » utilisait le style Fluent par défaut (en-tête noir en sombre) ; ses clés Fluent sont maintenant reliées à la palette dans `Styles/AgenStartTheme.axaml`.
- Corrigé : logos Firefox et GOG monochromes (noirs, invisibles en sombre) ; couleur de marque ajoutée au `path`.
- Restent (mineurs, non traités) : ligne en échec du rapport sans cause ni couleur ; compteur de désinstallation qui compte les résultats filtrés ; « 0 s » avant le premier chronométrage.

## 2026-12-15 09:44 — Optimisation Windows : services (#138) et tâches planifiées (#139)

- #138 (PR #150, fusionnée) : mécanisme `service-start-type`.
  - Lecture du type de démarrage depuis HKLM `Services\<nom>`. Écriture par `sc.exe config` uniquement depuis le writer élevé.
  - SysMain et WSearch sont proposés seulement sur un poste modeste dont le disque système est un HDD (`applicability.requiresHardDisk`).
  - ADR-0009.
- #139 (PR #152, fusionnée) : mécanisme `scheduled-task`.
  - Lecture CIM `MSFT_ScheduledTask`. Écriture par `schtasks /Change /TN <chemin> /ENABLE|/DISABLE` depuis le writer élevé.
  - Une tâche absente vaut `disabled` : rien n'est écrit ni journalisé.
  - Réglage `privacy.telemetry-tasks` : 7 tâches (CEIP, Application Experience, Feedback\Siuf), optionnel pour tous les profils. Catalogue `2026.12.15-p3`.
  - Plancher de sécurité : mêmes fragments que pour le registre, plus `\UpdateOrchestrator` et `\WaaSMedic`.
  - ADR-0009 amendé.
- Limite connue : une tâche supprimée après l'application fait échouer la restauration au moment de `schtasks`. L'entrée du journal est alors gardée.
- Rien n'a été exécuté sur la machine (ni `sc`, ni `schtasks`) : les écritures sont couvertes par des faux.
- Preuves : Tuning 161, Platform.Windows 246 et Desktop 199 tests verts. `dotnet format` propre.

## 2026-12-15 09:49 — Trois correctifs UX mineurs (fix/minor-ux)

- Rapport : une ligne en échec affiche la cause (même texte que la file d'installation) et le résultat en rouge.
- Désinstallation : avec une recherche active, l'en-tête affiche « x sur N programmes · taille ».
- Installation : le chronomètre de phase reste vide avant la première seconde (plus de « 0 s »).
- Preuve : 7 projets de tests verts (1 066), dotnet format sans écart.

## 2026-12-15 10:15 — Identité Apple du thème

- Branche `feat/apple-identity` : palette Apple (fond #F2F2F7, séparateurs #D1D1D6, cases cochées vertes #34C759), police Inter (`Avalonia.Fonts.Inter`, OFL), grands titres en gras, boutons capsule, barre d'onglets translucide sur Mica (repli opaque).
- 4 nouvelles clés dans les 4 palettes (`AgenWindowBrush`, `AgenPillRadius`, `AgenTitleWeight`, `AgenCheckOnBrush`) ; les autres thèmes gardent leur rendu.
- Accent gardé à #0071E3 (contraste AA avec texte blanc) au lieu de #007AFF.
- Non fait : curseur glissant animé du contrôle segmenté, transitions à ressort, séparateurs décalés ; Mica non vérifié sur une vraie fenêtre Windows.

## 2026-12-15 10:18 — Optimisation : mode d'alimentation et fichier d'hibernation (#140, PR #155)

- `power.high-performance` : mode Performances élevées via `PowerSetActiveScheme`, en portée utilisateur (sans élévation). Le GUID d'origine est journalisé. Recommandé pour Gaming.
- `power.hibernation-file-reduced` : nouveau mécanisme `hibernation-file-type`. Il passe par `powercfg /hibernate /type reduced`, en portée machine élevée, et journalise le type précédent. Réservé aux machines modestes.
- Nouvelle applicabilité `requiresNoBattery` (`GetSystemPowerStatus`) : une batterie, ou une lecture inconnue, masque les deux réglages.
- Mode absent ou hibernation désactivée : « non disponible ». État illisible : « inconnu ». Catalogue `2026.12.15-p4`, ADR-0009 amendé.
- Rien n'a été écrit sur la machine (aucun `powercfg /h`, aucun `/setactive`). Les écritures sont couvertes par des faux.
- Preuves : Tuning 174, Platform.Windows 265 et Desktop 201 tests verts. `dotnet format` propre, CI verte.
- Non vérifié en réel : l'effet de `PowerSetActiveScheme` sur une machine Modern Standby, où le mode est masqué. Dans ce cas, le réglage est classé « non disponible ».

## 2026-12-15 10:24 — Guide « Comment faire… ? » (feat/user-guide)

- Le choix de la langue existe déjà à l'onboarding (étape 1, `OnboardingStep.Language`).
- Nouveau bouton « ? » (F1) dans la barre d'onglets : un panneau de recherche (accents et casse ignorés) liste 8 sujets ; un clic ouvre l'écran cible et, dans Paramètres, fait défiler jusqu'à la ligne visée, lui donne le focus et la teinte 2,5 s.
- `GuideViewModel` (sujets déclarés en un seul endroit), `MainWindowViewModel.GuideAnchorRequested`, ancres `x:Name` dans `SettingsView`, clés `Guide.*` FR/EN.
- Preuves : Desktop 209 tests verts (8 nouveaux dans `GuideTests`, dont la présence de chaque ancre dans SettingsView).
- Non vérifié : rendu du panneau dans l'app réelle (pas de capture headless de MainWindow, qui branche les vrais services).

## 2026-12-15 10:40 — Optimisation : trois services d'arrière-plan

- Branche `feat/tuning-more-services` (depuis main d1e360d). Ajouts au catalogue `docs/product/windows-tuning.json` :
  `privacy.diagtrack-service` (DiagTrack → disabled, optionnel tous profils), `background.maps-broker`
  (MapsBroker → manual, palier modeste), `privacy.geolocation-service` (lfsvc → disabled, risque moyen, optionnel).
- Les ids `services.*` sont réservés aux réglages « disque dur » (test ServiceTuningTests) : ne pas les y ranger.
- Un réglage sans recommandation ni palier n'est jamais affiché (TuningEvaluator) : le test ajouté le couvre.
- Preuve : Tuning 177/177, Desktop 209/209. Non vérifié sur machine réelle (aucun service modifié ici).
- Candidats écartés exprès : wisvc (Insider), DoSvc, InstallService, services *_xxxx par utilisateur.

## 2026-12-15 10:45 — #119 P4 : restes côté utilisateur vers la Corbeille

- Livré : #159 (cœur : `ILeftoverRemover`, `LeftoverCleanupSession`) et #161 (Windows `RecycleBinRemover` + interface bureau), fusionnées.
- Comportement : après une désinstallation officielle réussie, les restes cochés (fichiers, dossiers, raccourcis côté utilisateur) partent à la Corbeille après confirmation ; consentements séparés pour les données personnelles et les gros volumes ; un élément que la Corbeille ne peut pas recevoir reste en place (veto `PreDeleteItem`, LL-018).
- Garde-fous : `IFileOperation` autorisé uniquement dans `RecycleBinRemover.cs`, `SHFileOperation` interdit ; tests purs, jamais la vraie Corbeille.
- Reste pour #119 (laissée ouverte) : P5, restes côté machine (registre, tâches, pare-feu) via l'exe élevé.

## 2026-12-15 11:14 — #119 P5a : restes de portée machine via le helper élevé

- Livré : #163 (cœur : `LeftoverScope.IsMachineScope`, session en mode Machine, export avant suppression des clés HKLM) et #164 (helper `--uninstall-elevated`, `LeftoverCleanupRouter`, `ElevatedLeftoverLauncher`, `RegistryLeftoverRemover`, messages fr/en).
- Fonctionnement : éléments utilisateur → Corbeille dans le processus ; éléments machine → une seule invite UAC, le helper replanifie et ne garde que les empreintes identiques ; journal et sauvegardes `.reg` sous `%ProgramData%\AgenStart\uninstall\`. UAC refusé = rien touché, message dédié.
- Tests : fakes uniquement (aucun UAC, `reg.exe`, suppression registre ni Corbeille réels). Application 121, Platform.Windows 278, Desktop 221, tous verts.
- Non vérifié : vraie invite UAC, `reg import` de restauration et clés WOW6432Node, à faire sur la machine jetable (critère d'acceptation P5 encore ouvert).
- Reste : P5b (tâches planifiées, pare-feu) → #165. #119 reste ouverte.

## 2026-12-15 14:17 — Landing : migration Vercel → Cloudflare Pages (intégration Git native)
- Contexte : Vercel bloqué (`402 DEPLOYMENT_DISABLED`), site hors ligne. Voie retenue par le propriétaire : intégration GitHub native de Cloudflare Pages (pas d'OIDC AppFactory, réservé à `Trigenys/` ; pas de secrets Cloudflare dans le dépôt). ADR-0008.
- Fait : projet Pages `agenstart` créé (dépôt EagleFox31/AgenStart, branche `main`, build `node site/build-assets.mjs`, sortie `site`) → https://agenstart.pages.dev qualifié (assets générés, robots/sitemap, liens de téléchargement résolus vers v0.4.1 `win-x64.exe`, canonical, OG, Twitter).
- Branche `chore/cloudflare-pages` : ADR-0008, README et site/README mis à jour, `vercel.json`, `api/og.js`, `package.json` supprimés, sorties de build ignorées.
- Ancien projet Pages `agenstart-landing` (source `Trigenys/agenstart-landing`, sans domaine) : laissé tel quel, retrait à décider.
- Backlog AppFactory : Trigenys/appfactory#308 (dépôts externes en liste blanche, permissions par dépôt, workflow et ressource).
- Reste : ajouter le domaine `agenstart.trigenys.com` au projet Pages puis passer le CNAME chez Spaceship (actuellement vers Vercel) à `agenstart.pages.dev` ; fusionner la PR seulement après qualification du domaine.

## 2026-12-15 14:19 — Landing : domaine personnalisé ajouté sur Cloudflare Pages
- Fait : `agenstart.trigenys.com` ajouté au projet Pages `agenstart` (méthode « My DNS provider »), statut en attente du DNS.
- Action propriétaire : chez Spaceship, enregistrement CNAME `agenstart` → `agenstart.pages.dev` (remplace la cible Vercel actuelle), puis « Check DNS records » dans Cloudflare (Custom domains).
- Ensuite : vérifier `curl -sI https://agenstart.trigenys.com` (200, servi par Cloudflare), puis fusionner la PR #167 et retirer l'app GitHub Vercel du dépôt.

## 2026-12-15 14:27 — Landing : agenstart.trigenys.com servi par Cloudflare Pages
- DNS Spaceship changé par le propriétaire : CNAME `agenstart` → `agenstart.pages.dev` (vérifié via 8.8.8.8 et launch1.spaceship.net).
- Domaine qualifié : HTTPS valide, 200, `Server: cloudflare`, page, robots, sitemap et assets générés en 200. Certains résolveurs servent encore l'ancienne cible Vercel le temps du TTL.
- Reste : fusionner la PR #167 (accord du propriétaire), puis retirer l'app GitHub Vercel du dépôt (check « Vercel » rouge) ; décider du sort de `agenstart-landing`.

## 2026-12-15 15:18 — Désinstallation P5b (#165) : tâches planifiées et règles de pare-feu
- Fusionné : PR #168 (merge `f302a03`), #165 fermée. #119 : P5 complet (P5a + P5b).
- Le planificateur propose une tâche dont toutes les actions lancent un programme du dossier désinstallé et une règle qui nomme un tel programme (élevées). Tâches `\Microsoft\`, règles Windows ou d'app empaquetée : interdites.
- Seul l'assistant élevé agit : export (`<itemId>.xml` via `schtasks /query /xml`, `<itemId>.firewall.reg`) dans `%ProgramData%\AgenStart\uninstall\backups\<session>\`, puis suppression (`schtasks /delete`, WMI `MSFT_NetFirewallRule.Delete()`). Aucun effacement si l'export échoue.
- Restauration documentée (ADR-0005 §4) : `schtasks /create /tn "<chemin>" /xml <fichier>` ; `reg import <fichier> /reg:64` puis redémarrage de `mpssvc` ou de Windows. Jamais exécutée sur une machine jetable.
- TaskScheduler NuGet : Learn, non adopté.
- Risques : XML de tâche à caractères non ASCII possiblement altéré (page de code de schtasks) ; export/suppression réels jamais lancés.

## 2026-12-15 15:42 — #170 P6 désinstallation : MSIX, orphelins, launchers

- P6a (#171, fusionnée) : applications MSIX de l'utilisateur listées depuis le dépôt AppModel de HKCU, retrait par `winget uninstall --id MSIX\…` ; frameworks, ressources, apps système, winget, Store et Sécurité Windows exclus.
- P6b (#172, fusionnée) : dossiers de `Program Files` non revendiqués listés avec la source `orphan`, en lecture seule (aucune étape officielle, confiance plafonnée à Moyenne, jamais présélectionnés, helper élevé ne connaît pas `orphan`). Suppression = phase future : revérifier sur un inventaire frais + chemins d'image des services.
- P6c (#174, ferme #170) : test figeant le renvoi d'un jeu Steam à Steam (interactif) ; Epic hors périmètre (pas d'entrée de désinstallation).
- Suivi ouvert : #173 (`WinGetPackageId` jamais rempli pour les entrées du registre).
- Non vérifié : inventaire des orphelins sur la vraie machine (faux positifs possibles, sans risque tant que rien n'est supprimable).

## 2026-12-15 15:56 — #173 corrélation winget des entrées du registre livrée

- PR #176 fusionnée (Closes #173) : `WinGetInstalledPackageSource` lit `winget list --source winget --details --output-locale en-US` (lecture seule, ~1,3 s) ; `WinGetCorrelatedInventory` remplit `WinGetPackageId` quand une seule clé ARP (portée, vue X64/X86, nom de clé) correspond, sinon la commande éditeur reste.
- Composée seulement avec la désinstallation expérimentale : la page par défaut reste sans processus (garde-fou Desktop inchangé, vert).
- Tests : Uninstall 416, Platform.Windows 288, Application 124, Desktop 221 ; CI verte.
- Prochaine étape : aucune sur ce sujet. Non vérifié : désinstallation winget réelle via l'app (interdit ici).

## 2026-12-15 17:05 — #178 installation sans client winget livrée

- PR #179 fusionnée (Closes #178) : sans `winget.exe`, `WinGetProvider` passe en mode catalogue (`winget.catalogue-fallback`) : index `source2.msix` → `Public/index.db`, manifeste installeur `microsoft/winget-pkgs`, téléchargement https + SHA256 vérifié, installation par le chemin « préparé » existant. ADR-0010.
- Installeurs acceptés : msi, wix, inno, nullsoft, burn, exe avec switch silencieux ; msix/zip/portable refusés (`winget-catalogue.no-silent-installer`).
- Tests : Platform.Windows 305 (14 nouveaux, fakes), autres suites inchangées et vertes ; CI verte. Essai réel en lecture seule (index + manifeste) OK.
- Limites connues : dépendances, accords et `ExpectedReturnCodes` des manifestes non gérés ; repli seulement si le client manque (pas s'il est en panne).
- Verrous : aucun. Prochaine étape : aucune sur ce sujet. Non vérifié : installation réelle sur une machine sans winget.

## 2026-12-15 17:11 — #15 conception télémétrie livrée

- PR #181 fusionnée (docs seulement) : `docs/design/2026-12-15-privacy-first-telemetry.md`, `docs/adr/0011-privacy-first-telemetry.md`, renvoi dans `docs/security/security-model.md`. #15 fermée.
- Décisions : opt-in par défaut off, liste fermée de champs (pas de modèle, pas d IP), assemblage `AgenStart.Telemetry` sans dépendance Windows, UUID aléatoire, Pages Functions + D1 gratuit, brut 30 j, publication k >= 20.
- Aucun code écrit. Prochaine étape : les 4 étapes de livraison (section 9 du design), à ouvrir en issues si validé.
- Verrous : aucun.

## 2026-12-15 20:54 — Télémétrie : issues d implémentation ouvertes

- Issues ouvertes depuis la section 9 du design #15 : #183 (assemblage Telemetry, DTO, tests de fuite), #184 (consentement, réglages, file locale, dépend de #183), #185 (backend Pages Functions + D1), #186 (API publique et section landing, dépend de #185).
- Aucun code écrit. Prochaine étape : traiter #183.
- Verrous : aucun.

## 2026-12-15 21:40 — #183 telemetry contract delivered

- State: PR #188 merged, #183 closed. New `src/AgenStart.Telemetry` (DTO, `TelemetryDeviceMapper`, `TelemetryJsonContext`), tests `tests/AgenStart.Telemetry.Tests` (45/45), allow-list `docs/product/telemetry-allowlist.json`, workflow `telemetry-tests.yml`. No network code.
- Notes: the golden JSON follows System.Text.Json order (base fields `name`, `day` first, then derived properties; `appVersion` last in the envelope because it is a guarded body property). Manufacturer and form factor are mapper parameters; the Windows platform must supply them.
- Locks: none.
- Next: #184 (opt-in consent, installation id, local queue, platform wiring of manufacturer and form factor), then #185 (server validating against the allow-list), #186.

## 2026-12-15 22:02 — #184 telemetry consent delivered

- Done: PR #190 merged (closes #184). Onboarding has a consent step (Share / Not now, equal weight), Settings toggle is live with "View what AgenStart shares" (exact next batch). Installation id lives in settings (`TelemetryInstallationId`), created at opt-in, removed on opt-out (best-effort `DELETE /v1/installations/{id}`) and on clear local data.
- `TelemetryClient` (queue 200, hourly flush, exit flush, 5 s timeout, one retry) and `HttpTelemetrySender` (endpoint from `AGENSTART_TELEMETRY_ENDPOINT`, https or loopback http; unset = nothing sent). Manufacturer and form factor come from `WindowsComputerSystemReader` (read-only WMI).
- Not checked: the app was not launched by hand; no real endpoint exists yet, so no network call was exercised.
- Locks: none.
- Next: #185 (server validating against the allow-list), #186.

## 2026-12-15 22:29 — #185 serveur de collecte de télémétrie livré

- PR #192 fusionnée (issue #185 fermée). `POST /v1/events` et `DELETE /v1/installations/{id}` en Pages Functions (`functions/v1/`), logique et cron Worker dans `telemetry-server/`, schéma D1 dans `telemetry-server/migrations/`.
- Validation stricte contre `docs/product/telemetry-allowlist.json`, lot rejeté en entier (400) ; aucune IP, aucun User-Agent ni en-tête stocké ; limites 30 req/min par IP (mémoire d'isolat) et 200 lignes/jour par installation.
- Cron quotidien 00:15 UTC : agrégats journaliers (dont installations uniques), purge des lignes brutes après 30 jours, somme des téléchargements des installeurs GitHub Releases.
- La liste autorisée est servie au bundler par `telemetry-server/src/allowlist.js`, généré (`npm run sync-allowlist`) ; un test échoue s'il diverge du JSON. Raison : le build Cloudflare Pages refusait `import … with { type: "json" }`.
- Tests : `cd telemetry-server && npm test` (15, D1 local via wrangler), dont la charge utile exacte du test C# « golden ». CI : `telemetry-server-tests.yml`.
- **Reste à faire par le titulaire du compte Cloudflare** (non fait ici) : `wrangler d1 create agenstart-telemetry`, reporter l'id dans `telemetry-server/wrangler.toml`, `npm run migrate:remote`, `npm run deploy:cron`, lier `TELEMETRY_DB` au projet Pages `agenstart` (prod + preview), éventuellement une règle WAF de limitation sur `/v1/*`. Détail dans `telemetry-server/README.md`. Sans liaison, les endpoints répondent 503 et le client garde sa file locale.
- Suite : #186 (Telemetry 4/4).

## 2026-12-15 22:37 — #186 métriques publiques livrées

- PR #194 fusionnée, issue #186 fermée : `GET /v1/metrics` (`functions/v1/metrics.js` → `telemetry-server/src/metrics.js`), agrégats seuls, cache 1 h, CORS ouvert, 503 sans D1.
- Suppression : k >= 20 sinon `other`, pas de croisement, pas de répartition matériel sous 100 installations. Nouvel agrégat `activated` (enregistrement + `setup_started`) dans le cron.
- Page d'accueil : bloc de chiffres caché si l'endpoint est absent, en erreur ou vide. Nouvelle page `site/privacy.html`, liée dans la section confiance, le pied de page et le sitemap.
- Rien de déployé : l'endpoint répond dès que la liaison D1 de #185 est configurée sur le projet Pages.
- Série télémétrie 1/4 → 4/4 terminée.
