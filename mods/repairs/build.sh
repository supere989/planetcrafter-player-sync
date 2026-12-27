#!/usr/bin/env bash
set -euo pipefail
# Build a manager-importable repair ZIP. No third-party libraries are redistributed.
[[ $# == 5 ]] || { echo 'Usage: bash build.sh MANAGED CORE AutoMine.dll QuickStore.dll NEW_OUTPUT' >&2; exit 2; }
managed=$(realpath -e "$1")
core=$(realpath -e "$2")
mine=$(realpath -e "$3")
store=$(realpath -e "$4")
mkdir -- "$5"
out=$(realpath -e "$5")
cd "$(dirname "$0")"
sdk=$(dotnet --list-sdks | awk '$1 ~ /^8[.]/ {v=$1; sub(/^[^[]*\[/,""); sub(/\]$/,""); p=$0} END{if(v) print p "/" v}')
refs=()
for dll in "$managed"/{mscorlib,netstandard,System,System.Core,Assembly-CSharp,EVP5,UnityEngine,UnityEngine.*,Unity.Netcode.Runtime,Unity.InputSystem,Unity.TextMeshPro}.dll "$core"/{BepInEx,0Harmony}.dll; do
    refs+=("-r:$dll")
done
mkdir "$out/plugins"
compile() {
    local name=$1
    shift
    dotnet "$sdk/Roslyn/bincore/csc.dll" -nologo -nostdlib+ -noconfig -target:library -deterministic+ -optimize+ \
        "-out:$out/plugins/$name.dll" "${refs[@]}" "$@"
}
compile ArchitectPreviewGuard ArchitectPreviewGuard/*.cs
compile InventoryLayout ../InventoryLayout/*.cs
compile GuestCraftPreview GuestCraftPreview/*.cs ../shared/InventoryStackingBuild.cs
compile GuestInventoryGuard "-r:$mine" "-r:$store" GuestInventoryGuard/*.cs ../shared/InventoryStackingBuild.cs ../shared/ModTheme.cs
cp README.md manifest.json "$out/"
(cd "$out" && zip -q -X PlayerSyncRepairKit-0.1.0.zip README.md manifest.json plugins/*.dll)
