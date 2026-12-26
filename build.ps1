# Compile GaletDock (le dock) et Galet (les réglages, qui contient tout) avec le compilateur C# fourni avec Windows
# (.NET Framework 4.8) — aucun SDK à installer.
#   -LanceurSeul : ne recompile que Galet.exe (pratique quand le dock tourne).
param([switch]$LanceurSeul)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw   = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf  = "$fw\WPF"
$out  = Join-Path $here 'bin'
New-Item -ItemType Directory -Force $out | Out-Null

$base = @(
  "$wpf\PresentationCore.dll", "$wpf\PresentationFramework.dll", "$wpf\WindowsBase.dll",
  "$fw\System.Xaml.dll", "$fw\System.dll", "$fw\System.Core.dll", "$fw\System.Drawing.dll",
  "$fw\System.Windows.Forms.dll", "$fw\System.Web.Extensions.dll", "$fw\Microsoft.CSharp.dll",
  "$fw\System.IO.Compression.dll" # scènes Wallpaper Engine livrées en zip
)
$common = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/utf8output', '/codepage:65001',
            "/win32manifest:$here\src\app.manifest", "/win32icon:$here\src\galet.ico", "/resource:$here\src\logo.png,logo.png", "/resource:$here\ressources\logo-anime.jpg,logo-anime.jpg")

# Mises à jour : numéro de cette version, adresse de la fiche en ligne, clé publique qui vérifie la signature.
if (-not $LanceurSeul -or -not (Test-Path "$out\version.txt")) { [IO.File]::WriteAllText("$out\version.txt", (Get-Date -Format 'yyyyMMddHHmm')) }
$update = @("/resource:$out\version.txt,version.txt", "/resource:$here\ressources\maj.txt,maj.txt", "/resource:$here\ressources\maj-cle.xml,maj-cle.xml", "/resource:$here\ressources\nouveautes.txt,nouveautes.txt")

# ---- GaletDock.exe (le dock)
# API Windows modernes (conversion des vidéos, image fixe d'une vidéo).
# Nécessite les métadonnées du SDK Windows pour compiler ; sans elles Galet est compilé sans ces fonctions.
$refs = $base + @("$wpf\UIAutomationClient.dll", "$wpf\UIAutomationTypes.dll", # flèche des icônes cachées
                 "$here\ressources\webview2\Microsoft.Web.WebView2.Core.dll")   # fonds « web » (moteur d'Edge)
$defines = @()
$winrt = @() # les réglages en ont besoin aussi : lire une vidéo image par image
$winmd = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\*\Windows.winmd" -ErrorAction SilentlyContinue |
  Where-Object { $_.Directory.Name -ne 'Facade' } | Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
if ($winmd) {
  $winrt = "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.dll", "$fw\System.Threading.Tasks.dll",
           "$fw\System.Runtime.InteropServices.WindowsRuntime.dll", "$fw\System.Numerics.dll", "$fw\System.Numerics.Vectors.dll",
           "$fw\System.IO.dll", $winmd.FullName
  $refs += $winrt
  $defines += '/define:WINRT'
} else {
  Write-Warning "SDK Windows introuvable : conversion vidéo désactivée (les mp4 H.264 restent lisibles)."
}

if (-not $LanceurSeul) {
  # Lecteur de scènes (effets, particules, scripts) : une page locale dessinée par la carte graphique
  $scenes = @('index.html', 'glsl.js', 'player.js') | ForEach-Object { "/resource:$here\src\scene\$_,scene/$_" }
  & "$fw\csc.exe" @common @scenes @update "/out:$out\GaletDock.exe" @defines ($refs | ForEach-Object { "/reference:$_" }) `
    (Get-ChildItem "$here\src\*.cs" | ForEach-Object FullName)
  if ($LASTEXITCODE -ne 0) { throw "Echec de la compilation de GaletDock.exe" }
  Write-Host "OK -> $out\GaletDock.exe"
  Copy-Item "$here\ressources\webview2\*.dll" $out -Force
}

# ---- Galet.exe (réglages) : partage la configuration et les utilitaires du dock
# Galet.exe contient le dock, l'image de l'intro et le fond animé : un seul fichier à envoyer (voir launcher\Installer.cs).
$embed = @("/resource:$out\GaletDock.exe,GaletDock.exe", "/resource:$here\ressources\intro.jpg,intro.jpg", "/resource:$here\ressources\ouverture.mp4,ouverture.mp4",
           "/resource:$here\ressources\webview2\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll",
           "/resource:$here\ressources\webview2\WebView2Loader.dll,WebView2Loader.dll")
$embed += Get-ChildItem "$here\ressources\fonds\*" -ErrorAction SilentlyContinue | ForEach-Object { "/resource:$($_.FullName),fonds/$($_.Name)" }
& "$fw\csc.exe" @common @embed "/out:$out\Galet.exe" @defines (($base + $winrt) | ForEach-Object { "/reference:$_" }) `
  "$here\src\Native.cs" "$here\src\Services.cs" "$here\src\IconStyle.cs" "$here\src\LogoFrames.cs" "$here\src\WallTones.cs" "$here\src\ScenePackage.cs" "$here\src\UiSound.cs" "$here\src\Fluid.cs" "$here\src\Memoire.cs" "$here\src\WallCrop.cs" "$here\src\WallStill.cs" "$here\src\FrameGrab.cs" "$here\src\GifLoader.cs" "$here\src\ClaudeLien.cs" "$here\src\OldClient.cs" (Get-ChildItem "$here\launcher\*.cs" | ForEach-Object FullName)
if ($LASTEXITCODE -ne 0) { throw "Echec de la compilation de Galet.exe" }
Write-Host "OK -> $out\Galet.exe"
