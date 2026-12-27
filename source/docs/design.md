# How Player Sync works

See the [build guide](packaging.md) for the desktop, in-game bridge and services.

See [Assistant setup and evidence flow](assistant.md) for the local AI preview.

Guest diagnostics copy the local Research recording preference into the private temporary profile independently of report sharing. Before launching, Player Sync rechecks both preferences and honors opt-outs. Neither preference comes from the host. If the game reports a connection and a later integrity check fails, the desktop shows the connection and the warning together and suppresses retry while connected.

During guest play, the stage verifier checks the default radio list that Field Terminal 1.1.0 generates at world entry. It accepts only the exact local path, plugin hash and default file hash after launch. The list stays out of transfers and the cache. The session ledger records verification or rejection. Custom station lists remain unsupported.

See [Profile inventory](profile-inventory.md) for comparing installations and saved ModPacks without switching the running profile.

## Selected profile and running game

The desktop keeps three observations separate. The selection comes from the mod manager, the installation is the folder the monitor can use, and the running game is identified by fresh bridge evidence. A background worker reads the selection every 1.5 seconds with a three-second deadline. The desktop treats an observation older than eight seconds as unavailable. A changed selection can appear before deployment finishes. When the game and other operations are idle, the worker rechecks the selection and updates the installation. A switch in the same Vortex folder still invalidates stale checks. A game in progress keeps its original binding.

Vortex supplies the selected profile, deployed profile, staging location and deployment identity through its connector. Its heartbeat keeps the report current. r2modman and Thunderstore Mod Manager supply their last saved Planet Crafter selection through their local settings. The reader is bounded and read-only. It rejects ambiguous, unsupported and changing records. No profile name, folder timestamp or saved list can substitute for a verified selection.

Host and Play bind the selected profile to the enabled files and dispatch through Steam. The game bridge reports the plugins actually loaded. Saved sharing restrictions still apply to the host payload. The guest’s Steam launch option selects the Player Sync helper. The helper stages the host’s required files for an invitation and preserves the command for ordinary play.

The monitor counts checks, failed and superseded observations, deferred switches, verified launches and Steam route changes. Its activity ledger records the outcome without profile names or paths. The decision uses exact matches. There is no scoring or random profile selection.

## Guest history and file reuse

Each guest attempt gets a local entry. The monitor keeps the ten most recent entries in `guest-history/recent.json`. A background writer combines pending updates and replaces the index atomically. Records contain timestamps, the kind of invitation, outcome, mod count and eligible file sizes and digests. A confirmed Steam admission for the intended ticket is required for **Joined**. Preparing files or reaching a different world cannot produce that result.

The private `session-cache` holds at most 1,024 files and 512 MiB. Eligible host DLLs can be retained after verified staging or a confirmed exact match. Settings, personal UI choices, the bridge and files requiring their own package checks stay outside this reuse path. Each invitation needs a current host manifest and an approved source. The cache saves transfers and never approves a download or authorizes a join.

The desktop requests `GET /api/guest-session/history` when the guest opens the history in **Advanced Options** or asks for a refresh. The local handler checks current cache contents and returns counts without sending file identifiers. The UI cancels the read and clears rows when hidden. Session counters track index rotation, retained files, deferred checks, incomplete retention and failed reads and writes. No history is sent to the coordination service. Retention and reuse are deterministic.

## Desktop and game

See [Mod Manager](mod-manager.md) for editing a private copy and using those settings in the game.

Start with the [first installation and multiplayer workflow](initialization.md). It covers players who have neither the desktop app nor mods and identifies the changes needed for automatic roles.

On Windows, the background session watcher checks for an exact, case-insensitive Planet Crafter executable name using a native process snapshot. It no longer waits for a tasklist subprocess during game detection. Only a completed enumeration can establish absence. A failed or cancelled check keeps DLL changes paused. The existing game process check counter and warning events report these observations.

On Windows, the desktop launcher supervises Electron through an authenticated local connection. The launcher starts the monitor separately and owns its lifetime. The launcher records rejected control connections, stalled shutdowns, and launch failures. On Linux and with older launchers, Electron uses the standard input and output control channel.

Desktop Updates offers **Apply Update** when a verified update is staged. The request expires after 30 seconds and applies only to the selected version. It skips the wait after recent input while preserving checks for unsaved edits, a running game, and pending work. Both automatic and requested updates use the same launcher-owned monitor, restart lease, and verified trial. The desktop counts and records accepted requests, rejected requests, and completed handoffs.

The desktop checks suggestions in the background. The game notice counts all pending decisions. A separate launch status tells the desktop when review or deployment must finish. A recommendation for the optional Interplanetary Inventory Viewer stays available during setup. Players can host, join or play without dismissing it. An accepted installation or a repair awaiting review still directs the player to Suggested Mods and Patches before a manual start. Known suggestions remain available when the service disconnects. An active deployment defers new handshakes and launches until its file changes finish or the invitation expires. Desktop counters distinguish launches that continued with an optional suggestion from those held for review or deployment.

After accepting a suggestion, the player can deploy it in the desktop. The monitor checks the original Viewer ZIP in Downloads or accepts it through the file picker. It verifies the archive and the DLL against the publisher release, then verifies the deployed DLL before clearing the launch gate. Signed repairs require a fresh catalogue, a permitted manual installation, and a unique DLL with the original digest. The repair journal supports Undo and restoration after revocation. If the file or selected profile changes, Player Sync records the blocked operation for review. Deployment jobs run in the monitor and publish their progress and result through the existing suggestion view.

```mermaid
flowchart LR
  PublicRelease[GitHub release and signed desktop manifest] --> OfflineInbox[Launcher inbox]
  OfflineInbox --> PublicStage[Monitor verifies signature and stages exact platform]
  PublicStage --> IdleGate[Session and game idle checks]
  UpdateRequest[Apply Update] --> IdleGate
  IdleGate --> TrialRun[Launcher verifies bundle and starts trial]
  TrialRun -->|Ready| Confirmed[Confirmed desktop version]
  TrialRun -->|Failed or interrupted| PriorVersion[Last confirmed desktop]
  Confirmed -->|Game closed, owned setup| OwnedBridge[Bundled bridge for next launch]
  OwnedBridge --> CraftPair[Check both ingredient lookup and removal hooks]
  CraftPair -->|Reviewed Stacking 2.0.7 or 2.0.8 and remote crafting enabled| CraftOwner[Prefer Stacking when configured]
  CraftPair -->|Missing hooks or unknown provider| CraftAudit[Leave hooks unchanged and report guard state]
  SteamClient[Local Steam client] -->|Account and cached contacts| Hints[Background presence worker]
  Hints <-->|Reciprocal pair tags and short leases| Directory[Delta availability]
  Hints -->|Advisory display only| UI
  Profile -->|Host opens online world| Snapshot[Current host files and connection target]
  Steam[Steam launches Planet Crafter] -->|Recognized cold invitation| Wrapper[Windows helper or Steam Proton wrapper]
  Wrapper -->|Authenticated Steam friend and current invitation| Snapshot
  Snapshot -->|Shareable encrypted files only| Delta[Expiring preparation service]
  Snapshot -->|Private Steam reply| Resolve[Guest monitor uses verified cache and fetches missing content]
  Delta -->|Encrypted manifest and files| Resolve
  Resolve -->|All required files available| Stage[Isolated guest runtime]
  Resolve -->|Incomplete or canceled| NoLaunch[Keep the game closed]
  Stage -->|Return preloader and local reference| WrapperReady[Helper continues original launch once]
  WrapperReady --> SteamIsolated
  SteamIsolated --> Menu[Prepared bridge receives target via loopback]
  Menu -->|Resume join in the same game| Candidate
  UI[Desktop window] <-->|Loopback| Monitor[Local monitor]
  DesktopLauncher[Desktop launcher] <-->|Local control and readiness| UI
  DesktopLauncher -->|Confirmed active release| BridgeSync[Background bridge update]
  ManagerSelection -->|Selected profile and package owner| BridgeSync
  BridgeSync -->|Windows prerequisite package| VortexUpgrade
  BridgeSync -->|Manager closed| R2Upgrade[Replace selected r2modman package and cache]
  R2Upgrade -->|Read back deployment and package records| Monitor
  Suggestions[Service suggestions] -->|Check verified recommendations in background| Monitor
  Monitor -->|Pending suggestions and local choices| SuggestionReview[Suggested Mods and Patches]
  ManagerSelection[Selected manager profile] -->|Verify destination and reject stale file selections| SuggestionReview
  ManagerSelection -->|Match one complete prerequisite package| VortexUpgrade[Update through Vortex]
  VortexUpgrade -->|Verify deployment and the selected profile receipt| Monitor
  ReleaseKey[Production repair verification key] -->|Pin the same identity in the monitor and bridge| ModuleTrust[Executable repair verification]
  ModuleTrust -->|Verify before staging| Monitor
  ModuleTrust -->|Verify again before activation| F7
  SuggestionReview -->|Accepted offer and verified scope| DeploySuggestion[Deploy suggestion in background]
  DeploySuggestion -->|Verified file or recorded failure| Monitor
  DeploySuggestion -->|Signed manual repair| RepairReceipt[Verify installed DLL and journal reversible change]
  RepairReceipt -->|Undo or listed revocation| Monitor
  SuggestionReview -->|Approved Viewer and verified Nexus ZIP| VortexViewer[Vortex import, enable and deploy in active profile]
  VortexViewer -->|Verified deployed DLL and ownership| Monitor
  SuggestionReview -->|Optional Viewer stays available during launch| SteamIsolated
  SuggestionReview -->|Accepted installation or repair needs review| UI
  DeploySuggestion -->|Wait until files are stable| GuestCheckFiles
  Monitor -->|Pending count and review status| Game
  Game <-->|F7 session chat| Monitor
  Monitor -->|Opt-in questions and classified incidents| Agent[Local sync-server Eino agent]
  Agent <-->|Model and tool choices| Gateway[Pangolin AI Gateway]
  Agent -->|Evidence-based proposals| UI
  UI -->|Review and save| Copy[Inactive profile copy]
  Folders[r2modman and Thunderstore folders] --> Inventory[Local profile inventory worker]
  Selector[Vortex profile and package snapshots] --> Inventory
  Staging[Vortex staging folders] --> Inventory
  UI -->|Mods| Editor[Mod Manager]
  Catalog[Embedded repair catalog] -->|Required builds and roles| Editor
  Catalog --> Repair[Bridge repair policy]
  Game -->|Loaded kit and bounded error signals| Repair
  Repair -->|Verified in-memory hooks| Game
  Repair -->|Verified Storage Customization iterator| DisplayGuard[Deferred storage display check]
  DisplayGuard -->|Continue a valid redraw or finish a stale one| Game
  DisplayGuard -->|Missing objects, detached grids, invalid scale and faults| Repair
  Repair -->|Verified inventory layout iterator| LayoutGuard[Check for a first grid child]
  LayoutGuard -->|Position icons when a child is available| Game
  LayoutGuard -->|Checks, empty grids and faults| Repair
  Repair -->|Exact mod pair and current game| DeliveryMove[Check delivery before ARCHITECT removes items]
  DeliveryMove -->|Permit the move or ask the player to retry| Game
  DeliveryMove -->|Checks, cancellations and uncertain state| Repair
  Repair -->|Session receipts| SnapshotScan[Background snapshot verification]
  SnapshotScan -->|Verified receipt or rejection| Monitor
  Monitor -->|Single writer| History[Local repair history]
  History -->|Counters and recent decisions| UI
  Helper[Paired support desktop] <-->|Encrypted requests and responses| Relay[Expiring support relay]
  Relay <-->|Per-request consent| Monitor
  Game -->|Sector loading and world identity| HostGate[Host support readiness]
  SnapshotScan -->|Current binding and repair evidence| HostGate
  HostGate -->|Suspend approvals until the same host is verified| Monitor
  HostGate <-->|Fresh challenge and acknowledgement| Relay
  Monitor <-->|Pending command and result| ApprovalF7[F7 host review and fresh file check]
  Game -->|Visible request followed by opening ModConfMenu| ApprovalF7
  ApprovalF7 -->|Scoped grant| Repair
  F7 -->|Open review or settings window| MenuShield[Owned pointer blocker on the active ModConfMenu canvas]
  Editor -->|Exact build pair| Placement[ARCHITECT and Freehand compatibility warning]
  F7 -->|Live provider and control checks| Placement
  Editor -->|Review ZIP and confirm digest| PackageCheck[Validate files and plugin metadata]
  Editor -->|Prepare from selected installation| ManagedCopy[Player Sync editable profile]
  PackageCheck --> ManagedCopy
  Editor -->|Recheck revision and game state| ManagedCopy
  ManagedCopy <-->|BepInEx settings and disabled plugins| F7
  ManagedCopy -->|Binding conflicts and guard settings| Editor
  ManagedCopy -->|Verify selected files before Play| SteamIsolated
  Library[Saved ModPacks and managed snapshots] --> Inventory
  Inventory -->|Scoped revisions and evidence| Monitor
  Monitor -->|Compare or validate| UI
  Inventory -->|Active Vortex selection| Reconcile[Check staged DLLs against deployment manifests and available archives]
  Reconcile -->|Verified files| Isolated[Isolated BepInEx profile]
  Isolated -->|Explicit Play and fresh validation| SteamIsolated[Steam with isolated preloader]
  SteamIsolated --> Presence
  Isolated -->|Plugin entry points and file hashes| Proof
  Monitor -->|Recheck source and library before saving| Copy
  Copy --> Library
  Monitor -->|Read-only startup| Setup[Installation and dependency checks]
  UI -->|First Host or Join| Initialize[Multiplayer setup worker]
  Monitor -->|Background check| SelectedManager[Selected game profile in the mod manager]
  SelectedManager -->|Idle and deployed| Target
  SelectedManager -->|Show pending selection separately| UI
  UI -->|Host or Join with a pending Vortex selection| Confirm[Vortex confirms the selected profile]
  Confirm -->|Same active profile and verified deployment| Initialize
  Confirm -->|Busy, changed or unverified| ReviewDeployment[Keep launch stopped and show recovery]
  Initialize -->|Recognized older bridge with game closed| RepairBridge[Update the owned bridge in the selected profile]
  RepairBridge -->|Check deployed bytes, manager and profile again| VerifySetup
  RepairBridge -->|Review or cancellation required| ReviewDeployment
  ReviewDeployment --> Monitor
  SelectedManager -->|Host, Join or Play| SelectedFiles[Read current installed plugins and sharing rules]
  SelectedFiles -->|Verify identity and files before launch| Rescan
  SelectedFiles -->|Known r2modman startup packages| Imported[Match cache and deployed records, exact DLL and install path]
  Imported -->|Same reviewed file in the startup layout| Rescan
  Imported -->|Unknown owner or changed file| Monitor
  Rescan -->|After the first launch of a reviewed mod| Generated[Compare actual gameplay settings with the launch manifest]
  Generated -->|Unchanged or exact first-run Rover Gears defaults| Snapshot
  Generated -->|Unexpected change or missing required settings| Monitor
  Monitor -->|First run or confirmed update| Helpers[Install per-user Steam launch helpers]
  Helpers --> SteamChoice[Identify the Steam account and Planet Crafter setting]
  SteamChoice -->|Steam or game active| WaitExit[Wait in the background for exit]
  WaitExit --> SteamChoice
  SteamChoice -->|Empty option and Steam closed| SetOption[Write and read back only the game launch option]
  SteamChoice -->|Custom option or ambiguous account| Help
  SetOption -->|Ready for the next invitation| Wrapper
  SetOption -->|Undo requested and command still owned| UndoOption[Restore previous setting and disable automatic setup]
  Initialize -->|Play without mods or unmanaged host| Vanilla[Check clean Steam installation]
  Vanilla -->|Open game for Host or Join| Game
  Initialize -->|Verified manager| Bootstrap[Prepare manager profile and dependencies]
  Bootstrap -->|Guest with game closed| SteamChoice
  Bootstrap --> VerifySetup
  Setup --> Target[Identify the game and active deployment]
  Target --> Versions[Check latest dependency releases]
  Versions -->|Missing or outdated| Init[Automatically install or update while the game is closed]
  Versions -->|Current| VerifySetup[Verify deployed versions and integrity]
  Init --> VerifySetup
  VerifySetup -->|Verified| Profile[Active profile]
  VerifySetup -->|Failed update| Restore[Restore previous working set and report the failure]
  Profile --> Loader[Check managed loader against Windows x64 target]
  Profile -->|Saved list launch| PrepareHost[Background host job bound to active profile revision]
  PrepareHost -->|Startup profile with changed manager deployment| ManagerPins[Verify and capture updated manager pins]
  ManagerPins --> Manager
  PrepareHost --> Manager[Verify manager and prepare pinned builds]
  Manager --> Rescan[Recheck deployment and required hashes]
  Rescan -->|Verified| Loader
  Rescan -->|Unresolved| Help
  Loader --> Check[Launch checks]
  Check --> Native[Verify game and native Doorstop format, plus Proton configuration on Linux]
  Profile -->|Opt in while closed| Default[Verified Steam launch profile]
  Default -->|Steam starts game after user confirmation| Game
  Steam -->|New launch observed| GuestCheck[Pause competing launches and check the profile route]
  GuestCheck -->|Status only| Monitor
  Game -->|Steam launch argument or callback| Candidate[Verify current Steam account and playing friend]
  Game -->|No early callback| StartupLookup[Check the Steam launch command at the first idle menu]
  StartupLookup -->|One valid command before expiry| Candidate
  Candidate -->|Fresh guest ticket| Approval[Verify Steam friend and world]
  Approval --> GuestCheckFiles[Verify inventory and sharing policy]
  SavedPolicy[Local multiplayer policy] -->|Missing checks and sharing default on| GuestCheckFiles
  SavedPolicy -->|Host enforcement| Review
  GuestCheckFiles -->|Required sharing disabled| Help
  GuestCheckFiles -->|Incomplete evidence| GuestWait[Wait for the original game to finish loading]
  GuestWait -->|Same binding and fresh inventory| GuestCheckFiles
  GuestWait -->|Eligible stacking changes and same ticket at idle menu| InMemory
  GuestWait -->|Unresolved or manual start| Retire[End this invitation and keep the game open]
  GuestCheckFiles -->|Only eligible stacking values differ| InMemory[Read back temporary values in the running game]
  InMemory -->|Verified before signing| Challenge
  InMemory -->|Expired or unverified| Retire
  GuestCheckFiles -->|Different files needed| Retire
  Retire -->|Guest closes game and accepts a fresh invite| Wrapper
  GuestCheckFiles -->|Idle menu, exact files and required sharing verified| Challenge[Check current world and fresh host proof]
  Challenge -->|Single native join| Admission[Check connected player and admitted ticket]
  GuestCheckFiles -->|New attempt| LocalHistory[Recent guest sessions on this PC]
  Admission -->|Verified entry| LocalHistory
  Admission -->|Same game and account report the menu| GuestLeft[End this guest and preserve the manager profile]
  GuestLeft -->|Negotiated receipt-bound departure| Peers
  Peers -->|Verified departure of one guest| Hosting
  Stage -->|Eligible files| ReuseFiles[Bounded private file cache]
  Challenge -->|Exact match acknowledged| ReuseFiles
  ReuseFiles -->|Recheck size and hash| GuestCheckFiles
  LocalHistory -->|Advanced Options only| HistoryView[Guest session history]
  ReuseFiles -->|Verified counts| HistoryView
  Admission -->|Failed at menu| Retry[Wait for a fresh invitation]
  Retry --> Candidate
  Steam -->|Ordinary launch| Default
  Native -->|Ready and Play selected| Dispatch
  Native -->|Verified host request| Dispatch
  Dispatch -->|Personal or host profile| Game[Planet Crafter]
  Presence -->|New game session| Proof[Compare loaded host plugins with approved host inventory]
  Proof -->|Mismatch or timeout| Help
  Host[Host profile] -->|Required files| Review[Guest review]
  Host -->|Reviewed assets beside their matching DLL| Review
  Review -->|Approved| Worker[Session worker]
  Worker --> Stage
  Stage --> Verify[File verification]
  Verify -->|Classify reviewed settings failures| GuestSettingsAudit[Local session status and opt-in workflow report]
  Verify -->|Signed receipt| Host
  Host -->|Acknowledgement| Check
  Game <-->|Steam invite and session status| Monitor
  Game --> F7[Player Sync bridge]
  F7 --> Timing[Queue early reads in Steam until the real connection event]
  Timing --> Admission
  Host --> Packages[Check package receipts and Vortex staging ownership]
  Host --> OfferCheck[Verify all invitation files before Steam launch]
  OfferCheck --> Packages
  Packages --> Clone[Verify both active pins and the original installation]
  Clone --> LocalFiles[Keep independent package files on each computer]
  LocalFiles --> Verify
  Verify --> MenuFiles[Check the local menu plugin, add-on and patcher separately]
  Packages --> Review
  F7 -->|Current session poll| Presence[Invitation bridge and loaded inventory]
  Presence -->|Online host detected| Hosting[World-scoped Steam listener]
  Hosting --> Peers[Independent guest tickets]
  Peers --> ReplaceOffer[Replace an unanswered offer from the same friend and world]
  ReplaceOffer --> Approval
  Peers --> Answer[Reserve the transfer when the host accepts an answer]
  Answer --> Verify
  Presence --> Manual[Detect a separate connection after a held menu invitation]
  Manual --> Preserve[End the unused invitation and keep the current game open]
  Peers --> Approval
  Host --> Config[Match reviewed plugin builds and select typed host settings]
  Config --> CraftConfig[Select stacking limits by DLL digest and read standalone crafting state]
  CraftConfig --> Stage
  Verify -->|Recheck after game config rewrites| CraftConfigCheck[Verify both crafting providers against host fields]
  CraftConfigCheck --> Policy
  Config -->|Missing or invalid on offer| Help
  Config -->|Only approved fields| Review
  Worker -->|Same build on guest| Preferences[Local controls and resource filters]
  Preferences -->|Private copy only| Stage
  Stage -->|Check local copy and host settings separately| Verify
  Manual -->|No verified transfer| Guide[Show how to prepare a temporary profile]
  Policy -->|Supported settings differ| Changes[F7 review while disconnected]
  Game --> Queue[Pending guest inventory callbacks]
  Queue -->|Connected guest with requests in flight| Guard[Defer the Inventory Stacking watchdog]
  Guard -->|Preserve reply order| Responses[Game handles host responses]
  Presence --> Role[Observed game role]
  Role -->|Matched join target and loaded player| Joined[Invited world confirmed]
  Stage -->|Interrupted launch| Recovery[Check game and owner before private recovery]
  Presence -->|Missing or out of date| Help[Setup and retry guidance]
  Hosting -->|New invitation| Candidate
  Game --> NativeAdmission[Native version and world check]
  NativeAdmission -->|Accepted by game| Policy[Managed mod check]
  NativeAdmission -->|Native refusal| Help
  Policy -->|Refused| Help
  Policy -->|Approved| Runtime[Runtime inventory checks]
  F7 -->|Local drafts| Outbox[Profile outbox]
  F7 -->|Consented summaries| Monitor
  Profile -->|Local reporting consent and debug flags| Stage
  Game -->|BepInEx events from all log sources| Capture[Bridge error listener]
  Game -->|Loading state and optional research observations| Activity[Recent gameplay operations]
  Activity -->|Freeze at the error| Capture
  Capture -->|Stack and message classification on the worker| Evidence[Bounded gameplay context]
  Evidence -->|Consented ordinary reports with matching capability| Monitor
  Capture -->|Redacted summaries and bounded counts| Monitor
  Game -->|Authoritative task and cargo lifetime| Cargo[Verify destruction before unloading]
  Cargo -->|Confirmed loss fingerprint| Repair
  Cargo -->|Consent and standalone count| Monitor
  Profile -->|Fresh startup log before listener registration| Boot[Desktop startup check]
  Boot -->|Confirmed startup error counts| Reports
  Monitor -->|Confirmed game session| Reports[Report service]
  Reports -->|Submission receipt| Monitor
  Monitor -->|Delivery counters| UI
  F7 -->|Optional recording| Writer[Local capture writer]
```

## First multiplayer startup

The monitor recognizes a clean Steam installation at startup. Selecting **Host a session** or **Join a session** starts one background job when setup is needed. The job checks the game, installed managers, and deployment ownership. The player can choose **Play without mods** for a clean game even when a manager is installed. Native Steam opens the unmodded game for either role. The guest chooses **Play Game** on the invitation after the main menu appears. Player Sync observes the unmodded process and reports launch separately from menu and world entry.

Managed setup verifies the dependencies and selected deployment before saving the installation. The host monitor verifies the loaded inventory after launch. Guest setup leaves the game closed and displays the one-time per-game launch option under **Join a session**. Save the original Steam launch option before applying the helper. Vortex requires the bundled profile extension and an initialized Planet Crafter entry. Managed Proton launches require the Wine Doorstop override.

When several mod managers are installed, choose a manager in Multiplayer session and select **Host a session** or **Join a session**. The monitor verifies that the chosen manager is still installed and checks deployment ownership before preparing its separate profile. The current selection remains active until the new manager's profile passes verification. Restore a previous Player Sync Steam route before switching if that setup still owns it. The manager list contains identifiers only. The monitor logs rejected choices and reports the manager used with its setup progress.

r2modman and Thunderstore Mod Manager use separate profile directories. They can reuse the three game-level Doorstop files when the complete set matches the reviewed Windows loader byte for byte and the game directory has no other mod-deployment markers. Player Sync verifies the loader before and after setup and logs whether it reused, installed or rejected the files.

For a manager-based launch, the monitor checks new DLLs against the deployed Vortex links or the manager's exact-version cache, then rechecks the selected installation and bytes before launching. Saved lists are optional. The separate saved-list workflow can refresh a startup snapshot after a manager-confirmed deployment change. Player-edited profiles and manually selected snapshots keep their own pins. Package and guest transfer approvals still apply.

When the monitor has no startup snapshot for an already modded profile, it checks every deployed plugin against the selected manager before capturing required pins. A file outside the deployment or the enabled package cache blocks capture. Direct dependency provisioning continues to require a dependency-only inventory.

When Vortex, r2modman, Thunderstore Mod Manager or ModConfMenu owns the selected profile, the automatic installer reports manager ownership and skips its direct installation checks. **Check dependencies** still reads the selected loader, ModConfMenu and bridge, including any failure or mismatch. An explicit direct installation request keeps its own status and diagnostics.

The initialization worker reports checks, preparation, launch, cancellation, and failures through the local status endpoint, counters, and event log. Steam and manager operations run in the background. A pending Steam invitation or an open game defers another launch. Before dispatch the worker also checks for a recent invitation in a bounded local Steam log read. It discards the log text and retains no invitation argument. Scope, duplicate requests, cancellation and deployment drift have explicit outcomes. These routes are deterministic.

When two Vortex profiles contain identical files, changing profiles can leave the new selection without a deployment event. The monitor exposes a separate `deploy_intent` for an idle, identified Vortex selection. Only an explicit Host or Join request can use it to ask Vortex for confirmation. The worker binds that request to the installation, Vortex instance, staging folder, selected profile and connector scope. It checks the running manager, loader, menu and bundled bridge before and after deployment. A deployment that finished in the meantime can satisfy the request once. Launch still requires the ordinary verified selection. Counters distinguish confirmation attempts, already completed deployments, success, cancellation and blocked requests.

After the launcher confirms a signed desktop update, the monitor's provisioning worker checks the selected manager profile for an older Player Sync bridge. It waits while Planet Crafter or a competing operation is active. It uses the same package repair functions as Host and Join without starting a session or opening the game. A desktop trial, rollback, or ordinary profile inspection cannot trigger this work. The update applies to one profile per desktop release.

Vortex uses its extension and native deployment receipts. The r2modman and Thunderstore flow verifies package records, cached metadata, deployed files and the selected profile before committing a replacement. The worker reports progress through Game setup, Activity and the provisioning counters. A different profile, unknown package owner or failed verification stops the repair. Host and Join can still repair recognized older packages when preparing a session.

A confirmed game exit clears readiness for the completed Host or Join operation. Pending jobs and failure details stay visible.

### First-use recovery

An automatically detected installation is a suggestion. Player edits defer a desktop restart even when the installation panel is collapsed. The player can save the selected destination or discard the edits. During a signed update trial the monitor defers bridge installation until the launcher confirms startup. With no selected or requested destination the worker stays idle. Clearing a pending destination retires the waiting alert and records the transition in the existing dependency counters.

Host and Join share one pending manager selection with Game setup. Selecting a manager is separate from saving an installation. Discovery reports candidate folders. Dependency checks apply to the saved installation. On a blocked attempt the initialization response can offer an explicit switch to Vortex, a bridge review or a deployment review. A retry starts a new attempt for the same role. A manager selection alone never authorizes replacing files. Initialization counters and Activity distinguish blocked attempts from fresh requests and successful transitions.

Private packages can set `PLAYER_SYNC_PRIVATE_BUILD` to a positive build number. The monitor includes it in the desktop update status for display and test identification. Update ordering, compatibility and signed version checks still use the release version.

The collapsed Desktop updates heading displays the running version and optional private build. The desktop's View menu controls zoom. The existing desktop event handler counts the preset command as `zoom-applied` and records window integration failures as `window-error`. Neither event records the user's profile or mod names.

### Vortex setup and verification

On Windows, install Planet Crafter game support and enable the Player Sync Profiles extension. The monitor starts Vortex if necessary. It checks that the manager is running in the same Windows session and that both the profile and extension status were written after that process started. It checks the process and active profile again before submitting a deployment request.

For a profile with no enabled mods, the extension creates a dedicated Player Sync profile and installs the complete dependency bundle through Vortex. If Vortex already manages a single verified BepInEx package, the extension can keep that loader enabled and install just ModConfMenu and the bridge. The monitor checks manifest ownership, file identity and contents against the reviewed package. It rejects partial loaders, unrelated enabled packages during bootstrap, and conflicting files. The extension records requests, reuse, refusals, failures and completed deployments.

The connector supports nine reviewed 33-file Windows prerequisite bundles. The original 1.1.1 bundle, the published 1.1.5, 1.2.0 and 1.2.1 bundles, and five 1.1.6 builds can move to the 1.2.2 bridge. The desktop and connector require the complete source manifest and the bridge digest. Extension 0.3.13 confirms the expected target through its upgrade heartbeat. A combined package must stay intact because disabling it can remove the loader and ModConfMenu.

The desktop worker checks hardlink ownership, creates the reviewed archive in memory and uses the existing Vortex request queue. The extension binds its journal to the source and target manifests. A profile-specific receipt lets the desktop finish an interrupted update after a different profile has been used. Conflicting evidence leaves the operation pending for review. The existing upgrade counters, activity log and request journal record rejections, interrupted work and successful deployment.

The desktop checks the selected profile, deployment records and staged files before preparing a replacement. The connector checks the package against its own expected digest, imports through Vortex and switches the enabled package on that profile. The desktop checks deployment again before advancing matching active bridge pins. A request or an import alone cannot establish success. The old package stays in Vortex for recovery. Monitor activity and connector logs record the outcome. An interrupted switch requires reconciliation before launch.

The desktop binds each review to the manager process, the Vortex profile, the package source and the current Player Sync library and settings. It checks for an outstanding request, claim or journal at launch. Background workers verify file contents and ownership. The existing activity counters distinguish queued, settled and blocked updates. A pending deployment or a conflicting saved profile keeps launch on hold.

An explicit managed **Host** or **Join** can recover known Player Sync prerequisites before it starts Planet Crafter. The initialization worker retains one cancellable request tied to the selected profile and rechecks the game, settings, launch state, and manager identity at each step. On Windows it can update one recognized copy of its own Vortex connector after Vortex exits. It reopens Vortex, waits for the new process to confirm the same profile, and uses the native deploy and receipt checks. On r2modman and Thunderstore it verifies Player Sync ownership and updates the managed bridge only after the manager is closed. The verified post-repair selection resumes the original role. Changes to the selected profile, unresolved requests, cancellation and unverified files block that resume. Dependency checks only report recovery eligibility. Initialization status and Activity describe the current step, and the existing counters track attempts, waits, cancellations, refused changes and verified repairs. The decisions are deterministic.

If deployment finishes before the desktop saves the profile, **Finish profile update** checks the target package again. It updates the selected profile without another install. If the profile library was already saved, the desktop can repair its startup record only when the previous profile backup proves the exact change. The process uses deterministic checks and preserves unrelated profiles.

For the suggested Interplanetary Inventory Viewer, Player Sync Profiles 0.3.4 and later accept a short-lived request for the active Planet Crafter profile. When the current Vortex process has yet to observe a deployment, Player Sync first asks Vortex to confirm the existing profile. The monitor and extension verify the original Nexus ZIP. Vortex imports it, enables the new package in the existing profile and deploys it. The monitor confirms the staging source and installed DLL against the deployment manifest. Background work reports requests, refusals, failures and verified deployments through the monitor and Vortex logs. Deployment waits defer Player Sync launches. The selection and verification rules are deterministic.

The Planet Crafter game extension can offer to download BepInEx during setup. When using the full Player Sync bundle, close that offer to avoid installing a second loader. Windows may also request approval for Vortex deployment. Use the Vortex Mods screen to confirm the enabled packages before launching.

## Automatic presence

The monitor checks the local Steam process and current connection evidence off the UI thread. Cached names stay on the computer. The monitor reports availability and up to 512 directional tags derived from account pairs. Each side computes the same digest with a different side prefix. Delta returns a match when it sees the opposite side on another live lease. A desktop renews every 15 seconds. Leases expire after 45 seconds without renewal.

These stable tags are linkable and reproducible by anyone who knows both IDs. This display has no authority to release files, share inventory, start a game or approve a Steam invitation. The Steam bridge checks the sender independently. A missing presence service does not prevent Steam play. Account changes discard the previous view.

The local monitor reports discovery and network outcomes through its counters and events. Delta exposes aggregate lease and request statistics on its loopback listener. Discovery and admission use deterministic rules.

## Mod delivery and support patches

Verified Steam invitation → authenticated session control channel → direct WebRTC file transfer → Suggestions review → Managed profile.

The Steam session supplies delivery authority. Both monitors check the active pair, local account, game bridge and current multiplayer-sharing preference. Hosts require a verified receipt and the world proof. Guests require admission to the invited world. The invitation secret and its scope bind capability negotiation and ephemeral transfer keys to the two desktops. The existing pack exchange carries encrypted connection details. A compatible peer advertises support once per session. Idle sessions use their existing heartbeat channel. A local automation request supplies the exact ZIP bytes and a peer ID through the authenticated loopback dispatcher.

The monitor validates the archive outside the renderer on both desktops. The recipient verifies the length and SHA-256 digest before acknowledging staging. A new mod remains in memory until the recipient selects **Install** in Suggestions against the current Managed profile revision. The payload travels directly between peers, who can see each other's network addresses. Delivery depends on direct connectivity.

Authorized maintainers can queue a signed update for the matching installed plugin in a shared Managed profile. The queue lives in service memory. The opted-in desktop checks it while idle and uses the same local install guards as a Steam-delivered signed update. The desktop takes a short server claim just before publishing the verified Managed profile revision. The server checks the current saved snapshot again at claim time. A replacement must advance the installed plugin version and match the signed prior DLL digest. The server and desktop verify signatures against the configured public key.

The vault encrypts the current snapshot and its bounded change history together. History contains differences between observed manager snapshots, with server receipt timestamps and a flag for settings changes. Reads require the owner credential or maintainer access to a shared profile.

The monitor records starts, authorization holds, delivery receipts, installs and failures through its existing activity and status surfaces. The service records queue and history totals through its existing status and audit surfaces. These rules are deterministic. See [mod delivery operations and service endpoints](friend-delivery.md).

## Preparation and admission

The host prepares the active world’s required files in a background job after an authenticated Steam request. The host compares the payload to its running inventory. Matching friends can reuse the same transfer while the world and enforcement policy remain current.

The service holds encrypted manifests and files for up to 30 minutes. Steam carries the private retrieval capability from host to guest. The service sees opaque identifiers, sizes and timing. The host retires the transfer when the world changes or invitations are paused. No transfer capability appears in the desktop UI.

The guest resolver uses verified local and cached content, then fetches the outstanding transferable bytes. Independently installed dependencies must be available in the matching local build. The disposable game directory is separate from the cache and the guest’s normal profile.

## Setup and launch

The window requests installation and dependency checks from the local monitor. The monitor tracks the game process in the background. **Check launch** reports blockers without starting the game. **Play** requests launch after checks pass.

A native Steam guest launch waits for the private session directory before opening the game. The guest keeps local reporting preferences and supported controls. After BepInEx rewrites settings, the monitor compares the host-controlled fields.

## Session verification

**Check launch** verifies the same host invitation manifest that **Host a session** checks before it prepares the Steam command. The host worker verifies the manifest again just before dispatch. A successful check covers the assets and supported settings that the running plugin inventory cannot measure. Each invitation still requires a fresh snapshot and a report from the running game.

Field Terminal keeps its adjacent bundle, decoder DLLs and background readme together in the session manifest. Warning Sounds keeps its DLL and six warning sound files together. Vortex ownership comes from its deployment records. A dedicated regular plugin folder can also supply each package. The host checks each DLL against its active ModPack pin. The guest checks every member before staging. These independently sourced files stay out of the host transfer.

When an invitation requires missing or different local packages, the guest screen lists all affected packages. **Get missing mods** runs a bounded Downloads search and tries authorized Nexus Mods downloads for reviewed publisher releases. Some reviewed packages require a local ZIP and offer **Check Downloads** or **Choose ZIP**. Both routes can open the official Files page. The background job checks the archive digest against the reviewed package and verifies every required member against the host manifest before saving the ZIP in the private guest cache. The next invitation rechecks the cache and stages verified files in the private session profile. Failed or expired Steam invitations require a fresh invite. Acquisition stops on cancellation, installation changes, or a new invitation. Counters and the local event log track acquisition, archive handoff, mismatches, cancellations and successful verification.

For the reviewed ARCHITECT and AutoCrafterLimits builds, an r2modman copy can use the original installation as read-only proof. Both active profiles must pin the same bytes, the source must have a unique matching installation receipt, and both installations must contain the full reviewed file set. The check never creates a receipt or grants removal rights. ARCHITECT can generate two local settings files, `ARCHITECT_keybinds.json` and `CompartmentRecolor_targets.json`. Only bounded, single-link JSON objects at the expected paths qualify. They stay on the player's computer. Guests must independently supply the files of a local package.

The guest looks up the ModConfMenu add-on by its own DLL name and verifies it against its own digest, even though the resolver groups it with the main plugin. The local-only menu set requires the installed plugin, add-on and patcher together. A cache entry cannot satisfy this check.

Monitor counters and the event log record accepted and rejected launch checks, changed manifests, independent package counts and local menu verification. Ambiguous package sources and unexpected files stop the check. All choices use exact comparisons with no random selection.

The staging worker checks cached bytes before reuse. Session receipts identify the manifest and the staged runtime separately.

### Host settings and guest controls

When the game confirms entry and the active guest session reports zero matched or staged settings, the role label shows the connection alone. An offer, expired session or missing settings record cannot establish that result. A failed verification still takes precedence. The guest session history and admission counters record the outcome.

Inventory Stacking shares stack size, items per drone trip, multi-rocket mode, remote crafting and its radius. Version 2.0.8 caps the drone setting at 999. Version 2.0.7 retains its original bound. Craft From Containers 0.7.2 shares its enabled flag independently. The guest keeps local controls and diagnostics. Missing reviewed settings stop the transfer and prompt a fresh host offer. The session activity log and verification counters track these checks. The desktop names the providers whose settings were staged and reports game admission separately. The game checks loaded settings against the matching binary during admission.

The desktop worker reads each reviewed plugin's settings from the selected host deployment. The initial launch check allows a fresh plugin to generate its configuration. At offer time, both endpoints require a configuration for each recognized settings owner. A preparation link goes through the same coverage check. Each projected file has a known destination, an approved owner digest and an ordered list of typed values with bounds. Missing, repeated or invalid required values stop preparation. Unreviewed builds cannot supply settings.

The file digest covers only the host projection. A matching deployment can be reused. A changed value selects private staging even if every DLL matches. The worker can merge reviewed guest controls and resource filters into that private copy after checking the local mod build. The local additions have a separate prelaunch digest and stay out of the cache and receipt. After BepInEx rewrites the file, verification extracts the host fields again. Counters and events cover collection, verification, reuse, staging, skipped preferences and failed checks.

Guest verification distinguishes unreadable files, unstable reads, invalid required values, changes to the approved local bytes before launch, and confirmed changes to host gameplay settings. A running session may reread once after an observed write to the same regular settings file. An empty or incomplete file receives a brief grace period, and the worker only rereads it if its size or modification time changes. The directory and file identities must still match. The new read must be stable and match the host projection. The monitor counts verification attempts, successful checks, rereads and failures. Failure events name the reviewed settings owner locally. With workflow sharing enabled, an incident carries only the stage and failure category, including after admission. If the check ends the sync worker during play, the failed status remains available and the temporary files stay in use until the game exits.

The bridge captures typed values from loaded plugins. Its worker computes fingerprints for approval and periodic comparison. The host's exact rules compare effective settings as well as plugin files. A supported difference can supply a bounded F7 proposal. Applying or undoing a proposal requires disconnection and an unchanged local entry. The existing save task writes the explicit choice. Native game codes can reach this check without a desktop transfer. The desktop distinguishes reviewed files from a native connection with no matching preparation. A late invitation cannot restart that world.

### Delayed guest inventory replies

Inventory Stacking 2.0.7 can clear a game callback queue after one second of continuous occupancy. Each host reply consumes one queue entry, including entries without a callback. A clear can break the association between a guest pickup and its reply. The bridge verifies the watchdog method and queue field, then checks only the client state and queue count at each invocation. It leaves the watchdog active for empty queues, hosts, offline play, unknown implementations and opt-outs. The game handles every accepted or rejected operation. The guard never sends another pickup, invents a reply or changes inventory contents.

The collision status and bounded log summaries report protected checks and anomalous waits. Queue length alone cannot identify a failed operation. The guard and configuration policies use deterministic checks with no sampled choices.

### Steam invitation lifecycle

The desktop polls the monitor for bounded invitation attention markers and deduplicates each action token. On Linux it sends fixed notification text through a separate, time-limited process. Its output can only signal an explicit click to open Player Sync. In-app status and the tray remain available, and an unavailable notification service flashes the unfocused window. The existing desktop events count shown notices, clicks, read failures, delivery failures and suppression. The dispatch uses deterministic rules.

The manifest pairs reviewed plugin builds with specific assets and checks their sizes and hashes. CorridorsExtended requires its adjacent Unity bundle so both games initialize the same multiplayer prefab settings. ARCHITECT requires its HUD and collector bundles. Reviewed Cloner and Teleport Tablet images are included when present. An incomplete or changed required pair blocks the session before launch.

For a recognized cold invitation, the Windows helper receives Steam’s launch command. On Linux the helper keeps the original Steam Runtime and Proton prefix and runs the Windows helper inside Proton. The helper validates the account and invitation, then asks the authenticated friend hosting the current world for the encrypted preparation. The guest desktop binds the received invitation target and returned payload to the same handoff.

The helper waits for the verified staged preloader and local generation. It then continues the original Steam launch once with that preloader and a `+connect playersync-<generation>` reference. An interrupted or incomplete preparation leaves the game closed. The helper releases its Steam API session before game startup. Player Sync uses the local reference in its prepared launch command and keeps the native invitation out of status and logs.

At the menu, the running bridge presents the reference on its authenticated loopback poll. The monitor supplies the matching native target to that game, which continues the invitation without a second user action. World admission comes from the game’s report.

Steam must provide a recognized startup invitation argument for the helper to stage files ahead of time. Ordinary Steam launches keep the original command. For an invitation delivered to an already running game, the bridge can use the loaded profile when it matches. A different required deployment ends that attempt and leaves the running game open. The [live development tests](initialization.md#validation-starting-points) covered cold invitations in both directions between Windows and Proton.

A guest may decline or fail local file review before sending the host an answer. A later valid ticket for the same Steam friend and world can replace that unanswered offer. The host checks the current peer, world, offer and policy before cancelling the old worker. It waits for cleanup without holding the monitor lock, remembers retired tickets and verifies the new request from scratch. Accepting an answer and retiring an offer take the same lock. Once the answer has been claimed, a retry cannot interrupt the transfer or inherit a grant.

After twelve seconds without a reply the guest displays the next steps while continuing to send requests. If the same game was at the menu with a held invitation and then reports a connected world without a Player Sync grant, the desktop ends the unused invitation before acting on any late offer. The game keeps its connection. An invitation received while the player was already in a world still waits for the menu. Connected gameplay and admission through a verified invitation have separate status messages.

The guest status distinguishes the prepared menu from entry into the host’s world. Admission comes from the running game.

- **Observe.** Existing status and counters distinguish waiting for the host, publishing and returning the preparation, staging files, releasing the original launch and confirming game admission.
- **Map.** The design graph shows the Steam helper, live host, encrypted transfer service, temporary guest profile and bridge handoff.
- **Audit.** Local events record invalid or superseded requests, failed and interrupted staging, expired worlds and missing admission. They omit native join codes, retrieval capabilities and account identifiers.
- **Decision paths.** Matching invitation, world and inventory evidence either releases the launch or leaves the game closed. Routing is deterministic.

On the invitation channel, Steam `NoConnection` and `ConnectFailed` each permit one immediate retry of the same message with [Steam’s session restart flag](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages#SendMessageToUser). The [GameNetworkingSockets implementation](https://sources.debian.org/src/gamenetworkingsockets/1.6.0-2/src/steamnetworkingsockets/clientlib/csteamnetworkingmessages.cpp/#L1451) returns `ConnectFailed` for a retained broken session when the restart flag is absent. The bridge rechecks the current account, peer and invitation or host world before the retry. If the send still fails, it defers that peer for two seconds and leaves the message unacknowledged. Other channels stay open. The bridge counts both initial results separately and records changes in authorization, final result codes, retry attempts, throttling and successful sends without peer IDs. Only a confirmed game connection counts as a visit.

Steam owns Play Game and its confirmation prompt. The helper enters through the per-game Launch Options. Steam log observations can defer a competing personal launch. The monitor never runs a logged command or uses logs to authorize a join.

The bundled monitor installs the launch helpers in a stable per-user directory. The setup worker waits for Steam and the game to close before editing the account’s `localconfig.vdf`. It targets only `Software/Valve/Steam/apps/1284190/LaunchOptions`. An ambiguous account, an independently configured command or a concurrent edit leaves the existing configuration in place. The setup endpoint reports progress, and the activity log records outcomes without copying account identifiers or command text. Setup and undo use deterministic decisions.

An optional Linux r2modman inbox moves verified data in one direction. Fresh guest admission from the locally enrolled Steam account queues the approved session files for the enrolled profile. The admission poll only queues work. A background worker rechecks plugin and asset hashes, projects reviewed host settings, preserves local configuration and Player Sync records, and prepares manager metadata in private staging. Existing-profile reuse already satisfies the inbox. A different host, stale admission or unrelated installation cannot queue an update.

When the game and manager are closed, the worker verifies the old profile, archives it through the enrolled local archive helper, and atomically exchanges the staged profile. A subsequent readback verifies the result. If the inbox has a matching saved ModPack that is active on this profile alone, the worker also updates that library entry and active snapshot using the current library revision. The former active snapshot remains available for rollback. A failed library commit restores the prior manager files. The expected old and staged fingerprints survive a desktop restart with the pending update. Drift keeps the pending revision available for review. The existing desktop counters and event history track deferred work, refusals, capture, archive receipts and publication. Host enrollment, materialization and publication use deterministic checks.

The bridge keeps an unverified candidate in memory while Steam initializes. It reads the Steam launch argument again during startup if necessary. Only a validated friend and game can start a ticket. A second callback cannot authorize another native join for the same ticket. A new attempt after a failed join needs new evidence, even when the target text is identical. The existing desktop counters and event history distinguish launch observations, route checks, invitation approval, grant expiry, native handoff and world admission.

The bridge reads the local multiplayer policy on a worker. Missing host checks and guest sharing default to enabled. Strict parity defaults to disabled. Saved values take precedence. An invalid policy keeps sharing off and surfaces a warning in Session compatibility. Local research recordings count policy load outcomes under `policy / multiplayer-load`. These choices are deterministic.

Host preparation reads the effective enforcement setting. The guest review uses its own sharing preference once per review and keeps any change the user makes. Approving a temporary profile pins that run’s effective sharing value, including an explicit refusal. Steam uses the current bridge’s sharing decision. If required sharing is off, the guest must choose to enable it before joining. A lost permission can trigger one new challenge if the original ticket remains unconsumed at the menu. This never extends the receipt or replays a native join.

For Vortex, the Steam route worker can verify a hard-linked Doorstop file against the active deployed profile and its staged file. It checks the deployment again after reading and keeps the link read-only. The monitor counts link checks, successes and rejections. An unverified deployment prompts the player to redeploy in Vortex.

The game assigns its session number at host startup. Player Sync scopes each approval to a distinct ticket even when the game code repeats. An accepted invitation, an approved manifest, a native join attempt and entry into the invited world are separate outcomes. A return to the menu after joining starts is evidence that admission failed, without establishing why.

After approval, the guest checks loaded plugin hashes at the menu before requesting proof. A missing inventory is inconclusive. A nonempty inventory with missing or unexpected builds shows the counts separately. A replaced DLL can contribute to both. A sustained discrepancy for 12 seconds ends the attempt and records the reason. The loaded inventory check runs after file verification and staging.

### Invitation state and evidence

#### One startup per Steam request

The bridge can recover a missed Steam command at the idle menu for up to 120 seconds after it initializes. An independent game start ends that lookup. A late command must pass the same sender, account and world checks as a callback. The desktop gives a still-loading game time to report its first inventory and to confirm the idle menu before applying temporary settings. These waits never extend the invitation, receipt or world proof. An expired wait leaves the current game open.

Desktop Play, host, guest, isolated profile and initialization launches pass through `dispatchGameLaunch`. The monitor serializes local launch attempts, checks for a live game and examines a bounded tail of Steam's local log immediately before handing over the runtime. A newer Steam action wins, including a new action for the same destination. Steam can mirror one URL in its log. A second pair or distinct launch action in the same second is competing evidence. The log can defer a launch. It cannot authorize a connection. The desktop keeps a startup reservation until a fresh bridge binding, sustained process observations or the startup deadline. A helper process exiting leaves the reservation in place. Steam itself can start a process independently after the final check.

Before signing a receipt, the guest verifies the current deployment and loaded inventory against the offered files. A change needs two consistent readings from distinct fresh polls. The worker rechecks the running game after transfers. An exact retained temporary profile can receive a fresh invitation with a new receipt, world challenge and admission check. The original host manifest digest remains separate from the temporary runtime digest. If evidence remains incomplete, the worker leaves the game running and records the unresolved check.

For the reviewed Inventory Stacking 2.0.7 build, only three numeric settings can change in memory. The two feature switches must match. Verified canonical host bytes, a matching baseline, original game, account, pending invitation, sharing choice and idle menu bind the change. The bridge prepares separate entries on a worker. It swaps the three runtime references on the game thread, verifies actual values and reports the effective digest before the desktop signs readiness. Registered settings remain personal, including during a save. F7 displays session values. A change to a relevant live field invalidates the effective proof until readback agrees. The admitted world owns the values until disconnection and return to the menu. A manual start restores the personal values before building its compatibility message. Losing the desktop during play leaves the active world intact.

The desktop advertises `inviteSessionSettings` for changes supported in memory. An invitation never authorizes the bridge to quit the game or the desktop to launch a replacement process.

Local counters and events distinguish inconclusive inventory, changes to plugins, assets or settings, profile reuse, held invitations, process exit, launch and admission. The optional workflow report sends only preselected categories, timing, counts and outcomes. Session settings, paths, account identifiers, launch arguments and confirmation values stay out of those reports. Routing uses deterministic checks.

#### Sender, world and admission checks

The shell and bridge require the 1.1.6 desktop marker, `player-sync-session` edition and protocol 5. Both bridge endpoints independently check incoming requests. The game thread samples world state and the poll worker sends the current world identifier, invitation target digest and approval evidence. The desktop binds each request to the current world and peer. Session wire version 2 uses `S2-` codes. Reject obsolete requests before sharing files and record refusals in the existing diagnostics. Never log connection strings or target digests.

The host defers reads for up to 32 accepted Steam sockets for up to 15 seconds each. The transport log counts deferred reads, releases, expirations and resets. The original callback and approval checks remain in effect. The session audit reports rejected packages and counts verified files. Package members must match independent local receipts or verified manager deployments when a transferable source is unavailable.

Steam invitations use peer protocol 4. After the player clicks Play Game, the guest validates the sender, friendship, running game and target format. Planet Crafter can send a valid invitation without publishing a Steam `connect` value. The host checks the target against its current world before sharing an offer. After file verification the guest challenges the approved host again. The reply must match the ticket, target, world, manifest, inventory-sharing requirement and fresh challenge. Only a fresh proof and matching inventory can authorize a native join. Stale or rejected requests are counted in session diagnostics. The game reports successful entry separately.

The listener accepts up to four independent pending or active Steam requests. Peer, ticket, generation and world scope protect approval and cancellation. A world change retires the listener and its child sessions. The desktop counts transitions, expired requests, refusals and interrupted runs. Required inventory sharing is scoped to the temporary deployment. Role selection is deterministic.

File verification accounts for every transferred assembly. The runtime check excludes exactly two reviewed companion builds by destination and hash. Configuration transfer uses approved typed fields from recognized builds. During play, two known JSON outputs from ARCHITECT can appear in its private plugin directory. Each must be a regular file containing a JSON object no larger than 64 KiB. The cache retains verified content. If the monitor dies, a later startup checks exclusive ownership and game exit before moving identifiable abandoned runs to private recovery storage.

The monitor checks the selected installation and the running game’s binding session. A current poll establishes bridge availability for six seconds. Hosted invitations also require a verified inventory and a positive online host signal. A guest can verify its bridge from the main menu. File checks, active bridge, verified inventory, invitation acceptance and admission are separate observations.

The native approval check compares game version and session. Its shared refusal reason cannot identify which check failed. Player Sync applies its own policy after native approval. The desktop describes the latest observed host refusal without attributing it to a specific friend. A timeout of the desktop invitation does not establish the lifetime of the game’s invitation code. Absent evidence leaves the cause unresolved.

Readiness and expiry use the existing session counters and event log. The bridge samples game state on the Unity thread and uses the existing background transport. Decisions use fixed checks and have no probability distribution.

A confirmed exit retires the binding and any consumed guest grant. A fresh invitation can reuse a matching private stage at the menu. The guest appears connected when the current binding, bridge account, consumed grant, world epoch and admitted ticket agree.

The background Steam log watcher discards the contents of oversized Proton launch-client records and counts them separately. Unknown oversized records, missing windows and read errors produce a warning.

The guest records a return to the main menu only after admission. That observation is separate from an interrupted connection. Peers that negotiated departure support exchange a receipt-bound notice and acknowledgment on the original transfer channel. The host checks the current world and guest identity. Only the matching child session ends. The listener and other guests stay active. The background worker bounds the exchange to two seconds. The existing session audit tracks negotiation, acceptance, omissions, errors and timeouts. No Steam identifiers or receipt data are recorded. All decisions are deterministic.

For manual and ModConfMenu upgrades, setup recognizes the exact published 1.1.3, 1.1.4 and 1.1.5 bridge DLL hashes. Existing setup status shows the version and the available action. An unknown DLL, ambiguous ownership, a disabled import or a downgrade still stops replacement. Joining always requires the current matching build.

## Repair repository and live control

`internal/liverepair/catalog.json` is versioned with Player Sync. The desktop embeds it with Go and the bridge with a managed resource. Both check the same digest and revision. A rule identifies its reviewed handler, required plugin GUIDs, exact versions and SHA-256 digests, game assembly module ID, applicable roles, local preference, incident fingerprints, conflicts and revocation status. The Mod Manager worker checks the selected active package files before showing a preview. A preview cannot authorize execution. In play, the bridge checks the loaded kit and the current world, and verifies the expected method shapes before installing supported hooks. A changed build, ambiguous identity, conflicting rule, unsupported role, disabled preference or failed probe leaves that repair inactive.

The handlers protect guest inventory callbacks, building preview cancellation, inventory prefetch, AutoMine's manual key, ModConfMenu's font diagnostic, Storage Customization's delayed display refresh, the game's inventory layout and drone deliveries during container moves. These preventive hooks operate in memory. The guest guard refuses withdrawal while there are outstanding callbacks. A lost host response cannot be recreated. New handlers require a reviewed bridge build. The catalog, database, error messages and remote helpers cannot supply executable code.

Catalog revision 2 adds the Storage Customization 0.7.2 rule for the reviewed assembly. After the end-of-frame yield, a missing display, grid or required rectangle makes the pending visual refresh unsafe. The guard ends only that refresh. It leaves the small-grid scale correction independent. The inventory and outstanding transfers remain under game control. An error in the same coroutine without a confirmed missing dependency remains unresolved. Previous catalog records remain historical evidence. The running bridge must match the current catalog digest.

Catalog revision 3 adds **Drone delivery protection** for the reviewed ARCHITECT 1.6.2 and Inventory Stacking 2.0.7 pair. Moving an object can replace its linked inventory and cancel a delivery, even when the player later cancels the move. Numeric inventory IDs can be reused. A host or solo grab therefore checks the captured items against the current inventory and checks both assigned tasks and actual drones. This happens at the final ARCHITECT continuation before the first removal. The scan runs on the game thread only when the player tries a move. It has limits of 4,096 tasks, 4,096 drones and 32 secondary links. A busy target, a changed snapshot or inconclusive evidence for a known logistics target invokes the mod's own cancellation path. A failed probe cannot certify safety. The player retries manually after the delivery clears. Player Sync never creates substitute items or replays the move.

The client cannot establish server task state from cached demand groups. A guest attempting to move a recognized delivery destination gets guidance to have the host move it. Other guest moves have limited evidence, recorded locally. The host guard cannot intercept a different player's unguarded client before it sends the separate inventory requests. Both sides need a compatible bridge. F7 shows repair status, including interventions, unresolved checks and faults. The current session can pause or resume this rule independently of the cargo observer.

Catalog revision 4 adds **Empty inventory layout** for the reviewed game, Storage Customization 0.7.2 and Inventory Stacking 2.0.7. After a one-frame delay, the game's inventory display reads the position of the first grid child. A live grid can be empty by then. The guard checks the objects already selected by the game just before that read. With a live icon rectangle and zero grid children, it finishes the current layout pass. A populated grid follows the original positioning path. This check is independent of the Storage Customization refresh guard. The repair history distinguishes an empty-grid exception from an intervention that prevented the read. The handler verifies the iterator and competing patches before arming. It neither edits inventory data nor catches unrelated game exceptions.

Catalog revision 5 updates **Storage display** to rule revision 2. The mod uses the parent of the grid on both scroll paths and divides by the grid's horizontal world scale. When the delayed layout resumes, a detached grid or a verified zero or nonfinite horizontal scale ends that one layout before it writes invalid dimensions. All finite nonzero scales remain eligible for normal layout. A subsequent refresh starts from current geometry. The local counters distinguish missing components, detached grids, invalid scale and unavailable geometry checks. If a geometry check is unavailable the original missing-component check remains active. A debug line with an invalid width alone does not identify the source of a null-reference error.

The bridge observes error signals independently of upload preferences. It classifies bounded evidence, drains up to 24 signals per frame and records unknown, stale and dropped observations. The first recognized error schedules a new check. Incident-driven inventory refreshes are rate-limited to one per 12 seconds. A recurrence after an intervention is visible separately. A background writer publishes `BepInEx/PlayerSync/live-repairs.json`. The desktop validates the active binding, root, freshness, sequence, catalog, kit and decision reasons before handing records to a bounded single-writer queue. Unity work stays on the game thread. File hashing, persistence, relay traffic and report delivery use workers.

`live-repairs.db` lives under the desktop state directory. The bbolt transaction indexes rules by catalog and fingerprint, kits by build, and observations by session and kit. Local session references use a database-specific pseudonym. It retains up to 16 catalogs, 64 session checkpoints and 512 history records. Checkpoints keep current cumulative counters. First interventions, first errors and state changes are journaled immediately. Repetitive activity is summarized every five minutes and on scope exit when needed, occupying at most 64 history slots. Summaries yield to events. A skipped snapshot sequence can reflect a later read of a newer file. Explicitly discarded observations have a separate count. The desktop exposes current decisions, history, storage failures, stale receipts, unknowns and drops under **Repairs**. Stored history grants no authority over a running game.

**Host control.** The monitor listens on IPv4 loopback. A helper uses the official expiring exchange and an encrypted, sequenced relay with separate directions. PSFIX/2 requires matching catalogs, a one-use code, a shared verification phrase compared independently and separate local approvals. The pairing window lasts two minutes and a connection lasts at most ten minutes. The host must have a fresh online host world and matching profile. A request names one catalog rule and revision and expires within a minute. Each request needs its own host approval. Inspection returns only matching reviewed build triples and the selected decision. There is no remote path input, file browser, save upload, command shell, arbitrary DLL delivery or general file write operation.

**Support discovery.** Diagnostics shows a shortcut to Repairs → Remote support when the local profile configures both research recording and automatic error reporting. A worker samples the exact local settings outside the state lock and drops superseded readings. The desktop remembers per-profile hide preferences and offers a reset to the automatic setting. Opening the panel queries local readiness. Creating a code and pairing retain the same explicit actions. The desktop tracks local settings checks, read failures, retired readings, preference changes and opens in its existing counters. The decision is deterministic.

**Map streaming.** Unity briefly sets its scene-loading flag when a player crosses a sector boundary. The bridge preserves counters and local pauses while the same host or solo world remains identifiable. It retires pending approvals on entry to loading. A verified host connection may stay paired during this interval, with only disconnection available. Both endpoints discard prior disclosures and requests. To resume, the desktop must prove the same host, world, profile and kit again, and the helper must acknowledge a fresh readiness challenge. An old heartbeat cannot resume the connection. A new request needs a new approval. If the host identity changes, the connection ends. Loading transitions, interrupted operations and rejected stale requests appear in the bridge logs and desktop counters.

**In-game approval.** A pause or restore is an intent for up to 45 seconds. F7 shows what was requested. The bridge rehashes the whole kit on a worker after confirmation and checks the approval, role, generation and kit again before applying a short local grant. The desktop tracks proposed, granted and acknowledged outcomes separately. A grant without a game result is unconfirmed. A helper can wait ten more seconds for delivery of the result without extending permission to act. Changing worlds, revoking access or losing the verified host invalidates pending authority. The host can undo an applied change in F7. Approval, rejection, expiry, repeated messages, failed cleanup and missing results are counted without recording access codes or pairing material.

**Snapshot reads.** The desktop scans the selected profile on its existing worker. If a publisher replaces a regular binding or repair file during a read, the worker discards those bytes and tries the new file once within the same verified directory. Windows sharing or lock conflicts have the same limit. Redirects, directory changes, missing files and invalid content end the observation. A retry never permits a cached result. Binding checks, sequence checks and retirement still apply. Per-source counters distinguish attempts, recoveries, exhausted retries and the final reason. Relay workers sample the clock after taking the state lock so the newest Steam poll can be evaluated at the actual time of the decision.

**Review input.** The bridge remembers which request it painted. If the player opens ModConfMenu during that notice, Player Sync routes the player to the current review. A different request, a higher-priority notification or a stale notice cannot use that shortcut. The panel must render and observe released input before accepting a separate confirmation. A replacement request cannot inherit a click. Research recording counts transitions without collecting invitation or approval material.

**F7 pointer isolation.** The bridge attaches an owned transparent image last on the active ModConfMenu canvas while a Player Sync overlay is visible. The image catches uGUI clicks that could otherwise reach the underlying backdrop while Player Sync handles the same input through IMGUI. A bounded check confirms the root and blocker order. Closing the overlay, taking a screenshot, or shutting down removes the blocker. The interactive error prompt uses the same mechanism within its scaled window bounds in F7 and retains its Right Alt pointer control during gameplay. Existing status logs and research recording expose attachment, removal, reordering and unavailable menu roots. The behavior is deterministic.

**Key binding advisories.** The desktop checks the reviewed ARCHITECT and Freehand Placement pair against configured keyboard and controller assignments. Missing settings can yield a labeled default. F7 checks actual bindings for both devices. The overlap is between Structured Deployment activation and Freehand's grid control. The F6 object-snapping switch is distinct. A separate compatibility warning remains even when the two inputs differ because Freehand can override the grid result ARCHITECT uses. The warning preserves the player's choice of mods. Managed revisions preserve a validated adjacent `ARCHITECT_keybinds.json` for the reviewed DLL as a private setting. The ZIP review identifies excluded bindings. Neither the shared package cache nor a host invitation supplies those personal choices. The existing binding counters and unresolved entries expose incomplete observations.

All repair selection, collision handling and retry scheduling are deterministic. The assistant can discuss the evidence but has no role in determining a grant or selecting executable code.

## Reporting and recordings

### HUD Metrics power readout

When HUD Metrics 1.1.0 is present, the bridge attaches a Harmony postfix to the Power row only. It verifies the existing whole-kilowatt equation before displaying consumption followed by generation. It preserves zero and deficit readings without dividing. Unsupported builds and unfamiliar formats keep their original text. The collision guards panel counts formatted and unchanged rows. The bridge removes its own hook on shutdown. The vendor DLL, save and multiplayer calculations remain unchanged.

### Runtime mod state and error timing

The game bridge samples BepInEx on the Unity thread once per second during play. It tracks loaded plugins, Unity component activity and a recognized boolean enable setting separately. A missing setting is unknown. An active component can still have a feature disabled, and disabling a component does not prove that a Harmony patch stopped running. Changes between samples can go unseen.

The bridge publishes bounded snapshots locally. The desktop reads them with the current game binding on its background poll and discards stale data from earlier sessions. Diagnostics shows the latest observations. Neither the mod manager's enabled list nor the temporary profile manifest is changed by monitoring.

When an error arrives, the listener takes the most recent immutable sample. It can include up to eight preceding transitions from the last minute. Their ages are relative to the sample. A change close to an error is a troubleshooting lead, not proof of what caused it. Later toggles must not rewrite queued evidence. Error reports include this context only when the desktop advertises runtime support and the player permits mod diagnostics. The desktop accepts recognized labels and bounded states and counts. Private config values, arbitrary plugin identifiers, file paths and raw exception text are excluded from this snapshot.

The runtime status path is deterministic. The existing diagnostic counters and event log record polling, changes, stale or invalid snapshots and evidence omissions. Triage should check sample age and missing coverage before treating an absence of changes as evidence.

The bridge counts repeat errors and groups exact duplicates within the same consent and capture state. Its pending queue holds 128 distinct entries. Overflow and unresolved deliveries remain visible in local diagnostics. The monitor checks the active session before accepting in-game reports.

The bridge registers its BepInEx listener early in `OnEnable`. Player Sync, Unity and third-party Error and Fatal entries use the same queue. The callback records counters and queues bounded previews. Workers redact and send them. Enabling both local reporting switches permits automatic reports with the popup hidden. With the popup enabled, Cancel and local logging remain available. A change of consent invalidates queued automatic sends. An unconfirmed error becomes a local draft. Automatic reports for unknown mod sources use a fixed description and the label `Other`.

The monitor advertises `modDiagnosticsVersion` on the existing game session route. The bridge sends the original report shape to older desktops. A compatible desktop validates the session and reads the active profile’s reporting flags again before accepting a diagnostic attachment. The attachment contains counts for Debug, Info, Message, Warning, Error and Fatal, plus counts of recognizable inventory failures. It uses a fixed source list, a limit of 8 KiB and no raw log text. Matching repeats reuse their original snapshot. The desktop forwards the validated data through the existing bug report log field. Service receipts, blocked reports and unconfirmed sends are counted separately. The diagnostic rules are deterministic.

### Gameplay context

The normal error route negotiates `gameplayContextVersion` 1 alongside diagnostics sharing. The log listener freezes a small activity sample before the alert waits in the queue. A worker then checks complete stack frames and known fault messages from specific sources. A match identifies the code being executed. Nearby operations are separate evidence. A drone delivery, an auto-crafter check and a player opening a container can overlap without any one of them causing the fault. The bridge never replays a placement, transfer or craft from this evidence.

Research Mode supplies operation entries within the recording limits. Entry means a call was attempted. A later patch may suppress it or the call may fail. The movement sample measures local displacement at most five times per second while recording. It discards the previous position on a scope change. A ground check does not establish a hit, a fall or a particular location. Scene loading can be sampled independently. A change to consent, loaded kit, role, world or player retires the previous sample. Stale and contended reads return unavailable evidence. Missing hooks, throttling, contested reads, exact matches, temporal matches and omitted samples are counted locally.

An ordinary consented report may include one `gameplayContext` object with eight required integers. It cannot accompany standalone incident or startup reports. The desktop limits the object to 512 bytes and includes it within the existing 8 KiB log budget. The automatic summary uses a fixed description for gameplay evidence. Neither the context nor that summary includes coordinates, map names, identifiers, item contents, timestamps, object references or raw error text. The reviewer can still see the local preview. A retry uses the same bytes and stops if the capability disappears.

| Field | Meaning |
| --- | --- |
| `version` | 1 |
| `frames` | Families identified by qualified stack frames |
| `signals` | Families identified by known fault messages |
| `exception` | 0 unknown, 1 null reference, 2 invalid operation, 3 missing reference, 4 index, 5 argument, 6 other exception |
| `coverage` | Families with an available live observation source |
| `recent` | Covered activity in the preceding three seconds |
| `immediate` | Subset of recent activity within half a second |
| `loading` | 0 unavailable, 1 settled, 2 loading, 3 recently transitioned |

The family masks use the following values. Several bits may be set together.

| Bit | Family | Bit | Family |
| ---: | --- | ---: | --- |
| 1 | Construction and preview | 128 | Drone operations |
| 2 | Inventory links and displays | 256 | Automatic crafting |
| 4 | Inventory changes and transfers | 512 | Nearby container lookup |
| 8 | Add or remove reply | 1024 | Movement |
| 16 | New item reply | 2048 | Ground checks |
| 32 | Inventory retrieval reply | 4096 | Sector and scene loading |
| 64 | Logistics | 8192 | Object lifecycle and physics |

The three reply families use separate game queues. The guest watchdog guard applies only to the add or remove queue. In a bounded offline review, `DeliveryTests.dll --gameplay-context-aggregate <local-log>` prints numeric counts by evidence family and exception category. The command sends nothing and cannot reconstruct activity that was never recorded.

### Delivery and recording

**Silent drone cargo loss.** With diagnostic consent, the bridge observes a bounded set of task and item references in the current host or solo world. A candidate follows assignment, loading and transit, then finishes without unloading. Confirmation requires the same registered, save-eligible item in the drone's first slot, a matching nested destruction during `Drone.EndAssignement`, and absence from the registry and cargo inventory afterwards. Ordinary unloading, a canceled move, a duplicate completion and incomplete traces cannot create a loss report. Loading, authority changes and consent changes invalidate in-progress evidence. The optional research recorder is independent of these checks.

The bridge records a confirmed `drone-cargo-destroyed` observation separately from guard interventions. The existing background delivery worker negotiates `droneCargoVersion` 1. A standalone incident carries fixed wording, a bounded positive `droneCargoDestroyed` count and an empty source list. It carries no player, task, item or inventory identifiers, coordinates or log text. The desktop verifies the live profile, session and consent before forwarding. It rejects unrelated evidence or mismatched labels. Old monitors cannot accept this incident. The bridge counts skipped, incomplete and ambiguous observations, delivery attempts and unconfirmed sends. The monitor records validation, attempts and receipts. The evidence establishes an in-game deletion before unloading. Verifying permanence requires comparing saved inventories.

The desktop session watcher takes a baseline while the game is closed. It checks up to 4 MiB of fresh startup output for up to 75 seconds after launch, ending at the listener-ready marker. A missing marker needs an explicit bridge load error and completed chainloader startup. Ambiguous files, missing baselines, discarded captures and failed deliveries have separate counters. This route only sends counts. It cannot recover a crash that starts and exits between process observations.

Automatic startup and in-game reports have one retry owner each, the desktop and bridge respectively. They reuse a frozen payload and operation ID for up to three total attempts within 90 seconds. Temporary network failures or explicit server backpressure use delays of one and five seconds, extended by a valid longer Retry-After if the remaining time permits. A changed session, server, profile or consent invalidates retries. Permanent errors and malformed acknowledgements stop delivery. Manual reports retain their single attempt. The existing diagnostics record retries, recovery, cancelled work and final unconfirmed delivery.

The report service retains up to 1,024 evidence rows and 8,192 submissions with a 96 MiB state limit and a default 14-day lifetime. Idempotent replays can return the original receipt even at capacity. A full queue returns HTTP 503 with Retry-After. The public `/api/status` report_queue fields show aggregate counts, limits, full rejections and duplicate retries. Report contents remain in private triage.

Staging applies local reporting flags to a private guest copy. With both switches on it also preserves reviewed BepInEx logging options and per-mod debug flags where the installed build matches. These fields stay out of the signed manifest and transfer cache. Launch rechecks opt-outs and subsequent submissions check the running profile. Host settings comparisons ignore private diagnostics.

Desktop multiplayer diagnostics flow from the Steam handoff, host preparation, mod staging, and admission counters through an opt-in event allowlist to a bounded in-memory queue. Only the game bridge's admission evidence marks a guest as admitted. The background worker posts to the official report service and counts acknowledgements after receiving a receipt. It retries once using the same operation ID. Local counters distinguish captures, repeated stages, queue loss, unresolved timelines, rate limits, retries, and acknowledgements. Disabling sharing or changing installation, active profile, or server discards captured work and cancels in-flight requests. The route uses fixed rules and has no probabilistic choices.

Admission closes the original invitation timeline. A later guest gameplay verification failure opens a separate failed workflow report under the same workflow sharing preference. The report records the stage at which a change was detected, without setting names or values. It does not change the game’s admission status.

For an offline test across the bridge and desktop, build `plugin/delivery-tests` in Release mode and set `PLAYER_SYNC_TEST_DELIVERY_DLL` to the absolute path of `DeliveryTests.dll` for `go test ./internal/desktop -run '^TestModDiagnosticsBridgeRoundTrip$'`. This test uses temporary profiles, a pipe for the desktop exchange and the local service handler. It uses the test serializer in place of Unity and sends nothing to production.

Research Mode uses a bounded queue and a background writer. Parts share a sequence so the replay tool can detect gaps. Run `python3 -B tests/research_replay.py /path/to/first.jsonl` with the other parts in the same directory. Local recording and report submission have separate controls.

### Saved mod profiles

The [profile record](saved-profiles.md) combines manager inventory, saved preferences and a separate local bridge snapshot. Unity observations → background publisher → session-bound profile collector → typed filter → per-profile reconciliation → conditional HTTPS write → encrypted storage. Owner and maintainer reads go through separate access checks. The design leaves diagnostic report allowlists unchanged.

The bridge samples every two seconds and writes changed observations or a 15-second heartbeat. Its counters distinguish omitted rows, busy workers, abandoned samples and capture or write failures. The desktop checks the active profile and game binding before using a sample. The worker handles collection and transport independently of the window. The publisher and collector count incomplete observations. Missing evidence stays unknown. Explicit annotations retain their provenance.

Launcher and shell share a temporary handoff secret only with the monitor they start. The shell authenticates the monitor before provisioning a protected owner key. The service receives a separate derived credential. Its aggregate counters cover requests, conflicts, failures and support reads. Revision checks prevent blind overwrite. Selection, validation and state reconciliation are deterministic.

### Runtime display repairs

For executable repairs across mods, see [the repair module contract](live-modules.md). Production builds read the public verification key from `deploy/release-module-key.json`. Both components use that key. A different repair identity requires an explicitly numbered private build. The signed desktop updater has its own verification key. An unexpected production key stops packaging and reports the failed build step.

The runtime path is local manifest and DLL import → desktop signature and target check → content-addressed staging outside the plugin search directory → session-bound command → in-game consent and grant → independently verified module → apply and verify → per-ID active receipt. The channel carries metadata and approvals. It never distributes DLL bytes. Remote support cannot activate modules.

The worker handles file verification. The bridge owns the per-revision lifecycle and runs target changes on the game thread. The desktop counts staging checks and superseded evidence. The bridge records preparations, applications, rejections, withdrawals, revocations and unverified cleanup. Active revisions are reconciled against the current game scope. The decision path is deterministic.

Signed JSON → desktop import or 15-second inbox scan → verified revision registry → local review → repair channel → ModConfMenu preview and approval → scoped grant → HUD formatter → active revision receipt.

The desktop verifies a domain-separated signature and persists the signed envelope to authenticate revision and revocation floors after restart. The bridge checks the approved payload digest, active game scope, loaded target and expiry. The only instruction set currently supported extracts integer fields from the Power equation, checks their arithmetic and renders a bounded template. No transferred assembly executes. For example, 45962 kW generated minus 42190 kW consumed gives 3772 kW spare. The baseline shows 42190 kW / 45962 kW.

The background scanner handles file reads. The game uses a compiled display rule and can discard it on undo, expiry, revocation or loss of authorization. Desktop counters record unreadable and rejected offers. The repair channel records grants, scope drops and acknowledgements. The bridge logs application, withdrawal and revocation counts with withdrawal reasons. These decisions are deterministic.
