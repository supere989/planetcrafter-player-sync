# Trade Rocket Stacks

Choose more items per stack on the Trade Rocket's purchase screen. The order uses the rocket's available slots and the current **MaxStackSize** from Inventory Stacking 2.0.7 or the reviewed 2.0.8 build. Each item type occupies its own stacks. The order can contain up to 500 items. Planet Crafter sends each item separately in the order data and rebuilds the order on each change.

For 2.0.8, the module ID must be `6625302e-e46d-4e33-b4dc-33fb68f79b4f`. Stacked orders also require the active IsFull prefix and MaxItemCapacity helper.

Install the local ZIP in r2modman or place `plugins/TradeRocketStacks.dll` in the active BepInEx plugins folder. Keep Inventory Stacking installed. The host can place stacked orders in solo and co-op. Guests use the standard purchase limit. The game handles launch, sale payouts, order delivery and payment per item.

Open **Trade Rocket Stacks** in ModConfMenu and use **General → Enabled** to control stacked purchase orders. This setting takes effect on the next click.

## Runtime

```text
Trade screen plus click
  -> verify the host and read the rocket's effective Inventory Stacking capacity
  -> check projected slot use, order size and token total
  -> let the game's purchase handler apply an eligible change
  -> restore the window's capacity field
```

Inventory Stacking handles the rocket's physical cargo, including manually loaded items and drone deliveries. Inventory Stacking 2.0.7 defines auto-launch fullness as reaching the total capacity of every slot, so mixed cargo can require manual launch.

If the expected Trade screen or stacking hooks are unavailable, the BepInEx log records why the companion did not activate. The plugin records counters for expanded orders, capacity and safety limits, guest clicks, unavailable capacity and errors in the same log. This decision path is deterministic. The click hook reads local state and runs a bounded capacity check. It uses the game's existing order and inventory messages.

## Bulk Feed

Bulk Feed moves goods from a docked, unlinked **Interplanetary Exchange Rocket** to a docked **Trade Rocket** on the same planet. Use the exchange rocket's Logistics demand if drones should deliver the goods. Clear the trade rocket's purchase orders and unrelated cargo before running a route.

Bulk Feed requires **Storage Limits 1.0.2**. Set a maximum for individual items from the **Storage Limits** button in the Trade Rocket's cargo inventory. Drones and Bulk Feed honor those limits. Manual transfers can still exceed them.

Open **Trade Rocket Stacks → Configure Bulk Feed** in ModConfMenu on the host. Choose the source and destination, then select **All eligible cargo**, **Match both Demand filters**, or **Choose items**. Put the higher priority route first. Save the routes and enable Bulk Feed from the editor. Use the **X** to discard unsaved edits.

**Keep per item** reserves a quantity of each item type in the exchange rocket. **Start when available** is the total available count after those reserves. **Max cargo in Trade Rocket** caps the number of delivered items. Zero uses the stack capacity. **Check interval** controls how often the route runs.

The Trade Rocket's auto-launch setting still controls automatic sales. Set **Auto-launch after idle** and **Minimum cargo to launch** to allow a partly loaded rocket to depart after a feed has finished. A delay of zero leaves that timer off.

```text
Drones -> exchange cargo -> Bulk Feed -> trade cargo -> native launch and sale
```

The host checks the route and the destination's stack capacity before transfers. The BepInEx log records status changes and rejected transfers. Use the route on the host.

## Build and checks

Run `bash build.sh <game-managed-directory> <bepinex-core-directory> <modconfmenu-dll> <new-output-directory>` with .NET 8, `zip` and `rsvg-convert` installed. Run `dotnet run --project TradeRocketStacks.Tests.csproj` for offline capacity checks.

For a live acceptance test, order 26 copies of a cheap item on the host with sufficient tokens and wait for the rocket return. Check that the cargo stacks, the purchase subtracts the expected total, and the sell payout still matches the individual items. Check the minus button, multiple item types, a second rocket, and managing the purchase from a guest.

For Bulk Feed, set up a route with a reserve of ten and 30 eligible items in the exchange rocket. Verify that the host sees 20 matching items in the Trade Rocket and ten at the source after transfer. Try the two other selection modes with nonmatching cargo, raise the start threshold before adding cargo, and verify the idle launch sends the intended order once.
