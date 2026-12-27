# Build and verify Player Sync

See the [1.2.2 release record](releases/1.2.2.md) for the shipped artifacts, update behavior and validation scope.

## GitHub Actions release build

Run **Compile Player Sync** on the reviewed commit of `main`. Pushes to `release/**` also produce test builds. The [workflow](../.github/workflows/release.yml) has read-only repository access. Publishing is a separate step.

1. The first Ubuntu runner downloads four pinned Mono framework packages, verifies their SHA-256 digests and extracts the framework assemblies. It generates temporary reference assemblies from the [public API definitions](../deploy/contracts/api.json) and compiles the plugin with .NET SDK 8.0.422. The result must match the SHA-256 digest of the plugin built against the actual game and mod assemblies. When changing the plugin, verify the new digest against those real assemblies before updating `deploy/ci_bridge.sh`.
2. A fresh Ubuntu runner receives only the compiled plugin from the first job. It verifies the pinned Electron downloads, builds both desktop targets and runs the test suites. Build logs and job summaries record test results and failures.
3. Linux and Windows runners verify the same six archives. Each starts the packaged monitor on loopback, checks the embedded bridge and Host status, and exercises the manager adapters with disposable profiles. The Windows check runs after artifact upload. Wait for it to pass before using the packages.
4. Download the `player-sync-<commit>` artifact from the successful run. Verify the source commit and run `sha256sum --check SHA256SUMS.txt` inside the extracted artifact. This build provides six ZIPs. For automatic updates, also prepare the signed desktop feed and final checksums described in the [release record](releases/1.2.2.md#release-assets). Keep generated references out of release packages.

The independent `preparation-service-<commit>` artifact contains the Linux x64 preparation server and its checksum file. Verify it separately before deploying the test endpoint. Keep this server artifact out of the player downloads.

## Manager interaction tests

The [Vortex interaction workflow](../.github/workflows/manager-interaction.yml) runs on the release branches listed in its push trigger. A push to `main` alone does not exercise the Vortex desktop. It opens a pinned Vortex build with a disposable synthetic game and requests deployment through the extension. Changes confined to this harness skip recompilation.

On Linux, the optional `TestR2modmanIsolatedLive` test requires r2modman in `/opt/r2modman`, Bubblewrap, Xvfb, xdotool, D-Bus and a Python virtual environment with Playwright. Set `PLAYER_SYNC_BROWSER_PYTHON` to that environment's Python and `PLAYER_SYNC_R2_TEST_BRIDGE` to the Thunderstore ZIP. Run the Go command below with `-count=1 -run '^TestR2modmanIsolatedLive$'` before the package argument. The manager imports a test package offline in a private desktop. Player Sync repairs the missing DLL, then the manager reopens the profile. Neither manager test launches Steam or joins a world.

## Local verification against the game

Use Linux with Bash, Go 1.25 or later (CI pins 1.27.5), Python 3.11 or later, the .NET 8 SDK and `rsvg-convert`. The build references your own Planet Crafter managed assemblies, BepInEx 5 core and ModConfMenu DLL.

Place `electron-v45.8.2-linux-x64.zip` and `electron-v45.8.2-win32-x64.zip` from [Electron 45.8.2](https://github.com/electron/electron/releases/tag/v45.8.2) in a single directory. The packager verifies each archive against its pinned SHA-256.

From the repository root, supply your paths and a fresh output directory.

```bash
mkdir -p build
bash deploy/build_release.sh build/release122 \
  /path/to/electron-archives \
  "/path/to/The Planet Crafter/Planet Crafter_Data/Managed" \
  /path/to/BepInEx/core \
  /path/to/ModConfMenu.dll
(cd build/release122/packages && sha256sum -c SHA256SUMS.txt)
(cd build/release122/bridge && sha256sum -c SHA256SUMS.txt)
```

The build compiles the bridge and packages it for each mod manager. It embeds those packages in the monitor, builds the Windows and Linux launchers, and assembles both desktop ZIPs. Each ZIP ships a Steam launch helper next to the monitor in `resources`. The Linux ZIP also carries the Windows companion used under Proton. Use the ZIP matching your platform and extract it completely before starting Player Sync.

The first run of the extracted desktop app installs the helpers into the user's Player Sync data directory and configures Steam Launch Options for The Planet Crafter. The command stays at the same path when the desktop app updates. For a release test, start with empty launch options and Steam open. Exit Steam, wait for setup to finish, then reopen Steam and accept a standard invitation. Verify that undo removes the managed command and leaves other games and accounts unchanged.

The bridge and desktop embed the same [production repair verification key](../deploy/release-module-key.json). The local and CI build commands use this public key automatically and require no signing credentials. See [Live repair modules](live-modules.md#build-and-test) for private builds.

## Verify the release

From a clean checkout, run `go test -overlay="$PWD/build/release122/desktop/full-auto-overlay/overlay.json" ./...` and `python3 -B -m unittest discover -s tests -p test_release_parity.py`. Run `python3 -B tests/player_sync_lab.py --bridge build/release122/bridge/PlanetCrafterPlayerSync-1.2.2-vortex.zip` to exercise the offline workflow for 1.2.2. Compare the installed bridge with the DLL in the manager package. The desktop and plugin versions must agree, and the setup check should report a match.

To compare a rebuild with a published desktop, use the exact release revision and original manager ZIPs as inputs to `deploy/build.sh`. Set `PLAYER_SYNC_FULL_AUTO_BRIDGE_DIR` to the directory containing all three manager ZIPs and `PLAYER_SYNC_BUILD_DIR` to a fresh output directory. ZIP timestamps, file permissions and the bundled manager README affect embedded bytes. Use the published checksums for downloads.
