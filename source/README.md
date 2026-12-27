# PlanetCrafter Player Sync

[Build from source](docs/packaging.md) · [GNU General Public License v3.0 only](../LICENSE)

Player Sync’s original code is licensed under GPL-3.0-only. Third-party dependencies and separately installed mods retain their respective licenses. The [downloads repository](https://github.com/supere989/planetcrafter-player-sync) provides the desktop packages and setup guide.

Player Sync helps you and a friend get the same mods ready before you enter a world in *The Planet Crafter*. Choose a profile, check your installation and launch the game from one window. You can also play solo with your usual profile.

**[Download 1.2.2 for Windows and Linux](https://github.com/supere989/planetcrafter-player-sync/releases/tag/v1.2.2)** · [Setup and troubleshooting](https://github.com/supere989/planetcrafter-player-sync/blob/main/SETUP.md) · [ModConfMenu controls](deploy/manager/README.md)

**New in 1.2.2** · The bridge recognizes the reviewed Inventory Stacking 2.0.8 build for crafting prefetch, guest inventory callbacks and shortcut detection. After a signed desktop update, Player Sync automatically updates the recognized in-game bridge in your [selected Vortex or r2modman profile](docs/profile-inventory.md#which-profile-will-play). Keep Planet Crafter closed until the update finishes.

Open [Mods](docs/mod-manager.md) to prepare an editable copy, install a ZIP, change key bindings and launch with your settings. Open ModConfMenu in the game to adjust the same profile.

## Get started

Select your profile in your mod manager. Player Sync follows it when you choose Host or Play. [See how manager selection and guest history work](docs/profile-inventory.md#which-profile-will-play).

**Both players need the same Player Sync build and its matching game bridge.** Keep Player Sync running on both computers. Install BepInEx 5 and ModConfMenu as part of Game setup.

1. Download the **Windows x64** or **Linux x64** ZIP. Close the game, quit Player Sync from the tray and extract the whole ZIP to a writable folder outside the game. Run `player-sync.exe` on Windows or `./player-sync` on Linux.
2. Open **Game setup**. If it is hidden, select **Advanced Options**. For a single clean Steam installation, Player Sync checks for BepInEx, ModConfMenu and the bundled bridge automatically. It installs verified packages with the game closed and creates an initial profile. If discovery finds more than one possible installation, confirm the target first.
3. Check the dependency report. Automatic installation requires access to verified packages. ModConfMenu needs authorized Nexus access or a recognized local archive. A newer unverified package, offline provider or missing authorization can prevent setup. See [dependency availability](docs/initialization.md#dependency-availability).
4. If a mod manager owns your files, choose its deployed profile under **Installation**. Vortex may restart to update its Profiles extension. If prompted, quit r2modman and leave Player Sync open so it can update the bridge. A manager profile can work even when the Steam game folder has no BepInEx folder.
5. To host, choose **Host a session** and load an online world. To join, keep the game closed, check **Join a session** and accept the [Steam invitation](#joining). For solo play, choose **Play**. **Check launch** verifies the setup without launching a game.

If an old Windows launcher closes immediately, quit its UI from the tray and extract the complete matching ZIP. Start `player-sync.exe`. The standalone UI cannot supervise updates.

The launcher checks for signed updates on startup and every six hours. To check now, choose **Advanced Options → Update settings → Check for updates**. After the download, expand **Desktop updates** at the bottom of the window and choose **Apply Update**, or let Player Sync restart when idle. Close the game and finish pending edits first. Check the running version in **Desktop updates** and verify the bridge in **Game setup → Check dependencies**.

In **Suggested Mods and Patches**, accept an offer to see its installation options. For [Interplanetary Inventory Viewer](https://www.nexusmods.com/planetcrafter/mods/288), download the original Nexus ZIP to Downloads and choose **Install Viewer**. You can also select the ZIP directly. Vortex users need the bundled Profiles extension enabled and the intended profile deployed. Press F5 in game to open the Viewer. Eligible manual installations can apply signed repairs directly. Use the owning manager for updates to manager-controlled DLLs.

## Play with a friend

### Automatic Steam setup

Extract the desktop package and start Player Sync. On first run it sets up **The Planet Crafter** in Steam for the current account. If Steam is already running, leave Player Sync open, finish any games and choose **Steam → Exit**. Reopen Steam when **Join a session** reports that setup is ready.

Player Sync leaves custom launch commands alone. If setup needs attention, open **Join a session** for details and advanced options. On Linux with Proton, keep your Doorstop `winhttp` override in effect. You can undo automatic setup before removing Player Sync.

### Joining

1. **Host.** Choose **Host a session**, load an online world, and use **Esc → Invite friends**. Keep the world and the Player Sync monitor open. Host a profile you are willing and permitted to share with Steam friends.
2. **Guest.** With Planet Crafter closed and Player Sync running, click **Play Game** once in the Steam invitation from your trusted host. If chat stays on **Starting game**, choose **Open Steam**. Review the Planet Crafter launch prompt in the main Steam window and select **Continue** for the invitation you accepted.

Player Sync stages the host’s mods and supported settings in a temporary profile before starting Planet Crafter. The game opens once and continues into the invited world. The guest’s manager profile stays intact. If a required file is unavailable, Steam preparation stops before game startup.

**Multiplayer defaults** — Fresh profiles enable host compatibility checks and guest inventory sharing. A joining guest shares mod IDs, versions, file checksums and fingerprints of supported gameplay settings with the host. Strict parity stays off. Review the switches in **ModConfMenu → PlanetCrafter Player Sync → Session compatibility → Run**. Player Sync keeps saved choices, including a previous decision to turn sharing off. A host that requires inventory checks may refuse a join without sharing.

If the required builds cannot be verified, the attempt stops with a diagnostic. A menu, matching files or a completed launch alone cannot confirm that you entered the world.

### See who's available

Player Sync detects a connected Steam account in the background. When the presence service is available, two desktops can report that they recognize each other using matching tags derived from the SteamIDs in their local Steam caches. Names stay local. The list can be stale or incomplete, and anyone who knows both IDs can reproduce the tags. Treat availability as a hint. You can still play if presence is unavailable.

If the guest returns to the menu, a new Steam invitation can reuse the already loaded profile when the host’s mods still match. For a changed host profile, close the guest game before accepting the new invitation.

### If the guest returns to the menu

| What you see | What to do |
| --- | --- |
| Game running with no bridge response | Close the guest game. Check Game setup and **SyncSteamInvitations**. Open **Join a session** and make sure Steam setup is ready before retrying the invitation. |
| Steam invitation expired | Check the Host indicator and send a fresh invitation from the loaded world. |
| Game version or session refused | Compare the game versions on both PCs. If they match, send a new invite from the current multiplayer world. |
| Missing inventory or handshake | Check the guest’s bridge and sharing setting. Wait for the loaded mod inventory to finish. |
| Waiting for the main menu | Leave the game open. Player Sync waits for the menu and verifies the active profile before it continues. |
| Another Play request took over | Let Steam finish opening the game. Accept a fresh invitation at the menu if you still need to join. |
| A specific mod or setting was refused | Review the listed difference before changing files. Save and exit before changing the installation. |
| “No internet connection” with no confirmed reason | Check both game builds, the current world, a fresh invitation and connectivity. The game can show the same message for different failures. |

The native helper needs an invitation Steam supplies with a usable startup target. If Steam opens the usual profile at the menu, check the launch option and retry with the game closed. An already running game can join only if its loaded mods satisfy the host. Independently installed packages and local ModConfMenu builds need a matching installation on both computers.

### Which settings follow the host?

The Steam invitation prepares reviewed gameplay settings with the host’s files in the guest’s temporary profile. If the guest is already at the menu, the bridge can apply a smaller set of supported changes in the running game. Close the guest game before accepting an invitation that needs different files.

For Steam invitations, the running guest can use **Inventory Stacking 2.0.7** settings in memory when only the stack size, drone trip capacity or whole-number remote crafting radius differ. This requires the reviewed build, matching files and a verified guest profile. Open **ModConfMenu → PlanetCrafter Player Sync → Session compatibility → Review settings** to see the temporary values. The guest's original values return after leaving the session. Other approved changes use a temporary profile.

| Mod | Host settings included |
|---|---|
| Inventory Stacking | Stack size, items per drone trip, multiple rockets, remote crafting and its radius |
| Storage Customization | Enabled state, icon scale, five container sizes and seven backpack bonuses |
| Equipment Extend | Enabled state, extra equipment slots and five equipment stacking switches |
| AutoMine | Enabled state, periodic mining, check interval, loose resources and range |
| Rover Gears | Enabled state, transmission chip requirement and four speed levels |
| AutoCrafter Limits | Default output limit, input threshold and range |
| Corridors Extended | Enabled state |

Player Sync shares only these fields from recognized builds. Personal shortcuts, resource filters, debug options and private files stay on their owner's computer. The temporary profile can reuse supported guest controls, AutoMine filters and the stack count font size from a matching local build. Other local preferences may use mod defaults. The number of slots visible on screen also depends on the inventory layout mod.

### Start a host game

Select the profile you want to play in your mod manager, then click **Host a session** with the game closed. Player Sync starts Planet Crafter from that profile through Steam. You can follow progress in the desktop.

If the manager cannot supply an approved build, the desktop identifies what needs attention and keeps the game closed. See [host setup](docs/initialization.md#host-setup) for the supported repairs. Once the game opens, choose an online world. Wait for the Host indicator before inviting friends.

## Mod delivery and support patches

Player Sync can receive a mod during a verified Steam invitation session when both desktops support delivery and both players enable multiplayer mod sharing. Local automation dispatches the ZIP over that session. New mods appear in **Suggestions** for the recipient to review and install in their Managed profile after the game closes.

In **Saved mod profiles**, enable **Allow automatic support patches** to let Player Sync apply signed updates for matching installed builds when the Managed profile is idle. Support can queue a patch on the server while the desktop is offline. See [mod delivery limits and support procedures](docs/friend-delivery.md).

## Saved mod profiles

Open **Installation → Saved mod profiles** or **Mods → Saved mod profiles** and choose **Enable profile saving** to keep a server record for yourself and authorized Player Sync support staff. The desktop checks for changes every 30 seconds while it runs. **Save current profile** requests an immediate check.

Compare the installed version, manager selection, in-game activity and recognized enable switch with the last observed session. Select a disabled mod to record why you turned it off. A nearby error alone leaves the reason unknown. You can copy the support reference for a maintainer when troubleshooting.

The service keeps a bounded encrypted history of changes observed between saved manager snapshots. Owners and authorized support can read it through the profile service.

**Stop saving** pauses updates. **Delete server copy** removes the shared record and its history while leaving your installation intact. See [profile access, retention and coverage](docs/saved-profiles.md).

## Live repairs and remote help

**Repairs → Repair modules** accepts a signed repair for a loaded BepInEx plugin. The repair author supplies a JSON manifest and a separate repair DLL. Select both, click **Verify and import**, review the exact target and revision, then choose **Send to game**. Confirm in Player Sync through ModConfMenu. Wait for the game to report the active revision. A successful import alone leaves the game unchanged.

Repair code runs with the game's permissions. Only approve a publisher and repair you trust. The original mod stays installed. Withdraw the repair to restore its behavior, or review a newer revision while playing. A publisher can issue a signed revocation by supplying just the JSON file. See the [module authoring and recovery guide](docs/live-modules.md).

For a Power display fix during play, open **Repairs** and import a signed JSON repair or place it in the displayed inbox. Review the revision and target, request activation, then open Player Sync in ModConfMenu to preview and approve the result. Check the active revision on the desktop. Use the in-game undo control to return to the baseline immediately. Each player controls their own display.

The lightweight [display recipe format](cmd/recipefeed/README.md) targets HUD Metrics 1.1.0. General repair modules can add their own hooks. Both paths need a compatible desktop and bridge loaded at launch. A frozen game cannot process an approval. Changes that require a new startup sequence or a physical unload of an existing assembly still need a restart.

Before launch, open **Mods** and review the repair preview for the intended role. A matching version label alone is insufficient. Player Sync verifies the enabled files and checks the game build, loaded plugins and current role again during play.

Open **Repairs** on the desktop or **ModConfMenu → PlanetCrafter Player Sync → View collision guards** in the game. **Armed** means the repair is ready. The intervention count shows how often it changed the outcome. Pause or resume a repair for the current world from F7. The switches under **Collision guards** set your longer-term preferences. These changes leave the installed mod files intact.

To get help while hosting an online world, both people need a compatible Player Sync desktop. The host also needs the matching bridge running.

1. On the host desktop, choose **Repairs → Remote support → Create host code**. Share the one-time code privately with the helper. It expires after two minutes.
2. The helper opens **Repairs → Remote support**, enters the code and chooses **Use host code**. Compare the displayed phrases on a separate trusted call. Select **Phrases match** on both computers only if they agree.
3. The helper selects one repair and requests an inspection, pause or resume. Approve each request separately on the host desktop. Inspection shares the recognized mod IDs, versions, checksums and status for that repair. The helper has no file browser or general write access.
4. For a change, open **ModConfMenu** (F7 by default) while the in-game reminder is visible. Review the request, then choose **Pause**, **Resume** or **Decline**. Opening the menu never approves a change. If you are already in the menu, use **PlanetCrafter Player Sync → View collision guards**. Wait for the game's acknowledgement. If the result is **Unconfirmed**, check F7 before trying again.
5. Select **End connection** when done. The connection also expires automatically. A completed change remains in effect for this world until you undo it or leave.

The catalog covers guest inventory callbacks, building preview cleanup, inventory prefetch, AutoMine's manual key, a ModConfMenu font diagnostic, delayed Storage Customization display refreshes, empty inventory grids and drone deliveries. The display guard skips a pending redraw if the display or grid has disappeared, the grid is detached or its width cannot be calculated. A separate check skips positioning the icons if the grid has no first row. Both leave items and transfers alone. Unknown errors stay visible for investigation. New repair code ships in a reviewed bridge update. Replacing an already loaded DLL requires a restart.

**Moving a logistics container.** If Player Sync flags a delivery in progress, wait for the drone to unload before trying again. For a continuous route, pause dispatch at the drone station, wait for current jobs to finish, move the container, verify its settings and resume dispatch. Have the host move delivery destinations. Check **Repairs** to confirm the guard is active for your mod versions. An unguarded grab can cause cargo loss even if you cancel placement.

## In-game controls

Open **ModConfMenu → PlanetCrafter Player Sync** to check key bindings, inspect collision guards or review captured errors. ModConfMenu uses F7 by default and can be remapped.

**HUD Metrics power.** With HUD Metrics 1.1.0 and the display repair enabled, the Power row shows usage followed by total generation. For example, `42190 kW / 45962 kW` means you have 3772 kW to spare. Turn off **Display → UsedPowerFirst** in Player Sync to restore the original equation.

**Checking a mod during play.** Open **Diagnostics** to compare current mod activity with the state at the last error. The bridge samples once a second. A mod may be loaded while its Unity component or its own enable switch is off. Unknown means the bridge could not read a reliable state. A recent change can help you reproduce a problem, but timing alone cannot identify the cause.

**Mod error reporting.** Open **ModConfMenu → PlanetCrafter Player Sync → Reporting**. Turn on **AutoReportErrors** and **ShareModDiagnostics** to send redacted summaries and log counts to `playersync.active-iq.com`. With a compatible desktop, ordinary errors can include recognized mod states and up to eight changes from the preceding minute. The bridge captures this context when the error occurs. A draft saved for later keeps its redacted summary only. Local monitoring works with sharing off.

With **EnableErrorPopup** on, each error type gets a five-second alert once per launch. Choose **Cancel** or save locally to stop that submission. With both sharing switches on, turning alerts off keeps automatic reporting active. Eligible repeats are batched. Confirmed startup errors and specific guest inventory timeouts can send count-only reports without a popup. Raw debug logs and screenshots stay local. The desktop **Diagnostics** panel shows service acknowledgements and delivery problems.

Reporting is local to your profile. A temporary guest copy keeps your reporting preferences and supported debug settings. A host cannot enable uploads for a guest. New installations start with sharing off. Restart the game after changing logging settings in configuration files.

**Investigating a gameplay error.** With diagnostics sharing enabled, a compatible desktop can receive categories for the failing code and scene loading. Enable **Research recording** before reproducing a problem to include recent operations such as placing an object, opening or moving a container, a drone transfer, automatic crafting or movement. The report distinguishes operations in the error itself from activity in the preceding three seconds. The activity categories exclude coordinates, contents and player names. The full recording stays local. [How to read the evidence](docs/design.md#gameplay-context)

Automatic delivery can make up to three attempts in 90 seconds for temporary outages. A retry rechecks permission and the game session and reuses the original report ID and contents. Saving locally and cancelling stop automatic submission of that alert.

**Multiplayer diagnostics.** Open **Diagnostics** in the desktop app and enable **Share multiplayer workflow diagnostics** to send Steam invitation, file preparation and game admission stages with timing and transfer counts. This setting starts off and is separate from in-game error reporting. The diagnostic payload excludes Steam IDs, invite codes, chat, paths, mod lists, and logs.

**Research Mode.** Use **Research recording** to start or stop a local capture. Recording is off by default. Files stay in `PlayerSync/Research` under the game's save directory. Keep the numbered 32 MiB parts together. Recording stops when the folder reaches 1 GiB or 2,048 entries. Existing captures are preserved.

## Other desktop functions

| Feature | Available controls |
| --- | --- |
| Background log scanner and report inbox | Review captured errors under **ModConfMenu → PlanetCrafter Player Sync → Report a bug**. |
| Mod administration | Open **Mods** to review or edit a managed copy of your profile. |
| Remote repair requests | Open **Repairs → Remote support**. Steam invitations continue to handle multiplayer sessions. |
| Automatic desktop updater | Use **Advanced Options → Update settings** to check for a build and **Desktop updates** to apply it. |

## Build and operate

[1.2.2 release record](docs/releases/1.2.2.md) · [Build the desktop and bridge](docs/packaging.md) · [How sessions work](docs/design.md) · [Desktop runtime](internal/desktop/README.md)
