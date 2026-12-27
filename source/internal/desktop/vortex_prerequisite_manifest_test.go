package desktop

import (
	"bytes"
	"maps"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func TestVortexPrerequisiteDigestUsesCanonicalManifest(t *testing.T) {
	files := map[string][]byte{
		"a.dll":             []byte("z"),
		".doorstop_version": []byte("x"),
		"A.dll":             []byte("y\n"),
	}
	// Independently calculated from the three filename, size and digest lines.
	const want = "710d94d4eee0c4b2f8df250d246865f99e96908a283011fb8b103f53325c279b"
	if got := vortexPrerequisiteDigest(files); got != want {
		t.Fatalf("canonical manifest digest = %s, want %s", got, want)
	}
}

func TestVortexPrerequisiteSourceRequiresExactVerifiedBuild(t *testing.T) {
	old, ok := knownVortexPrerequisiteSource(vortexPrerequisiteOldBridgeSHA)
	if !ok || !old.knownSource() || old.version != "1.1.1" || old.manifest != vortexPrerequisiteOldManifest {
		t.Fatal("verified 1.1.1 should be a source")
	}
	previousRelease, ok := knownVortexPrerequisiteSource(vortexPrerequisite115BridgeSHA)
	if !ok || !previousRelease.knownSource() || previousRelease.version != "1.1.5" ||
		previousRelease.manifest != vortexPrerequisite115Manifest ||
		!previousRelease.matchesPin(packItem{Version: "1.1.5", SHA256: vortexPrerequisite115BridgeSHA}) ||
		previousRelease.matchesPin(packItem{Version: "1.1.1", SHA256: vortexPrerequisite115BridgeSHA}) ||
		previousRelease.matchesPin(packItem{Version: "1.1.5", SHA256: vortexPrerequisiteOldBridgeSHA}) {
		t.Fatal("verified 1.1.5 should be a source bound to its exact bridge")
	}
	lab, ok := knownVortexPrerequisiteSource(vortexPrerequisiteLabBridgeSHA)
	if !ok || !lab.knownSource() || lab.version != "1.1.6" || lab.manifest != vortexPrerequisiteLabManifest ||
		old == lab || old.bridgeSHA == lab.bridgeSHA || old.manifest == lab.manifest {
		t.Fatal("verified private 1.1.6 should be a different source")
	}
	rc5, ok := knownVortexPrerequisiteSource(vortexPrerequisiteRC5BridgeSHA)
	if !ok || !rc5.knownSource() || rc5.version != "1.1.6" || rc5.manifest != vortexPrerequisiteRC5Manifest ||
		!rc5.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteRC5BridgeSHA}) ||
		rc5.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteLabBridgeSHA}) ||
		rc5.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteNewBridgeSHA}) ||
		rc5.matchesPin(packItem{Version: "1.1.5", SHA256: vortexPrerequisiteRC5BridgeSHA}) {
		t.Fatal("release candidate 5 should match only its exact source manifest and bridge pin")
	}
	rc7, ok := knownVortexPrerequisiteSource(vortexPrerequisiteRC7BridgeSHA)
	if !ok || !rc7.knownSource() || rc7.version != "1.1.6" || rc7.manifest != vortexPrerequisiteRC7Manifest ||
		!rc7.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteRC7BridgeSHA}) ||
		rc7.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteRC5BridgeSHA}) ||
		rc7.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteNewBridgeSHA}) ||
		rc7.matchesPin(packItem{Version: "1.1.5", SHA256: vortexPrerequisiteRC7BridgeSHA}) {
		t.Fatal("release candidate 7 should match only its exact source manifest and bridge pin")
	}
	rc11, ok := knownVortexPrerequisiteSource(vortexPrerequisiteRC11BridgeSHA)
	if !ok || !rc11.knownSource() || rc11.version != "1.1.6" || rc11.manifest != vortexPrerequisiteRC11Manifest ||
		!rc11.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteRC11BridgeSHA}) ||
		rc11.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteNewBridgeSHA}) ||
		rc11.matchesPin(packItem{Version: "1.1.5", SHA256: vortexPrerequisiteRC11BridgeSHA}) {
		t.Fatal("release candidate 11 should match only its exact source manifest and bridge pin")
	}
	native, ok := knownVortexPrerequisiteSource(vortexPrerequisiteNativeBridgeSHA)
	if !ok || !native.knownSource() || native.version != "1.1.6" || native.manifest != vortexPrerequisiteNativeManifest ||
		!native.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteNativeBridgeSHA}) ||
		native.matchesPin(packItem{Version: DesktopVersion, SHA256: vortexPrerequisiteNativeBridgeSHA}) ||
		native.matchesPin(packItem{Version: "1.1.6", SHA256: vortexPrerequisiteNewBridgeSHA}) {
		t.Fatal("the native invite build should match only its exact prior manifest and bridge pin")
	}
	release120, ok := knownVortexPrerequisiteSource(vortexPrerequisite120BridgeSHA)
	if !ok || !release120.knownSource() || release120.version != "1.2.0" ||
		release120.manifest != vortexPrerequisite120Manifest ||
		!release120.matchesPin(packItem{Version: "1.2.0", SHA256: vortexPrerequisite120BridgeSHA}) ||
		release120.matchesPin(packItem{Version: DesktopVersion, SHA256: vortexPrerequisite120BridgeSHA}) ||
		release120.matchesPin(packItem{Version: "1.2.0", SHA256: vortexPrerequisiteNewBridgeSHA}) {
		t.Fatal("the published 1.2.0 build should match only its exact prior manifest and bridge pin")
	}
	release121, ok := knownVortexPrerequisiteSource(vortexPrerequisite121BridgeSHA)
	if !ok || !release121.knownSource() || release121.version != "1.2.1" ||
		release121.manifest != vortexPrerequisite121Manifest ||
		!release121.matchesPin(packItem{Version: "1.2.1", SHA256: vortexPrerequisite121BridgeSHA}) ||
		release121.matchesPin(packItem{Version: DesktopVersion, SHA256: vortexPrerequisite121BridgeSHA}) ||
		release121.matchesPin(packItem{Version: "1.2.1", SHA256: vortexPrerequisiteNewBridgeSHA}) {
		t.Fatal("the published 1.2.1 build should match only its exact prior manifest and bridge pin")
	}
	for _, invalid := range []vortexPrerequisiteBuild{
		{DesktopVersion, vortexPrerequisiteNewBridgeSHA, vortexPrerequisiteNewManifest},
		{"1.1.6", strings.Repeat("a", 64), vortexPrerequisiteLabManifest},
		{old.version, old.bridgeSHA, lab.manifest},
		{lab.version, old.bridgeSHA, old.manifest},
		{previousRelease.version, previousRelease.bridgeSHA, lab.manifest},
		{previousRelease.version, old.bridgeSHA, previousRelease.manifest},
		{lab.version, previousRelease.bridgeSHA, previousRelease.manifest},
		{rc5.version, rc5.bridgeSHA, vortexPrerequisiteNewManifest},
		{rc5.version, rc5.bridgeSHA, lab.manifest},
		{rc5.version, lab.bridgeSHA, rc5.manifest},
		{rc7.version, rc7.bridgeSHA, vortexPrerequisiteNewManifest},
		{rc7.version, rc7.bridgeSHA, rc5.manifest},
		{rc7.version, rc5.bridgeSHA, rc7.manifest},
		{rc11.version, rc11.bridgeSHA, vortexPrerequisiteNewManifest},
		{rc11.version, rc11.bridgeSHA, rc7.manifest},
		{rc11.version, rc7.bridgeSHA, rc11.manifest},
		{release120.version, release120.bridgeSHA, vortexPrerequisiteNewManifest},
		{release120.version, vortexPrerequisiteNewBridgeSHA, release120.manifest},
		{DesktopVersion, release120.bridgeSHA, release120.manifest},
		{release121.version, release121.bridgeSHA, vortexPrerequisiteNewManifest},
		{release121.version, vortexPrerequisiteNewBridgeSHA, release121.manifest},
		{DesktopVersion, release121.bridgeSHA, release121.manifest},
	} {
		if invalid.knownSource() {
			t.Fatalf("unrecognized version, DLL and manifest tuple was accepted: %+v", invalid)
		}
	}
}

func TestVortexPrerequisiteUpdateManifestAndDeployment(t *testing.T) {
	const packageSource = "PlayerSync-Prerequisites-00112233445566778899aabbccddeeff"
	const loader = "BepInEx/core/BepInEx.dll"
	old := map[string][]byte{
		vortexPrerequisiteBridge: []byte("previous bridge"),
		loader:                   []byte("loader"),
		".doorstop_version":      []byte("4.5.0"),
	}
	newBridge := []byte("next bridge")
	next := maps.Clone(old)
	next[vortexPrerequisiteBridge] = newBridge
	prior, target := vortexPrerequisiteDigest(old), vortexPrerequisiteDigest(next)
	for _, tc := range []struct {
		name        string
		want        string
		targetProof bool
	}{
		{name: "match"},
		{name: "extra file", want: "extra"},
		{name: "empty directory", want: "extra"},
		{name: "modified loader", want: "differs from the verified build"},
		{name: "modified target", want: "differs from the verified target build"},
		{name: "wrong reviewed bridge", want: "differs from the reviewed Vortex prerequisite package"},
		{name: "unlinked deployed loader", want: "did not deploy all files"},
		{name: "wrong staged owner", want: "different staged path"},
		{name: "not deployed", want: "Deploy the active"},
		{name: "aliased staging files", want: "extra"},
		{name: "orphaned deployment record", want: "unexpected Vortex deployment records"},
		{name: "target with unrelated mod", targetProof: true},
		{name: "target still previous package", want: "differs from the verified build", targetProof: true},
		{name: "target extra file", want: "extra", targetProof: true},
		{name: "target wrong package", want: "does not belong", targetProof: true},
		{name: "target stale deployment", want: "Deploy the active", targetProof: true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			gameDir, staging := t.TempDir(), t.TempDir()
			profile := vortexGameProfiles{
				Path: gameDir, StagingPath: staging, GameID: "planetcrafter", Instance: "vortex-test",
				ActiveID: "active", DeployedID: "active",
			}
			game, err := os.OpenRoot(gameDir)
			if err != nil {
				t.Fatal(err)
			}
			defer game.Close()
			source := packageSource
			if tc.name == "target wrong package" {
				source = "other-mod"
			}
			pack := filepath.Join(staging, source)
			contents := old
			if tc.targetProof && tc.name != "target still previous package" {
				contents = next
			}
			create := func(path string, data []byte) {
				t.Helper()
				if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
					t.Fatal(err)
				}
				if err := os.WriteFile(path, data, 0600); err != nil {
					t.Fatal(err)
				}
			}
			var items []map[string]string
			for name, data := range contents {
				member := filepath.FromSlash(name)
				staged, deployed := filepath.Join(pack, member), filepath.Join(gameDir, member)
				create(staged, data)
				if err := os.MkdirAll(filepath.Dir(deployed), 0700); err != nil {
					t.Fatal(err)
				}
				if tc.name == "unlinked deployed loader" && name == loader {
					create(deployed, data)
				} else if err := os.Link(staged, deployed); err != nil {
					t.Fatal(err)
				}
				owner := source
				if tc.name == "wrong staged owner" && name == loader {
					owner = "other-mod"
				}
				items = append(items, map[string]string{"source": owner, "relPath": name})
			}
			if tc.name == "orphaned deployment record" {
				items = append(items, map[string]string{"source": source, "relPath": "BepInEx/plugins/extra.dll"})
			}
			if tc.name == "target with unrelated mod" {
				const extra = "BepInEx/plugins/extra.dll"
				member := filepath.FromSlash(extra)
				staged := filepath.Join(staging, "other-mod", member)
				create(staged, []byte("unrelated mod"))
				if err := os.Link(staged, filepath.Join(gameDir, member)); err != nil {
					t.Fatal(err)
				}
				items = append(items, map[string]string{"source": "other-mod", "relPath": extra})
			}
			writeVortexTestJSON(t, filepath.Join(gameDir, "vortex.deployment.test.json"), map[string]any{
				"version": 1, "instance": profile.Instance, "gameId": profile.GameID,
				"targetPath": gameDir, "stagingPath": staging, "deploymentMethod": "hardlink_activator",
				"files": items,
			})
			wantTarget := target
			switch tc.name {
			case "extra file", "target extra file":
				create(filepath.Join(pack, "extra.dll"), []byte("extra"))
			case "empty directory":
				if err := os.Mkdir(filepath.Join(pack, "empty"), 0700); err != nil {
					t.Fatal(err)
				}
			case "modified loader":
				create(filepath.Join(pack, filepath.FromSlash(loader)), []byte("changed"))
			case "modified target":
				wantTarget = prior
			case "not deployed", "target stale deployment":
				profile.DeployedID = "other"
			case "aliased staging files":
				member := filepath.Join(pack, filepath.FromSlash(loader))
				if err := os.Remove(member); err != nil {
					t.Fatal(err)
				}
				if err := os.Link(filepath.Join(pack, ".doorstop_version"), member); err != nil {
					t.Fatal(err)
				}
			}
			var owner string
			var files map[string][]byte
			if tc.targetProof {
				owner, files, err = readVerifiedVortexPrerequisitePackage(game, profile, len(old), target)
			} else {
				build := vortexPrerequisiteBuild{"1.1.1", setupDigest(old[vortexPrerequisiteBridge]), prior}
				if tc.name == "wrong reviewed bridge" {
					build.bridgeSHA = setupDigest(newBridge)
				}
				owner, files, err = planVortexPrerequisiteUpdate(game, profile, newBridge, len(old), build, wantTarget)
			}
			if tc.want != "" {
				if err == nil || !strings.Contains(err.Error(), tc.want) || owner != "" || files != nil {
					t.Fatalf("expected %q failure without a replacement, got %q and %v", tc.want, owner, err)
				}
				if strings.Contains(err.Error(), gameDir) || strings.Contains(err.Error(), staging) {
					t.Fatalf("error exposed local paths: %s", err)
				}
				return
			}
			if err != nil || owner != source || !maps.EqualFunc(files, next, bytes.Equal) {
				t.Fatalf("expected verified replacement of the bridge only, got %q and %v", owner, err)
			}
			for _, prefix := range []string{pack, gameDir} {
				data, err := os.ReadFile(filepath.Join(prefix, filepath.FromSlash(vortexPrerequisiteBridge)))
				if err != nil || !bytes.Equal(data, contents[vortexPrerequisiteBridge]) {
					t.Fatalf("update planning wrote to a bridge: %v", err)
				}
			}
		})
	}
}

func TestVortexPrerequisiteTreeRejectsRedirectsAndCaseCollisions(t *testing.T) {
	for _, kind := range []string{"link", "case collision"} {
		t.Run(kind, func(t *testing.T) {
			path := t.TempDir()
			original := filepath.Join(path, "name.dll")
			if err := os.WriteFile(original, []byte("contents"), 0600); err != nil {
				t.Fatal(err)
			}
			switch kind {
			case "link":
				if err := os.Symlink(original, filepath.Join(path, "link.dll")); err != nil {
					t.Skipf("could not create fixture symlink: %v", err)
				}
			case "case collision":
				if runtime.GOOS == "windows" {
					t.Skip("Windows does not ordinarily permit duplicate names that differ only in case")
				}
				if err := os.WriteFile(filepath.Join(path, "NAME.dll"), []byte("another file"), 0600); err != nil {
					t.Fatal(err)
				}
			}
			root, err := os.OpenRoot(path)
			if err != nil {
				t.Fatal(err)
			}
			defer root.Close()
			if files, err := readVortexPrerequisiteTree(root, 2); err == nil || files != nil {
				t.Fatalf("accepted %s", kind)
			}
		})
	}
}
