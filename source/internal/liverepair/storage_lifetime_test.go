package liverepair

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"errors"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"testing"

	bolt "go.etcd.io/bbolt"
)

const storageDisplayRule = "storage-display"
const storageDisplayFingerprint = "storage-display-refresh"
const previousRepairCatalogSHA256 = "ea81a0946c098c90bd0603c2f0bc974e8d27562d189fe20465f2cb1b6833fb7a"
const gridRepairCatalogSHA256 = "aced0aa8f3150890864b0df5c9b1ee6e5793449c3c23936e8dd52f70dbe8514b"

//go:embed testdata/catalog-v4.json
var catalogRevision4JSON []byte

func historicalCatalog(t *testing.T, revision int) *Catalog {
	t.Helper()
	history := [...]struct{ nextRule, sha256 string }{
		{storageDisplayRule, previousRepairCatalogSHA256},
		{droneDeliveryRule, storageRepairCatalogSHA256},
		{emptyGridRule, droneRepairCatalogSHA256},
		{"", gridRepairCatalogSHA256},
	}
	if revision < 1 || revision > len(history) {
		t.Fatalf("no historical fixture for catalog revision %d", revision)
	}
	want := history[revision-1]
	data := catalogRevision4JSON
	if want.nextRule != "" {
		// Revisions 2 through 4 appended rules without changing earlier rows.
		before, _, ok := bytes.Cut(data, []byte("    },\n    {\n      \"id\": \""+want.nextRule+"\""))
		if !ok {
			t.Fatalf("missing first later rule for catalog revision %d", revision)
		}
		data = slices.Concat(before, []byte("    }\n  ]\n}\n"))
		data = bytes.Replace(data, []byte("  \"revision\": 4,"), []byte("  \"revision\": "+strconv.Itoa(revision)+","), 1)
	}
	catalog, err := parseCatalog(data)
	if err != nil || catalog.Revision != revision || catalog.Digest != want.sha256 {
		t.Fatalf("historical catalog revision %d differs from deployed bytes, error %v", revision, err)
	}
	return catalog
}

func TestStorageDisplayCatalogRequiresReviewedInWorldBuild(t *testing.T) {
	current := reviewedCatalog(t)
	rule := review(t, current, storageDisplayRule)
	expected := Build{
		GUID: "aedenthorn.storagecustomization", Version: "0.7.2",
		SHA256: "ec28db9cad183cfd4525b5e853e15a750557981f9a35925cad2c4f5714b06c58",
	}
	if current.Schema != 1 || current.Revision != 6 || len(current.Repairs) != 8 ||
		current.Repairs[5].ID != storageDisplayRule || rule.Revision != 2 ||
		rule.Handler != storageDisplayRule || rule.Title != "Storage display lifetime" ||
		rule.ConfigKey != "GuardStorageDisplayLifetime" || rule.Activation != "preventive" ||
		rule.Revoked || len(rule.Conflicts) != 0 || !slices.Equal(rule.Roles, []string{"host", "guest", "solo"}) ||
		!slices.Equal(rule.Requires, []Build{expected}) || !slices.Equal(rule.Fingerprints, []string{storageDisplayFingerprint}) {
		t.Fatal("the storage guard must retain its reviewed build, roles and handler")
	}
	if !strings.Contains(rule.Provenance, "grid parent") || !strings.Contains(rule.Provenance, "horizontal scale is zero or nonfinite") {
		t.Fatal("the storage revision must describe the reviewed resumed geometry checks")
	}
	mixedCase := expected
	mixedCase.GUID = "aedenthorn.StorageCustomization"
	mixedCase.SHA256 = strings.ToUpper(mixedCase.SHA256)
	wrongHash, wrongVersion, wrongGUID := expected, expected, expected
	wrongHash.SHA256 = strings.Repeat("c", 64)
	wrongVersion.Version = "0.7.3"
	wrongGUID.GUID = "unreviewed.storagecustomization"
	for _, sample := range []struct {
		name, role, reason string
		kit                []Build
	}{
		{"host", "host", "matched", []Build{expected}},
		{"guest", "guest", "matched", []Build{mixedCase}},
		{"solo", "solo", "matched", []Build{expected}},
		{"menu", "menu", "role-mismatch", []Build{expected}},
		{"unassigned", "unassigned", "role-mismatch", []Build{expected}},
		{"unknown checksum", "guest", "build-mismatch", []Build{wrongHash}},
		{"different version", "guest", "build-mismatch", []Build{wrongVersion}},
		{"different plugin", "guest", "", []Build{wrongGUID}},
		{"no storage mod", "guest", "", nil},
		{"ambiguous duplicate", "guest", "", []Build{expected, mixedCase}},
	} {
		t.Run(sample.name, func(t *testing.T) {
			results := current.Match(sample.kit, sample.role)
			index := slices.IndexFunc(results, func(d Decision) bool { return d.ID == storageDisplayRule })
			if sample.reason == "" {
				if index >= 0 {
					t.Fatal("an absent or ambiguous build produced a repair decision")
				}
				return
			}
			if index < 0 || results[index].Reason != sample.reason ||
				(results[index].State == "eligible") != (sample.reason == "matched") {
				t.Fatalf("unexpected storage display preview: %+v", results)
			}
		})
	}
	current.Repairs[5].Roles = []string{"host", "guest", "menu"}
	data, err := json.Marshal(current)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := parseCatalog(data); !errors.Is(err, ErrInvalid) {
		t.Fatal("an altered catalog authorized the storage repair in a menu")
	}
}

func storageDisplayReceipt(t *testing.T, current *Catalog) Receipt {
	t.Helper()
	r := receiptFixture(t, current)
	r.Session = "cfbbf58fa1bbb120f036adb97a627eb2"
	rule := review(t, current, storageDisplayRule)
	r.Kit = slices.Clone(rule.Requires)
	r.Decisions = []Decision{{ID: rule.ID, Revision: rule.Revision, State: "armed", Reason: "active", Checks: 3}}
	r.Incidents = []Incident{{Fingerprint: storageDisplayFingerprint, Count: 1}}
	return r
}

func TestStorageDisplayReceiptValidatesCatalogRoleAndKit(t *testing.T) {
	current := reviewedCatalog(t)
	for _, sample := range []struct {
		name   string
		change func(*Receipt)
		want   error
	}{
		{"reviewed runtime", func(_ *Receipt) {}, nil},
		{"unknown checksum cannot arm", func(r *Receipt) { r.Kit[0].SHA256 = strings.Repeat("f", 64) }, ErrInvalid},
		{"different version cannot arm", func(r *Receipt) { r.Kit[0].Version = "0.7.3" }, ErrInvalid},
		{"menu cannot arm", func(r *Receipt) { r.Role = "menu" }, ErrInvalid},
		{"unknown game cannot arm", func(r *Receipt) { r.GameModule = "00000000-0000-0000-0000-000000000001" }, ErrInvalid},
		{"prior catalog cannot arm", func(r *Receipt) { r.CatalogSHA256 = previousRepairCatalogSHA256 }, ErrCatalog},
		{"prior rule revision cannot arm", func(r *Receipt) { r.Decisions[0].Revision = 1 }, ErrInvalid},
	} {
		t.Run(sample.name, func(t *testing.T) {
			receipt := storageDisplayReceipt(t, current)
			sample.change(&receipt)
			wire, err := json.Marshal(receipt)
			if err != nil {
				t.Fatal(err)
			}
			if _, err := current.DecodeReceipt(wire); !errors.Is(err, sample.want) {
				t.Fatalf("receipt validation got %v, want %v", err, sample.want)
			}
		})
	}
}

func TestStorageDisplayCatalogUpgradePreservesHistory(t *testing.T) {
	current := reviewedCatalog(t)
	previous := historicalCatalog(t, 1)
	path := filepath.Join(t.TempDir(), "live-repairs.db")
	db, err := bolt.Open(path, 0o600, nil)
	if err != nil {
		t.Fatal(err)
	}
	olderStore := &Store{db: db}
	t.Cleanup(func() { _ = olderStore.Close() })
	if err := db.Update(func(tx *bolt.Tx) error {
		if err := migrate(tx); err != nil {
			return err
		}
		olderStore.namespace = bytes.Clone(tx.Bucket(metaBucket).Get(namespaceKey))
		return saveCatalog(tx, previous)
	}); err != nil {
		t.Fatal(err)
	}
	oldReceipt := receiptFixture(t, previous)
	oldReceipt.Incidents = []Incident{{Fingerprint: "inventory-callback-empty", Count: 3}}
	oldApply := applyTestReceipt(t, olderStore, previous, oldReceipt)
	if !oldApply.Recorded || oldApply.Replay {
		t.Fatal("the valid previous receipt could not seed history")
	}
	if err := olderStore.Close(); err != nil {
		t.Fatal(err)
	}

	newStore := openTestStore(t, path)
	history, err := newStore.History(HistoryQuery{KitID: oldApply.KitID, Fingerprint: "inventory-callback-empty"})
	if err != nil || len(history) != 1 || history[0].CatalogSHA256 != previous.Digest ||
		!slices.Equal(history[0].Decisions, oldReceipt.Decisions) || !slices.Equal(history[0].Kit, oldReceipt.Kit) {
		t.Fatalf("opening the new catalog lost prior repair history, error %v", err)
	}
	oldReceipt.Sequence++
	if _, err := newStore.Apply(current, oldReceipt); !errors.Is(err, ErrCatalog) {
		t.Fatalf("new monitor admitted an old receipt, error %v", err)
	}
	currentReceipt := storageDisplayReceipt(t, current)
	newApply := applyTestReceipt(t, newStore, current, currentReceipt)
	if !newApply.Recorded || newApply.Replay {
		t.Fatal("the new catalog could not record its reviewed storage decision")
	}
	if err := newStore.Close(); err != nil {
		t.Fatal(err)
	}
	reopened := openTestStore(t, path)
	records, err := reopened.Recent(10)
	if err != nil || len(records) != 2 || records[0].CatalogSHA256 != current.Digest ||
		records[0].SessionKey == history[0].SessionKey || records[1].SessionKey != history[0].SessionKey ||
		records[1].CatalogSHA256 != previous.Digest {
		t.Fatalf("old and new catalog decisions did not persist together, error %v", err)
	}
	storage, err := reopened.History(HistoryQuery{
		KitID: newApply.KitID, RepairID: storageDisplayRule, Fingerprint: storageDisplayFingerprint,
	})
	if err != nil || len(storage) != 1 || !slices.Equal(storage[0].Decisions, currentReceipt.Decisions) ||
		!slices.Equal(storage[0].Kit, currentReceipt.Kit) {
		t.Fatalf("new storage decision or fingerprint was not indexed, error %v", err)
	}
	totals, err := reopened.Stats()
	if err != nil || totals.Receipts != 2 || totals.Journaled != 2 ||
		totals.Unresolved["inventory-callback-empty"] != 3 || totals.Unresolved[storageDisplayFingerprint] != 1 {
		t.Fatalf("catalog update changed durable observation counts, error %v", err)
	}
}

func TestStorageDisplayRevisionKeepsLiteralRevision4History(t *testing.T) {
	previous, current := historicalCatalog(t, 4), reviewedCatalog(t)
	oldRule := review(t, previous, storageDisplayRule)
	newRule := review(t, current, storageDisplayRule)
	if oldRule.Revision != 1 || newRule.Revision != 2 || oldRule.Provenance == newRule.Provenance {
		t.Fatal("the historical storage rule must retain the original revision and provenance")
	}

	path := filepath.Join(t.TempDir(), "live-repairs.db")
	db, err := bolt.Open(path, 0o600, nil)
	if err != nil {
		t.Fatal(err)
	}
	older := &Store{db: db}
	t.Cleanup(func() { _ = older.Close() })
	if err := db.Update(func(tx *bolt.Tx) error {
		if err := migrate(tx); err != nil {
			return err
		}
		older.namespace = bytes.Clone(tx.Bucket(metaBucket).Get(namespaceKey))
		return saveCatalog(tx, previous)
	}); err != nil {
		t.Fatal(err)
	}
	oldReceipt := storageDisplayReceipt(t, previous)
	oldRecord := applyTestReceipt(t, older, previous, oldReceipt)
	if err := older.Close(); err != nil {
		t.Fatal(err)
	}

	store := openTestStore(t, path)
	currentReceipt := storageDisplayReceipt(t, current)
	currentReceipt.Session = "ad54f6d2a23143629d96379a64c7dc1e"
	currentRecord := applyTestReceipt(t, store, current, currentReceipt)
	if !oldRecord.Recorded || !currentRecord.Recorded || currentRecord.KitID != oldRecord.KitID {
		t.Fatal("both revisions must be recorded under the same reviewed kit")
	}
	history, err := store.History(HistoryQuery{KitID: oldRecord.KitID, RepairID: storageDisplayRule,
		Fingerprint: storageDisplayFingerprint})
	if err != nil || len(history) != 2 {
		t.Fatalf("both storage revisions must be searchable, error %v", err)
	}
	for _, receipt := range []Receipt{oldReceipt, currentReceipt} {
		if !slices.ContainsFunc(history, func(record Record) bool {
			return record.CatalogSHA256 == receipt.CatalogSHA256 &&
				slices.Equal(record.Decisions, receipt.Decisions) && slices.Equal(record.Incidents, receipt.Incidents)
		}) {
			t.Fatalf("stored history differs from the original storage decision revision %d", receipt.Decisions[0].Revision)
		}
	}
	if err := store.db.View(func(tx *bolt.Tx) error {
		rules := tx.Bucket(ruleBucket)
		fingerprints := tx.Bucket(fingerprintBucket)
		for _, catalog := range []*Catalog{previous, current} {
			want := review(t, catalog, storageDisplayRule)
			key := indexKey(catalog.Digest+want.ID, uint64(want.Revision))
			var saved Rule
			if err := readValue(rules, key, &saved); err != nil {
				return err
			}
			if saved.Revision != want.Revision || saved.Provenance != want.Provenance ||
				!bytes.Equal(fingerprints.Get([]byte(catalog.Digest+storageDisplayFingerprint)), key) {
				return errors.New("storage rule revision, provenance or fingerprint index differs")
			}
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
}
