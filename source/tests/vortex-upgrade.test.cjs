"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { EventEmitter } = require("node:events");
const { createHash } = require("node:crypto");
const fs = require("node:fs/promises");
const os = require("node:os");
const path = require("node:path");
const { setTimeout: sleep } = require("node:timers/promises");
const {
  gatherGames, watchProfiles, writeSnapshot, readUpgradeRequestShape, prerequisiteManifest, verifyPrerequisiteDeployment,
} = require("../vortex-extension/index.js");

const id = "1".repeat(32);
const oldSource = "PlayerSync-Prerequisites-" + "2".repeat(32);
const newSource = "PlayerSync-Prerequisites-" + id;
const game = "planetcrafter";
const oldManifest = "44fb884b2ec0b4b5ce3860500a269e6f409dbd50c92ea2ffe505ceb55a17af60";
const previousReleaseManifest = "1757a41ef1ebb81b88a5a42de2a84506fd65e74b43b09164175697af86581243";
const labManifest = "ba1c8e41aed4d905350ac372d10c6287680e652a53e282ed9538bdaf925a53cd";
const rc5Manifest = "f5a579afb4e31edc4efc12a297513afa75f678ee9a29a540b801a549bd848bbf";
const rc7Manifest = "1cb944c7a0840ef018544fae2f6452716a67ef88b421664da9f7fc90f2db9b29";
const rc11Manifest = "854443360b4d3ed0e93a9a9515b48434864539a39a9b866d71922d4670a0e2dc";
const nativeManifest = "f3cfaaa3ad8e56ea6f88cff4a4c1c989a302af5558f473e367b11e5f36dfccb0";
const release120Manifest = "2f01f8e7a7718ed8ca5334bce21f60687fddda28f3559e480a1cad84de9b2ed0";
const release121Manifest = "021da66b8d08ec5a1c7cbd1ffbbbe58752c4411ca037150eeb060890b277be47";
const newManifest = "cfffdee3178fc5e53239f87e3a3f0d0a32d2e7ca4692017d07c245ac21f647ca";
const archiveHash = "dd024a59858ebb5250aa195fad2846105d42a757a7112b0521304c2a4fc116cd";
const release121ArchiveHash = "2390e8d1963096ff82df632c4abbff4f893a21106857e24cf2fabff685c489a1";
const release120ArchiveHash = "2aaa8fbfc3e5cda152963e3b7fc8826d562882ae80f119310ada55a5443e2020";
const rc11ArchiveHash = "fa762daee3fe0a304df6bcfea6069cf87af14b91937a3f19bcc6ea6b34ba01bc";
const rc7ArchiveHash = "8f4b577964e32e2ff6761ceb24883100e4e36102faaa9b6c7b0123275e704bee";
const rc5ArchiveHash = "b436f92784babedd702b0d2a3c285d9f2638c04c43e23eb293404f7e85ca2e41";
const legacyArchiveHash = "36f7c778eb54f7e0d48539a71af421acdf9d8a89d7d76992e862bbb0d4efc0b3";
const upgradeClaim = "vortex-upgrade-claim.json";
const upgradeJournal = "vortex-upgrade-journal.json";
const upgradeRequest = "vortex-upgrade-request.json";
const upgradeReceipt = `vortex-upgrade-receipt-${id}.json`;
const upgradeResult = "vortex-upgrade-result.json";
const upgradeSupport = "vortex-upgrade-support.json";
const bridge = "BepInEx/plugins/Local-PlayerSync/PlayerSyncPlugin.dll";

function request(scope = "a".repeat(32), now = Date.now(), manifest = oldManifest) {
  return {
    schema: 2, id, scope, game_id: game, profile_id: "active", instance: "vortex",
    expires_ms: now + 14_000,
    source: oldSource, manifest, sha256: archiveHash, size: 15791809,
  };
}

function legacyRequest(scope, now) {
  return { ...request(scope, now), schema: 1, sha256: legacyArchiveHash, size: 15791937 };
}

function terminalResult(claim, useNew) {
  const result = { schema: claim.schema, id, status: useNew ? "settled" : "rolled-back",
    updated_ms: Date.now() - 30_000 };
  if (claim.schema === 2) {
    result.manifest = claim.manifest;
    result.profile = claim.profile_id;
  }
  if (useNew) result.source = newSource;
  return result;
}

test("accepts only the verified sources for the production upgrade", () => {
  const now = Date.now();
  const valid = request(undefined, now);
  assert.deepEqual(readUpgradeRequestShape(valid, now), valid);
  const lab = request(undefined, now, labManifest);
  assert.deepEqual(readUpgradeRequestShape(lab, now), lab);
  const previousRelease = request(undefined, now, previousReleaseManifest);
  assert.deepEqual(readUpgradeRequestShape(previousRelease, now), previousRelease);
  const rc5 = request(undefined, now, rc5Manifest);
  assert.deepEqual(readUpgradeRequestShape(rc5, now), rc5);
  const rc7 = request(undefined, now, rc7Manifest);
  assert.deepEqual(readUpgradeRequestShape(rc7, now), rc7);
  const rc11 = request(undefined, now, rc11Manifest);
  assert.deepEqual(readUpgradeRequestShape(rc11, now), rc11);
  const native = request(undefined, now, nativeManifest);
  assert.deepEqual(readUpgradeRequestShape(native, now), native);
  const release120 = request(undefined, now, release120Manifest);
  assert.deepEqual(readUpgradeRequestShape(release120, now), release120);
  const release121 = request(undefined, now, release121Manifest);
  assert.deepEqual(readUpgradeRequestShape(release121, now), release121);
  assert.equal(readUpgradeRequestShape(legacyRequest(undefined, now), now), undefined);
  const legacy = legacyRequest(undefined, now);
  assert.deepEqual(readUpgradeRequestShape(legacy, now, true), legacy);
  assert.equal(readUpgradeRequestShape({ ...legacy, manifest: previousReleaseManifest }, now, true), undefined);
  assert.equal(readUpgradeRequestShape({ ...legacy, manifest: rc5Manifest }, now, true), undefined);
  assert.equal(readUpgradeRequestShape({ ...legacy, manifest: rc7Manifest }, now, true), undefined);
  assert.equal(readUpgradeRequestShape({ ...legacy, manifest: rc11Manifest }, now, true), undefined);
  assert.equal(readUpgradeRequestShape({ ...legacy, manifest: nativeManifest }, now, true), undefined);
  for (const mutation of [
    { source: "../" + oldSource }, { source: newSource }, { manifest: newManifest },
    { manifest: "c".repeat(64) }, { sha256: legacyArchiveHash, size: 15791937 },
    { sha256: rc5ArchiveHash, size: 15791932 },
    { sha256: rc7ArchiveHash, size: 15793671 },
    { sha256: rc11ArchiveHash, size: 15793742 },
    { sha256: release120ArchiveHash, size: 15791516 },
    { sha256: release121ArchiveHash, size: 15791518 },
    { sha256: "b".repeat(64) }, { size: 6 }, { loader_id: "loader" },
    { cmd: "anything" }, { schema: 1 }, { schema: 3 }, { expires_ms: now }, { game_id: "other" },
  ]) {
    assert.equal(readUpgradeRequestShape({ ...valid, ...mutation }, now), undefined);
  }
});

async function fixtureFolder(t) {
  const folder = await fs.mkdtemp(path.join(os.tmpdir(), "vortex-upgrade-"));
  t.after(() => fs.rm(folder, { recursive: true, force: true }));
  return folder;
}

function sha(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

test("publishes a complete Vortex receipt without overwriting an existing record", async t => {
  const folder = await fixtureFolder(t);
  const result = terminalResult(request(), true);
  await writeSnapshot(folder, result, () => true, upgradeReceipt);
  const apiDir = path.join(folder, "PlanetCrafterPlayerSync");
  const receipt = path.join(apiDir, upgradeReceipt);
  await assert.rejects(writeSnapshot(folder, { ...result, profile: "another" }, () => true, upgradeReceipt),
    { code: "EEXIST" });
  assert.deepEqual(JSON.parse(await fs.readFile(receipt, "utf8")), result);
  assert.equal((await fs.stat(receipt)).nlink, 1);
  assert.deepEqual(await fs.readdir(apiDir), [upgradeReceipt]);
});

test("binds the exact staged bytes and deployment to Vortex hardlinks", async t => {
  const folder = await fixtureFolder(t);
  const staging = path.join(folder, "staging");
  const gameDir = path.join(folder, "game");
  const bytes = Buffer.from("verified synthetic bridge");
  for (const root of [staging, gameDir]) {
    await fs.mkdir(path.dirname(path.join(root, bridge)), { recursive: true });
  }
  const staged = path.join(staging, bridge);
  const deployed = path.join(gameDir, bridge);
  await fs.writeFile(staged, bytes);
  const pin = sha(bridge + "\t" + bytes.length + "\t" + sha(bytes) + "\n");
  const members = await prerequisiteManifest(staging, pin, 1);
  await fs.copyFile(staged, deployed);
  await assert.rejects(verifyPrerequisiteDeployment(gameDir, members), /did not deploy/);
  await fs.unlink(deployed);
  await fs.link(staged, deployed);
  await verifyPrerequisiteDeployment(gameDir, members);
  const duplicate = path.join(gameDir, "BepInEx/plugins/playersyncplugin.dll");
  await fs.link(staged, duplicate);
  await assert.rejects(verifyPrerequisiteDeployment(gameDir, members), /more than one/);
  await fs.unlink(duplicate);
  await fs.writeFile(path.join(staging, "unexpected.txt"), "extra");
  await assert.rejects(prerequisiteManifest(staging, pin, 1), /Unrecognized/);
  await fs.unlink(path.join(staging, "unexpected.txt"));
  await fs.writeFile(staged, "different");
  await assert.rejects(prerequisiteManifest(staging, pin, 1), /differs/);
});

async function until(predicate, failure) {
  for (let attempt = 0; attempt < 200; attempt++) {
    const result = await predicate();
    if (result) return result;
    await sleep(10);
  }
  assert.fail(failure);
}

async function exists(file) {
  try {
    await fs.access(file);
    return true;
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
    return false;
  }
}

async function runUpgrade(t, fault, recovery, priorManifest = oldManifest) {
  const folder = await fixtureFolder(t);
  const gameDir = path.join(folder, "game");
  const staging = path.join(folder, "staging");
  const apiDir = path.join(folder, "PlanetCrafterPlayerSync");
  const receipt = path.join(apiDir, upgradeReceipt);
  await fs.mkdir(staging);
  await fs.mkdir(apiDir);
  const oldID = "old-vortex-id";
  const newID = "new-vortex-id";
  const other = { enabled: true };
  const mods = {
    [oldID]: { installationPath: oldSource, state: "installed", type: "playersync-prerequisites" },
    other: { installationPath: "other", state: "installed", type: "" },
  };
  const profile = { name: "Existing profile", gameId: game, modState: { [oldID]: { enabled: true }, other } };
  const inactive = { name: "Other profile", gameId: game, modState: { [oldID]: { enabled: true } } };
  const state = {
    app: { instanceId: "vortex" },
    persistent: { profiles: { active: profile, inactive }, mods: { [game]: mods },
      deployment: { needToDeploy: { [game]: false }, purged: {} } },
    settings: {
      gameMode: { discovered: { [game]: { path: gameDir } } },
      profiles: { activeProfileId: "active", nextProfileId: "active" },
    },
    session: { base: { activity: { mods: [] } } },
  };
  const handlers = new Map();
  const watchers = [];
  const snapshots = [];
  const support = [];
  const results = [];
  const deployments = [];
  const toggles = [];
  const events = new EventEmitter();
  const api = {
    getState: () => state, events,
    onAsync: (event, handler) => handlers.set(event, handler),
    onStateChange: (_keys, handler) => watchers.push(handler),
  };
  const targetManifest = recovery?.legacy ? labManifest : newManifest;
  let deployed = priorManifest;
  let savedReceipt;
  let permittedInstaller;
  const onStateChanged = () => watchers.forEach(handler => handler());
  if (recovery) {
    const scope = "a".repeat(32);
    const claim = recovery.legacy ? legacyRequest(scope, Date.now() - 60_000) :
      request(scope, Date.now() - 60_000, priorManifest);
    const useNew = recovery.useNew !== false;
    if (useNew || recovery.journal) {
      mods[newID] = { installationPath: newSource, state: "installed", type: "playersync-prerequisites" };
      profile.modState[newID] = { enabled: useNew };
    }
    profile.modState[oldID] = { enabled: !useNew };
    if (recovery.otherEdit) profile.modState.other = { enabled: false };
    deployed = useNew ? targetManifest : priorManifest;
    if (recovery.claim !== false) {
      await fs.writeFile(path.join(apiDir, upgradeClaim), JSON.stringify(claim));
    }
    if (recovery.journal) {
      const journal = {
        schema: recovery.legacy || 3, id: recovery.corrupt ? "bad-record" : id,
        instance: "vortex", profile_id: "active",
        old_source: oldSource, new_source: newSource, old_mod: oldID, new_mod: newID,
        phase: "switching", before_enabled_sha256: sha(JSON.stringify([oldID, "other"])),
      };
      if (journal.schema >= 2) Object.assign(journal, { owner_pid: process.pid + 1, scope, game_id: game });
      if (journal.schema === 3) Object.assign(journal, {
        old_manifest: recovery.wrongPrior ? (priorManifest === oldManifest ? labManifest : oldManifest) : priorManifest,
        new_manifest: recovery.wrongTarget ? labManifest : targetManifest,
      });
      await fs.writeFile(path.join(apiDir, upgradeJournal), JSON.stringify(journal));
    }
    if (recovery.terminal) {
      const result = terminalResult(claim, useNew);
      if (recovery.wrongProfile) result.profile = "inactive";
      await fs.writeFile(path.join(apiDir, upgradeResult), JSON.stringify(result));
    }
    if (recovery.receipt) {
      savedReceipt = JSON.stringify(terminalResult(claim, true));
      await fs.writeFile(receipt, savedReceipt);
    }
    if (recovery.template) {
      const template = { schema: 1, updated_ms: Date.now() - 60_000, instance: "vortex",
        profile: "active", scope, mods: [
          { id: oldID, folder: oldSource, version: "" },
          { id: "other", folder: "other", version: "" },
        ],
      };
      await fs.writeFile(path.join(apiDir, "vortex-template.json"), JSON.stringify(template));
    }
  }
  if (fault === "foreign-receipt" || fault === "linked-receipt") {
    const existing = terminalResult(request(undefined, undefined, priorManifest), true);
    if (fault === "foreign-receipt") existing.profile = "inactive";
    savedReceipt = JSON.stringify(existing);
    const existingPath = fault === "linked-receipt" ? path.join(staging, "linked.json") : receipt;
    await fs.writeFile(existingPath, savedReceipt);
    if (fault === "linked-receipt") await fs.link(existingPath, receipt);
  }
  events.on("import-downloads", (files, callback) => {
    assert.deepEqual(files, [path.join(apiDir, newSource + ".zip")]);
    callback(["download-id"]);
  });
  events.on("start-install-download", (download, options, done) => {
    assert.equal(download, "download-id");
    assert.equal(permittedInstaller?.id, id);
    assert.equal(options.allowAutoEnable, false);
    assert.equal(options.profileId, "active");
    assert.equal(options.forceInstaller, "playersync-prerequisites");
    mods[newID] = { installationPath: newSource, state: "installed", type: "playersync-prerequisites" };
    if (fault === "auto-enable") {
      profile.modState = { ...profile.modState, [newID]: { enabled: true } };
      onStateChanged();
    }
    done(null, newID);
  });
  events.on("deploy-mods", (done, profileID) => {
    deployments.push(profileID);
    assert.equal(profileID, "active");
    if (fault === "timeout" && deployments.length === 1) return;
    if (fault === "rollback" && deployments.length === 1) {
      done(new Error("simulated deployment error"));
      return;
    }
    void (async () => {
      await handlers.get("will-deploy")(profileID);
      deployed = profile.modState[newID]?.enabled ? targetManifest : priorManifest;
      await handlers.get("did-deploy")(profileID);
      onStateChanged();
      done(null);
    })().catch(done);
  });
  const audit = [];
  let verificationReads = 0;
  const stop = watchProfiles(api, folder, (_severity, label, metadata) => audit.push({ label, metadata }), {
    gather: (next, deployment) => gatherGames(next, deployment, async () => true, () => staging),
    write: async (_folder, snapshot, current, filename) => {
      if (current() && !filename) snapshots.push(snapshot);
      if (current() && filename === upgradeSupport) support.push(snapshot);
      return current();
    },
    writeHostResult: async (_folder, payload, current, name) => {
      if (name === upgradeReceipt && current()) {
        assert.equal(payload.schema, 2);
        assert.equal(payload.status, "settled");
        assert.equal(payload.profile, "active");
        assert.equal(payload.manifest, priorManifest);
        assert.equal(payload.source, newSource);
        if (fault !== "missing-receipt") await fs.writeFile(receipt, JSON.stringify(payload), { flag: "wx" });
      }
      if (name === upgradeResult && current()) {
        if (payload.status !== "accepted") {
          if (!recovery || recovery.claim !== false) assert.equal(await exists(path.join(apiDir, upgradeClaim)), true);
          if (recovery?.journal || (!recovery && ["settled", "rolled-back"].includes(payload.status))) {
            assert.equal(await exists(path.join(apiDir, upgradeJournal)), true);
          }
        }
        if (payload.schema === 2 && payload.status === "settled") {
          assert.deepEqual(JSON.parse(await fs.readFile(receipt, "utf8")), payload);
        }
        await fs.writeFile(path.join(apiDir, name), JSON.stringify(payload));
        results.push(payload);
      }
      return current();
    },
    stagingFor: () => staging, requestMS: 10, hostWaitMS: 55, isGameFile: async () => true,
    bootstrapActions: {
      setModsEnabled: async (_api, profileID, ids, enabled, options) => {
        assert.equal(profileID, "active");
        assert.equal(options.allowAutoDeploy, false);
        assert.equal(ids.length, 1);
        assert.equal(await exists(path.join(apiDir, upgradeJournal)), true);
        toggles.push([ids[0], enabled]);
        profile.modState = { ...profile.modState, [ids[0]]: { enabled } };
        onStateChanged();
      },
    },
    approveInstaller: permitted => { permittedInstaller = permitted; },
    upgradeEnabled: true,
    verifyUpgradeArchive: async () => path.join(apiDir, newSource + ".zip"),
    verifyUpgradeStaging: async (source, manifest) => {
      verificationReads++;
      assert.equal(path.dirname(source), staging);
      const expected = path.basename(source) === oldSource ? priorManifest : targetManifest;
      assert.equal(manifest, expected);
      if (fault === "bad-source" && path.basename(source) === oldSource) throw new Error("Source differs");
      return manifest;
    },
    verifyUpgradeDeployed: async (root, manifest) => {
      assert.equal(root, gameDir);
      assert.equal(deployed, manifest);
    },
  });
  t.after(stop);
  const heartbeat = await until(() => support.at(-1), "Vortex must publish upgrade support");
  assert.deepEqual(heartbeat, { schema: 2, updated_ms: heartbeat.updated_ms, manifest: newManifest });
  if (recovery) {
    await until(() => snapshots.at(-1)?.games.find(row => row.host_busy), "an interrupted operation must block launch");
    assert.deepEqual(results, []);
    assert.equal(verificationReads, 0);
  }
  await handlers.get("will-deploy")("active");
  await handlers.get("did-deploy")("active");
  onStateChanged();
  if (recovery) {
    if (recovery.expected) {
      const result = await until(() => results.at(-1), "recovery should classify the confirmed deployment");
      assert.equal(result.status, recovery.expected);
      assert.equal(result.schema, recovery.legacy ? 1 : 2);
      if (result.schema === 2) {
        assert.equal(result.profile, "active");
        assert.equal(result.manifest, priorManifest);
      }
      if (result.status === "settled") assert.equal(result.source, newSource);
      if (recovery.receipt) assert.equal(await fs.readFile(receipt, "utf8"), savedReceipt);
      await until(async () => !await exists(path.join(apiDir, upgradeClaim)) &&
        !await exists(path.join(apiDir, upgradeJournal)), "recovery records should be released");
      assert.equal(verificationReads, 1);
    } else {
      await until(() => audit.find(entry => entry.metadata?.recovery_deferred), "unsafe recovery must be reported");
      assert.equal(await exists(path.join(apiDir, upgradeClaim)), recovery.claim !== false);
      assert.equal(await exists(path.join(apiDir, upgradeJournal)), Boolean(recovery.journal));
      assert.equal(verificationReads, 0);
      assert.deepEqual(results, []);
    }
    assert.deepEqual(toggles, []);
    assert.deepEqual(deployments, []);
    assert.equal(inactive.modState[oldID].enabled, true);
    stop();
    return;
  }
  const snapshot = await until(() => snapshots.at(-1)?.games.find(
    row => row.deployed_id === "active" && !row.host_busy,
  ), "the existing deployment should be published");
  const incoming = request(snapshot.host_scope, undefined, priorManifest);
  if (fault === "bad-request") incoming.manifest = "a".repeat(64);
  await fs.writeFile(path.join(apiDir, upgradeRequest), fault === "bad-json" ? "{" : JSON.stringify(incoming));
  if (fault === "bad-request" || fault === "bad-json") {
    const refusal = await until(() => audit.find(entry => entry.metadata?.invalid_requests), "invalid request should be recorded");
    assert.equal(refusal.metadata.invalid_requests, 1);
    assert.deepEqual(results, []);
    assert.deepEqual(toggles, []);
    assert.deepEqual(deployments, []);
    assert.equal(await exists(path.join(apiDir, upgradeClaim)), false);
    assert.equal(verificationReads, 0);
    stop();
    return;
  }
  const result = await until(() => results.find(row => row.status !== "accepted"), "upgrade result should settle");
  assert.equal(result.id, id);
  assert.equal(result.schema, 2);
  assert.equal(result.manifest, priorManifest);
  assert.equal(result.profile, "active");
  if (fault === "bad-source") {
    assert.deepEqual(results.map(row => row.status), ["failed"]);
    assert.deepEqual(toggles, []);
    assert.deepEqual(deployments, []);
    assert.equal(await exists(receipt), false);
    await until(async () => !await exists(path.join(apiDir, upgradeClaim)), "the refused claim should be released");
    stop();
    return;
  }
  assert.deepEqual(results.map(row => row.status), ["accepted", result.status]);
  assert.equal(state.settings.profiles.activeProfileId, "active");
  assert.equal(profile.modState.other, other);
  assert.deepEqual(inactive.modState, { [oldID]: { enabled: true } });
  assert.equal(Object.keys(mods).length, 3);
  if (["timeout", "auto-enable", "missing-receipt", "foreign-receipt", "linked-receipt"].includes(fault)) {
    assert.equal(result.status, "review");
    assert.equal(await exists(path.join(apiDir, upgradeClaim)), true);
    assert.equal(await exists(path.join(apiDir, upgradeJournal)), fault !== "auto-enable");
    const current = await until(() => snapshots.at(-1)?.games.find(row => row.host_busy), "review must block launches");
    assert.equal(current.active_id, "active");
    assert.equal(deployments.length, fault === "auto-enable" ? 0 : 1);
    if (savedReceipt) assert.equal(await fs.readFile(receipt, "utf8"), savedReceipt);
    if (fault === "missing-receipt") assert.equal(await exists(receipt), false);
    if (fault === "auto-enable") assert.deepEqual(toggles, []);
    if (fault === "timeout") {
      await handlers.get("will-deploy")("active");
      await handlers.get("did-deploy")("active");
      onStateChanged();
      await until(() => audit.find(entry => entry.metadata?.recovery_deferred), "same-process recovery must be deferred");
      assert.equal(await exists(path.join(apiDir, upgradeClaim)), true);
      assert.equal(await exists(path.join(apiDir, upgradeJournal)), true);
      assert.deepEqual(results.map(row => row.status), ["accepted", "review"]);
    }
  } else {
    await until(async () => !await exists(path.join(apiDir, upgradeClaim)) &&
      !await exists(path.join(apiDir, upgradeJournal)), "the upgrade records should be released");
    assert.equal(await exists(path.join(apiDir, upgradeJournal)), false);
    if (fault === "rollback") {
      assert.equal(result.status, "rolled-back");
      assert.equal(profile.modState[oldID].enabled, true);
      assert.equal(profile.modState[newID].enabled, false);
      assert.equal(deployed, priorManifest);
      assert.equal(await exists(receipt), false);
      assert.deepEqual(toggles, [[oldID, false], [newID, true], [newID, false], [oldID, true]]);
      assert.equal(deployments.length, 2);
    } else {
      assert.equal(result.status, "settled");
      assert.equal(result.source, newSource);
      assert.equal(profile.modState[oldID].enabled, false);
      assert.equal(profile.modState[newID].enabled, true);
      assert.equal(deployed, targetManifest);
      assert.deepEqual(JSON.parse(await fs.readFile(receipt, "utf8")), result);
      assert.deepEqual(toggles, [[oldID, false], [newID, true]]);
      assert.equal(deployments.length, 1);
    }
  }
  stop();
}

test("upgrades only the active Vortex profile", t => runUpgrade(t));
test("upgrades the verified private 1.1.6 package", t => runUpgrade(t, "", undefined, labManifest));
test("upgrades the verified native invite 1.1.6 package", t => runUpgrade(t, "", undefined, nativeManifest));
test("upgrades the published 1.2.0 package to 1.2.2", t => runUpgrade(t, "", undefined, release120Manifest));
test("upgrades the published 1.2.1 package to 1.2.2", t => runUpgrade(t, "", undefined, release121Manifest));
test("upgrades the published 1.1.5 package", t => runUpgrade(t, "", undefined, previousReleaseManifest));
test("upgrades the verified release candidate 5 package", t => runUpgrade(t, "", undefined, rc5Manifest));
test("upgrades the verified release candidate 7 package", t => runUpgrade(t, "", undefined, rc7Manifest));
test("records an unrecognized source before claiming or deploying anything", t => runUpgrade(t, "bad-request"));
test("records malformed upgrade data before claiming or deploying anything", t => runUpgrade(t, "bad-json"));
test("rejects staging that differs from the claimed source", t => runUpgrade(t, "bad-source", undefined, labManifest));
test("restores and redeploys the old package on a reported deployment failure", t => runUpgrade(t, "rollback"));
test("rolls back to the selected private source package", t => runUpgrade(t, "rollback", undefined, labManifest));
test("retains recovery records while Vortex may still be deploying", t => runUpgrade(t, "timeout"));
test("blocks deployment if Vortex enabled a package during staging", t => runUpgrade(t, "auto-enable"));
test("classifies a verified switch after Vortex restarts before writing its result", t =>
  runUpgrade(t, "", { journal: true, expected: "settled" }));
test("finishes recovery after the claim was released and the journal remained", t =>
  runUpgrade(t, "", { journal: true, claim: false, terminal: true, expected: "settled" }));
test("recovers an old-only claim using the original published profile and deployment", t =>
  runUpgrade(t, "", { useNew: false, template: true, expected: "rolled-back" }));
test("recovers a new-only claim only with a matching terminal result", t =>
  runUpgrade(t, "", { template: true, terminal: true, expected: "settled" }));
test("leaves a new-only claim unresolved without a terminal result", t =>
  runUpgrade(t, "", { template: true }));
test("leaves a malformed recovery journal unresolved", t =>
  runUpgrade(t, "", { journal: true, corrupt: true }));
test("leaves recovery pending when unrelated enabled mods changed", t =>
  runUpgrade(t, "", { journal: true, otherEdit: true }));
test("recovers the previous journal format using its one verified legacy target", t =>
  runUpgrade(t, "", { journal: true, legacy: 2, expected: "settled" }));
test("completes an orphaned legacy journal with a matching legacy receipt", t =>
  runUpgrade(t, "", { journal: true, legacy: 1, claim: false, terminal: true, expected: "settled" }));
test("recovers a journal-only rollback to the verified private source", t =>
  runUpgrade(t, "", { journal: true, claim: false, terminal: true, useNew: false, expected: "rolled-back" }, labManifest));
test("rejects a production journal that disagrees with the claimed source", t =>
  runUpgrade(t, "", { journal: true, wrongPrior: true }, labManifest));
test("rejects a production journal with a legacy target", t =>
  runUpgrade(t, "", { journal: true, wrongTarget: true }));
test("rejects a terminal result for the wrong profile", t =>
  runUpgrade(t, "", { journal: true, claim: false, terminal: true, wrongProfile: true }));
test("reuses the settled production receipt after a restart", t =>
  runUpgrade(t, "", { journal: true, receipt: true, expected: "settled" }, labManifest));
test("reuses the receipt of a settled upgrade from 1.1.5 after a restart", t =>
  runUpgrade(t, "", { journal: true, receipt: true, expected: "settled" }, previousReleaseManifest));
test("reuses the receipt of a settled upgrade from release candidate 5 after a restart", t =>
  runUpgrade(t, "", { journal: true, receipt: true, expected: "settled" }, rc5Manifest));
test("reuses the receipt of a settled upgrade from release candidate 7 after a restart", t =>
  runUpgrade(t, "", { journal: true, receipt: true, expected: "settled" }, rc7Manifest));
test("requires a readable receipt before releasing a successful switch", t => runUpgrade(t, "missing-receipt"));
test("defers recovery when a receipt belongs to another profile", t => runUpgrade(t, "foreign-receipt"));
test("defers recovery when the receipt is linked to another file", t => runUpgrade(t, "linked-receipt"));
