"use strict";

const fs = require("node:fs/promises");
const path = require("node:path");
const { createHash, randomUUID } = require("node:crypto");

const HEARTBEAT_MS = 20_000;
const MAX_GAMES = 32;
const MAX_PROFILES = 256;
const MAX_INVENTORY_PACKAGES = 4096;
const SNAPSHOT_LIMIT = 512 << 10;
const INVENTORY_FILE = "vortex-profile-inventory.json";
const INVENTORY_ID = /^[a-zA-Z0-9_.-]{1,128}$/;
const PROFILE_ID = /^[a-zA-Z0-9_-]{1,128}$/;
const UNSAFE_TEXT = /[\p{Cc}\p{Cs}]/u;
const HOST_REQUEST = "vortex-host-request.json";
const HOST_CLAIM = "vortex-host-claim.json";
const HOST_RESULT = "vortex-host-result.json";
const NONCE = /^[a-f0-9]{32}$/;
const HOST_REQUEST_MS = 15_000;
const HOST_WAIT_MS = 80_000;
const BOOTSTRAP_REQUEST = "vortex-bootstrap-request.json";
const BOOTSTRAP_CLAIM = "vortex-bootstrap-claim.json";
const BOOTSTRAP_RESULT = "vortex-bootstrap-result.json";
const BOOTSTRAP_SUPPORT = "vortex-bootstrap-support.json";
const BOOTSTRAP_KIND = "playersync-prerequisites";
const BOOTSTRAP_PREFIX = BOOTSTRAP_KIND + "/";
const BOOTSTRAP_GAME = "planetcrafter";
const BOOTSTRAP_LIMIT = 64 << 20;
const BOOTSTRAP_LOADER_ID = /^[a-zA-Z0-9_-][a-zA-Z0-9_. -]{0,127}$/;
const VIEWER_REQUEST = "vortex-viewer-request.json";
const VIEWER_CLAIM = "vortex-viewer-claim.json";
const VIEWER_RESULT = "vortex-viewer-result.json";
const VIEWER_SUPPORT = "vortex-viewer-support.json";
const VIEWER_KIND = "playersync-suggested-viewer";
const VIEWER_ARCHIVE_SHA256 = "b03b9037f7f931eae03416a76bd88696142e8792f20ccbe668731fbc32f5ba18";
const VIEWER_DLL = "BepInEx/plugins/InterplanetaryInventoryViewer.dll";
const UPGRADE_REQUEST = "vortex-upgrade-request.json";
const UPGRADE_CLAIM = "vortex-upgrade-claim.json";
const UPGRADE_RESULT = "vortex-upgrade-result.json";
const UPGRADE_RECEIPT = /^vortex-upgrade-receipt-[a-f0-9]{32}\.json$/;
const UPGRADE_SUPPORT = "vortex-upgrade-support.json";
const UPGRADE_JOURNAL = "vortex-upgrade-journal.json";
const UPGRADE_TEMPLATE = "vortex-template.json";
const UPGRADE_SOURCE = /^PlayerSync-Prerequisites-[a-f0-9]{32}$/;
const UPGRADE_MEMBER_COUNT = 33;
const UPGRADE_OLD_MANIFEST = "44fb884b2ec0b4b5ce3860500a269e6f409dbd50c92ea2ffe505ceb55a17af60";
const UPGRADE_115_MANIFEST = "1757a41ef1ebb81b88a5a42de2a84506fd65e74b43b09164175697af86581243";
const UPGRADE_LAB_MANIFEST = "ba1c8e41aed4d905350ac372d10c6287680e652a53e282ed9538bdaf925a53cd";
const UPGRADE_RC5_MANIFEST = "f5a579afb4e31edc4efc12a297513afa75f678ee9a29a540b801a549bd848bbf";
const UPGRADE_RC7_MANIFEST = "1cb944c7a0840ef018544fae2f6452716a67ef88b421664da9f7fc90f2db9b29";
const UPGRADE_RC11_MANIFEST = "854443360b4d3ed0e93a9a9515b48434864539a39a9b866d71922d4670a0e2dc";
const UPGRADE_NATIVE_MANIFEST = "f3cfaaa3ad8e56ea6f88cff4a4c1c989a302af5558f473e367b11e5f36dfccb0";
const UPGRADE_120_MANIFEST = "2f01f8e7a7718ed8ca5334bce21f60687fddda28f3559e480a1cad84de9b2ed0";
const UPGRADE_121_MANIFEST = "021da66b8d08ec5a1c7cbd1ffbbbe58752c4411ca037150eeb060890b277be47";
const UPGRADE_NEW_MANIFEST = "cfffdee3178fc5e53239f87e3a3f0d0a32d2e7ca4692017d07c245ac21f647ca";
const UPGRADE_ARCHIVE_SHA256 = "dd024a59858ebb5250aa195fad2846105d42a757a7112b0521304c2a4fc116cd";
const UPGRADE_ARCHIVE_SIZE = 15791809;
const UPGRADE_LEGACY_ARCHIVE_SHA256 = "36f7c778eb54f7e0d48539a71af421acdf9d8a89d7d76992e862bbb0d4efc0b3";
const UPGRADE_LEGACY_ARCHIVE_SIZE = 15791937;
const UPGRADE_SCHEMA = 2;
const UPGRADE_JOURNAL_SCHEMA = 3;
const upgradeClaimsInProcess = new Set();

function profilesOf(state) {
  return state.persistent?.profiles ?? {};
}

function selectedProfile(state) {
  const { activeProfileId, nextProfileId } = state.settings?.profiles ?? {};
  return nextProfileId && nextProfileId !== activeProfileId ? "" : activeProfileId ?? "";
}

function deploymentBusy(state, gameId) {
  const base = state.session?.base;
  return (Array.isArray(base?.activity?.mods) && base.activity.mods.includes("deployment"))
    || Object.values(base?.purges ?? {}).some(purge => purge?.gameId === gameId);
}

function runningTools(state) {
  return Object.keys(state.session?.base?.toolsRunning ?? {}).length > 0;
}

function deploymentSettled(state, gameId) {
  const deployment = state.persistent?.deployment;
  return deployment?.needToDeploy?.[gameId] === false
    && deployment.purged?.[gameId] !== true
    && !deploymentBusy(state, gameId);
}

function localPath(value) {
  return typeof value === "string" && Buffer.byteLength(value) <= 4096 && path.isAbsolute(value)
    && !/^[\\/]{2}/.test(value) && !UNSAFE_TEXT.test(value);
}

async function ordinaryFile(filename) {
  try {
    return (await fs.lstat(filename)).isFile();
  } catch (err) {
    if (err.code === "ENOENT" || err.code === "ENOTDIR") return false;
    throw err;
  }
}

async function gatherGames(state, deployment, isFile = ordinaryFile, installPathForGame = () => undefined) {
  const grouped = new Map();
  const active = selectedProfile(state);
  const discovery = state.settings?.gameMode?.discovered ?? {};
  let omitted = 0;
  for (const [id, profile] of Object.entries(profilesOf(state))) {
    if (!profile || profile.pendingRemove || !localPath(discovery[profile.gameId]?.path)) continue;
    if (!grouped.has(profile.gameId)) grouped.set(profile.gameId, []);
    grouped.get(profile.gameId).push({ id, name: profile.name });
  }

  const games = [];
  const seenPaths = new Set();
  for (const [gameId, entries] of grouped) {
    const gamePath = path.normalize(discovery[gameId].path);
    if (!await isFile(path.join(gamePath, "Planet Crafter.exe"))) continue;
    const pathKey = gamePath.toLowerCase();
    if (seenPaths.has(pathKey) || games.length >= MAX_GAMES) {
      omitted += entries.length;
      continue;
    }
    seenPaths.add(pathKey);
    const profiles = [];
    // Prefer the active profile if an installation exceeds the list limit.
    entries.sort((a, b) => Number(b.id === active) - Number(a.id === active) || a.id.localeCompare(b.id));
    const seenIds = new Set();
    for (const { id, name } of entries) {
      const idKey = id.toLowerCase();
      if (profiles.length >= MAX_PROFILES || seenIds.has(idKey) || !PROFILE_ID.test(id)
        || typeof name !== "string" || !name.trim() || [...name].length > 240 || UNSAFE_TEXT.test(name)) {
        omitted++;
        continue;
      }
      seenIds.add(idKey);
      profiles.push({ id, name });
    }
    const active_id = profiles.some(profile => profile.id === active) ? active : "";
    const deployed_id = active_id && deployment?.id === active_id && deployment.gameId === gameId
      && deployment.confirmed && deploymentSettled(state, gameId) ? active_id : "";
    const game = { path: gamePath, profiles, active_id, deployed_id };
    if (deployed_id && PROFILE_ID.test(gameId)) {
      try {
        const staging = installPathForGame(state, gameId);
        const instance = state.app?.instanceId;
        if (localPath(staging) && typeof instance === "string" && PROFILE_ID.test(instance)) {
          game.game_id = gameId;
          game.instance = instance;
          game.staging_path = path.normalize(staging);
        }
      } catch {
        // Profile names remain usable if this Vortex version cannot resolve staging.
      }
    }
    games.push(game);
  }
  return { games, omitted };
}

async function writeSnapshot(appData, snapshot, current, filename = "vortex-profiles.json") {
  const data = JSON.stringify(snapshot);
  if (Buffer.byteLength(data) > SNAPSHOT_LIMIT) throw new Error("profile snapshot exceeds its size limit");
  const directory = path.join(appData, "PlanetCrafterPlayerSync");
  try {
    await fs.mkdir(directory, { mode: 0o700 });
  } catch (err) {
    if (err.code !== "EEXIST") throw err;
  }
  if (!(await fs.lstat(directory)).isDirectory()) throw new Error("profile snapshot directory is redirected");
  const receipt = UPGRADE_RECEIPT.test(filename);
  if (receipt) await ordinaryUpgradeDirectory(directory);
  const temporary = path.join(directory, `vortex-profiles-${randomUUID()}.tmp`);
  const target = path.join(directory, filename);
  const file = await fs.open(temporary, "wx", 0o600);
  try {
    try {
      await file.writeFile(data, "utf8");
      if (filename === UPGRADE_RESULT || receipt) await file.sync();
    } finally {
      await file.close();
    }
    if (receipt) await ordinaryUpgradeDirectory(directory);
    if (!current()) return false;
    if (receipt) {
      // A settled receipt is immutable. Link the fully written file without
      // replacing another entry at its destination.
      await fs.link(temporary, target);
    } else {
      await fs.rename(temporary, target);
    }
    return true;
  } finally {
    await fs.unlink(temporary).catch(err => { if (err.code !== "ENOENT") throw err; });
  }
}

function inventoryText(value, limit) {
  return typeof value === "string" && value.trim() && Buffer.byteLength(value) <= limit
    && !UNSAFE_TEXT.test(value) ? value : "";
}

function inventoryMap(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function sourceIdentifier(value) {
  if (Number.isSafeInteger(value) && value > 0) return String(value);
  return typeof value === "string" && INVENTORY_ID.test(value) ? value : "";
}

function inventoryPackage(id, mod) {
  const folder = inventoryText(mod.installationPath, 255);
  if (!inventoryText(id, 240) || !folder || /[\\/:*?"<>|]/.test(folder) || folder.trim() !== folder
    || /[.]$/.test(folder) || /^(?:con|prn|aux|nul|conin\$|conout\$|com[1-9¹²³]|lpt[1-9¹²³])(?:[ ]*\.|$)/i.test(folder))
    return undefined;
  const attributes = mod.attributes ?? {};
  return {
    id, installation_path: folder, version: inventoryText(attributes.version, 128),
    source: sourceIdentifier(attributes.source), mod_id: sourceIdentifier(attributes.modId),
    file_id: sourceIdentifier(attributes.fileId), source_game_id: sourceIdentifier(attributes.downloadGame),
    archive_id: sourceIdentifier(mod.archiveId),
  };
}

// This sidecar is staged inventory evidence. It neither activates nor deploys a profile.
function gatherProfileInventory(state, result, stagingFor, updatedMS = Date.now()) {
  const instance = state.app?.instanceId;
  const snapshot = {
    schema: 1, updated_ms: updatedMS, instance: typeof instance === "string" && PROFILE_ID.test(instance) ? instance : "",
    omitted_profiles: result.omitted, omitted_packages: 0, omitted_selections: 0, missing_metadata: 0, games: [],
  };
  // Leave room for the envelope and omission counters. Measure each row once.
  let remaining = SNAPSHOT_LIMIT - 1024;
  const reserveBytes = size => {
    if (size > remaining) return false;
    remaining -= size;
    return true;
  };
  const reserve = (row, extra = 0) => reserveBytes(Buffer.byteLength(JSON.stringify(row)) + 1 + extra);
  const profiles = profilesOf(state);
  for (const game of result.games) {
    const gameID = profiles[game.profiles[0]?.id]?.gameId;
    let staging;
    try {
      if (typeof gameID === "string" && PROFILE_ID.test(gameID)) staging = stagingFor(state, gameID);
    } catch {
      // An unresolved staging path leaves profile name discovery available.
    }
    const inventory = {
      game_id: gameID, path: game.path, staging_path: localPath(staging) ? path.normalize(staging) : "",
      packages: [], profiles: [],
    };
    const sourceMods = state.persistent?.mods?.[gameID];
    if (!snapshot.instance || !inventory.staging_path || !inventoryMap(sourceMods) || !reserve(inventory)) {
      snapshot.omitted_profiles += game.profiles.length;
      continue;
    }
    const visibleIDs = new Map();
    const installedIDs = new Set();
    // Do not choose arbitrarily between packages backed by the same staging folder.
    const candidates = Object.keys(sourceMods).sort().map(id => {
      const mod = sourceMods[id];
      if (mod?.state !== "installed") return undefined;
      installedIDs.add(id.toLowerCase());
      return inventoryPackage(id, mod) ?? null;
    });
    const folderCounts = new Map();
    const idCounts = new Map();
    for (const mod of candidates) {
      if (!mod) continue;
      const folder = mod.installation_path.toLowerCase();
      const id = mod.id.toLowerCase();
      folderCounts.set(folder, (folderCounts.get(folder) ?? 0) + 1);
      idCounts.set(id, (idCounts.get(id) ?? 0) + 1);
    }
    for (const mod of candidates) {
      if (mod === undefined) continue;
      if (!mod || inventory.packages.length >= MAX_INVENTORY_PACKAGES ||
        folderCounts.get(mod.installation_path.toLowerCase()) !== 1 ||
        idCounts.get(mod.id.toLowerCase()) !== 1 || !reserve(mod)) {
        snapshot.omitted_packages++;
        continue;
      }
      visibleIDs.set(mod.id, Buffer.byteLength(JSON.stringify(mod.id)));
      inventory.packages.push(mod);
      if (!mod.version || !mod.source || !mod.mod_id || !mod.file_id) snapshot.missing_metadata++;
    }
    for (const { id, name } of game.profiles) {
      const row = { id, name, omitted: 0, mods: [] };
      if (!reserve(row, 15)) {
        snapshot.omitted_profiles++;
        continue;
      }
      const selected = profiles[id].modState;
      if (!inventoryMap(selected)) {
        snapshot.omitted_profiles++;
        continue;
      }
      for (const [index, mod] of inventory.packages.entries()) {
        const selection = Object.hasOwn(selected, mod.id) ? selected[mod.id] : undefined;
        if (Object.hasOwn(selected, mod.id) && typeof selection?.enabled !== "boolean") {
          row.omitted++;
          continue;
        }
        const choice = { id: mod.id, enabled: selection?.enabled === true };
        // One comma, the encoded ID, and the longest spelling of the flag.
        if (!reserveBytes(24 + visibleIDs.get(mod.id))) {
          row.omitted += inventory.packages.length - index;
          break;
        }
        row.mods.push(choice);
      }
      const missing = new Map();
      for (const [packageID, selection] of Object.entries(selected)) {
        if (visibleIDs.has(packageID) || selection?.enabled !== true) continue;
        const key = packageID.toLowerCase();
        if (!inventoryText(packageID, 240) || installedIDs.has(key)) {
          row.omitted++;
          continue;
        }
        if (!missing.has(key)) missing.set(key, []);
        missing.get(key).push(packageID);
      }
      for (const ids of missing.values()) {
        const choice = { id: ids[0], enabled: true };
        if (ids.length === 1 && row.mods.length < MAX_INVENTORY_PACKAGES && reserve(choice))
          row.mods.push(choice);
        else row.omitted += ids.length;
      }
      snapshot.omitted_selections += row.omitted;
      inventory.profiles.push(row);
    }
    snapshot.games.push(inventory);
  }
  return snapshot;
}

// Bind enabled packages to live DLLs by file identity, never by display name.
// A removable package may contain one DLL plus documentation only.
async function duplicatePlan(state, scope, repair) {
  const [id, pin] = repair.split(":");
  const filename = id + ".dll";
  const mods = state.persistent.mods?.[scope.game_id] ?? {};
  const plugins = path.join(scope.gamePath, "BepInEx", "plugins");
  let budget = 24000;
  async function walk(dir, depth = 0) {
    if (depth > 24 || !(await fs.lstat(dir)).isDirectory()) throw Error("unexpected folder");
    const files = [];
    for (const entry of await fs.readdir(dir, { withFileTypes: true })) {
      if (--budget < 0 || entry.isSymbolicLink()) throw Error("incomplete package");
      const file = path.join(dir, entry.name);
      if (entry.isDirectory()) files.push(...await walk(file, depth + 1));
      else if (entry.isFile()) files.push(file);
      else throw Error("unsupported member");
    }
    return files;
  }
  const matches = file => path.basename(file).toLowerCase() === filename;
  async function identity(file) {
    const stat = await checkedFileStat(file, true);
    if (!stat.isFile() || !stat.ino || stat.size <= 0n || stat.size > 67108864n) throw Error("invalid DLL");
    return stat.dev + ":" + stat.ino;
  }
  const live = new Map();
  if (!(await fs.lstat(path.dirname(plugins))).isDirectory() ||
      !(await fs.lstat(scope.staging)).isDirectory()) throw Error("redirected root");
  for (const file of (await walk(plugins)).filter(matches)) {
    const key = await identity(file);
    if (live.has(key)) throw Error("ambiguous hardlink");
    live.set(key, file);
  }
  if (live.size < 2 || live.size > 16) throw Error("unexpected duplicate count");
  const candidates = [];
  for (const [modId, value] of Object.entries(scope.modState ?? {})) {
    if (!value?.enabled) continue;
    const folder = mods[modId]?.installationPath;
    if (!folder || /[\\/:]|[. ]$/.test(folder) || folder === ".") throw Error("unknown mod folder");
    const files = await walk(path.join(scope.staging, folder));
    const hits = files.filter(matches);
    if (!hits.length) continue;
    if (hits.length !== 1) throw Error("duplicate within one package");
    const key = await identity(hits[0]);
    const file = live.get(key);
    if (!file) throw Error("unbound package");
    live.delete(key);
    const digest = createHash("sha256").update(await fs.readFile(file)).digest("hex");
    if (await identity(file) !== key) throw Error("changed deployment");
    const bundled = files.some(f => f !== hits[0] &&
      !/^(?:readme(?:\.md|\.txt)?|changelog\.md|license(?:\.md|\.txt)?|icon\.png|manifest\.json|__folder_managed_by_vortex)$/i.test(path.basename(f)));
    candidates.push({ modId, bundled, digest, key });
  }
  if (live.size) throw Error("unowned duplicate");
  const eligible = candidates.filter(c => c.digest === pin);
  eligible.sort((a,b) => Number(b.bundled) - Number(a.bundled) || a.modId.localeCompare(b.modId));
  const keep = eligible[0];
  const remove = candidates.filter(c => c !== keep);
  if (!keep || remove.some(c => c.bundled)) throw Error("no safe standalone resolution");
  const verify = async () => {
    budget = 24000;
    const deployed = (await walk(plugins)).filter(matches);
    if (deployed.length !== 1 || await identity(deployed[0]) !== keep.key ||
        createHash("sha256").update(await fs.readFile(deployed[0])).digest("hex") !== pin)
      throw Error("repair did not retain the pinned DLL");
  };
  return { keep: keep.modId, disable: remove.map(c => c.modId), verify };
}

async function repairDuplicates(api, actions, scope, request, getScope, deploy) {
  const profile = request.profile_id;
  const enabled = () => profilesOf(api.getState())[profile]?.modState ?? {};
  const plan = await duplicatePlan(api.getState(), scope, request.repair);
  const current = () => getScope(api.getState());
  const safe = () => {
    const s = current();
    return s && ["profile_id","game_id","instance","gamePath","staging"].every(k => s[k] === scope[k])
      && !runningTools(api.getState()) && !deploymentBusy(api.getState(), scope.game_id);
  };
  if (!actions || !safe() || current() !== scope || request.expires_ms <= Date.now()) throw Error("stale repair");
  const before = Object.keys(enabled()).filter(k => enabled()[k]?.enabled).sort();
  const expected = before.filter(k => !plan.disable.includes(k));
  const matches = list => JSON.stringify(Object.keys(enabled()).filter(k => enabled()[k]?.enabled).sort()) === JSON.stringify(list);
  const toggle = on => actions.setModsEnabled(api, profile, plan.disable, on, { allowAutoDeploy: false });
  try {
    await toggle(false);
    if (!safe() || !enabled()[plan.keep]?.enabled || !matches(expected)) throw Error("unexpected mod state");
    const token = current().token;
    await deploy();
    await plan.verify();
    if (!safe() || current().token !== token || !matches(expected)) throw Error("deployment changed");
    return token;
  } catch (error) {
    if (safe() && plan.disable.some(id => !enabled()[id]?.enabled)) {
      await toggle(true);
      if (safe() && matches(before)) await deploy();
    }
    throw error;
  }
}

function readHostRequestShape(request, now) {
  if (request && Object.hasOwn(request,"repair")) {
    const {repair,...base} = request;
    if (typeof repair !== "string" || !/^[a-z0-9][a-z0-9 ._-]{0,95}:[0-9a-f]{64}$/.test(repair) ||
        /^(playersyncplugin|modconfmenu|modconfmenu\.addon):/.test(repair) ||
        base.game_id !== BOOTSTRAP_GAME || !readHostRequestShape(base,now)) return undefined;
    return request;
  }
  if (!request || Object.getPrototypeOf(request) !== Object.prototype ||
      Object.keys(request).length !== 7 || request.schema !== 1 ||
      typeof request.id !== "string" || !NONCE.test(request.id) ||
      typeof request.scope !== "string" || !NONCE.test(request.scope) ||
      !["profile_id", "game_id", "instance"].every(k => typeof request[k] === "string" && PROFILE_ID.test(request[k])) ||
      !Number.isSafeInteger(request.expires_ms) || request.expires_ms <= now ||
      request.expires_ms > now + HOST_REQUEST_MS) return undefined;
  return request;
}

// Windows libuv may omit the volume serial in path-based stat results.
// Use a second handle for the volume ID while retaining lstat's link checks.
async function checkedFileStat(file, bigint = false) {
  const before = await fs.lstat(file, { bigint });
  if (process.platform !== "win32" || before.dev || !before.isFile()) return before;
  const fd = await fs.open(file, "r");
  try {
    const opened = await fd.stat({ bigint });
    const after = await fs.lstat(file, { bigint });
    for (const stat of [opened, after]) {
      if (!stat.isFile() || !stat.ino || stat.ino !== before.ino || stat.size !== before.size ||
          stat.mtimeMs !== before.mtimeMs || stat.nlink !== before.nlink) throw Error("file changed during open");
    }
    return opened;
  } finally { await fd.close(); }
}

async function readHostRequest(appData, requestName = HOST_REQUEST, claimName = HOST_CLAIM,
  parse = readHostRequestShape, onRejected) {
  const directory = path.join(appData, "PlanetCrafterPlayerSync");
  const file = path.join(directory, requestName);
  let before;
  try {
    if (!(await fs.lstat(directory)).isDirectory()) throw new Error("request directory redirected");
    before = await checkedFileStat(file);
  } catch (error) {
    if (error.code === "ENOENT") return undefined;
    throw error;
  }
  if (!before.isFile() || before.nlink !== 1 || before.size <= 0 || before.size > 4096)
    throw new Error("invalid host request file");
  const fd = await fs.open(file, "r");
  let request;
  try {
    const opened = await fd.stat();
    if (opened.dev !== before.dev || opened.ino !== before.ino || opened.nlink !== 1 ||
        opened.size !== before.size || !opened.isFile()) return undefined;
    const contents = Buffer.alloc(before.size + 1);
    const { bytesRead } = await fd.read(contents);
    if (bytesRead !== before.size) return undefined;
    const payload = contents.subarray(0, bytesRead);
    try {
      request = parse(JSON.parse(payload.toString("utf8")), Date.now());
    } catch {
      // The desktop publishes via a guarded rename. A malformed payload
      // cannot be claimed.
    }
    if (!request) onRejected?.(payload);
  } finally {
    await fd.close();
  }
  if (!request) return undefined;
  async function claim() {
    try {
      const after = await checkedFileStat(file);
      if (after.dev !== before.dev || after.ino !== before.ino || after.mtimeMs !== before.mtimeMs || after.nlink !== 1)
        return false;
      const claimed = path.join(directory, claimName);
      try {
        await fs.lstat(claimed);
        return false;
      } catch (err) {
        if (err.code !== "ENOENT") throw err;
      }
      // Rename and withdrawal of the source are competing atomic operations.
      await fs.rename(file, claimed);
      return true;
    } catch (err) {
      if (err.code === "ENOENT") return false;
      throw err;
    }
  }
  return { request, claim, release: () => fs.unlink(path.join(directory, claimName)) };
}

function readBootstrapRequestShape(value, now) {
  if (!value) return undefined;
  const { sha256, size, loader_id, ...request } = value;
  const parsed = readHostRequestShape(request, now);
  if (!parsed || parsed.repair || parsed.game_id !== BOOTSTRAP_GAME || typeof sha256 !== "string" ||
      !/^[0-9a-f]{64}$/.test(sha256) || !Number.isSafeInteger(size) || size <= 0 || size > BOOTSTRAP_LIMIT) return undefined;
  if (loader_id !== undefined) {
    if (typeof loader_id !== "string" || !BOOTSTRAP_LOADER_ID.test(loader_id) || /[ .]$/.test(loader_id)) return undefined;
    return { ...parsed, sha256, size, loader_id };
  }
  return { ...parsed, sha256, size };
}

function bootstrapMember(filename) {
  const source = filename.replaceAll("\\", "/");
  if (!source.startsWith(BOOTSTRAP_PREFIX)) return undefined;
  const relative = source.slice(BOOTSTRAP_PREFIX.length);
  if (!relative || relative.split("/").some(part => !part || part === "." || part === ".." ||
      !/^[a-zA-Z0-9_. -]{1,120}$/.test(part) || /[ .]$/.test(part))) return undefined;
  if (["winhttp.dll", "doorstop_config.ini", ".doorstop_version"].includes(relative) ||
      /^BepInEx\/core\/[a-zA-Z0-9_. -]+\.(?:dll|xml)$/.test(relative) ||
      relative === "BepInEx/patchers/ModConfMenu.Patcher.dll" ||
      relative === "BepInEx/plugins/Local-PlayerSync/PlayerSyncPlugin.dll" ||
      relative.startsWith("BepInEx/plugins/ModConfMenu/")) return relative;
  return undefined;
}

function bootstrapFiles(files, gameId, reuseLoader = false) {
  if (gameId !== BOOTSTRAP_GAME || files.length > 768) return undefined;
  const result = [];
  const seen = new Set();
  for (const filename of files) {
    if (/[\\/]$/.test(filename)) continue;
    const relative = bootstrapMember(filename);
    if (!relative || seen.has(relative.toLowerCase())) return undefined;
    if (reuseLoader && !relative.startsWith("BepInEx/plugins/") && !relative.startsWith("BepInEx/patchers/")) return undefined;
    seen.add(relative.toLowerCase());
    result.push({ source: filename, destination: path.normalize(relative), type: "copy" });
  }
  const plugins = ["bepinex/patchers/modconfmenu.patcher.dll", "bepinex/plugins/modconfmenu/modconfmenu.dll",
    "bepinex/plugins/modconfmenu/modconfmenu.addon.dll", "bepinex/plugins/local-playersync/playersyncplugin.dll"];
  if (reuseLoader && !plugins.every(name => seen.has(name))) return undefined;
  if (!reuseLoader && (!seen.has("winhttp.dll") || !seen.has("doorstop_config.ini") || !seen.has("bepinex/core/bepinex.dll"))) return undefined;
  return result;
}

function matchingBootstrapProfile(state, request, profileID, installedID) {
  const expected = [request.loader_id, installedID].filter(Boolean);
  const active = Object.entries(profilesOf(state)[profileID]?.modState ?? {})
    .filter(([, mod]) => mod.enabled).map(([id]) => id);
  if (active.length !== expected.length || !active.every(id => expected.includes(id))) return false;
  return !request.loader_id || (deploymentSettled(state, request.game_id) || profileID !== request.profile_id)
    && Object.hasOwn(state.persistent?.mods?.[request.game_id] ?? {}, request.loader_id);
}

function bootstrapArchiveName(request) {
  return `PlayerSync-Prerequisites-${request.id}.zip`;
}

function isUpgradeSourceManifest(manifest) {
  return manifest === UPGRADE_OLD_MANIFEST || manifest === UPGRADE_115_MANIFEST ||
    manifest === UPGRADE_LAB_MANIFEST || manifest === UPGRADE_RC5_MANIFEST ||
    manifest === UPGRADE_RC7_MANIFEST || manifest === UPGRADE_RC11_MANIFEST ||
    manifest === UPGRADE_NATIVE_MANIFEST || manifest === UPGRADE_120_MANIFEST ||
    manifest === UPGRADE_121_MANIFEST;
}

function readUpgradeRequestShape(value, now, allowLegacy = false) {
  const legacy = allowLegacy && value?.schema === 1;
  if (!legacy && value?.schema !== UPGRADE_SCHEMA) return undefined;
  const { source, manifest, ...base } = value;
  const request = readBootstrapRequestShape({ ...base, schema: 1 }, now);
  if (!request || request.loader_id !== undefined ||
      typeof source !== "string" || !UPGRADE_SOURCE.test(source) ||
      source === path.basename(bootstrapArchiveName(request), ".zip") ||
      request.size !== (legacy ? UPGRADE_LEGACY_ARCHIVE_SIZE : UPGRADE_ARCHIVE_SIZE) ||
      request.sha256 !== (legacy ? UPGRADE_LEGACY_ARCHIVE_SHA256 : UPGRADE_ARCHIVE_SHA256) ||
      (legacy ? manifest !== UPGRADE_OLD_MANIFEST : !isUpgradeSourceManifest(manifest))) return undefined;
  return { ...request, schema: value.schema, source, manifest };
}

function upgradeModID(state, game, source) {
  const matches = Object.entries(state.persistent?.mods?.[game] ?? {}).filter(
    ([, mod]) => typeof mod?.installationPath === "string" &&
      mod.installationPath.toLowerCase() === source.toLowerCase(),
  );
  if (matches.length !== 1) return undefined;
  const [id, mod] = matches[0];
  return INVENTORY_ID.test(id) && mod.state === "installed" && mod.type === BOOTSTRAP_KIND &&
    mod.installationPath === source ? id : undefined;
}

function sameUpgradeProfileState(before, current, oldID, oldEnabled, newID, newEnabled) {
  if ((current[oldID]?.enabled === true) !== oldEnabled ||
      (newID && (current[newID]?.enabled === true) !== newEnabled)) return false;
  const oldAndNew = key => key === oldID || key === newID;
  return Object.keys(current).every(key => oldAndNew(key) || before[key] === current[key]) &&
    Object.keys(before).every(key => oldAndNew(key) || Object.hasOwn(current, key));
}

function upgradeEnabledDigest(ids) {
  return createHash("sha256").update(JSON.stringify([...ids].sort())).digest("hex");
}

async function ordinaryUpgradeDirectory(folder) {
  const stat = await fs.lstat(folder);
  const resolved = path.normalize(await fs.realpath(folder));
  const expected = path.normalize(folder);
  const samePath = process.platform === "win32" ? resolved.toLowerCase() === expected.toLowerCase() : resolved === expected;
  if (!stat.isDirectory() || !samePath) throw new Error("The Vortex prerequisite directory was redirected");
}

async function readUpgradeMember(file) {
  const before = await checkedFileStat(file, true);
  if (!before.isFile() || !before.ino || before.size <= 0n || before.size > BigInt(BOOTSTRAP_LIMIT)) {
    throw new Error("Invalid Vortex prerequisite file");
  }
  const handle = await fs.open(file, "r");
  const same = stat => stat.isFile() && stat.dev === before.dev && stat.ino === before.ino &&
    stat.size === before.size && stat.mtimeNs === before.mtimeNs && stat.nlink === before.nlink;
  try {
    if (!same(await handle.stat({ bigint: true }))) throw new Error("Vortex prerequisite file changed");
    const hash = createHash("sha256");
    let length = 0;
    for await (const chunk of handle.createReadStream({ autoClose: false, end: Number(before.size) - 1 })) {
      length += chunk.length;
      hash.update(chunk);
    }
    if (length !== Number(before.size) || !same(await checkedFileStat(file, true))) {
      throw new Error("Vortex prerequisite file changed");
    }
    return { size: length, sha256: hash.digest("hex"), dev: before.dev, ino: before.ino };
  } finally {
    await handle.close();
  }
}

async function prerequisiteManifest(folder, expected, memberCount = UPGRADE_MEMBER_COUNT) {
  const members = new Map();
  const names = new Set();
  let budget = 96;
  let size = 0;
  async function walk(relative) {
    const dir = path.join(folder, relative);
    await ordinaryUpgradeDirectory(dir);
    const entries = await fs.readdir(dir, { withFileTypes: true });
    if (!entries.length) throw new Error("Unrecognized empty Vortex prerequisite folder");
    for (const entry of entries) {
      const filename = relative ? relative + "/" + entry.name : entry.name;
      if (--budget < 0 || filename.length > 384 || !/^[a-zA-Z0-9_. -]{1,120}$/.test(entry.name) ||
          /[ .]$/.test(entry.name) || names.has(filename.toLowerCase())) throw new Error("Unrecognized Vortex prerequisite member");
      names.add(filename.toLowerCase());
      if (entry.isDirectory()) {
        await walk(filename);
      } else {
        if (!entry.isFile() || !bootstrapMember(BOOTSTRAP_PREFIX + filename) || members.size === memberCount) {
          throw new Error("Unrecognized Vortex prerequisite file");
        }
        const member = await readUpgradeMember(path.join(folder, filename));
        size += member.size;
        if (size > BOOTSTRAP_LIMIT) throw new Error("Vortex prerequisite package is too large");
        members.set(filename, member);
      }
    }
  }
  await walk("");
  const hash = createHash("sha256");
  // These ASCII package paths sort in the same byte order as the monitor.
  for (const filename of [...members.keys()].sort()) {
    const { size, sha256 } = members.get(filename);
    hash.update(filename + "\t" + size + "\t" + sha256 + "\n", "utf8");
  }
  if (members.size !== memberCount || hash.digest("hex") !== expected) {
    throw new Error("Vortex prerequisite package differs from the reviewed manifest");
  }
  return members;
}

async function verifyPrerequisiteDeployment(gamePath, members) {
  await ordinaryUpgradeDirectory(gamePath);
  const checked = new Set();
  for (const [name, staged] of members) {
    for (let dir = path.dirname(name); dir !== "."; dir = path.dirname(dir)) {
      if (checked.has(dir)) break;
      await ordinaryUpgradeDirectory(path.join(gamePath, dir));
      checked.add(dir);
    }
    const deployed = await readUpgradeMember(path.join(gamePath, name));
    if (deployed.sha256 !== staged.sha256 || deployed.size !== staged.size ||
        deployed.ino !== staged.ino || deployed.dev !== staged.dev) {
      throw new Error("Vortex did not deploy the reviewed prerequisite package");
    }
  }
  // Catch separately installed dependencies even if this package's own
  // files match. Unreadable or linked directories cannot establish uniqueness.
  let budget = 8192;
  const counts = new Map();
  for (const name of members.keys()) {
    if (name.startsWith("BepInEx/plugins/") && /\.dll$/i.test(name)) {
      counts.set(path.basename(name).toLowerCase(), 0);
    }
  }
  async function scanPlugins(dir, depth = 0) {
    if (depth > 24) throw new Error("Vortex plugin tree is too deep");
    await ordinaryUpgradeDirectory(dir);
    for (const entry of await fs.readdir(dir, { withFileTypes: true })) {
      if (--budget < 0) throw new Error("Vortex plugin tree is too large");
      const file = path.join(dir, entry.name);
      const leaf = entry.name.toLowerCase();
      if (entry.isDirectory()) await scanPlugins(file, depth + 1);
      else if (counts.has(leaf)) counts.set(leaf, counts.get(leaf) + 1);
      else if (entry.isSymbolicLink() && (await fs.stat(file)).isDirectory()) {
        throw new Error("Unverified Vortex plugin directory");
      }
    }
  }
  await scanPlugins(path.join(gamePath, "BepInEx", "plugins"));
  if ([...counts.values()].some(count => count !== 1)) {
    throw new Error("The Vortex deployment is missing a dependency or contains more than one copy");
  }
}

async function writeUpgradeJournal(directory, request, oldID, newID, before) {
  await ordinaryUpgradeDirectory(directory);
  const enabled = Object.keys(before).filter(id => before[id]?.enabled).sort();
  const record = {
    schema: UPGRADE_JOURNAL_SCHEMA, id: request.id, instance: request.instance, profile_id: request.profile_id,
    old_source: request.source, new_source: path.basename(bootstrapArchiveName(request), ".zip"),
    old_manifest: request.manifest, new_manifest: UPGRADE_NEW_MANIFEST,
    old_mod: oldID, new_mod: newID, phase: "switching",
    before_enabled_sha256: upgradeEnabledDigest(enabled),
    owner_pid: process.pid, scope: request.scope, game_id: request.game_id,
  };
  const handle = await fs.open(path.join(directory, UPGRADE_JOURNAL), "wx", 0o600);
  try {
    await handle.writeFile(JSON.stringify(record), "utf8");
    await handle.sync();
  } finally {
    await handle.close();
  }
  const saved = await readUpgradeRecord(directory, UPGRADE_JOURNAL);
  if (saved?.hash !== createHash("sha256").update(JSON.stringify(record)).digest("hex")) {
    throw new Error("Vortex upgrade journal could not be verified");
  }
  return saved;
}

async function upgradeFileExists(directory, name) {
  try {
    await fs.lstat(path.join(directory, name));
    return true;
  } catch (error) {
    if (error.code === "ENOENT") return false;
    throw error;
  }
}

async function readUpgradeRecord(directory, name, max = 4096) {
  const filename = path.join(directory, name);
  let previous;
  try {
    previous = await checkedFileStat(filename, true);
  } catch (error) {
    if (error.code === "ENOENT") return undefined;
    throw error;
  }
  await ordinaryUpgradeDirectory(directory);
  if (!previous.isFile() || !previous.ino || previous.nlink !== 1n ||
      previous.size <= 0n || previous.size > BigInt(max)) throw new Error("Invalid Vortex upgrade record");
  const same = stat => stat.isFile() && stat.dev === previous.dev && stat.ino === previous.ino &&
    stat.size === previous.size && stat.nlink === previous.nlink && stat.mtimeNs === previous.mtimeNs;
  const handle = await fs.open(filename, "r");
  try {
    if (!same(await handle.stat({ bigint: true }))) throw new Error("Vortex upgrade record changed");
    const buffer = Buffer.alloc(Number(previous.size) + 1);
    const { bytesRead } = await handle.read(buffer);
    if (bytesRead !== Number(previous.size) || !same(await checkedFileStat(filename, true))) {
      throw new Error("Vortex upgrade record changed");
    }
    const bytes = buffer.subarray(0, bytesRead);
    return { value: JSON.parse(bytes.toString("utf8")), hash: createHash("sha256").update(bytes).digest("hex"),
      dev: previous.dev, ino: previous.ino };
  } finally {
    await handle.close();
  }
}

async function releaseUpgradeRecords(directory, claim, journal, confirm = () => {}) {
  for (const [name, reviewed] of [[UPGRADE_CLAIM, claim], [UPGRADE_JOURNAL, journal]]) {
    if (!reviewed) continue;
    const current = await readUpgradeRecord(directory, name);
    if (!current || current.hash !== reviewed.hash || current.dev !== reviewed.dev || current.ino !== reviewed.ino) {
      throw new Error("The Vortex upgrade recovery record changed");
    }
    confirm();
    await fs.unlink(path.join(directory, name));
  }
}

function upgradeClaimRequest(record, now) {
  const value = record?.value;
  // An expired claim can still establish the identity of an interrupted switch.
  // Recovery only classifies a deployment that Vortex has already confirmed.
  if (!Number.isSafeInteger(value?.expires_ms) || value.expires_ms <= 0 ||
      value.expires_ms > now + HOST_REQUEST_MS) return undefined;
  return readUpgradeRequestShape(value, value.expires_ms - 1, true);
}

function upgradeJournalPlan(record, request) {
  const item = record?.value;
  if (!item || typeof item !== "object" || ![1, 2, UPGRADE_JOURNAL_SCHEMA].includes(item.schema) ||
      Object.keys(item).length !== (item.schema === 1 ? 10 : item.schema === 2 ? 13 : 15) ||
      ![item.id, item.instance, item.profile_id, item.old_source, item.old_mod, item.new_mod]
        .every(value => typeof value === "string") ||
      !NONCE.test(item.id) || !PROFILE_ID.test(item.instance) || !PROFILE_ID.test(item.profile_id) ||
      !UPGRADE_SOURCE.test(item.old_source) || item.new_source !== "PlayerSync-Prerequisites-" + item.id ||
      item.old_source === item.new_source || !INVENTORY_ID.test(item.old_mod) ||
      !INVENTORY_ID.test(item.new_mod) || item.old_mod === item.new_mod ||
      item.phase !== "switching" || typeof item.before_enabled_sha256 !== "string" ||
      !/^[a-f0-9]{64}$/.test(item.before_enabled_sha256)) return undefined;
  if (item.schema >= 2 && (item.game_id !== BOOTSTRAP_GAME || typeof item.scope !== "string" ||
      !NONCE.test(item.scope) || !Number.isSafeInteger(item.owner_pid) || item.owner_pid <= 0 ||
      item.owner_pid === process.pid)) return undefined;
  const legacy = item.schema !== UPGRADE_JOURNAL_SCHEMA;
  const old_manifest = legacy ? UPGRADE_OLD_MANIFEST : item.old_manifest;
  const new_manifest = legacy ? UPGRADE_LAB_MANIFEST : item.new_manifest;
  if (!legacy && (!isUpgradeSourceManifest(old_manifest) || new_manifest !== UPGRADE_NEW_MANIFEST)) return undefined;
  if (request && (request.schema !== (legacy ? 1 : UPGRADE_SCHEMA) || request.manifest !== old_manifest ||
      request.id !== item.id || request.profile_id !== item.profile_id ||
      request.instance !== item.instance || request.source !== item.old_source ||
      (item.schema >= 2 && request.scope !== item.scope))) return undefined;
  return { ...item, old_manifest, new_manifest };
}

function matchingUpgradeResult(record, operation, now) {
  const result = record?.value;
  const fields = operation.schema === UPGRADE_SCHEMA ? 6 : 4;
  if (!result || result.schema !== operation.schema || result.id !== operation.id ||
      (operation.schema === UPGRADE_SCHEMA &&
        (result.manifest !== operation.manifest || result.profile !== operation.profile_id)) ||
      !Number.isSafeInteger(result.updated_ms) ||
      result.updated_ms <= 0 || result.updated_ms > now + 5000 ||
      Object.keys(result).length !== fields + (result.status === "settled" ? 1 : 0) ||
      !["accepted", "failed", "refused", "review", "rolled-back", "settled"].includes(result.status) ||
      (result.status === "settled" && result.source !== "PlayerSync-Prerequisites-" + operation.id) ||
      (result.status !== "settled" && Object.hasOwn(result, "source"))) return undefined;
  return result;
}

function upgradeTemplateDigest(record, request, oldID, mods, now) {
  const template = record?.value;
  if (!template || Object.keys(template).length !== 6 || template.schema !== 1 ||
      template.scope !== request.scope || template.profile !== request.profile_id || template.instance !== request.instance ||
      !Number.isSafeInteger(template.updated_ms) || template.updated_ms <= 0 || template.updated_ms > now + 5000 ||
      !Array.isArray(template.mods) || !template.mods.length || template.mods.length > MAX_INVENTORY_PACKAGES) return undefined;
  const ids = new Set();
  for (const item of template.mods) {
    if (!item || Object.keys(item).length !== 3 || !inventoryText(item.id, 255) ||
        ids.has(item.id) || typeof item.folder !== "string" ||
        typeof item.version !== "string" || item.folder !== mods[item.id]?.installationPath ||
        item.version !== String(mods[item.id]?.attributes?.version ?? "")) return undefined;
    ids.add(item.id);
  }
  return ids.has(oldID) ? upgradeEnabledDigest(ids) : undefined;
}

async function verifyBootstrapFile(filename, request) {
  return verifyScopedArchiveFile(filename, bootstrapArchiveName(request), request.size, request.sha256);
}

async function verifyScopedArchiveFile(filename, expectedName, size, sha256) {
  if (!localPath(filename) || path.basename(filename) !== expectedName) {
    throw new Error("invalid bootstrap bundle location");
  }
  const before = await checkedFileStat(filename);
  if (!before.isFile() || before.nlink !== 1 || before.size !== size) throw new Error("invalid scoped archive");
  const fd = await fs.open(filename, "r");
  try {
    const opened = await fd.stat();
    if (!opened.isFile() || opened.nlink !== 1 || opened.dev !== before.dev || opened.ino !== before.ino ||
        opened.size !== before.size) throw new Error("bootstrap bundle changed");
    const hash = createHash("sha256");
    let count = 0;
    for await (const chunk of fd.createReadStream({ autoClose: false, end: size - 1 })) {
      count += chunk.length;
      hash.update(chunk);
    }
    const after = await checkedFileStat(filename);
    if (count !== size || hash.digest("hex") !== sha256 ||
        after.dev !== before.dev || after.ino !== before.ino || after.mtimeMs !== before.mtimeMs ||
        after.size !== before.size || after.nlink !== 1) throw new Error("bootstrap bundle failed verification");
    return filename;
  } finally {
    await fd.close();
  }
}

function readViewerRequestShape(value, now) {
  if (!value) return undefined;
  const { size, ...request } = value;
  const parsed = readHostRequestShape(request, now);
  if (!parsed || parsed.repair || parsed.game_id !== BOOTSTRAP_GAME ||
      !Number.isSafeInteger(size) || size <= 0 || size > (64 << 10)) return undefined;
  return { ...parsed, size };
}

function viewerArchiveName(request) {
  return `PlayerSync-Viewer-${request.id}.zip`;
}

function viewerFiles(files, gameId) {
  if (gameId !== BOOTSTRAP_GAME || !Array.isArray(files) || files.length > 4) return undefined;
  const allowed = new Set([VIEWER_DLL, "README.txt", "BepInEx/", "BepInEx/plugins/"]);
  const seen = new Set();
  let source;
  for (const file of files) {
    if (typeof file !== "string") return undefined;
    const normalized = file.replaceAll("\\", "/");
    if (!allowed.has(normalized) || seen.has(normalized)) return undefined;
    seen.add(normalized);
    if (normalized === VIEWER_DLL) source = file;
  }
  // The official ZIP includes a README. Vortex only needs the DLL at runtime.
  if (!source) return undefined;
  return [{ source, destination: path.normalize(VIEWER_DLL), type: "copy" }];
}

function sameViewerProfileState(before, current, newModID, enabled = false) {
  const added = newModID && Object.hasOwn(current, newModID);
  if (newModID && (Object.hasOwn(before, newModID) || (current[newModID]?.enabled === true) !== enabled)) return false;
  return Object.keys(current).length === Object.keys(before).length + (added ? 1 : 0) &&
    Object.keys(before).every(key => Object.hasOwn(current, key) && before[key] === current[key]);
}

async function verifyBootstrapArchive(appData, request) {
  const directory = path.join(appData, "PlanetCrafterPlayerSync");
  if (!(await fs.lstat(directory)).isDirectory()) throw new Error("bootstrap directory redirected");
  return verifyBootstrapFile(path.join(directory, bootstrapArchiveName(request)), request);
}

function timedVortexEvent(event, invoke, timeout = 45_000) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("Vortex did not finish " + event)), timeout);
    function done(error, value) {
      clearTimeout(timer);
      if (error) reject(error);
      else resolve(value);
    }
    try {
      if (invoke(done) === false) done(new Error("Vortex event unavailable"));
    } catch (error) {
      done(error);
    }
  });
}

async function waitForBootstrapProfile(api, profileID, gameID, gamePath, instance) {
  for (let i = 0; i < 120; i++) {
    const state = api.getState();
    const next = state.settings?.profiles?.nextProfileId;
    if ((next && next !== profileID) || state.app?.instanceId !== instance ||
        state.settings?.gameMode?.discovered?.[gameID]?.path !== gamePath || runningTools(state)) {
      throw new Error("Vortex changed profile during setup");
    }
    if (selectedProfile(state) === profileID && !deploymentBusy(state, gameID)) return;
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  throw new Error("Vortex did not activate the new profile");
}

function templateSelection(state, active) {
  const mods = state.persistent?.mods?.[active.game_id] ?? {};
  return Object.entries(active.modState ?? {}).filter(([,v]) => v?.enabled)
    .map(([id]) => ({id, folder:mods[id]?.installationPath || "", version:String(mods[id]?.attributes?.version ?? "")}))
    .sort((a,b) => a.id.localeCompare(b.id));
}

function watchProfiles(api, appData, log, {
  gather = gatherGames, write = writeSnapshot, heartbeatMS = HEARTBEAT_MS,
  writeInventory = write === writeSnapshot ? writeSnapshot : undefined,
  stagingFor, getRequest = readHostRequest, writeHostResult = writeSnapshot,
  requestMS = 500, hostWaitMS = HOST_WAIT_MS, isGameFile = ordinaryFile, bootstrapActions,
  approveInstaller = () => {}, approveViewerInstaller,
  verifyUpgradeArchive = verifyBootstrapArchive,
  verifyUpgradeStaging = prerequisiteManifest, verifyUpgradeDeployed = verifyPrerequisiteDeployment,
  upgradeEnabled = Boolean(bootstrapActions && stagingFor && write === writeSnapshot),
} = {}) {
  let deployed;
  let sequence = 0;
  let pending = false;
  let writerActive = false;
  let stopped = false;
  let scheduled;
  let previousLog;
  let inventoryCache;
  let inventoryStatus = "waiting";
  let scope;
  let requestActive = false;
  let deploymentActive = false;
  let bootstrapBusy = false;
  let pollingBootstrap = false;
  let viewerBusy = false;
  let pollingViewer = false;
  let upgradeBusy = false;
  let upgradeReview = upgradeEnabled;
  let upgradeReviewLogged = false;
  let pollingUpgrade = false;
  let lastRejectedUpgrade;
  let lastUpgradeRecoveryDeployment;
  let observedDeployment;
  let hostTimer;
  let hostResultQueue = Promise.resolve();
  const seenRequests = new Map();
  const stats = { requested: 0, saved: 0, superseded: 0, failed: 0, omitted: 0 };
  const inventoryStats = { saved: 0, failed: 0, superseded: 0, omitted_profiles: 0,
    omitted_packages: 0, omitted_selections: 0, missing_metadata: 0 };
  const hostStats = { requests: 0, dispatches: 0, settled: 0, refused: 0, failed: 0, timed_out: 0 };
  const bootstrapStats = { requests: 0, accepted: 0, reusedLoader: 0, refused: 0, settled: 0, failed: 0 };
  const viewerStats = { requests: 0, accepted: 0, refused: 0, settled: 0, failed: 0 };
  const upgradeStats = {
    requests: 0, accepted: 0, refused: 0, settled: 0, failed: 0, "rolled-back": 0, review: 0,
    invalid_requests: 0, receipts_saved: 0, receipts_reused: 0,
    recovery_checks: 0, recovered: 0, recovery_deferred: 0,
  };

  function currentScope(state) {
    if (!stagingFor) return undefined;
    const profile_id = selectedProfile(state);
    const profile = profilesOf(state)[profile_id];
    const game_id = profile?.gameId;
    const instance = state.app?.instanceId;
    const gamePath = state.settings?.gameMode?.discovered?.[game_id]?.path;
    if (!profile || profile.pendingRemove || ![profile_id, game_id, instance].every(id => typeof id === "string" && PROFILE_ID.test(id)) ||
        !localPath(gamePath)) {
      scope = undefined;
      return undefined;
    }
    let staging;
    try { staging = stagingFor(state, game_id); } catch { /* Unsupported manager state. */ }
    if (!localPath(staging)) {
      scope = undefined;
      return undefined;
    }
    const candidate = {
      profile_id, game_id, instance, gamePath: path.normalize(gamePath),
      staging: path.normalize(staging), modState: profile.modState,
    };
    if (!scope || Object.keys(candidate).some(key => scope[key] !== candidate[key]))
      scope = { ...candidate, token: randomUUID().replaceAll("-", "") };
    return scope;
  }

  async function hostResult(request, status, newScope) {
    if (stopped) return;
    hostStats[status]++;
    log(status === "settled" ? "debug" : "warn", "Player Sync Vortex Host deployment", { ...hostStats, status });
    const result = { schema: 1, id: request.id, status, updated_ms: Date.now() };
    if (newScope) result.new_scope = newScope;
    const write = hostResultQueue.then(() => writeHostResult(appData, result, () => !stopped, HOST_RESULT));
    hostResultQueue = write.catch(() => {});
    await write;
  }

  async function pollHostRequest() {
    if (requestActive || stopped) return;
    requestActive = true;
    try {
      const pendingRequest = await getRequest(appData);
      if (!pendingRequest || stopped) return;
      const { request, claim } = pendingRequest;
      hostStats.requests++;
      const state = api.getState();
      const active = currentScope(state);
      if (bootstrapBusy || viewerBusy || upgradeBusy || upgradeReview || deploymentActive || !active || request.scope !== active.token ||
          request.profile_id !== active.profile_id || request.game_id !== active.game_id ||
          request.instance !== active.instance || !active.published ||
          !await isGameFile(path.join(active.gamePath, "Planet Crafter.exe"))) {
        if (await claim()) await hostResult(request, "refused");
        return;
      }
      if (stopped || !await claim()) return;
      const now = Date.now();
      for (const [id, expiry] of seenRequests) {
        if (expiry <= now) seenRequests.delete(id);
      }
      const current = api.getState();
      if (stopped || bootstrapBusy || viewerBusy || upgradeBusy || upgradeReview || deploymentActive ||
          currentScope(current) !== active || deploymentBusy(current, active.game_id) || runningTools(current) ||
          request.expires_ms <= now || seenRequests.has(request.id) || seenRequests.size >= 128) {
        await hostResult(request, "refused");
        return;
      }
      seenRequests.set(request.id, request.expires_ms);
      deploymentActive = true;
      observedDeployment = { id: request.profile_id, started: false, completed: false };
      hostStats.dispatches++;
      queue();
      let finished = false;
      const finish = (status, newScope) => {
        if (finished) return;
        finished = true;
        clearTimeout(hostTimer);
        deploymentActive = false;
        observedDeployment = undefined;
        queue();
        void hostResult(request, status, newScope).catch(() => {
          log("warn", "Player Sync Vortex Host deployment result unavailable", { ...hostStats });
        });
      };
      hostTimer = setTimeout(() => {
        // Keep the manager busy until Vortex reports completion. A missing
        // callback may leave a deployment in progress.
        void hostResult(request, "timed_out").catch(() => {});
      }, hostWaitMS);
      hostTimer.unref?.();
      try {
        if (request.repair) {
          const deploy = () => new Promise((resolve,reject) => {
            observedDeployment = { id: request.profile_id, started: false, completed: false };
            const emitted = api.events.emit("deploy-mods", error => {
              if (error || !observedDeployment?.completed || !deploymentSettled(api.getState(),request.game_id))
                reject(Error("repair deployment failed"));
              else resolve();
            }, request.profile_id, undefined, { failOnError: true });
            if (emitted === false) reject(Error("deployment unavailable"));
          });
          const token = await repairDuplicates(api,bootstrapActions,active,request,
            state => stopped ? undefined : currentScope(state),deploy);
          finish("settled",token);
          return;
        }
        // Vortex 2.12 can resolve without deploying and suppress internal
        // errors by default. Require this request's actual deployment events.
        // https://github.com/Nexus-Mods/Vortex/blob/v2.12.0/src/renderer/src/extensions/mod_management/index.ts
        const emitted = api.events.emit("deploy-mods", error => {
          const state = api.getState();
          finish(error || !observedDeployment?.completed || currentScope(state)?.token !== request.scope ||
            !deploymentSettled(state, request.game_id) ? "failed" : "settled");
        }, request.profile_id, undefined, { failOnError: true });
        if (emitted === false) finish("failed");
      } catch {
        finish("failed");
      }
    } catch {
      hostStats.failed++;
    } finally {
      requestActive = false;
    }
  }

  async function pollBootstrapRequest() {
    if (stopped || pollingBootstrap || !bootstrapActions) return;
    pollingBootstrap = true;
    let pendingBootstrap;
    let claimed = false;
    async function result(status, profileID) {
      bootstrapStats[status]++;
      log(status === "accepted" || status === "settled" ? "debug" : "warn",
        "Player Sync Vortex dependency setup", { ...bootstrapStats, status });
      const payload = { schema: 1, id: pendingBootstrap.request.id, status, updated_ms: Date.now() };
      if (profileID) payload.profile_id = profileID;
      await writeHostResult(appData, payload, () => !stopped, BOOTSTRAP_RESULT);
    }
    try {
      pendingBootstrap = await readHostRequest(appData, BOOTSTRAP_REQUEST, BOOTSTRAP_CLAIM, readBootstrapRequestShape);
      if (!pendingBootstrap || stopped) return;
      bootstrapStats.requests++;
      const { request } = pendingBootstrap;
      if (!await pendingBootstrap.claim()) return;
      claimed = true;
      bootstrapBusy = true;
      queue();
      const state = api.getState();
      const active = currentScope(state);
      const profileID = "ps-" + request.id;
      if (!active?.published || active.token !== request.scope || active.profile_id !== request.profile_id ||
          active.game_id !== request.game_id || active.instance !== request.instance || request.expires_ms <= Date.now() ||
          viewerBusy || upgradeBusy || upgradeReview || deploymentActive || deploymentBusy(state, request.game_id) || runningTools(state) ||
          profilesOf(state)[profileID] ||
          !matchingBootstrapProfile(state, request, active.profile_id) ||
          !await isGameFile(path.join(active.gamePath, "Planet Crafter.exe"))) {
        await result("refused");
        return;
      }
      if (request.loader_id) bootstrapStats.reusedLoader++;
      await result("accepted");
      const archive = await verifyBootstrapArchive(appData, request);
      const ready = api.getState();
      if (stopped || currentScope(ready) !== active || runningTools(ready) ||
          !matchingBootstrapProfile(ready, request, active.profile_id)) {
        await result("refused");
        return;
      }
      const initialPath = state.settings.gameMode.discovered[request.game_id].path;
      api.store.dispatch(bootstrapActions.setProfile({
        id: profileID, gameId: request.game_id, name: "Player Sync",
        modState: request.loader_id ? { [request.loader_id]: { enabled: true } } : {},
      }));
      api.store.dispatch(bootstrapActions.setNextProfile(profileID));
      const check = async (installedID) => {
        await waitForBootstrapProfile(api, profileID, request.game_id, initialPath, request.instance);
        if (!matchingBootstrapProfile(api.getState(), request, profileID, installedID)) {
          throw new Error("The Player Sync profile changed during setup");
        }
      };
      await check();
      const downloadID = await timedVortexEvent("import", done =>
        api.events.emit("import-downloads", [archive], ids => done(ids?.length !== 1 ? new Error("import failed") : null, ids?.[0]), true));
      await check();
      approveInstaller(request);
      let modID;
      try {
        modID = await timedVortexEvent("install", done =>
          api.events.emit("start-install-download", downloadID,
            { allowAutoEnable: false, forceInstaller: BOOTSTRAP_KIND, unattended: true, profileId: profileID }, done));
      } finally {
        approveInstaller(undefined);
      }
      await check();
      if (typeof modID !== "string" || api.getState().persistent?.mods?.[request.game_id]?.[modID]?.type !== BOOTSTRAP_KIND) {
        throw new Error("Vortex did not install the prerequisite bundle");
      }
      await bootstrapActions.setModsEnabled(api, profileID, [modID], true, { installed: true, allowAutoDeploy: false });
      await check(modID);
      if (!profilesOf(api.getState())[profileID]?.modState?.[modID]?.enabled) throw new Error("Vortex did not enable dependencies");
      observedDeployment = { id: profileID, started: false, completed: false };
      await timedVortexEvent("deployment", done =>
        api.events.emit("deploy-mods", done, profileID, undefined, { failOnError: true }), HOST_WAIT_MS);
      if (!observedDeployment?.completed || selectedProfile(api.getState()) !== profileID ||
          !deploymentSettled(api.getState(), request.game_id) ||
          !matchingBootstrapProfile(api.getState(), request, profileID, modID)) throw new Error("Vortex did not confirm deployment");
      await result("settled", profileID);
    } catch {
      if (claimed) await result("failed").catch(() => {});
      else log("warn", "Player Sync could not read a Vortex dependency setup request", { ...bootstrapStats });
    } finally {
      if (claimed) {
        observedDeployment = undefined;
        await pendingBootstrap.release().catch(() => {});
        queue();
      }
      bootstrapBusy = false;
      pollingBootstrap = false;
    }
  }

  async function pollViewerRequest() {
    if (stopped || pollingViewer || !approveViewerInstaller) return;
    pollingViewer = true;
    let pendingViewer;
    let claimed = false;
    let stage = "request";
    async function result(status, source) {
      viewerStats[status]++;
      log(status === "accepted" || status === "settled" ? "debug" : "warn",
        "Player Sync Vortex Viewer deployment", { ...viewerStats, status, stage });
      const payload = { schema: 1, id: pendingViewer.request.id, status, updated_ms: Date.now() };
      if (source) payload.source = source;
      await writeHostResult(appData, payload, () => !stopped, VIEWER_RESULT);
    }
    try {
      pendingViewer = await readHostRequest(appData, VIEWER_REQUEST, VIEWER_CLAIM, readViewerRequestShape);
      if (!pendingViewer || stopped) return;
      viewerStats.requests++;
      if (!await pendingViewer.claim()) return;
      claimed = true;
      const { request } = pendingViewer;
      const state = api.getState();
      const active = currentScope(state);
      if (stopped || bootstrapBusy || upgradeBusy || upgradeReview || deploymentActive || !active?.published ||
          active.token !== request.scope || active.profile_id !== request.profile_id ||
          active.game_id !== request.game_id || active.instance !== request.instance ||
          request.expires_ms <= Date.now() || deployed?.id !== active.profile_id || !deployed.confirmed ||
          !deploymentSettled(state, active.game_id) || runningTools(state)) {
        await result("refused");
        return;
      }
      // The importer runs on the current profile. Keep other Player Sync
      // deployment requests out until the Viewer has settled.
      viewerBusy = true;
      queue();
      const before = { ...active.modState };
      const installed = Object.keys(state.persistent?.mods?.[active.game_id] ?? {});
      const check = (newModID, enabled) => {
        const current = api.getState();
        const selection = currentScope(current);
        if (stopped || !selection || selection.profile_id !== active.profile_id ||
            selection.game_id !== active.game_id || selection.instance !== active.instance ||
            selection.gamePath !== active.gamePath || selection.staging !== active.staging ||
            deploymentBusy(current, active.game_id) || runningTools(current) ||
            !sameViewerProfileState(before, selection.modState ?? {}, newModID, enabled)) {
          throw new Error("The active Vortex profile changed");
        }
        return current;
      };
      stage = "verify archive";
      const directory = path.join(appData, "PlanetCrafterPlayerSync");
      if (!await isGameFile(path.join(active.gamePath, "Planet Crafter.exe")) ||
          !(await fs.lstat(directory)).isDirectory()) throw new Error("Invalid Vortex deployment location");
      const archive = await verifyScopedArchiveFile(path.join(directory, viewerArchiveName(request)),
        viewerArchiveName(request), request.size, VIEWER_ARCHIVE_SHA256);
      await result("accepted");
      check();
      stage = "import";
      const downloadID = await timedVortexEvent("import", done =>
        api.events.emit("import-downloads", [archive], ids =>
          done(ids?.length !== 1 || typeof ids[0] !== "string" ? new Error("import failed") : null, ids?.[0]), true), 30_000);
      check();
      stage = "install";
      approveViewerInstaller(request);
      let modID;
      try {
        modID = await timedVortexEvent("install", done =>
          api.events.emit("start-install-download", downloadID,
            { allowAutoEnable: false, forceInstaller: VIEWER_KIND, unattended: true, profileId: active.profile_id }, done), 30_000);
      } finally {
        approveViewerInstaller(undefined);
      }
      const current = check(modID);
      const mod = current.persistent?.mods?.[active.game_id]?.[modID];
      const source = mod?.installationPath;
      if (typeof modID !== "string" || installed.includes(modID) || mod?.type !== VIEWER_KIND ||
          typeof source !== "string" || !BOOTSTRAP_LOADER_ID.test(source) || /[ .]$/.test(source)) {
        throw new Error("Vortex did not install a new scoped Viewer package");
      }
      stage = "enable";
      await bootstrapActions.setModsEnabled(api, active.profile_id, [modID], true, { installed: true, allowAutoDeploy: false });
      check(modID, true);
      stage = "deploy";
      observedDeployment = { id: active.profile_id, started: false, completed: false };
      await timedVortexEvent("deployment", done =>
        api.events.emit("deploy-mods", done, active.profile_id, undefined, { failOnError: true }), hostWaitMS);
      if (!observedDeployment?.completed || !deploymentSettled(check(modID, true), active.game_id)) {
        throw new Error("Vortex did not confirm Viewer deployment");
      }
      await result("settled", source);
    } catch {
      if (claimed) await result("failed").catch(() => {});
      else {
        viewerStats.failed++;
        log("warn", "Player Sync could not read a Vortex Viewer deployment request", { ...viewerStats, stage });
      }
    } finally {
      if (viewerBusy) observedDeployment = undefined;
      if (claimed) await pendingViewer.release().catch(() => {});
      viewerBusy = false;
      if (claimed) queue();
      pollingViewer = false;
    }
  }

  async function publishUpgradeResult(operation, status, stage, source, confirm = () => {}) {
    let result = { schema: operation.schema, id: operation.id, status, updated_ms: Date.now() };
    if (operation.schema === UPGRADE_SCHEMA) {
      result.manifest = operation.manifest;
      result.profile = operation.profile_id;
    }
    if (source) result.source = source;

    const directory = path.join(appData, "PlanetCrafterPlayerSync");
    const current = () => {
      if (stopped) return false;
      confirm();
      return true;
    };
    async function writeVerified(filename) {
      if (!await writeHostResult(appData, result, current, filename)) {
        throw new Error("Vortex prerequisite upgrade result could not be recorded");
      }
      if (status === "accepted") return;
      const saved = await readUpgradeRecord(directory, filename);
      if (saved?.hash !== createHash("sha256").update(JSON.stringify(result)).digest("hex")) {
        throw new Error("Vortex prerequisite upgrade result could not be verified");
      }
    }
    if (operation.schema === UPGRADE_SCHEMA && status === "settled") {
      const filename = `vortex-upgrade-receipt-${operation.id}.json`;
      if (!UPGRADE_RECEIPT.test(filename)) throw new Error("Invalid Vortex prerequisite receipt name");
      await ordinaryUpgradeDirectory(directory);
      const existing = await readUpgradeRecord(directory, filename);
      if (existing) {
        const previous = matchingUpgradeResult(existing, operation, Date.now());
        if (previous?.status !== "settled" || previous.source !== source) {
          throw new Error("A different operation owns the Vortex prerequisite receipt");
        }
        result = previous;
        upgradeStats.receipts_reused++;
      } else {
        await writeVerified(filename);
        upgradeStats.receipts_saved++;
      }
    }
    await writeVerified(UPGRADE_RESULT);
    upgradeStats[status]++;
    const severity = ["accepted", "settled", "rolled-back"].includes(status) ? "debug" : "warn";
    log(severity, "Player Sync Vortex prerequisite upgrade", { ...upgradeStats, status, stage });
  }

  async function recoverUpgrade(directory) {
    const marker = deployed;
    if (!marker?.confirmed || marker === lastUpgradeRecoveryDeployment ||
        stopped || bootstrapBusy || viewerBusy || deploymentActive) return;
    lastUpgradeRecoveryDeployment = marker;
    upgradeStats.recovery_checks++;
    let stage = "read recovery records";
    try {
      const [claim, journal, priorResult] = await Promise.all([
        readUpgradeRecord(directory, UPGRADE_CLAIM),
        readUpgradeRecord(directory, UPGRADE_JOURNAL),
        readUpgradeRecord(directory, UPGRADE_RESULT),
      ]);
      const now = Date.now();
      const request = upgradeClaimRequest(claim, now);
      const plan = upgradeJournalPlan(journal, request);
      if ((claim && !request) || (journal && !plan) || (!claim && !journal)) {
        throw new Error("Invalid Vortex upgrade recovery records");
      }
      const operation = request ?? {
        schema: plan.schema === UPGRADE_JOURNAL_SCHEMA ? UPGRADE_SCHEMA : 1,
        id: plan.id, profile_id: plan.profile_id, manifest: plan.old_manifest,
      };
      if (upgradeClaimsInProcess.has(directory + "\0" + operation.id)) {
        throw new Error("The prior operation may still be running");
      }
      const previous = matchingUpgradeResult(priorResult, operation, now);
      if (priorResult && (!previous || (request && previous.updated_ms < request.expires_ms - HOST_REQUEST_MS))) {
        throw new Error("A different operation owns the Vortex upgrade result");
      }
      stage = "match the reviewed profile";
      const state = api.getState();
      const active = currentScope(state);
      const oldSource = plan?.old_source ?? request.source;
      const newSource = plan?.new_source ?? path.basename(bootstrapArchiveName(request), ".zip");
      if (!active || active.game_id !== BOOTSTRAP_GAME || active.profile_id !== (plan?.profile_id ?? request.profile_id) ||
          active.instance !== (plan?.instance ?? request.instance)) throw new Error("The active Vortex profile changed");
      const oldID = upgradeModID(state, active.game_id, oldSource);
      const newID = upgradeModID(state, active.game_id, newSource);
      if (!oldID || (plan && (oldID !== plan.old_mod || newID !== plan.new_mod))) {
        throw new Error("The Vortex prerequisite ownership changed");
      }
      const expected = plan?.before_enabled_sha256 ??
        upgradeTemplateDigest(await readUpgradeRecord(directory, UPGRADE_TEMPLATE, SNAPSHOT_LIMIT),
          request, oldID, state.persistent?.mods?.[active.game_id] ?? {}, now);
      if (!expected) throw new Error("The previous enabled packages could not be verified");
      const useNew = Boolean(newID && active.modState?.[newID]?.enabled);
      const oldEnabled = Boolean(active.modState?.[oldID]?.enabled);
      if (oldEnabled === useNew || (!plan && useNew && previous?.status !== "settled") ||
          (!request && previous?.status !== (useNew ? "settled" : "rolled-back") &&
            !(oldEnabled && previous?.status === "refused"))) throw new Error("The Vortex package switch is ambiguous");
      const confirm = () => {
        const current = api.getState();
        const selection = currentScope(current);
        const enabled = Object.keys(selection?.modState ?? {}).filter(
          key => key !== oldID && key !== newID && selection.modState[key]?.enabled);
        enabled.push(oldID);
        if (stopped || marker !== deployed || !marker.confirmed || marker.id !== active.profile_id ||
            selection !== active || bootstrapBusy || viewerBusy || deploymentActive || runningTools(current) ||
            !deploymentSettled(current, active.game_id) ||
            upgradeModID(current, active.game_id, oldSource) !== oldID ||
            upgradeModID(current, active.game_id, newSource) !== newID ||
            Boolean(selection.modState?.[oldID]?.enabled) !== oldEnabled ||
            Boolean(newID && selection.modState?.[newID]?.enabled) !== useNew ||
            upgradeEnabledDigest(enabled) !== expected) throw new Error("The Vortex deployment changed");
      };
      confirm();
      stage = "verify deployed package";
      if (!await isGameFile(path.join(active.gamePath, "Planet Crafter.exe"))) {
        throw new Error("The Vortex game installation changed");
      }
      const targetManifest = plan?.new_manifest ??
        (operation.schema === UPGRADE_SCHEMA ? UPGRADE_NEW_MANIFEST : UPGRADE_LAB_MANIFEST);
      const manifest = useNew ? targetManifest : operation.manifest;
      const source = useNew ? newSource : oldSource;
      await verifyUpgradeDeployed(active.gamePath, await verifyUpgradeStaging(path.join(active.staging, source), manifest));
      confirm();
      stage = "record verified recovery";
      await publishUpgradeResult(operation, useNew ? "settled" : "rolled-back", stage,
        useNew ? newSource : undefined, confirm);
      confirm();
      await releaseUpgradeRecords(directory, claim, journal, confirm);
      upgradeStats.recovered++;
      upgradeReview = false;
      upgradeReviewLogged = false;
      queue();
    } catch {
      upgradeStats.recovery_deferred++;
      log("warn", "Player Sync could not resolve the interrupted Vortex upgrade", { ...upgradeStats, stage });
    }
  }

  async function pollUpgradeRequest() {
    if (stopped || pollingUpgrade) return;
    pollingUpgrade = true;
    const directory = path.join(appData, "PlanetCrafterPlayerSync");
    let pendingUpgrade;
    let claimed = false;
    let claim;
    let journal;
    let retainClaim = false;
    let releaseConfirm;
    let stage = "request";
    const result = (status, source) => publishUpgradeResult(pendingUpgrade.request, status, stage, source,
      status === "settled" || status === "rolled-back" ? releaseConfirm : undefined);
    try {
      const priorReview = upgradeReview;
      upgradeReview = await upgradeFileExists(directory, UPGRADE_CLAIM) ||
        await upgradeFileExists(directory, UPGRADE_JOURNAL);
      if (priorReview !== upgradeReview) queue();
      if (upgradeReview) {
        if (!upgradeReviewLogged) {
          upgradeReviewLogged = true;
          upgradeStats.review++;
          log("warn", "Player Sync Vortex prerequisite upgrade needs deployment review", { ...upgradeStats });
        }
        await recoverUpgrade(directory);
        return;
      }
      upgradeReviewLogged = false;
      let rejected;
      pendingUpgrade = await readHostRequest(appData, UPGRADE_REQUEST, UPGRADE_CLAIM, readUpgradeRequestShape,
        payload => { rejected = createHash("sha256").update(payload).digest("hex"); });
      if (rejected && rejected !== lastRejectedUpgrade) {
        upgradeStats.invalid_requests++;
        log("warn", "Player Sync rejected a Vortex prerequisite upgrade request", { ...upgradeStats, stage });
      }
      lastRejectedUpgrade = rejected;
      if (!pendingUpgrade || stopped) return;
      upgradeStats.requests++;
      const { request } = pendingUpgrade;
      if (!await pendingUpgrade.claim()) return;
      claimed = true;
      retainClaim = true;
      upgradeClaimsInProcess.add(directory + "\0" + request.id);
      claim = await readUpgradeRecord(directory, UPGRADE_CLAIM);
      const claimedRequest = upgradeClaimRequest(claim, Date.now());
      if (JSON.stringify(claimedRequest) !== JSON.stringify(request)) {
        throw new Error("The claimed Vortex request changed");
      }
      retainClaim = false;
      const state = api.getState();
      const active = currentScope(state);
      const newSource = path.basename(bootstrapArchiveName(request), ".zip");
      if (stopped || bootstrapBusy || viewerBusy || deploymentActive || !active?.published ||
          active.token !== request.scope || active.profile_id !== request.profile_id ||
          active.game_id !== request.game_id || active.instance !== request.instance ||
          request.expires_ms <= Date.now() || deployed?.id !== active.profile_id || !deployed.confirmed ||
          !deploymentSettled(state, active.game_id) || runningTools(state)) {
        await result("refused");
        return;
      }
      upgradeBusy = true;
      queue();
      const oldID = upgradeModID(state, active.game_id, request.source);
      const before = { ...active.modState };
      const installed = new Set(Object.keys(state.persistent?.mods?.[active.game_id] ?? {}));
      if (!oldID || !before[oldID]?.enabled || upgradeModID(state, active.game_id, newSource)) {
        await result("refused");
        return;
      }
      const check = (oldEnabled, newID, newEnabled) => {
        const current = api.getState();
        const selection = currentScope(current);
        if (stopped || !selection || selection.profile_id !== active.profile_id ||
            selection.game_id !== active.game_id || selection.instance !== active.instance ||
            selection.gamePath !== active.gamePath || selection.staging !== active.staging ||
            deploymentBusy(current, active.game_id) || runningTools(current) ||
            upgradeModID(current, active.game_id, request.source) !== oldID ||
            (newID && upgradeModID(current, active.game_id, newSource) !== newID) ||
            !sameUpgradeProfileState(before, selection.modState ?? {}, oldID, oldEnabled, newID, newEnabled)) {
          throw new Error("The active Vortex profile changed");
        }
        return current;
      };
      const checkInitial = (newID) => {
        const current = check(true, newID, false);
        if (deployed?.id !== active.profile_id || !deployed.confirmed || !deploymentSettled(current, active.game_id)) {
          throw new Error("The reviewed Vortex deployment changed");
        }
      };
      stage = "verify current deployment";
      if (!await isGameFile(path.join(active.gamePath, "Planet Crafter.exe")) ||
          await upgradeFileExists(active.staging, newSource)) {
        await result("refused");
        return;
      }
      await verifyUpgradeDeployed(active.gamePath,
        await verifyUpgradeStaging(path.join(active.staging, request.source), request.manifest));
      checkInitial();
      stage = "verify archive";
      const archive = await verifyUpgradeArchive(appData, request);
      checkInitial();
      if (request.expires_ms <= Date.now()) {
        await result("refused");
        return;
      }
      await result("accepted");
      checkInitial();
      stage = "import";
      const downloadID = await timedVortexEvent("import", done =>
        api.events.emit("import-downloads", [archive], ids =>
          done(ids?.length !== 1 || typeof ids[0] !== "string" ? new Error("import failed") : null, ids?.[0]), true), 30_000);
      checkInitial();
      stage = "install";
      // Preserve the claim if the installer can still complete or if Vortex
      // enabled the replacement while it was supposed to remain staged.
      retainClaim = true;
      let installPending = true;
      approveInstaller(request);
      let newID;
      try {
        newID = await timedVortexEvent("install", done => {
          const emitted = api.events.emit("start-install-download", downloadID, {
            allowAutoEnable: false, forceInstaller: BOOTSTRAP_KIND, unattended: true, profileId: active.profile_id,
          }, (error, installedID) => {
            installPending = false;
            done(error, installedID);
          });
          if (!emitted) installPending = false;
          return emitted;
        }, 30_000);
      } catch (error) {
        if (!installPending) {
          checkInitial();
          retainClaim = false;
        }
        throw error;
      } finally {
        approveInstaller(undefined);
      }
      if (typeof newID !== "string" || installed.has(newID) || Object.hasOwn(before, newID)) {
        throw new Error("Vortex did not install a separate prerequisite package");
      }
      check(true, newID, false);
      retainClaim = false;
      stage = "verify replacement";
      const replacement = await verifyUpgradeStaging(path.join(active.staging, newSource), UPGRADE_NEW_MANIFEST);
      await verifyUpgradeDeployed(active.gamePath,
        await verifyUpgradeStaging(path.join(active.staging, request.source), request.manifest));
      check(true, newID, false);
      const toggle = (id, enabled) =>
        bootstrapActions.setModsEnabled(api, active.profile_id, [id], enabled, { installed: true, allowAutoDeploy: false });
      let callbackPending = false;
      async function deploy(oldEnabled, newEnabled) {
        check(oldEnabled, newID, newEnabled);
        observedDeployment = { id: active.profile_id, started: false, completed: false };
        callbackPending = true;
        await timedVortexEvent("deployment", done => {
          const emitted = api.events.emit("deploy-mods", error => {
            callbackPending = false;
            done(error);
          }, active.profile_id, undefined, { failOnError: true });
          if (!emitted) callbackPending = false;
          return emitted;
        }, hostWaitMS);
        if (!observedDeployment?.completed || !deploymentSettled(check(oldEnabled, newID, newEnabled), active.game_id)) {
          throw new Error("Vortex did not confirm deployment");
        }
      }
      stage = "record recovery";
      // The claim stays on disk if a process exits during or after this write.
      // Record the two mod IDs before the first change to Vortex's profile.
      retainClaim = true;
      journal = await writeUpgradeJournal(directory, request, oldID, newID, before);
      try {
        check(true, newID, false);
      } catch {
        // Still before the first toggle. Record the refusal without asking
        // the player to reconcile a switch that never started.
        await result("refused");
        retainClaim = false;
        return;
      }
      try {
        stage = "switch prerequisites";
        await toggle(oldID, false);
        check(false, newID, false);
        await toggle(newID, true);
        stage = "deploy prerequisites";
        await deploy(false, true);
        stage = "verify deployment";
        await verifyUpgradeDeployed(active.gamePath, replacement);
        if (!deploymentSettled(check(false, newID, true), active.game_id)) {
          throw new Error("The Vortex deployment changed during verification");
        }
      } catch {
        log("warn", "Player Sync could not verify the Vortex prerequisite switch", { ...upgradeStats, stage });
        stage = "restore previous prerequisites";
        // A timed-out manager callback may still change the deployment. The
        // journal deliberately survives until an operator can review it.
        if (callbackPending) throw new Error("The Vortex deployment did not finish");
        const oldEnabled = profilesOf(api.getState())[active.profile_id]?.modState?.[oldID]?.enabled === true;
        const newEnabled = profilesOf(api.getState())[active.profile_id]?.modState?.[newID]?.enabled === true;
        if (oldEnabled && newEnabled) throw new Error("Both prerequisite packages are enabled");
        check(oldEnabled, newID, newEnabled);
        const previous = await verifyUpgradeStaging(path.join(active.staging, request.source), request.manifest);
        check(oldEnabled, newID, newEnabled);
        if (newEnabled) {
          await toggle(newID, false);
          check(oldEnabled, newID, false);
        }
        if (!oldEnabled) await toggle(oldID, true);
        await deploy(true, false);
        await verifyUpgradeDeployed(active.gamePath, previous);
        releaseConfirm = () => {
          if (!deploymentSettled(check(true, newID, false), active.game_id)) {
            throw new Error("The restored Vortex deployment could not be confirmed");
          }
        };
        releaseConfirm();
        await result("rolled-back");
        retainClaim = false;
        return;
      }
      releaseConfirm = () => {
        if (!deploymentSettled(check(false, newID, true), active.game_id)) {
          throw new Error("The Vortex deployment changed during verification");
        }
      };
      await result("settled", newSource);
      retainClaim = false;
    } catch {
      if (claimed) {
        await result(retainClaim || journal ? "review" : "failed").catch(() => {
          retainClaim = true;
          log("warn", "Player Sync could not write the Vortex prerequisite upgrade result", { ...upgradeStats, stage });
        });
      } else {
        upgradeStats.failed++;
        log("warn", "Player Sync could not read the Vortex prerequisite upgrade request", { ...upgradeStats, stage });
      }
    } finally {
      if (upgradeBusy) observedDeployment = undefined;
      if (claimed && !retainClaim) {
        try {
          await releaseUpgradeRecords(directory, claim, journal, releaseConfirm);
          upgradeClaimsInProcess.delete(directory + "\0" + pendingUpgrade.request.id);
        } catch {
          retainClaim = true;
          upgradeStats.review++;
          log("warn", "Player Sync could not release the Vortex prerequisite upgrade claim", { ...upgradeStats });
        }
      }
      if (claimed) {
        upgradeReview = retainClaim;
        queue();
      }
      upgradeBusy = false;
      pollingUpgrade = false;
    }
  }

  function report(status, profiles) {
    const { omitted_profiles, omitted_packages, omitted_selections, missing_metadata } = inventoryStats;
    const signature = JSON.stringify([status, profiles, stats.omitted, inventoryStatus, omitted_profiles,
      omitted_packages, omitted_selections, missing_metadata]);
    if (signature === previousLog && stats.saved % 15 !== 0) return;
    previousLog = signature;
    log(status === "ready" && inventoryStatus !== "failed" ? "debug" : "warn", "Player Sync Vortex profile export", {
      ...stats, status, profiles, inventory: { ...inventoryStats, status: inventoryStatus },
    });
  }

  function reconcile(state) {
    if (!deployed) return;
    const profile = profilesOf(state)[deployed.id];
    if (!profile || selectedProfile(state) !== deployed.id
      || (deployed.finished && profile.modState !== deployed.modState)
      || state.settings?.gameMode?.discovered?.[deployed.gameId]?.path !== deployed.path) {
      deployed = undefined;
      return;
    }
    const settled = deploymentSettled(state, deployed.gameId);
    if (deployed.confirmed && !settled) deployed = undefined;
    else if (deployed.finished && !deploymentBusy(state, deployed.gameId)) {
      if (settled) deployed.confirmed = true;
      else deployed = undefined;
    }
  }

  async function publishInventory(state, result, current, updatedMS) {
    if (!stagingFor || !writeInventory || !current()) return;
    try {
      const keys = [profilesOf(state), state.persistent?.mods, state.settings?.mods,
        state.settings?.gameMode?.discovered, state.app?.instanceId, selectedProfile(state), result.omitted,
        ...result.games.map(game => game.path)];
      if (!inventoryCache || keys.length !== inventoryCache.keys.length ||
        keys.some((key, i) => key !== inventoryCache.keys[i])) {
        inventoryCache = { keys, snapshot: gatherProfileInventory(state, result, stagingFor, updatedMS) };
      }
      const snapshot = { ...inventoryCache.snapshot, updated_ms: updatedMS };
      for (const key of ["omitted_profiles", "omitted_packages", "omitted_selections", "missing_metadata"])
        inventoryStats[key] = snapshot[key];
      if (await writeInventory(appData, snapshot, current, INVENTORY_FILE)) {
        for (const game of snapshot.games) {
          const legacy = result.games.find(candidate => candidate.path === game.path);
          if (legacy && !legacy.host_scope) Object.assign(legacy, {
            game_id: game.game_id, instance: snapshot.instance, staging_path: game.staging_path,
          });
        }
        inventoryStatus = snapshot.omitted_profiles || snapshot.omitted_packages || snapshot.omitted_selections
          ? "partial" : "ready";
        inventoryStats.saved++;
      } else {
        inventoryStats.superseded++;
      }
    } catch {
      inventoryStatus = "failed";
      inventoryStats.failed++;
    }
  }

  async function flush() {
    if (stopped || writerActive || !pending) return;
    writerActive = true;
    pending = false;
    const revision = sequence;
    try {
      const state = api.getState();
      reconcile(state);
      const active = currentScope(state);
      const result = await gather(state, deployed ? { ...deployed } : undefined);
      stats.omitted = result.omitted;
      const current = () => !stopped && revision === sequence;
      const selected = result.games.find(game => active && game.active_id === active.profile_id && game.path === active.gamePath);
      if (selected) Object.assign(selected, {
        game_id: active.game_id, instance: active.instance, staging_path: active.staging, host_scope: active.token,
        host_busy: bootstrapBusy || viewerBusy || upgradeBusy || upgradeReview || deploymentActive || deploymentBusy(state, active.game_id),
      });
      const snapshot = { schema: 1, updated_ms: Date.now(), games: result.games };
      if (selected?.deployed_id && !selected.host_busy && active.game_id === BOOTSTRAP_GAME && write === writeSnapshot && current()) {
        await writeSnapshot(appData,{schema:1,updated_ms:snapshot.updated_ms,instance:active.instance,
          profile:active.profile_id,scope:active.token,mods:templateSelection(state,active)},
          current,"vortex-template.json");
      }
      await publishInventory(state, result, current, snapshot.updated_ms);
      if (current() && await write(appData, snapshot, current)) {
        if (selected && scope === active) active.published = true;
        stats.saved++;
        report("ready", result.games.reduce((count, game) => count + game.profiles.length, 0));
      } else stats.superseded++;
    } catch {
      stats.failed++;
      report("snapshot write or game inspection failed");
    } finally {
      writerActive = false;
      if (pending && !stopped) arm();
    }
  }

  function arm() {
    if (scheduled || writerActive || stopped) return;
    scheduled = setTimeout(() => {
      scheduled = undefined;
      void flush();
    }, 25);
    scheduled.unref?.();
  }

  function queue() {
    if (stopped) return;
    sequence++;
    stats.requested++;
    pending = true;
    arm();
  }

  // These observations return immediately. Vortex does not wait for disk I/O.
  api.onAsync("will-deploy", async id => {
    const state = api.getState();
    const profile = profilesOf(state)[id];
    const gamePath = state.settings?.gameMode?.discovered?.[profile?.gameId]?.path;
    if (profile?.gameId && gamePath) {
      deployed = { id, gameId: profile.gameId, path: gamePath, finished: false, confirmed: false };
    }
    if (observedDeployment?.id === id) observedDeployment.started = true;
    queue();
  });
  api.onAsync("did-deploy", async id => {
    if (deployed?.id === id) {
      deployed.finished = true;
      deployed.modState = profilesOf(api.getState())[id]?.modState;
    }
    if (observedDeployment?.id === id && observedDeployment.started) observedDeployment.completed = true;
    queue();
  });
  const purge = async id => {
    const gameId = profilesOf(api.getState())[id]?.gameId;
    if (!gameId || gameId === deployed?.gameId) deployed = undefined;
    queue();
  };
  // Full purge uses emitAndAwait in Vortex 2.12, including its profile switch path.
  // https://github.com/Nexus-Mods/Vortex/blob/v2.12.0/src/renderer/src/extensions/mod_management/util/deploy.ts
  api.onAsync("will-purge", purge);
  api.onAsync("did-purge", purge);
  api.onAsync("will-deploy-single-mod", async gameId => {
    if (gameId === deployed?.gameId) deployed = undefined;
    queue();
  });
  for (const key of [
    ["persistent", "profiles"],
    ["persistent", "mods"],
    ["persistent", "deployment"],
    ["settings", "mods"],
    ["settings", "profiles"],
    ["settings", "gameMode", "discovered"],
    ["session", "base", "activity", "mods"],
    ["session", "base", "purges"],
  ]) api.onStateChange(key, () => {
    if ((key[0] === "persistent" && key[1] !== "deployment") || (key[0] === "settings" && key[1] === "mods"))
      inventoryCache = undefined;
    reconcile(api.getState());
    queue();
  });
  api.events.on("profile-did-change", queue);
  const heartbeat = setInterval(queue, heartbeatMS);
  const hostHeartbeat = stagingFor ? setInterval(() => { void pollHostRequest(); }, requestMS) : undefined;
  const bootstrapPoll = bootstrapActions ? setInterval(() => { void pollBootstrapRequest(); }, requestMS) : undefined;
  const publishBootstrapSupport = () => void write(appData, { schema: 1, updated_ms: Date.now() },
    () => !stopped, BOOTSTRAP_SUPPORT).catch(() => log("warn", "Player Sync could not publish Vortex setup support"));
  const bootstrapHeartbeat = bootstrapActions ? setInterval(publishBootstrapSupport, heartbeatMS) : undefined;
  const viewerPoll = approveViewerInstaller && bootstrapActions ?
    setInterval(() => { void pollViewerRequest(); }, requestMS) : undefined;
  const publishViewerSupport = () => void write(appData, { schema: 1, updated_ms: Date.now() },
    () => !stopped, VIEWER_SUPPORT).catch(() => log("warn", "Player Sync could not publish Vortex Viewer support"));
  const viewerHeartbeat = viewerPoll ? setInterval(publishViewerSupport, heartbeatMS) : undefined;
  const upgradePoll = upgradeEnabled ? setInterval(() => { void pollUpgradeRequest(); }, requestMS) : undefined;
  const publishUpgradeSupport = () => void write(appData, {
    schema: UPGRADE_SCHEMA, updated_ms: Date.now(), manifest: UPGRADE_NEW_MANIFEST,
  },
    () => !stopped, UPGRADE_SUPPORT).catch(() => log("warn", "Player Sync could not publish Vortex upgrade support"));
  const upgradeHeartbeat = upgradeEnabled ? setInterval(publishUpgradeSupport, heartbeatMS) : undefined;
  heartbeat.unref?.();
  hostHeartbeat?.unref?.();
  bootstrapPoll?.unref?.();
  bootstrapHeartbeat?.unref?.();
  viewerPoll?.unref?.();
  viewerHeartbeat?.unref?.();
  upgradePoll?.unref?.();
  upgradeHeartbeat?.unref?.();
  if (bootstrapActions) publishBootstrapSupport();
  if (viewerPoll) publishViewerSupport();
  if (upgradeEnabled) {
    publishUpgradeSupport();
    void pollUpgradeRequest();
  }
  queue();
  return () => {
    stopped = true;
    clearTimeout(scheduled);
    clearInterval(heartbeat);
    clearInterval(hostHeartbeat);
    clearInterval(bootstrapPoll);
    clearInterval(bootstrapHeartbeat);
    clearInterval(viewerPoll);
    clearInterval(viewerHeartbeat);
    clearInterval(upgradePoll);
    clearInterval(upgradeHeartbeat);
    clearTimeout(hostTimer);
  };
}

function main(context) {
  let approvedInstall;
  let approvedViewerInstall;
  async function inspectInstaller(files, gameId, archive) {
    const approved = approvedInstall;
    if (!approved || typeof archive !== "string" || path.basename(archive) !== bootstrapArchiveName(approved)) return undefined;
    const instructions = bootstrapFiles(files, gameId, approved.loader_id !== undefined);
    if (!instructions) return undefined;
    try {
      await verifyBootstrapFile(archive, approved);
      if (approvedInstall === approved) return instructions;
    } catch {
      return undefined;
    }
  }
  context.registerModType(BOOTSTRAP_KIND, 10, gameId => gameId === BOOTSTRAP_GAME,
    game => context.api.getState().settings?.gameMode?.discovered?.[game.id]?.path,
    async () => false, { mergeMods: true, name: "Player Sync prerequisites" });
  context.registerInstaller(BOOTSTRAP_KIND, 5, async (files, gameId, archive) => ({
    supported: Boolean(await inspectInstaller(files, gameId, archive)), requiredFiles: [],
  }), async (files, _destination, gameId, _progress, _choices, _unattended, archive) => {
    const instructions = await inspectInstaller(files, gameId, archive);
    if (!instructions) throw new Error("Invalid Player Sync prerequisite package");
    return { instructions: [{ type: "setmodtype", value: BOOTSTRAP_KIND }, ...instructions] };
  });
  async function inspectViewerInstaller(files, gameId, archive) {
    const approved = approvedViewerInstall;
    const instructions = viewerFiles(files, gameId);
    if (!approved || !instructions || typeof archive !== "string") return undefined;
    try {
      await verifyScopedArchiveFile(archive, viewerArchiveName(approved), approved.size, VIEWER_ARCHIVE_SHA256);
      if (approvedViewerInstall === approved) return instructions;
    } catch {
      return undefined;
    }
  }
  context.registerModType(VIEWER_KIND, 10, gameId => gameId === BOOTSTRAP_GAME,
    game => context.api.getState().settings?.gameMode?.discovered?.[game.id]?.path,
    async () => false, { mergeMods: true, name: "Player Sync suggested Viewer" });
  context.registerInstaller(VIEWER_KIND, 5, async (files, gameId, archive) => ({
    supported: Boolean(await inspectViewerInstaller(files, gameId, archive)), requiredFiles: [],
  }), async (files, _destination, gameId, _progress, _choices, _unattended, archive) => {
    const instructions = await inspectViewerInstaller(files, gameId, archive);
    if (!instructions) throw new Error("Invalid Player Sync Viewer package");
    return { instructions: [{ type: "setmodtype", value: VIEWER_KIND }, ...instructions] };
  });
  context.once(() => {
    const { actions, log, selectors } = require("vortex-api");
    const appData = process.env.APPDATA;
    if (!localPath(appData)) {
      log("warn", "Player Sync Vortex profile export needs a local AppData directory");
      return;
    }
    watchProfiles(context.api, appData, log, {
      gather: (state, deployment) => gatherGames(state, deployment, ordinaryFile, selectors?.installPathForGame),
      stagingFor: selectors?.installPathForGame,
      bootstrapActions: actions?.setProfile && actions?.setNextProfile && actions?.setModsEnabled ? actions : undefined,
      approveInstaller: request => { approvedInstall = request; },
      approveViewerInstaller: request => { approvedViewerInstall = request; },
    });
  });
  return true;
}

exports.default = main;
exports.gatherGames = gatherGames;
exports.gatherProfileInventory = gatherProfileInventory;
exports.watchProfiles = watchProfiles;
exports.writeSnapshot = writeSnapshot;
exports.readHostRequestShape = readHostRequestShape;
exports.readBootstrapRequestShape = readBootstrapRequestShape;
exports.bootstrapFiles = bootstrapFiles;
exports.matchingBootstrapProfile = matchingBootstrapProfile;
exports.readViewerRequestShape = readViewerRequestShape;
exports.viewerFiles = viewerFiles;
exports.sameViewerProfileState = sameViewerProfileState;

exports.duplicatePlan = duplicatePlan;
exports.repairDuplicates = repairDuplicates;

exports.templateSelection = templateSelection;
exports.readUpgradeRequestShape = readUpgradeRequestShape;
exports.prerequisiteManifest = prerequisiteManifest;
exports.verifyPrerequisiteDeployment = verifyPrerequisiteDeployment;
