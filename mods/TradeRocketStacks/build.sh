#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 4 ]]; then
    echo "Usage: bash build.sh GAME_MANAGED_DIRECTORY BEPINEX_CORE_DIRECTORY MODCONFMENU_DLL NEW_OUTPUT_DIRECTORY" >&2
    exit 2
fi

managed=$(cd "$1" && pwd)
core=$(cd "$2" && pwd)
menu=$(cd "$(dirname "$3")" && pwd)/$(basename "$3")
mkdir -- "$4"
output=$(cd "$4" && pwd)
cd "$(dirname "$0")"

sdk=$(dotnet --list-sdks | awk '$1 ~ /^8\./ { v=$1; path=$0; sub(/^[^[]*\[/,"",path); sub(/\]$/,"",path) } END { if (v) print path "/" v }')
compiler="$sdk/Roslyn/bincore/csc.dll"
[[ -f "$compiler" ]] || { echo "Install the .NET 8 SDK to build Trade Rocket Stacks." >&2; exit 1; }

references=()
for dll in "$managed"/{mscorlib,netstandard,System,System.Core,Assembly-CSharp,UnityEngine,UnityEngine.CoreModule,UnityEngine.IMGUIModule,UnityEngine.TextRenderingModule,UnityEngine.UI,UnityEngine.UIModule,Unity.Netcode.Runtime}.dll "$core"/{BepInEx,0Harmony}.dll "$menu"; do
    [[ -f "$dll" ]] || { echo "Missing assembly $dll" >&2; exit 1; }
    references+=("-r:$dll")
done

staging="$output/package"
mkdir -p -- "$staging/plugins"
sources=(../shared/InventoryStackingBuild.cs TradeRocketStacks.cs TradeOrderCapacity.cs BulkFeed.cs BulkFeedPolicy.cs TradeRouteWindow.cs TradeRouteMenu.cs)
dotnet "$compiler" -nologo -noconfig -nostdlib+ -langversion:latest -optimize+ -deterministic+ -target:library \
    -out:"$staging/plugins/TradeRocketStacks.dll" "${references[@]}" "${sources[@]}"
cp -- manifest.json README.md "$staging"
rsvg-convert --width 256 --height 256 --output "$staging/icon.png" icon.svg
(
    cd "$staging"
    zip -q -X "$output/Local-TradeRocketStacks-1.0.0.zip" manifest.json README.md icon.png plugins/TradeRocketStacks.dll
)
