package desktop

import (
	"errors"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestSetupActionRespectsDeploymentOwnership(t *testing.T) {
	const older = "f4efefa4d3750472e9eb93961806a12cbd6f457c2f6632ef0fbc3a3321b8c204"
	root := temporaryRoot(t)
	for _, tc := range []struct {
		name, manager, owner, sha, wantAction, wantFormat string
		disabled, pending, alreadyCurrent, badFlags       bool
	}{
		{name: "manual clean install", manager: "manual", owner: "absent", wantAction: "apply"},
		{name: "manual known update", manager: "manual", owner: "unclaimed", sha: older, wantAction: "apply"},
		{name: "manual unverified version", manager: "manual", owner: "unclaimed", sha: "unknown"},
		{name: "manual linked deployment", manager: "manual", owner: "external", sha: older},
		{name: "ambiguous duplicate", manager: "manual", owner: "ambiguous"},
		{name: "disabled manual", manager: "manual", owner: "absent", disabled: true},
		{name: "pending ModConfMenu", manager: "modconfmenu", owner: "absent", pending: true},
		{name: "unreadable manager flags", manager: "vortex", owner: "external", badFlags: true},
		{name: "already installed", manager: "manual", owner: "unclaimed", alreadyCurrent: true},
		{name: "r2modman import", manager: "r2modman", owner: "absent", wantAction: "export", wantFormat: "thunderstore"},
		{name: "Thunderstore import", manager: "thunderstore", owner: "external", wantAction: "export", wantFormat: "thunderstore"},
		{name: "Vortex import", manager: "vortex", owner: "external", wantAction: "export", wantFormat: "vortex"},
		{name: "ModConfMenu import", manager: "modconfmenu", owner: "absent", wantAction: "export", wantFormat: "modconfmenu"},
		{name: "ModConfMenu owner precedence", manager: "r2modman", owner: "modconfmenu", sha: older, wantAction: "export", wantFormat: "modconfmenu"},
		{name: "r2modman unclaimed side load", manager: "r2modman", owner: "unclaimed", sha: older},
		{name: "unselected manager", manager: "unknown", owner: "absent"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			f7 := f7View{
				F7Ownership:     tc.owner,
				F7FlagsVerified: !tc.badFlags,
				F7Export:        tc.owner == "absent" || tc.owner == "modconfmenu",
				F7Claim:         tc.owner == "unclaimed",
				F7Disabled:      tc.disabled,
				F7Pending:       tc.pending,
			}
			if tc.owner != "absent" {
				f7.F7Path = manualSetupPath
			}
			view := setupView{
				setupInspection: setupInspection{
					f7View: f7, Root: root.Name(), Manager: tc.manager,
					BepInEx: true, ModConfMenu: true, InstalledSHA256: tc.sha,
				},
				Version: "0.4.0", InstalledMatches: tc.alreadyCurrent,
			}
			action, format, reason := setupAction(view)
			if action != tc.wantAction || format != tc.wantFormat {
				t.Fatalf("setupAction = %q/%q (%s), want %q/%q", action, format, reason, tc.wantAction, tc.wantFormat)
			}
		})
	}
}

func TestSetupRecentPublicBridgesUpgradeOnly(t *testing.T) {
	root := temporaryRoot(t)
	for version, digest := range map[string]string{
		"1.1.3": "aae43a16a68757889aae9625b5696db341dc7e31e5c71c9f8b9fb3a2855203c3",
		"1.1.4": "39f0f55c84f28e99f87da9a53ea2281a5130dafb8bbc8406bcd192e56683805b",
		"1.1.5": "fe689f2878cb4441659ee14bc1063d7a658157cf99da935d4745e6e22baa8836",
		"1.2.0": vortexPrerequisite120BridgeSHA,
		"1.2.1": vortexPrerequisite121BridgeSHA,
	} {
		for _, tc := range []struct{ manager, owner, action, format string }{
			{"manual", "unclaimed", "apply", ""},
			{"modconfmenu", "modconfmenu", "export", "modconfmenu"},
		} {
			t.Run(version+"/"+tc.manager, func(t *testing.T) {
				v := setupView{Version: DesktopVersion, setupInspection: setupInspection{
					Root: root.Name(), Manager: tc.manager, BepInEx: true, ModConfMenu: true, InstalledSHA256: digest,
					f7View: f7View{F7Path: manualSetupPath, F7FlagsVerified: true, F7Ownership: tc.owner,
						F7Claim: tc.manager == "manual", F7Export: tc.manager == "modconfmenu"},
				}}
				if action, format, _ := setupAction(v); action != tc.action || format != tc.format || knownSetupBridgeVersion(digest) != version {
					t.Fatalf("unexpected upgrade for %s: %s/%s", version, action, format)
				}
				if compatibleLaunchBridge(v.setupInspection) {
					t.Fatal("a bridge recognized for upgrade was allowed to launch")
				}
				for _, target := range []string{version, "1.1.2"} {
					v.Version = target
					if action, _, _ := setupAction(v); action != "" {
						t.Fatal("allowed an equal version or downgrade")
					}
				}
				v.Version, v.InstalledSHA256 = DesktopVersion, "0"+digest[1:]
				if action, _, _ := setupAction(v); action != "" {
					t.Fatal("offered to replace unknown DLL bytes")
				}
			})
		}
	}
}

func TestSetupPublishedRC6Upgrade(t *testing.T) {
	const rc6 = "292384843a9621678227445d45a2b2e55d593cb61ad5bd4fa0e711d7e491d0a2"
	root := temporaryRoot(t)
	for _, tc := range []struct{ manager, owner, action, format string }{
		{"manual", "unclaimed", "apply", ""},
		{"modconfmenu", "modconfmenu", "export", "modconfmenu"},
	} {
		t.Run(tc.manager, func(t *testing.T) {
			view := setupView{
				setupInspection: setupInspection{
					Root: root.Name(), Manager: tc.manager, BepInEx: true, ModConfMenu: true, InstalledSHA256: rc6,
					f7View: f7View{F7Path: manualSetupPath, F7FlagsVerified: true, F7Ownership: tc.owner,
						F7Claim: tc.manager == "manual", F7Export: tc.manager == "modconfmenu"},
				},
				Version: "1.1.1",
			}
			if action, format, reason := setupAction(view); action != tc.action || format != tc.format {
				t.Fatalf("RC6 upgrade = %q/%q (%s)", action, format, reason)
			}
			if compatibleLaunchBridge(view.setupInspection) {
				t.Fatal("older RC6 accepted for launch")
			}
			for _, version := range []string{"1.1.0", "1.0.2"} {
				view.Version = version
				if action, _, _ := setupAction(view); action != "" {
					t.Fatalf("offered %s to replace RC6 with %s", action, version)
				}
			}
		})
	}
}

func TestDeploySetupRejectsTargetChangedAfterReview(t *testing.T) {
	root := temporaryRoot(t)
	path := filepath.Join("plugins", bridgeDLL)
	old := []byte("verified synthetic older DLL")
	next := []byte("verified synthetic newer DLL")
	thirdParty := []byte("file changed by another application during setup")
	if err := root.WriteFile(path, old, 0600); err != nil {
		t.Fatal(err)
	}
	view := setupView{setupInspection: setupInspection{
		Root: root.Name(), Manager: "manual", InstalledSHA256: setupDigest(old),
		f7View: f7View{F7Path: filepath.ToSlash(path)},
	}}
	bundle := setupBundle{DLL: next, DLLSHA: setupDigest(next)}
	if err := deploySetup(view, bundle, func() error { return root.WriteFile(path, thirdParty, 0600) }); err == nil {
		t.Fatal("overwrote a DLL that changed after confirmation")
	}
	got, err := root.ReadFile(path)
	if err != nil || setupDigest(got) != setupDigest(thirdParty) {
		t.Fatalf("deployment did not preserve external update: %v", err)
	}
	if err := root.WriteFile(path, old, 0600); err != nil {
		t.Fatal(err)
	}
	if err := deploySetup(view, bundle, func() error { return nil }); err != nil {
		t.Fatal(err)
	}
	got, err = root.ReadFile(path)
	if err != nil || setupDigest(got) != bundle.DLLSHA {
		t.Fatalf("verified update did not replace the reviewed older DLL: %v", err)
	}
}

func TestDeploySetupVerificationAndConflict(t *testing.T) {
	root := temporaryRoot(t)
	view := setupView{setupInspection: setupInspection{Root: root.Name(), Manager: "manual"}}
	bundle := setupBundle{DLL: []byte("synthetic DLL body")}
	bundle.DLLSHA = setupDigest(bundle.DLL)
	conflict := errors.New("setup deployment changed")
	if err := deploySetup(view, bundle, func() error { return conflict }); !errors.Is(err, conflict) {
		t.Fatalf("expected precommit conflict, got %v", err)
	}
	if _, err := root.Lstat(manualSetupPath); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("bridge unexpectedly appeared after the precommit conflict: %v", err)
	}
	if err := deploySetup(view, bundle, func() error { return nil }); err != nil {
		t.Fatal(err)
	}
	if err := deploySetup(view, bundle, func() error { return nil }); !errors.Is(err, os.ErrExist) {
		t.Fatalf("fresh install replaced an existing bridge: %v", err)
	}
	got, err := root.ReadFile(manualSetupPath)
	if err != nil || setupDigest(got) != bundle.DLLSHA {
		t.Fatalf("mismatched install contents: %v", err)
	}
	entries, err := os.ReadDir(filepath.Join(root.Name(), filepath.Dir(manualSetupPath)))
	if err != nil || len(entries) != 1 || entries[0].Name() != bridgeDLL {
		t.Fatalf("unexpected installation directory entries: %v (%v)", entries, err)
	}
}

func TestSetupRoutesRespectLoopbackCSRF(t *testing.T) {
	app, err := New(Options{Dir: t.TempDir(), Address: "127.0.0.1:48120"})
	if err != nil {
		t.Fatal(err)
	}
	handler := app.Handler()
	const endpoint = "http://127.0.0.1:48120/api/setup"
	get := httptest.NewRecorder()
	handler.ServeHTTP(get, httptest.NewRequest(http.MethodGet, endpoint, nil))
	if get.Code != http.StatusOK || !strings.Contains(get.Body.String(), `"edition":`) {
		t.Fatalf("setup metadata response %d: %s", get.Code, get.Body)
	}
	post := httptest.NewRecorder()
	request := httptest.NewRequest(http.MethodPost, endpoint, strings.NewReader(`{"action":"apply"}`))
	request.Header.Set("Origin", "http://127.0.0.1:48120")
	request.Header.Set("Content-Type", "application/json")
	handler.ServeHTTP(post, request)
	if post.Code != http.StatusForbidden {
		t.Fatalf("setup was not CSRF-protected: %d", post.Code)
	}
	post = httptest.NewRecorder()
	request.Header.Set("X-CSRF-Token", app.csrf)
	handler.ServeHTTP(post, request)
	if post.Code != http.StatusConflict {
		t.Fatalf("setup accepted action without a reviewed root or revision: %d", post.Code)
	}
}
