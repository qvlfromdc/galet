# Galet

Un dock et des fonds d'écran animés pour Windows 11 (64 bits). Gratuit et open source.

**[Télécharger Galet](https://qvlfromdc.github.io/galet/)**

![La fenêtre de réglages de Galet](images/reglages.jpg)

## Fabriquer Galet soi-même

Rien à installer : Windows 11 contient déjà le compilateur (.NET Framework 4.8).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Le résultat est `bin/Galet.exe`, un seul fichier qui contient tout. Sans le SDK Windows 10 ou 11, Galet se compile quand même, mais sans la conversion des vidéos.

Pour vérifier : `bin/Galet.exe --capture <dossier>` passe les réglages en revue, enregistre des images et écrit `gestes.txt`. Il faut au moins 5 fonds dans la bibliothèque de Galet.

## Où est quoi

| Dossier | Contenu |
| --- | --- |
| `src` | Le dock, les fonds animés, les widgets (C#, WPF) |
| `launcher` | La fenêtre de réglages et l'installation |
| `ressources` | L'intro, le logo animé, WebView2 |
| `outils/intro` | L'intro 3D, calculée dans Chrome avec WebGL |
| `outils/fonds` | Le dessin du logo et de l'icône |
| `index.html`, `images`, `Galet.exe` | La page de téléchargement |

## Données

Galet n'a ni compte, ni publicité, ni statistiques. La page de téléchargement liste ce qui part sur Internet. La jauge Claude lit les pourcentages que Claude Code donne à sa ligne d'état (`src/ClaudeLien.cs`), jamais la connexion de la personne.

## Licence

[MIT](LICENSE) : tu peux utiliser, modifier et partager ce code, en gardant la mention de licence. Les composants WebView2 appartiennent à Microsoft, voir `ressources/webview2/LICENCE-Microsoft.txt`. Galet n'est lié ni à Microsoft, ni à Anthropic.
