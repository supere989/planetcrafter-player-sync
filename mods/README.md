# Planet Crafter mods

Start with the [version-specific repair kit](repairs/). Keep fixes for third-party bugs in that directory, with the target plugin ID, exact version, regression test and removal instructions. Submit fixes upstream when possible. Keep original vendor files, local profiles, saves and build products out of Git.

## Optional mods

- [Exchange Shuttle Control](ExchangeShuttleControl/) handles bulk exchange launches.
- [Trade Rocket Stacks](TradeRocketStacks/) targets Inventory Stacking 2.0.7 or the reviewed 2.0.8 build.
- [Storage Limits](StorageLimits/) adds per-item limits. Use TradeRocketStacks/build-storage.sh with StorageLimits and shared/ModTheme.cs as the source and theme arguments.
- [Launch Clearance](LaunchClearance/) prevents overlapping rockets.
- [Meteor Pickup](MeteorPickup/) targets AutoMine 0.8.6. Test separately from Guest Inventory Guard because both handle impact drops.
- [Inventory Layout](InventoryLayout/) is also included in the kit.
- [Rover Gears](https://github.com/supere989/RoverGears) has its own repository.

The [HUD power example](../source/cmd/recipefeed/hud-power.sample.json) is a targeted recipe, not a currently signed update. [ModConfMenu diagnostics](../source/companions/) live with PlayerSync.

## Contributing

Fork the repository, change one repair or feature per branch and open a pull request against main. Include the failing combination, expected behavior, test evidence and any untested versions. Keep gameplay mods independent of the desktop release and Steam invitation flow.

Some console projects share a directory. Use .NET 8 with isolated output so each run executes the intended tests. Set CORE and MANAGED to the absolute paths of BepInEx/core and the game's Managed directory. Set STACKING_DLL to the full path of PlanetCrafterInventoryStacking.dll. From the repository root, run the following in Bash.

```bash
set -e
for project in mods/*/*.csproj mods/*/*/*.csproj mods/repairs/*/tests/*.csproj; do
    name=$(basename "$project" .csproj)
    dotnet build "$project" -t:Rebuild --artifacts-path mods/build -p:CecilPath="$CORE/Mono.Cecil.dll"
    args=()
    if [[ $name == ExchangeShuttleControl.Tests ]]; then
        args=("$MANAGED/Assembly-CSharp.dll" "$STACKING_DLL")
    fi
    dotnet "mods/build/bin/$name/debug/$name.dll" "${args[@]}"
done
```
