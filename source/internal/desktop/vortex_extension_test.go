package desktop

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func vortexConnectorFixture(t *testing.T, folder string) (string, vortexConnectorInstallation) {
	t.Helper()
	plugins := filepath.Join(t.TempDir(), "plugins")
	writeVortexConnectorFixture(t, plugins, folder)
	installed, err := findVortexConnector(plugins)
	if err != nil {
		t.Fatal(err)
	}
	return plugins, installed
}

func writeVortexConnectorFixture(t *testing.T, plugins, folder string) {
	t.Helper()
	path := filepath.Join(plugins, folder)
	if err := os.MkdirAll(path, 0700); err != nil {
		t.Fatal(err)
	}
	for name, data := range map[string]string{
		vortexConnectorIndex: "const synthetic = 1;\n",
		vortexConnectorInfo:  `{"name":"Planet Crafter Player Sync Profiles","author":"supere989","version":"0.0.1"}`,
	} {
		if err := os.WriteFile(filepath.Join(path, name), []byte(data), 0600); err != nil {
			t.Fatal(err)
		}
	}
}

func TestVortexConnectorRefusesMixedReleases(t *testing.T) {
	releases := map[string]vortexConnectorHashes{
		"0.3.4": {
			"a80665caf60d24aeb4a0e6ea361502001f08a561c8c73834a050a9c8cf1ca2b4",
			"bec66d0c88c6a8175de15bf0c5947c1c99281b31ed6555c07d47aef5550442dc",
		},
		"0.3.6": {
			"31e36e721fef3a6426bd660765ec60c35343d13d161b1c262fe90ab846e64ed3",
			"cad0123eed033ccd1cb7708460b50650459d72d55ff297b2c9b55663147ff664",
		},
		"0.3.7": {
			"cece4fb5396e73e9192104d26eab76d88f7083ea977e824fd594555556c1fc50",
			"b8610a9130187bdd5ccc410b31942aac1f9e55d1cb33a0d04e44792df526280b",
		},
		"0.3.8": {
			"f66d4605437c7562c450106ed372c4b824f1ba900718e5dcc39c888850098b42",
			"47cf568fb301576136cae917e3aabc20af2e96e4225bd939be60dcd087c04a4f",
		},
		"0.3.9": {
			"71434ca0a65e9ddf3587403b00053d6f8c65e7f53b3c82619d42d7d1e7637552",
			"f5665fb0fcea6ca58535fa93e1e75e0c860bce4f484ed6dc8eaaa4ba5eeb899f",
		},
		"0.3.10": {
			"31736dbdacd0fed191fc91555ddacebc1e868e3357552d515411121aa27d2e54",
			"a080a8f8409fb71f79abd482b33f0f109e02fb7667ecc934e79e73ecb6460bbf",
		},
		"0.3.11": {
			"c8fceb1fd45a755ea9e20e0f17b5e5ee80d1dfd744243c9ab3efc4bfc8baa7be",
			"b6b0e5c2e92a1b2c172551aefd206151bc664eadb05cdda21771c8b39f69f263",
		},
		"0.3.12": {
			"613e2cb022040928efc03f3102c128bd7ef1e4b672cdb9a948fd62fa681d7ac9",
			"d071427343a346601148ebdec88c952c35f35c7260e11e6888427475d89fb2dc",
		},
	}
	for indexVersion, script := range releases {
		for infoVersion, manifest := range releases {
			t.Run(indexVersion+"/"+infoVersion, func(t *testing.T) {
				pair := vortexConnectorHashes{script.index, manifest.info}
				if pair.recognizedOld() != (indexVersion == infoVersion) {
					t.Fatal("the connector updater must recognize a complete prior release")
				}
			})
		}
	}
}

func TestVortexConnectorRefusesAmbiguousAndUnordinaryCopies(t *testing.T) {
	const name = "playersync-vortex-profiles"
	for test, modify := range map[string]func(t *testing.T, plugins string){
		"duplicate": func(t *testing.T, plugins string) {
			writeVortexConnectorFixture(t, plugins, "PlanetCrafter-Player-Sync-Vortex-Profiles-1.1.5")
		},
		"renamed duplicate": func(t *testing.T, plugins string) {
			writeVortexConnectorFixture(t, plugins, "custom-extension-name")
		},
		"extra file": func(t *testing.T, plugins string) {
			if err := os.WriteFile(filepath.Join(plugins, name, "extra"), nil, 0600); err != nil {
				t.Fatal(err)
			}
		},
		"hard link": func(t *testing.T, plugins string) {
			leaf := filepath.Join(plugins, name, vortexConnectorIndex)
			if err := os.Link(leaf, filepath.Join(filepath.Dir(plugins), "other.js")); err != nil {
				t.Fatal(err)
			}
		},
		"linked folder": func(t *testing.T, plugins string) {
			if err := os.Symlink(filepath.Join(plugins, name), filepath.Join(plugins, "linked")); err != nil {
				t.Skipf("symbolic links unavailable: %v", err)
			}
		},
	} {
		t.Run(test, func(t *testing.T) {
			plugins, _ := vortexConnectorFixture(t, name)
			modify(t, plugins)
			if _, err := findVortexConnector(plugins); err == nil {
				t.Fatal("unexpected eligibility for repair")
			}
		})
	}
}

func TestVortexConnectorReplacementPreservesFolderAndPeers(t *testing.T) {
	plugins, before := vortexConnectorFixture(t, "PlanetCrafter-Player-Sync-Vortex-Profiles-1.1.5")
	unrelated := filepath.Join(plugins, "unrelated")
	if err := os.Mkdir(unrelated, 0700); err != nil {
		t.Fatal(err)
	}
	flag := filepath.Join(unrelated, "keep.txt")
	if err := os.WriteFile(flag, []byte("installed"), 0600); err != nil {
		t.Fatal(err)
	}
	repair := vortexConnectorRepair{plugins: plugins, source: before}
	target := bundledVortexConnector()
	if err := repair.replace(target, func() error { return nil }, func() bool { return true }); err != nil {
		t.Fatal(err)
	}
	after, err := findVortexConnector(plugins)
	if err != nil || after.name != before.name || !os.SameFile(before.folder, after.folder) ||
		after.files.hashes() != target.hashes() {
		t.Fatalf("unexpected destination after repair: %v", err)
	}
	if data, err := os.ReadFile(flag); err != nil || string(data) != "installed" {
		t.Fatalf("unrelated extension changed: %v", err)
	}
	parentEntries, err := os.ReadDir(filepath.Dir(plugins))
	if err != nil || len(parentEntries) != 1 || parentEntries[0].Name() != "plugins" {
		t.Fatalf("repair left temporary files: %v", err)
	}
}

func TestVortexConnectorRestoresOriginalIfApprovalChanges(t *testing.T) {
	plugins, before := vortexConnectorFixture(t, "playersync-vortex-profiles")
	repair := vortexConnectorRepair{plugins: plugins, source: before}
	checks := 0
	err := repair.replace(bundledVortexConnector(), func() error {
		checks++
		if checks == 2 {
			return errors.New("the active profile changed")
		}
		return nil
	}, func() bool { return true })
	if err == nil || !strings.Contains(err.Error(), "previous files were restored") {
		t.Fatalf("partial commit was not rolled back: %v", err)
	}
	after, err := findVortexConnector(plugins)
	if err != nil || after.files.hashes() != before.files.hashes() {
		t.Fatalf("previous contents were not restored: %v", err)
	}
}

func TestVortexConnectorRechecksSourceAndDisableMarker(t *testing.T) {
	plugins, before := vortexConnectorFixture(t, "playersync-vortex-profiles")
	repair := vortexConnectorRepair{plugins: plugins, source: before}
	temp := filepath.Join(filepath.Dir(plugins), "temp")
	if err := os.Mkdir(temp, 0700); err != nil {
		t.Fatal(err)
	}
	marker := filepath.Join(temp, "__disable_"+before.name)
	if err := os.WriteFile(marker, nil, 0600); err != nil {
		t.Fatal(err)
	}
	if err := checkVortexConnectorDisableMarker(plugins, before.name); err == nil {
		t.Fatal("repair did not notice a native Vortex disable marker")
	}
	file := filepath.Join(plugins, before.name, vortexConnectorIndex)
	if err := os.WriteFile(file, []byte("const changed = 1;\n"), 0600); err != nil {
		t.Fatal(err)
	}
	err := repair.replace(bundledVortexConnector(), func() error { return nil }, func() bool { return true })
	if !errors.Is(err, errVortexConnectorChanged) {
		t.Fatalf("repair accepted a modified source: %v", err)
	}
}

func TestVortexConnectorWillNotRollBackWhileManagerRuns(t *testing.T) {
	plugins, before := vortexConnectorFixture(t, "playersync-vortex-profiles")
	repair := vortexConnectorRepair{plugins: plugins, source: before}
	target := bundledVortexConnector()
	checks := 0
	err := repair.replace(target, func() error {
		checks++
		if checks == 2 {
			return errVortexConnectorInUse
		}
		return nil
	}, func() bool { return false })
	if err == nil || !strings.Contains(err.Error(), "could not finish or restore") {
		t.Fatalf("update should stop when Vortex restarts: %v", err)
	}
	state, err := findVortexConnector(plugins)
	mixed := vortexConnectorHashes{target.hashes().index, before.files.hashes().info}
	if err != nil || state.files.hashes() != mixed || mixed.recognizedOld() {
		t.Fatalf("the installer wrote files after Vortex restarted: %v", err)
	}
}
