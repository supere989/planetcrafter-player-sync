# PlanetCrafter Player Sync

[Source code](source/) · [Mods and repair kit](mods/) · [Host and guest audit](source/docs/host-guest-audit.md) · [Build instructions](source/docs/packaging.md) · [GPLv3 license](LICENSE)

Play *The Planet Crafter* with a friend's mods through a normal Steam invitation. The host chooses a profile in their mod manager. When the guest accepts the invitation, Player Sync prepares the host's required files in a temporary profile **before the game starts**. The guest keeps their usual profile.

## Download Player Sync 1.2.2

| System | Download and extract the entire ZIP | Start this file |
| --- | --- | --- |
| Windows x64 | [Full-Auto for Windows](https://github.com/supere989/planetcrafter-player-sync/releases/download/v1.2.2/PlanetCrafter-Player-Sync-Full-Auto-1.2.2-windows-x64.zip) | `player-sync.exe` |
| Linux x64 with Proton | [Full-Auto for Linux](https://github.com/supere989/planetcrafter-player-sync/releases/download/v1.2.2/PlanetCrafter-Player-Sync-Full-Auto-1.2.2-linux-x64.zip) | `./player-sync` |

[Latest release](https://github.com/supere989/planetcrafter-player-sync/releases/latest) · [What's new in 1.2.2](https://github.com/supere989/planetcrafter-player-sync/releases/tag/v1.2.2) · [Setup and troubleshooting](SETUP.md)

**Already installed?** Start Player Sync with the launcher above and leave the game closed. The launcher checks for signed updates and restarts when idle. Version 1.2.2 also updates the recognized Player Sync mod (the **bridge**) in the selected manager profile. [Update now or check progress](SETUP.md#update-player-sync).

## First setup on both computers

1. Close the game. Extract Full-Auto to a writable folder outside the game and start the launcher. Opening `player-sync-ui.exe` directly skips automatic updates.
2. Select your Planet Crafter profile in your mod manager. Confirm the manager and profile in Player Sync. If **Game setup** is hidden, choose **Advanced Options**. Follow the prompts for BepInEx 5, ModConfMenu and one matching bridge. [See the Vortex and r2modman steps](SETUP.md#choose-your-manager).
3. On the guest computer, open **Join a session** to check **Steam setup**. If Player Sync asks you to exit Steam, finish any games, choose **Steam → Exit** and leave Player Sync open. Reopen Steam when setup is ready.

## Play together

| Host | Guest |
| --- | --- |
| Choose **Host a session** in Player Sync. Load an online world and wait for the **Host** indicator. Use **Esc → Invite friends** in the game. | Leave Player Sync open and the game closed. Click **Play Game** once on your friend's Steam invitation. Confirm Steam's prompt if shown. |

Steam handles the invitation. You don't need a separate Player Sync link or pairing code. Only accept invitations from hosts you trust. A modded session can download and run third-party code.

If Steam opens the main menu or a mod is missing, [check the symptom and next step](SETUP.md#troubleshooting).

## Source and license

The [source snapshot](source/) includes the 1.2.2 desktop, in-game bridge, manager integration, services and tests, including the server dependency fix. Run build commands from the `source/` directory. The workflows there document the build and do not run on pushes to this repository.

Player Sync’s original code is licensed under the [GNU General Public License version 3 only](LICENSE) (`GPL-3.0-only`). Third-party software and separately installed mods retain their own licenses.

## Help

Submit issues on Github. Keep invite codes, private reports and account details out of public posts.

Player Sync is an independent community project. GitHub's **Source code** archives contain these documents. Use **Full-Auto** to install the application.
