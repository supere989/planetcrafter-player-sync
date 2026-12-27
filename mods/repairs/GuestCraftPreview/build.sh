#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 3 ]]; then
    echo "Usage: bash build.sh GAME_MANAGED_DIRECTORY BEPINEX_CORE_DIRECTORY OUTPUT_DIRECTORY" >&2
    exit 2
fi

managed=$(cd "$1" && pwd)
core=$(cd "$2" && pwd)
guest_craft_output="$3"
source_dir=$(cd "$(dirname "$0")" && pwd)
sdk=$(dotnet --list-sdks | awk '$1 ~ /^8\./ { v=$1; path=$0; sub(/^[^[]*\[/,"",path); sub(/\]$/,"",path) } END { if (v) print path "/" v }')
compiler="$sdk/Roslyn/bincore/csc.dll"
[[ -f "$compiler" ]] || { echo "A .NET 8 SDK is required." >&2; exit 1; }

refs=()
for file in "$managed"/{mscorlib,netstandard,System,System.Core,Assembly-CSharp,UnityEngine,UnityEngine.CoreModule,Unity.Netcode.Runtime}.dll "$core"/{BepInEx,0Harmony}.dll; do
    [[ -f "$file" ]] || { echo "Missing reference $file" >&2; exit 1; }
    refs+=("-r:$file")
done
mkdir -p "$guest_craft_output"
dll="$guest_craft_output/GuestCraftPreview.dll"
[[ ! -e "$dll" ]] || { echo "Output already exists at $dll" >&2; exit 1; }
dotnet "$compiler" -nologo -noconfig -nostdlib+ -langversion:latest -optimize+ -deterministic+ -target:library -out:"$dll" "${refs[@]}" "$source_dir/GuestCraftPreview.cs" "$source_dir/../../shared/InventoryStackingBuild.cs"
