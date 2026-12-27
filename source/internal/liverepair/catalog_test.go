package liverepair

import (
	"bytes"
	"encoding/json"
	"errors"
	"slices"
	"strings"
	"testing"
)

func reviewedCatalog(t *testing.T) *Catalog {
	t.Helper()
	catalog, err := Load()
	if err != nil {
		t.Fatal(err)
	}
	return catalog
}

func review(t *testing.T, catalog *Catalog, id string) Rule {
	t.Helper()
	rule, ok := catalog.Lookup(id)
	if !ok {
		t.Fatalf("missing catalog rule %s", id)
	}
	return rule
}

func TestReviewedRuleMatching(t *testing.T) {
	catalog := reviewedCatalog(t)
	manual := review(t, catalog, "manual-mining-key")
	callback := review(t, catalog, "guest-callback")
	architect := review(t, catalog, "architect-ghost")
	menu := review(t, catalog, "menu-font-diagnostic")
	autoMine, stacking := manual.Requires[0], manual.Requires[1]
	if len(callback.Requires) != 1 || callback.Requires[0] != stacking || autoMine.GUID != "aedenthorn.automine" {
		t.Fatal("the manual key conflict must require both reviewed builds")
	}
	modified := stacking
	modified.SHA256 = strings.Repeat("c", 64)
	wrongVersion := stacking
	wrongVersion.Version = "2.0.8"
	stacking208 := wrongVersion
	stacking208.SHA256 = "4bff561c858eb60719e103de3a5f1da32affcf713b8e228bb3d632e8c60b489f"
	caseVariant := autoMine
	caseVariant.GUID = "aedenthorn.AutoMine"
	duplicate := stacking
	duplicate.GUID = strings.ToUpper(stacking.GUID)
	olderMenu := menu.Requires[0]
	olderMenu.SHA256 = "08344d525fa47bb2ca3c3d7a7605c8d74cfb58fa1bbb120f036adb97a627eb2d"
	for _, test := range []struct {
		name, role string
		kit        []Build
		id, reason string
	}{
		{"exact two mod conflict", "guest", []Build{stacking, caseVariant}, manual.ID, "matched"},
		{"AutoMine alone", "guest", []Build{autoMine}, manual.ID, "missing-mod"},
		{"disabled AutoMine absent from kit", "guest", []Build{stacking}, manual.ID, "missing-mod"},
		{"version label reused for modified DLL", "guest", []Build{autoMine, modified}, manual.ID, "build-mismatch"},
		{"SHA reused under a different version label", "guest", []Build{autoMine, wrongVersion}, manual.ID, "build-mismatch"},
		{"guest watchdog allowed", "guest", []Build{stacking}, callback.ID, "matched"},
		{"2.0.8 guest watchdog", "guest", []Build{stacking208}, callback.ID, "matched"},
		{"2.0.8 prefetch", "solo", []Build{stacking208}, "inventory-prefetch", "matched"},
		{"2.0.8 manual mining", "host", []Build{stacking208, autoMine}, manual.ID, "matched"},
		{"2.0.8 still needs AutoMine", "host", []Build{stacking208}, manual.ID, "missing-mod"},
		{"2.0.8 guest only", "host", []Build{stacking208}, callback.ID, "role-mismatch"},
		{"host watchdog is separate", "host", []Build{stacking}, callback.ID, "role-mismatch"},
		{"teardown keeps ghost eligible", "menu", architect.Requires, architect.ID, "matched"},
		{"reviewed menu before first F7", "menu", menu.Requires, menu.ID, "matched"},
		{"another menu build with the same DLL version", "menu", []Build{olderMenu}, menu.ID, "build-mismatch"},
		{"unknown inventory", "solo", nil, manual.ID, ""},
		{"ambiguous inventory rejected", "guest", []Build{stacking, duplicate}, manual.ID, ""},
	} {
		t.Run(test.name, func(t *testing.T) {
			match := catalog.Match(test.kit, test.role)
			index := slices.IndexFunc(match, func(d Decision) bool { return d.ID == test.id })
			if test.reason == "" {
				if index >= 0 {
					t.Fatal("ambiguous or unknown kit was given a decision")
				}
				return
			}
			if index < 0 || match[index].Reason != test.reason || (match[index].State == "eligible") != (test.reason == "matched") {
				t.Fatalf("unexpected matching reasons: %+v", match)
			}
		})
	}
}

func TestCatalogValidationAndConflicts(t *testing.T) {
	for _, test := range []struct {
		name   string
		change func(*Catalog)
		want   error
	}{
		{"unsupported schema", func(c *Catalog) { c.Schema++ }, ErrSchema},
		{"plugin file path as version", func(c *Catalog) { c.Repairs[0].Requires[0].Version = "../0.8.6" }, ErrInvalid},
		{"unknown compiled handler", func(c *Catalog) { c.Repairs[0].Handler = "another-handler" }, ErrInvalid},
		{"missing exact game module", func(c *Catalog) { c.GameModule = "" }, ErrInvalid},
		{"suffix in game module", func(c *Catalog) { c.GameModule += "a" }, ErrInvalid},
		{"ambiguous rule identity", func(c *Catalog) { c.Repairs = append(c.Repairs, c.Repairs[0]) }, ErrInvalid},
		{"ambiguous fingerprint", func(c *Catalog) { c.Repairs[0].Fingerprints = c.Repairs[1].Fingerprints }, ErrInvalid},
		{"unilateral exclusion", func(c *Catalog) { c.Repairs[0].Conflicts = []string{c.Repairs[1].ID} }, ErrInvalid},
		{"invalid activation mode", func(c *Catalog) { c.Repairs[0].Activation = "download" }, ErrInvalid},
		{"revoked rule", func(c *Catalog) { c.Repairs[0].Revoked = true }, nil},
		{"reviewed pair of conflicts", func(c *Catalog) {
			c.Repairs[0].Conflicts = []string{c.Repairs[1].ID}
			c.Repairs[1].Conflicts = []string{c.Repairs[0].ID}
		}, nil},
	} {
		t.Run(test.name, func(t *testing.T) {
			c := reviewedCatalog(t)
			test.change(c)
			data, err := json.Marshal(c)
			if err != nil {
				t.Fatal(err)
			}
			result, err := parseCatalog(data)
			if !errors.Is(err, test.want) {
				t.Fatalf("unexpected catalog result %v, want %v", err, test.want)
			}
			if result == nil {
				return
			}
			kit := slices.Concat(result.Repairs[0].Requires, result.Repairs[1].Requires)
			decisions := result.Match(kit, "guest")
			if len(decisions) < 2 || decisions[0].State != "blocked" {
				t.Fatalf("catalog allowed an excluded repair: %+v", decisions)
			}
			if len(result.Repairs[0].Conflicts) > 0 && decisions[1].Reason != "conflict" {
				t.Fatalf("conflict failed to block both repairs: %+v", decisions)
			}
		})
	}
}

func TestKitSHA256Canonical(t *testing.T) {
	a, b := strings.Repeat("a", 64), strings.Repeat("b", 64)
	input := []Build{
		{GUID: "B.Mod", Version: "1.0.0-beta.1", SHA256: strings.ToUpper(b)},
		{GUID: "a.mod", Version: "1.1.0", SHA256: a},
	}
	expected := digest([]byte("a.mod\t1.1.0\t" + a + "\nb.mod\t1.0.0-beta.1\t" + b + "\n"))
	if first, reverse := KitSHA256(input), KitSHA256([]Build{input[1], input[0]}); first != expected || reverse != expected {
		t.Fatalf("kit protocol hashes differ %s %s, want %s", first, reverse, expected)
	}
	if input[0].GUID != "B.Mod" || input[0].SHA256 != strings.ToUpper(b) {
		t.Fatal("canonicalization mutated input")
	}
	if KitSHA256(nil) != "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" ||
		KitSHA256([]Build{input[0], input[0]}) != "" ||
		KitSHA256([]Build{{GUID: "a.mod", Version: "1\t0", SHA256: a}}) != "" {
		t.Fatal("unexpected kit digest acceptance")
	}
}

func receiptFixture(t *testing.T, c *Catalog) Receipt {
	t.Helper()
	return Receipt{
		Schema: SchemaVersion, Session: "01a2903fe5bc790187e0d2aba3765cab", Sequence: 1, Generation: 1,
		At: 1798250240, Role: "guest", Verified: true, CatalogSHA256: c.Digest, GameModule: c.GameModule,
		Kit:       slices.Clone(review(t, c, "guest-callback").Requires),
		Decisions: []Decision{{ID: "guest-callback", Revision: review(t, c, "guest-callback").Revision, State: "armed", Reason: "active", Checks: 3}},
		Incidents: []Incident{},
	}
}

func TestReceiptValidation(t *testing.T) {
	c := reviewedCatalog(t)
	for _, test := range []struct {
		name   string
		change func(*Receipt)
		want   error
	}{
		{"exact current review", func(_ *Receipt) {}, nil},
		{"intervention is counted", func(r *Receipt) {
			r.Decisions[0].State, r.Decisions[0].Reason, r.Decisions[0].Interventions = "intervened", "handled", 1
		}, nil},
		{"cannot claim uncounted intervention", func(r *Receipt) { r.Decisions[0].State = "intervened" }, ErrInvalid},
		{"unknown role", func(r *Receipt) { r.Role = "operator" }, ErrInvalid},
		{"wrong role", func(r *Receipt) { r.Role = "host" }, ErrInvalid},
		{"wrong game", func(r *Receipt) { r.GameModule = "00000000-0000-0000-0000-000000000001" }, ErrInvalid},
		{"unknown build claims armed", func(r *Receipt) { r.Kit[0].SHA256 = strings.Repeat("a", 64) }, ErrInvalid},
		{"wrong role with blocked decision", func(r *Receipt) {
			r.Role, r.Decisions[0].State, r.Decisions[0].Reason = "host", "blocked", "role-mismatch"
		}, nil},
		{"verification lost", func(r *Receipt) {
			r.Verified, r.Kit, r.Decisions[0].State, r.Decisions[0].Reason = false, nil, "withdrawn", "verification-lost"
		}, nil},
		{"missing session token", func(r *Receipt) { r.Session = "" }, ErrInvalid},
		{"unknown schema", func(r *Receipt) { r.Schema++ }, ErrSchema},
		{"another reviewed catalog", func(r *Receipt) { r.CatalogSHA256 = strings.Repeat("a", 64) }, ErrCatalog},
		{"duplicate decision", func(r *Receipt) { r.Decisions = append(r.Decisions, r.Decisions[0]) }, ErrInvalid},
		{"rewritten rule revision", func(r *Receipt) { r.Decisions[0].Revision++ }, ErrInvalid},
		{"free text in reason", func(r *Receipt) { r.Decisions[0].Reason = "/home/private/test" }, ErrInvalid},
		{"unmapped typed error", func(r *Receipt) { r.Incidents = []Incident{{Fingerprint: "unknown", Count: 1}} }, nil},
		{"reviewed font diagnostic", func(r *Receipt) {
			r.Incidents = []Incident{{Fingerprint: "font-missing-color", Count: 1}}
		}, nil},
		{"raw exception", func(r *Receipt) { r.Incidents = []Incident{{Fingerprint: "exception: private text", Count: 1}} }, ErrInvalid},
		{"duplicate incident", func(r *Receipt) {
			r.Incidents = []Incident{{Fingerprint: "unknown", Count: 1}, {Fingerprint: "unknown", Count: 2}}
		}, ErrInvalid},
	} {
		t.Run(test.name, func(t *testing.T) {
			receipt := receiptFixture(t, c)
			test.change(&receipt)
			data, err := json.Marshal(receipt)
			if err != nil {
				t.Fatal(err)
			}
			_, err = c.DecodeReceipt(data)
			if !errors.Is(err, test.want) {
				t.Fatalf("receipt validation got %v, want %v", err, test.want)
			}
		})
	}
}

func TestReceiptRejectsAmbiguousJSON(t *testing.T) {
	c := reviewedCatalog(t)
	data, err := json.Marshal(receiptFixture(t, c))
	if err != nil {
		t.Fatal(err)
	}
	for _, test := range []struct {
		name string
		data []byte
	}{
		{"unknown field", append([]byte(`{"path":"/a/private/location",`), data[1:]...)},
		{"duplicate sequence", append([]byte(`{"Sequence":88,`), data[1:]...)},
		{"Unicode field alias", append([]byte(`{"ſession":"abc",`), data[1:]...)},
		{"trailing value", append(bytes.Clone(data), []byte(" {}")...)},
		{"nested duplicate", bytes.Replace(data, []byte(`"checks":3`), []byte(`"checks":3,"CHECKS":4`), 1)},
		{"oversize", bytes.Repeat([]byte{' '}, ReceiptLimit+1)},
		{"excessive nesting", []byte(`{"a":` + strings.Repeat("[", 15) + "0" + strings.Repeat("]", 15) + "}")},
	} {
		t.Run(test.name, func(t *testing.T) {
			if _, err := c.DecodeReceipt(test.data); !errors.Is(err, ErrInvalid) {
				t.Fatalf("want invalid receipt, got %v", err)
			}
		})
	}
}

func TestReceiptRestorableWithdrawalRequiresExactScope(t *testing.T) {
	c := reviewedCatalog(t)
	for _, test := range []struct {
		name   string
		change func(*Receipt)
		want   error
	}{
		{"known repair paused in matching scope", func(_ *Receipt) {}, nil},
		{"wrong role", func(r *Receipt) { r.Role = "host" }, ErrInvalid},
		{"wrong game module", func(r *Receipt) {
			r.GameModule = "00000000-0000-0000-0000-000000000001"
		}, ErrInvalid},
		{"missing kit verification", func(r *Receipt) { r.Verified, r.Kit = false, nil }, ErrInvalid},
		{"required build missing", func(r *Receipt) { r.Kit = nil }, ErrInvalid},
		{"unchanged version with different file", func(r *Receipt) {
			r.Kit[0].SHA256 = strings.Repeat("a", 64)
		}, ErrInvalid},
		{"only one of two required builds", func(r *Receipt) {
			r.Decisions[0].ID = "manual-mining-key"
		}, ErrInvalid},
		{"unknown repair revision", func(r *Receipt) { r.Decisions[0].Revision++ }, ErrInvalid},
		{"withdrawn after verification loss", func(r *Receipt) {
			r.Verified, r.Kit, r.Decisions[0].Reason = false, nil, "verification-lost"
		}, nil},
		{"withdrawn on role change", func(r *Receipt) {
			r.Role, r.Decisions[0].Reason = "host", "role-mismatch"
		}, nil},
	} {
		t.Run(test.name, func(t *testing.T) {
			receipt := receiptFixture(t, c)
			receipt.Decisions[0].State, receipt.Decisions[0].Reason = "withdrawn", "operator-disabled"
			test.change(&receipt)
			if err := c.ValidateReceipt(receipt); !errors.Is(err, test.want) {
				t.Fatalf("validate restorable withdrawal got %v, want %v", err, test.want)
			}
		})
	}
}
