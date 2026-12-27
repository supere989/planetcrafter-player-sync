# From a clean installation to multiplayer

Player Sync follows the selected profile in a supported mod manager. The [1.2.2 release record](releases/1.2.2.md) lists the tested update paths. The acceptance criteria below also describe setup goals that depend on package availability. [See the quick setup and Steam invitation steps](../README.md#play-with-a-friend).

## First contact

On both computers, extract and open the complete matching Player Sync build. In **Game setup**, select the game installation or deployed manager profile. Check for BepInEx 5, ModConfMenu and the matching Player Sync bridge before joining. Keep both desktop monitors running.

Start with installation discovery in **Game setup**. No role, save, existing BepInEx folder or exported modpack is required.

| Evidence | Next action | Check before advancing |
| --- | --- | --- |
| No desktop app | Download the Windows or Linux package, extract it and open Player Sync. | Desktop can reach its local monitor. |
| Game not found | Offer Steam installation, locate an existing game, or rescan. Report inaccessible libraries separately. | Verify the game executable and Steam installation. |
| Game present, no loader or manager profile | Create a Player Sync managed setup and install the dependencies automatically. | The launch route loads the selected deployment. |
| Existing or multiple profiles | Show each profile alongside its game. Confirm which one to launch. | Check the selected path, manager ownership and launch configuration. |
| Dependencies missing, outdated or damaged | Check all three release sources. Automatically install, update or repair the affected components in dependency order. | Read back the deployed versions and hashes. Confirm one enabled matching bridge and no pending deployment. |
| Existing mods or saved profile | Compare deployed files to the profile. Show missing, additional and changed files. | Review changes, including stale bridge pins. Preserve the original profile. |
| Dependencies ready, no gameplay mods | Set up the guest’s Steam launch option and accept an invitation. | Stage the host’s required files in a separate temporary profile before game startup. |
| Ready to launch | Continue the original Steam launch with the staged profile. | A fresh bridge report confirms what loaded in this game process. |

Keep setup available when the game is closed. While it runs, allow inspection and defer file changes until exit. Resume at the first incomplete check after a restart. A clean Steam folder can coexist with a working external manager profile. A stale saved profile can coexist with a clean deployment.

Vortex deployments may use symbolic links. Keep Vortex open with the Player Sync extension enabled and the active profile deployed. Player Sync checks the manifest and reads the verified target, even when Windows reports a zero-byte link. Selecting ModConfMenu still allows these read-only checks. Select Vortex to use its profile controls. If the snapshot is stale or a target changed, refresh the deployment before retrying.

## Automatic dependency management goals

Run on first launch, on subsequent desktop starts, when the selected installation changes and before a managed game launch. Both host and guest follow the same process. Do not wait for a failed invitation. Gameplay mods still require separate review.

| Component | Release source to check | Verification |
| --- | --- | --- |
| BepInEx | [Planet Crafter BepInExPack](https://thunderstore.io/c/the-planet-crafter/p/BepInEx/BepInExPack/) | Track the package version and the underlying loader version separately. Verify the loader, bootstrap files and platform launch configuration. |
| ModConfMenu | [Author's release files](https://www.nexusmods.com/planetcrafter/mods/300?tab=files) | Verify the current file identity, integrity, required assets, patcher and plugin interface. Confirm supported automatic download access before shipping. |
| Player Sync bridge | [Player Sync releases](https://github.com/supere989/planetcrafter-player-sync/releases) and verified package metadata | Resolve the latest matching desktop and bridge together. Verify the deployed DLL and runtime handshake. |

1. Resolve the latest stable release of each component from its trusted source. Compare it with the installed version and digest. A bundled copy alone cannot establish freshness. If the newest release conflicts with the game or another dependency, report that conflict and keep the working installation intact. Never label an older version as latest.
2. Download missing or changed packages in the background. Verify package identity and integrity against trusted release metadata before deployment. Preserve existing profiles, settings, saves and unrelated mods. Use the existing manager's supported deployment mechanism where it owns files. Avoid duplicate loaders and bridges.
3. With the game closed, apply the verified set in order, then reread the installed files. Restore the previous working set on failure. If the game is running, queue changes until exit. A restart must resume pending work.
4. Show progress for each dependency, including installed and latest versions, verification result and pending changes. If offline or awaiting provider authorization, retain the last verified state, explain the blocker and retry automatically. Never report a failed lookup as up to date.
5. Confirm the loaded versions on the next game launch. Record checks, downloads, updates, failures, deferrals and rollback results without credentials or private paths. A repeat check of a current installation must cause no writes to game files.

**Acceptance criterion.** Starting with a stock Steam game and the desktop download, a player can reach a verified modded launch without separately finding packages, importing ZIPs, copying DLLs or choosing dependency versions. The same applies when an update becomes available.

## How the game selects a role

Reviewed against Steam build 27444506. Keep the proposed session role separate from what the running game confirms.

| Event | Evidence in the game or Player Sync | Display |
| --- | --- | --- |
| Game opens at the menu | No active world or verified join | No world loaded |
| Local save selected | `SaveFilesSelector.SelectedSaveFile` stores the save name. `SessionController.Initialize` starts a host for a named save, including offline saves. | Loading world |
| Offline world ready | `onlineGame` is false, local world loaded | Solo |
| Online Steam world ready | `SessionNetwork.ObserveInviteWorld` verifies the Steam backend, online flag, listening host and server, loaded scene and active player. | Host, even before anyone joins |
| Steam Play Game selected with the guest game closed | The Steam helper checks the current account, host and invitation, then waits for the desktop to stage the required files. | Preparing host mods |
| Host files staged | The helper continues the Steam launch with the temporary profile. The bridge picks up the prepared invitation at the menu. | Joining as guest |
| Invitation accepted in a running game | The bridge checks the friend, current world and loaded inventory before joining. | Waiting at the menu or joining |
| Guest admitted | Confirm a connected non-server client, the intended session and a loaded local player. Report runtime compatibility separately. | Guest connected |
| Decline, timeout, disconnect or world exit | Clear only the affected pending attempt. Re-evaluate live game state and discard stale reports. | Current world role, menu or unverified |

Opening the Steam invitation dialog leaves the host world unchanged. The host responds to a Steam friend who presents the current world’s exact invitation. A conflicting incoming invitation cannot replace an active world.

## Dependency availability

The desktop can provision an unambiguous stock Steam installation and maintain the files it owns. It uses official BepInEx 5.4 release metadata and a verified Windows x64 archive for Windows or Proton. It requires an approved ModConfMenu archive. The current catalog recognizes version 5 in Downloads or via authorized Nexus access. The desktop reports an authorization or review requirement if it cannot establish freshness. The bundled bridge must match the desktop. Use the desktop launcher to receive signed updates. If you opened the UI executable directly, quit from the tray and start the launcher.

After a signed desktop update succeeds, the provisioning worker waits for the game to close and checks the selected profile for an older, recognized bridge. Vortex deploys through its extension. Close r2modman for its package replacement. The worker stops if the profile changes or ownership is unclear. Review **Game setup** and **Activity** before retrying. This step covers the Player Sync bridge in one selected profile. Other mods remain under manager control. See [profile selection and updates](profile-inventory.md#which-profile-will-play).

For both Windows and Linux with Proton, select the Windows x64 BepInEx 5 package. Setup checks the managed preloader and core separately from profile discovery. A managed AnyCPU DLL may have a PE32 header and still work in the x64 game. Steam launch also checks the native x64 game executable and Doorstop DLL. Linux additionally requires a working Proton drive mapping and winhttp override. A compatible binary format alone cannot establish package origin or prove the game loaded the selected profile.

## Prepare a multiplayer session

1. **Guest setup.** Start the extracted Player Sync desktop app. The monitor sets up Steam Launch Options for The Planet Crafter automatically. If Steam is running, finish playing and choose **Steam → Exit** while Player Sync stays open. Wait for **Join a session** to report that setup is ready, then reopen Steam. A custom command or an unclear account selection leaves the Steam setting unchanged. The advanced controls let you review the command and undo setup.
2. **Host.** Select the intended deployment and open an online world from **Host a session**. When Player Sync reports the host is ready, use the game’s **Invite friends** action.
3. **Guest.** Keep Player Sync open and select **Play Game** on the Steam invitation. If chat shows **Starting game**, select **Open Steam** to see the launch prompt. Review it and select **Continue** for the invitation you accepted. The helper waits for the staged files, then starts the original invitation with the temporary profile.

This path requires a Steam startup target the helper can recognize. If the payload cannot be prepared, review the desktop status and retry with a fresh Steam invitation after resolving the blocker. An invitation to an already running game needs a compatible loaded profile. Independently installed packages need the matching local build before launching.

## Host setup

**Host a session** starts a background job for the selected installation. Player Sync checks that the game is closed, verifies the mod manager’s selected deployment and launches the game through Steam. A changed selection, unverified file or competing session stops the launch. Cancellation after Steam accepts the request leaves the running game alone.

| Installation | What Host can prepare automatically |
| --- | --- |
| r2modman or Thunderstore | Restore missing DLLs from the exact enabled package in the manager cache. Check installation state before repair. For a local import without an installation-state file, require matching profile, cache and deployed package records. Replacing a mismatched file also requires the manager to be closed. |
| Vortex | With the bundled Player Sync Profiles extension enabled and Vortex open, request deployment of the active profile and wait for confirmation. Player Sync verifies linked targets against the deployment manifest. This also applies when ModConfMenu is selected over Vortex. |
| Manual or standalone ModConfMenu | Restore supported missing DLLs from verified local copies, including the matching bundled bridge. Replace an existing DLL only when Player Sync can verify its ownership and previous contents. |

If the required version is absent from the available packages, the mod is disabled in the manager or a profile contains only a source link, deployment may need attention. Player Sync preserves the recorded hashes and stops before launching with different files.

The game opens at the normal menu. Choose the online save in the game. The bridge reports loaded plugin hashes separately from deployed files. Known companion libraries stay in the file checks even though the game does not register them as plugins. Host-only plugins stay out of the guest transfer. Only a live online world establishes the Host role.

## Multiplayer boundaries

With invitation sync enabled, the bridge listens only while the game reports a live online host. The helper prepares recognized Windows and Proton invitations while the guest game is closed. The monitor reports admission after the connected client and loaded player match the invitation. A generic connection error cannot identify the failed check.

## Validation starting points

1. Use a fresh desktop account or isolated test environment with a stock Steam game, no manager data, no BepInEx and no Player Sync state. Follow the public download instructions through the first verified launch.
2. Repeat with a separate loader-only manager profile and a clean Steam folder. Confirm that setup targets the profile without adding a second loader.
3. Repeat with a previously modded profile whose DLLs have been cleared. Verify that saved metadata cannot satisfy missing dependencies.
4. Test an offline save, an online save with no guests, a cold Steam invitation and a running-game invitation. Check that no transition falsely reports admission.
5. Verify the approved temporary files before launch, then recheck after mods create their runtime settings. Confirm the guest's base files remain unchanged after exit.
6. Test one outdated dependency at a time, then all three together. Verify automatic updates, a second check with no changes, offline recovery, a running game, an interrupted update, a damaged download and rollback.

In live tests with development builds, a Windows Vortex host invited a Linux Proton guest whose r2modman profile lacked Rover Gears. The guest received Rover Gears before game startup and entered the world. With the roles reversed, the Windows guest entered the Linux world without loading its own extra Rover Gears. Both guests used the standard Steam invitation on existing Steam installations. Repeat the invitation tests with the signed release packages.
