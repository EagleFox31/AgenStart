# Recommandations UX / UI / CX (2026-12-15)

Revue de l'application de bureau et du site public. Chaque point a une source, un statut et une raison s'il est reporté.

Remarque : sources vues en extrait de recherche, sauf la page Microsoft sur les dialogues.

## Sources

| Réf. | URL | Ce qu'on en retient |
|---|---|---|
| S1 | https://www.w3.org/WAI/WCAG22/Understanding/status-messages.html | Un message d'état doit être annoncé sans prendre le focus (WCAG 4.1.3). |
| S2 | https://www.w3.org/WAI/WCAG22/Understanding/target-size-minimum.html | Cible de clic d'au moins 24 × 24 px (WCAG 2.5.8). |
| S3 | https://www.w3.org/WAI/WCAG22/Understanding/use-of-color.html | La couleur ne doit pas être le seul porteur d'information (WCAG 1.4.1). |
| S4 | https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html | Contraste du texte d'au moins 4,5:1 (WCAG 1.4.3). |
| S5 | https://learn.microsoft.com/windows/apps/design/controls/dialogs-and-flyouts/dialogs | Dialogues : titre clair, action explicite, pas de jargon. |
| S6 | https://learn.microsoft.com/windows/win32/uxguide/mess-error | Message d'erreur : le problème, la cause, l'action ; détails techniques à part. |
| S7 | https://learn.microsoft.com/windows/win32/uxguide/winenv-uac | Bouclier sur les actions qui demandent l'élévation. |
| S8 | https://support.microsoft.com/windows/microsoft-defender-smartscreen-faq | SmartScreen avertit sur les fichiers peu connus et non signés. |
| S9 | https://support.microsoft.com/windows/smart-app-control-frequently-asked-questions-285ea03d-fa88-4d56-882e-6698afdb7003 | Smart App Control peut bloquer sans contournement. |
| S10 | https://www.nngroup.com/articles/visibility-system-status/ | Montrer où en est le système : étape, progression, élément en cours. |
| S11 | https://www.nngroup.com/articles/empty-state-interface-design/ | Un état vide dit ce qui se passe et quoi faire. |

## Recommandations et statut

| # | Recommandation | Source | Statut |
|---|---|---|---|
| 1 | Guide « Windows protège votre PC » (SmartScreen, Exécuter quand même, SHA-256, Smart App Control) dans le README et le site | S8, S9 | Fait, lot 1 (`feat/ux-research-smartscreen`). Les versions publient bien un `.exe.sha256.txt` (vérifié sur v0.4.1). |
| 2 | `AutomationProperties.LiveSetting="Polite"` sur les états qui changent | S1 | Fait, lot 2 (#145). La propriété existe dans Avalonia 12.1.2. |
| 3 | Cibles de clic ≥ 24 × 24 | S2 | Fait, lot 2 (#145) : cases à cocher portées à 24 px, les boutons l'étaient déjà. |
| 4 | Pas d'information portée par la seule couleur | S3 | Déjà couvert, vérifié au lot 2. Les badges de recommandation ont déjà icône et texte. |
| 5 | Contraste du gris « muted » | S4 | Fait, lot 2 (#145) : #6E6E73 → #636368. Seule la palette Apple passe sous 4,5:1 (fond SoftTeal). |
| 6 | Bouclier sur les actions qui demandent l'élévation | S7 | Fait, lot 2 (#145), seulement dans la désinstallation : c'est la seule vue dont le view-model connaît l'élévation. |
| 7 | Progression numérotée « 3 sur 12 » avec l'élément et la phase | S10 | Fait, lot 3 (#147). Élément et phase existaient déjà (#124, #126). |
| 8 | Erreurs WinGet en langage clair, cause et action, détails repliés | S6 | Fait, lot 3 (#147). Le message brut et le code restent dans « Détails techniques », replié. |
| 9 | Espace disque requis / libre avant l'installation | S10 | Non fait : aucune taille de paquet n'est connue avant l'installation (catalogue sans taille, `BytesRequired` seulement au téléchargement). |
| 10 | Raison de recommandation non tronquée | S10 | Fait, lot 4 (#149). |
| 11 | États vides utiles, jamais « vide » pendant le chargement | S11 | Fait, lot 4 (#149). La désinstallation a déjà ses états chargement et aucun résultat. |
| 12 | « Exporter cette configuration » | — | Déjà livré (#130) : le bouton est activé par `MainWindow` dès qu'il y a un rapport. |
| 13 | Lien « Signaler un problème » vers un ticket GitHub prérempli, sans donnée personnelle | S6 | Fait, lot 4 (#149). |
| 14 | « applications » plutôt que « paquets » côté utilisateur | S5 | Fait, lot 4 (#149). |

## Hors périmètre

Non traités dans cette série :

- enquête CES et retour dans l'application ;
- notifications toast ;
- progression dans la barre des tâches ;
- respect du réglage Windows « effets d'animation » ;
- tests utilisateurs ;
- distribution Store / WinGet.

La réversibilité de l'optimisation Windows est déjà couverte. Le module Tuning crée un point de restauration (`WindowsRestorePoint`, avec un choix explicite pour continuer sans) et propose une restauration par réglage (`RestoreCommand`, `RestoreAnywayCommand` dans `WindowsTuningViewModel`).
