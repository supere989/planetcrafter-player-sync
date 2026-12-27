# PlanetCrafter Player Sync 1.2.2

Use the desktop and bridge from the same 1.2.2 release on both computers. Install BepInEx 5 and [ModConfMenu](https://www.nexusmods.com/planetcrafter/mods/300) with action contract 1.

Keep the game closed while Player Sync updates an existing recognized bridge after a signed desktop update. Leave Vortex open to deploy or quit r2modman for package replacement. If **Game setup** asks for manual installation, install the matching package for your manager and deploy if you use Vortex. Enable just one copy of `PlayerSyncPlugin.dll` in the active profile. Select **Check dependencies** to confirm the result.

## ModConfMenu controls

Open **ModConfMenu → PlanetCrafter Player Sync**.

- **Suggested Mods and Patches** shows pending recommendations. Review them on the desktop before your next session. Each player can choose whether to install the optional [Interplanetary Inventory Viewer](https://www.nexusmods.com/planetcrafter/mods/288). Press F5 in game to open the viewer.

- **Session compatibility** starts with host checks and **Share mod inventory when joining** on. A joining guest shares mod IDs, versions, file checksums and fingerprints of supported gameplay settings with the host. **Strict mod parity** stays off. To change these choices, select **Run** next to **Session compatibility**. Existing choices carry over. A host that requires these checks can refuse a guest who turns sharing off.
- **Review settings** appears when the host reports differences. Check the values before applying them to your current profile while disconnected. Use **Undo changes** to restore the previous values before closing the game. To use the host’s settings temporarily, leave Player Sync open, close the guest game and accept the host’s Steam invitation with **Play Game**.
- **Report a bug** lets you review captured errors. Under **Reporting**, enable **AutoReportErrors** and **ShareModDiagnostics** to send redacted errors and log counts for Player Sync, Unity and other BepInEx mods to playersync.active-iq.com. Both switches start off. With alerts on, cancel or save locally during the countdown. With both switches on, reporting continues when alerts are off. Repeats are batched. Startup failures and some inventory stalls can send count-only reports without alerts. Raw debug logs stay local. Check receipts in the desktop **Diagnostics** panel.
- **Key bindings** lists recognized shortcuts. Some hardcoded controls may be absent.
- **Research recording** starts or stops an optional local capture in `PlayerSync/Research` under the game's save directory. Recording defaults to off.
- With **ShareModDiagnostics** enabled, error reports can distinguish a failure in a stack frame from recent activity. Recording adds context about the preceding three seconds, including construction, container operations, logistics, automatic crafting and movement. This context contains no item lists, coordinates or player identifiers.
- **View collision guards** shows the verified mod count, repair status, interventions and errors. Pause or resume a repair for the current world here.

## Remote help

When hosting an online world, open **Repairs → Remote support → Create host code** on the desktop. Send the code privately to a trusted helper. The helper chooses **Use host code** under **Remote support**. Compare the phrases on a separate call before each person selects **Phrases match**.

The host reviews each request on the desktop. An inspection shares only recognized build IDs, versions, checksums and the selected repair's status. To review a change, open **ModConfMenu** (F7 by default) while the reminder is visible. Choose **Pause**, **Resume** or **Decline**. If the menu is already open, use **PlanetCrafter Player Sync → View collision guards**. Check F7 before retrying an unconfirmed change. Choose **End connection** to stop future requests. The helper cannot browse your files, replace DLLs or submit new code.

The desktop retries temporary service failures for startup diagnostics. The bridge retries automatic in-game reports. Each report gets up to three attempts within 90 seconds while the original session and permission remain valid.

## Collision guards

Open **ModConfMenu → PlanetCrafter Player Sync → View collision guards** to check the decisions in this session. The switches under **Collision guards** default to on. Turn off an individual switch to restore the original behavior of both mods. The guards leave the other mods' settings and files in place.

| Switch | Supported combination | What happens during an overlap |
|---|---|---|
| PreferInventoryStackingCraft | Craft From Containers 0.7.2 and Inventory Stacking 2.0.7 | Inventory Stacking handles remote ingredient checks and consumption when remote crafting is enabled. Craft From Containers keeps its building checks and Home toggle. The active provider's range applies. |
| PreferQuickStashHotkey | Quick Store 0.7.3 and Quick Stash Nearby 1.0.0 | Quick Stash Nearby handles the shared key. Assign different keys to use both. Other calls to Quick Store are unaffected. |
| PreferDeathBeaconChord | Death Beacon 1.4.0 and Inventory Stacking 2.0.7 | With the defaults, Left Shift+X dismisses markers without triggering quick transfer. Plain X and controller input still work. |
| PreferAutoMineManualC | AutoMine 0.8.6 and Inventory Stacking 2.0.7 | When C runs a manual mining check, use Left Ctrl to descend in noclip mode. |
| PreserveGuestInventoryCallbacks | Inventory Stacking 2.0.7 on a connected guest | Keeps pending inventory operations, including AutoMine pickups, in order until the host replies. The host still decides which pickups succeed. |
| GuardArchitectGhostLifetime | ARCHITECT 1.6.2 | Ignores a destroyed building preview after cancellation. |
| GuardInventoryPrefetchLifetime | Inventory Stacking 2.0.7 | Skips remote crafting cache refreshes while the local player is unavailable. |
| GuardModConfMenuFontDiagnostic | Reviewed ModConfMenu 1.0.0 build | Omits the missing color property in a font diagnostic. |
| GuardStorageDisplayLifetime | Reviewed Storage Customization 0.7.2 build | Skips a delayed redraw when the display or grid is gone, the grid is detached or its width cannot be calculated. Leaves item transfers unchanged. |
| GuardEmptyInventoryGrid | Reviewed game, Storage Customization 0.7.2 and Inventory Stacking 2.0.7 builds | Skips positioning icons when the grid has no first row. The next populated refresh positions them normally. |
| GuardDroneDeliveryMoves | Reviewed ARCHITECT 1.6.2 and Inventory Stacking 2.0.7 builds | Checks deliveries before moving a container. If a delivery is in progress, wait for it to finish and try again. A guest may need the host to move a delivery destination. |
| PreserveSmallGridLayout | Storage Customization 0.7.2 and Inventory Stacking 2.0.7 | For inventories of up to 35 slots, the display uses the default icon scale when Stacking would reset it. Larger inventories retain the configured scale. Capacity and scrolling remain available. |

These rules cover specific versions and features. After a mod update, check the F7 status and BepInEx log before relying on the guards. A skipped rule leaves the original callbacks in place. Restart after replacing an already loaded DLL.

For continuous deliveries, use the drone station to pause dispatch. Let loaded drones finish, move the container, check its contents and logistics settings, then resume dispatch. Canceling a grab can still replace a container. Wait until the route is clear before starting a move. Both players need the matching bridge for local checks.

ARCHITECT 1.6.2 warns about Freehand Placement 1.0.1. Freehand can override grid snapping even on separate keys. To avoid this, disable Freehand in Mod Manager before launch. If you keep both mods and they share Left Alt or the controller's left shoulder, open **Pause → ARCHITECT Settings → Structured Deployment → Activate** to choose a different control. Refresh **Key bindings** in F7. Separate shortcuts prevent simultaneous activation. The grid snapping warning still applies.

If Guest Inventory Guard already logged a mining timeout after a queue clear, let the host finish saving and reconnect with the updated bridge. A lost reply cannot be reconstructed safely. Repeated manual scans cannot release that pending request.

[Multiplayer setup and usage](https://github.com/supere989/planetcrafter-player-sync#play-with-a-friend)
