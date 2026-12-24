# final.sh <dossier> <sortie.mp4> : 1920x1080, 60 images/s, 6 secondes
D="$1"; I="$(cd "$(dirname "$0")" && pwd)"
python "$I/serveur.py" 8932 "$D" "$D/Rendu.exe" flux "$2" 1920 1080 60 6 14000000 & P=$!; sleep 1
"/c/Program Files/Google/Chrome/Application/chrome.exe" --headless=new --enable-gpu --use-angle=d3d11 --ignore-gpu-blocklist --user-data-dir="$D/prof3" "http://127.0.0.1:8932/intro.html?w=1920&h=1080&spp=96&dur=6&fps=60" >/dev/null 2>&1 & C=$!
wait $P; kill $C 2>/dev/null
