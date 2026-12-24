# essai.sh <dossier> <largeur> <hauteur> <echantillons> <instants separes par des virgules>
D="$1"; I="$(cd "$(dirname "$0")" && pwd)"
python "$I/serveur.py" 8931 "$D" & P=$!; sleep 1
"/c/Program Files/Google/Chrome/Application/chrome.exe" --headless=new --enable-gpu --use-angle=d3d11 --ignore-gpu-blocklist --user-data-dir="$D/prof" "http://127.0.0.1:8931/intro.html?w=$2&h=$3&spp=$4&ts=$5" >/dev/null 2>&1 & C=$!
wait $P; kill $C 2>/dev/null
for t in ${5//,/ }; do "$D/Rendu.exe" "$D/$t.rgba" "$D/$t.png" $2 $3; done
{ echo '<body style="margin:0;background:#555;display:grid;grid-template-columns:repeat(3,520px);gap:4px">'; for t in ${5//,/ }; do echo "<img src=$t.png width=520>"; done; } > "$D/p.html"
"/c/Program Files/Google/Chrome/Application/chrome.exe" --headless=new --disable-gpu --hide-scrollbars --allow-file-access-from-files --user-data-dir="$D/prof2" --window-size=1570,1290 --screenshot="$(cygpath -w "$D/p.png")" "file:///$D/p.html" 2>&1 | tail -1
