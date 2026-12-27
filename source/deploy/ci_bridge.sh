#!/usr/bin/env bash
set -Eeuo pipefail
cd "$(dirname "$0")/.."
refs=build/ci-refs
catalog=deploy/contracts/api.json
step=framework
summary=${GITHUB_STEP_SUMMARY:-/dev/null}
trap 'status=$?; echo "Bridge build failed during $step (exit $status)." >> "$summary"; exit "$status"' ERR
bash deploy/ci_framework.sh "$refs"
step=contracts
sha256sum "$catalog" | tee -a "$summary"
dotnet restore deploy/contracts/Contracts.csproj --locked-mode --lock-file-path "$PWD/deploy/contract-dependencies.lock.json"
dotnet run --no-restore --project deploy/contracts/Contracts.csproj --configuration Release -- emit "$catalog" "$refs"
step=compilation
bash plugin/build.sh "$refs" "$refs" "$refs/ModConfMenu.dll" build/plugin
step=verification
# This digest comes from compiling the same sources against the installed game
# and mod assemblies with .NET SDK 8.0.422. Never ship a different binding.
echo 'ed94a5331c98f7e5b6056389fd51791ad65c4fd6f08f86b33fb245202a0d3a6f  build/plugin/PlayerSyncPlugin.dll' | sha256sum --check
echo 'The compiled bridge matches the game-reference build byte for byte.' >> "$summary"
