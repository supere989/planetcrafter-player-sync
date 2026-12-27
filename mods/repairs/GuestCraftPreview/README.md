# Guest Craft Preview 0.1.0

Experimental compatibility test for The Planet Crafter, BepInEx 5 and Inventory Stacking 2.0.7 or the reviewed 2.0.8 build.

The add-on changes the storage lookup used by Inventory Stacking crafting and genetics. For multiplayer guests, a chest or locker with a missing inventory ID can use its active primary storage proxy after the usual chest-opening flow has supplied the inventory. The lookup uses the proxy's live position and the game's inventory cache. Existing range, recipe and inventory filters still apply. The crafting mod still controls ingredient removal and can send removals asynchronously. Verify item counts on both players before relying on this build.

## Test a recipe

1. Use a separate test profile. Install the DLL under BepInEx plugins, then start the game and join as a guest. Enable Inventory Stacking's RemoteCraftEnabled setting.
2. Put the ingredients for a low-cost recipe in an ordinary player-built chest or locker. Keep the guest's backpack empty of those ingredients. Use a chest near the crafting station and within the configured crafting range.
3. Open the chest as the guest, confirm its contents, then close it. Check whether the crafting menu now detects the recipe ingredients.
4. Craft once. Check that the host's chest lost precisely the recipe ingredients and the guest gained precisely one crafted item. Stop the test if the result or counts differ.
5. Repeat with a fresh chest outside the radius and an unopened chest to check the fallback. Restart between runs to compare with the add-on disabled.

The patch uses inventory information from chests already opened in the current guest session. Unopened chests with missing metadata still need to be opened. Existing vanilla inventory IDs use the original path.

## Build and inspect

Run `bash build.sh GAME_MANAGED_DIRECTORY BEPINEX_CORE_DIRECTORY OUTPUT_DIRECTORY` with a .NET 8 SDK. The disassembly hook expects a single inventory ID read and position read in Inventory Stacking's `FindNearbyItemsForMissing` method.

Run the fixture tests with `dotnet run --project tests/GuestCraftPreview.Tests.csproj`. They model the guest checks, inventory matching, and Harmony rewriting. They use game and library doubles. A real multiplayer session is needed to verify the in-game result.

Check `LogOutput.log` for active or skipped patch status. At most every 15 seconds the guard reports successful ID and position reads, plus counts for unavailable proxies, unconfirmed objects, missing inventories and invalid positions. These counters describe lookups. To roll back, disable or remove the add-on, then restart the game.
