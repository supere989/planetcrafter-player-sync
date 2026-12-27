# PlayerSync Repair Kit 0.1.0

Experimental BepInEx 5 modpack for The Planet Crafter. Install only one copy of each plugin. Use an isolated profile and a disposable save. Remove individual copies of these four fixes from that profile before importing the kit. Restart after changing mods. Remove the kit through the manager to undo it.

| Included fix | Exact runtime requirement | Behavior |
| --- | --- | --- |
| Architect Preview Guard | ARCHITECT 1.6.2 | Ignore expired previews |
| Inventory Layout | Storage Customization 0.7.2 | Stabilize the backpack grid. Equipment Extend integration also requires 2.0.2 |
| Guest Craft Preview | Inventory Stacking 2.0.7 or the reviewed 2.0.8 build | Use cached storage for opened containers |
| Guest Inventory Guard | AutoMine 0.8.6 and Quick Store 0.7.3 | Coordinate pickups and stash operations. The watchdog hook separately requires Inventory Stacking 2.0.7 or the reviewed 2.0.8 build |

Each plugin checks its own target before patching. Missing hard dependencies can appear as skipped plugins in BepInEx. The 2.0.8 hooks require module ID `6625302e-e46d-4e33-b4dc-33fb68f79b4f` and matching signatures. Guest Craft Preview respects `RemoteCraftEnabled`. The kit does not change the installed versions or require PlayerSync to join a game.

With the PlayerSync 1.2.1 bridge loaded, its collision guards own the ARCHITECT preview and inventory watchdog hooks. The kit skips those two hooks even if the player disabled them in the bridge. The watchdog also defers to newer bridges. The original 1.2.1 bridge cannot guard 2.0.8, so use a bridge with the updated collision guards for that combination. See the [live repair catalog](../../source/internal/liverepair/catalog.json) for the bridge’s separate version and file requirements.

## Build from the repository

Use Bash, .NET SDK 8 and zip. Supply local references from the game and original mods. The output directory must be new.

```sh
bash mods/repairs/build.sh "$MANAGED" "$CORE" "$AUTOMINE_DLL" "$QUICKSTORE_DLL" "$OUT"
```

The ZIP contains four repair DLLs, this document and the manifest. Test matching, missing and upgraded dependencies. Check BepInEx logs and confirm only the intended hooks run. For inventory changes, compare both players’ item counts after crafting and reconnecting. Build success alone does not demonstrate multiplayer safety.
