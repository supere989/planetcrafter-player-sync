# Player Sync setup and troubleshooting

[Downloads and quick start](README.md) · [Release notes and manual packages](https://github.com/supere989/planetcrafter-player-sync/releases/tag/v1.2.2)

## Update Player Sync

Start `player-sync.exe` on Windows or `./player-sync` on Linux. The launcher checks for signed desktop updates at startup and every six hours while automatic updates are enabled. Close Planet Crafter and finish pending edits. Player Sync can restart on its own when idle.

On **1.1.5**, open **Desktop updates** to find both **Check for updates** and **Apply Update**. On **1.2.0 through 1.2.2**, follow these steps.

1. **Find the update.** Open **Advanced Options → Update settings**. Look for **Advanced Options** beside the multiplayer controls or under **Game setup**. If updates are paused, choose **Resume automatic updates**. Select **Check for updates**.
2. **Install the update.** Expand **Desktop updates** at the bottom of the window. Wait for the download to finish, then choose **Apply Update**. If you have unsaved setup changes, finish them first.
3. **Confirm the result.** After the restart, expand **Desktop updates** to see the running version. In **Game setup**, check the selected profile and choose **Check dependencies**. For this release the desktop and bridge should both report **1.2.2**.

The bridge is the Player Sync mod that runs inside the game. Once the new desktop starts successfully, it can update a recognized older bridge in the selected profile with the game closed. You don't have to host, join or launch the game to trigger that update. When you switch to another profile, **Host a session** or **Join a session** can prepare its bridge.

## Choose your manager

Select the profile you want in your manager first. Check the manager and profile shown in Player Sync before continuing. You can use an existing deployed profile without creating a second mod list.

### Vortex on Windows

- Enable the **Planet Crafter Player Sync Profiles** extension for named profile detection. Full-Auto includes the extension. In 1.2.2 the extension version is **0.3.13**. Its version is separate from the bridge version.
- Keep Vortex open with the intended profile active. Let it restart if requested and leave **Player Sync Prerequisites** enabled during deployment.
- If Player Sync asks you to deploy manually, choose **Deploy Mods** in Vortex, wait for deployment to finish, then return to **Game setup** and check dependencies.

### r2modman

- Select the profile in r2modman. Confirm that Player Sync shows the same selection.
- Quit r2modman completely while Player Sync updates the bridge. Leave Player Sync running. Reopen the manager after the update finishes.

### Missing dependencies or manual installation

**Game setup** identifies the missing component. Use the matching Full-Auto desktop on both computers. BepInEx 5 and [ModConfMenu](https://www.nexusmods.com/planetcrafter/mods/300) must be available in the selected installation. ModConfMenu may require Nexus access or the original archive in Downloads.

If Player Sync asks for a manual bridge package, close the game and install **one** archive from the [same release as the desktop](https://github.com/supere989/planetcrafter-player-sync/releases/tag/v1.2.2). Use the archive ending in `-vortex.zip` for Vortex, `-thunderstore.zip` for r2modman or Thunderstore Mod Manager, or `-modconfmenu.zip` for direct ModConfMenu import. Deploy in Vortex if applicable. Check that only one copy of `PlayerSyncPlugin.dll` is enabled.

To verify a manual download, compare its SHA-256 with [SHA256SUMS.txt for 1.2.2](https://github.com/supere989/planetcrafter-player-sync/releases/download/v1.2.2/SHA256SUMS.txt). Run `Get-FileHash .\*.zip -Algorithm SHA256` in PowerShell or `sha256sum *.zip` on Linux from the download folder.

## Troubleshooting

| What you see | What to do |
| --- | --- |
| Automatic updates are unavailable | Quit Player Sync from the tray. Start the launcher from the fully extracted folder. If it's missing, download [Full-Auto](README.md#download-player-sync-121). |
| **Apply Update** is disabled | Wait for the update to be ready. Close the game, finish pending work and save or discard setup edits. Check the message under **Desktop updates**. |
| The desktop updated but the bridge is older | Confirm the selected profile, follow the [manager steps](#choose-your-manager) and check **Game setup**. If the package can't be identified, use the matching manual package. |
| Steam setup is waiting | Keep Player Sync open. Fully exit Steam when prompted and reopen it after setup completes. Player Sync preserves custom launch commands. Review **Advanced Options → Steam launch setup** if a custom command needs attention. |
| Steam chat stays on **Starting game** | Choose **Open Steam**. Review the launch prompt in the main Steam window and select **Continue** for the invitation you accepted. |
| **Required guest packages** appears | Choose **Get missing mods** or **Check Downloads**, whichever appears. For manual downloads, use the listed publisher page and select the original archive with **Choose ZIP**. Ask for a fresh invitation if the original expired. |
| The guest opens at the menu or the host changed mods | Close the guest game. Confirm Steam setup is ready and the host is in an online world. Accept a fresh Steam invitation with Player Sync running. |
| The host requires a mod inventory | Open **ModConfMenu → PlanetCrafter Player Sync → Session compatibility → Run**. Review **Share mod inventory when joining**. It shares mod IDs, versions, checksums and supported settings fingerprints. ModConfMenu uses F7 by default and can be remapped. |

## What stays on the guest computer

Player Sync can reuse cached files that still match the host's requirements. When you are a guest or between sessions, open **Advanced Options → Guest session history** to review prior visits. **Prepared** means the files were ready. **Joined** means the game confirmed entry into the world.

For help, note the operating system, manager, desktop and bridge versions and the message shown in **Game setup**. [Contact support](https://ansrlabs.org/contact/) privately. Leave out account details, invite codes and private file paths.
