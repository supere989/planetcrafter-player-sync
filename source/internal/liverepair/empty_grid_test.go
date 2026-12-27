package liverepair

import (
	"bytes"
	"encoding/json"
	"errors"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	bolt "go.etcd.io/bbolt"
)

const emptyGridRule = "inventory-empty-grid"
const emptyGridFingerprint = "inventory-grid-empty"
const droneRepairCatalogSHA256 = "1bc03cc31eacc3553fca892469e36f114354ebd3137aa5a7076530e9408122dd"

func TestEmptyGridCatalogRequiresReviewedPair(t *testing.T) {
	current := reviewedCatalog(t)
	rule := review(t, current, emptyGridRule)
	storage := review(t, current, storageDisplayRule).Requires[0]
	stacking := review(t, current, "guest-callback").Requires[0]
	if current.Schema != 1 || current.Revision != 6 || len(current.Repairs) != 8 || current.Repairs[7].ID != emptyGridRule ||
		current.GameModule != "40300496-8ff8-4d16-bb4a-13de1143f7b8" || rule.Revision != 1 ||
		rule.Handler != emptyGridRule || rule.Title != "Empty inventory layout" ||
		rule.ConfigKey != "GuardEmptyInventoryGrid" || rule.Activation != "preventive" ||
		rule.Revoked || len(rule.Conflicts) != 0 || !slices.Equal(rule.Roles, []string{"host", "guest", "solo"}) ||
		!slices.Equal(rule.Requires, []Build{storage, stacking}) ||
		!slices.Equal(rule.Fingerprints, []string{emptyGridFingerprint}) {
		t.Fatal("the empty grid rule must require both reviewed builds in the pinned game during play")
	}
	wrongStorage, wrongStacking := storage, stacking
	wrongStorage.Version = "0.7.3"
	wrongStacking.SHA256 = strings.Repeat("c", 64)
	for _, test := range []struct {
		name, role, reason string
		kit                []Build
	}{
		{"host", "host", "matched", []Build{storage, stacking}},
		{"guest", "guest", "matched", []Build{stacking, storage}},
		{"solo", "solo", "matched", []Build{storage, stacking}},
		{"menu", "menu", "role-mismatch", []Build{storage, stacking}},
		{"storage alone", "host", "missing-mod", []Build{storage}},
		{"stacking alone", "host", "missing-mod", []Build{stacking}},
		{"other storage version", "host", "build-mismatch", []Build{wrongStorage, stacking}},
		{"other stacking checksum", "host", "build-mismatch", []Build{storage, wrongStacking}},
	} {
		t.Run(test.name, func(t *testing.T) {
			decisions := current.Match(test.kit, test.role)
			index := slices.IndexFunc(decisions, func(d Decision) bool { return d.ID == emptyGridRule })
			if index < 0 || decisions[index].Reason != test.reason ||
				(decisions[index].State == "eligible") != (test.reason == "matched") {
				t.Fatalf("unexpected grid decision: %+v", decisions)
			}
		})
	}
	current.Repairs[7].Roles = []string{"host", "guest", "menu"}
	raw, err := json.Marshal(current)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := parseCatalog(raw); !errors.Is(err, ErrInvalid) {
		t.Fatal("an altered catalog authorized the grid repair in a menu")
	}
}

func emptyGridReceipt(t *testing.T, current *Catalog) Receipt {
	t.Helper()
	r := receiptFixture(t, current)
	r.Session = "03e52714ee614c8793d9392a42b8807e"
	r.Role = "solo"
	r.Kit = slices.Clone(review(t, current, emptyGridRule).Requires)
	r.Decisions = []Decision{{ID: emptyGridRule, Revision: 1, State: "armed", Reason: "active", Checks: 3}}
	r.Incidents = []Incident{{Fingerprint: emptyGridFingerprint, Count: 1}}
	return r
}

func TestEmptyGridReceiptsValidateScope(t *testing.T) {
	current := reviewedCatalog(t)
	for _, test := range []struct {
		name   string
		change func(*Receipt)
		want   error
	}{
		{"reviewed", func(_ *Receipt) {}, nil},
		{"paused", func(r *Receipt) { r.Decisions[0].State, r.Decisions[0].Reason = "withdrawn", "operator-disabled" }, nil},
		{"partial kit", func(r *Receipt) { r.Kit = r.Kit[:1] }, ErrInvalid},
		{"menu", func(r *Receipt) { r.Role = "menu" }, ErrInvalid},
		{"different game", func(r *Receipt) { r.GameModule = "00000000-0000-0000-0000-000000000001" }, ErrInvalid},
		{"free-form error", func(r *Receipt) { r.Incidents[0].Fingerprint = "Transform child out of bounds" }, ErrInvalid},
		{"old catalog", func(r *Receipt) { r.CatalogSHA256 = droneRepairCatalogSHA256 }, ErrCatalog},
	} {
		t.Run(test.name, func(t *testing.T) {
			receipt := emptyGridReceipt(t, current)
			test.change(&receipt)
			if err := current.ValidateReceipt(receipt); !errors.Is(err, test.want) {
				t.Fatalf("receipt validation got %v, want %v", err, test.want)
			}
		})
	}
}

func TestEmptyGridCatalogUpgradeKeepsPriorHistory(t *testing.T) {
	current := reviewedCatalog(t)
	prior := historicalCatalog(t, 3)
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
		return saveCatalog(tx, prior)
	}); err != nil {
		t.Fatal(err)
	}
	oldReceipt := droneDeliveryReceipt(t, prior)
	oldRecord := applyTestReceipt(t, older, prior, oldReceipt)
	if err := older.Close(); err != nil {
		t.Fatal(err)
	}

	store := openTestStore(t, path)
	oldHistory, err := store.History(HistoryQuery{KitID: oldRecord.KitID, RepairID: droneDeliveryRule,
		Fingerprint: droneCargoFingerprint})
	if err != nil || len(oldHistory) != 1 || oldHistory[0].CatalogSHA256 != prior.Digest ||
		!slices.Equal(oldHistory[0].Decisions, oldReceipt.Decisions) {
		t.Fatalf("opening the current catalog lost revision 3 history, error %v", err)
	}
	receipt := emptyGridReceipt(t, current)
	record := applyTestReceipt(t, store, current, receipt)
	history, err := store.History(HistoryQuery{KitID: record.KitID, RepairID: emptyGridRule,
		Fingerprint: emptyGridFingerprint})
	if err != nil || !record.Recorded || len(history) != 1 || history[0].CatalogSHA256 != current.Digest ||
		!slices.Equal(history[0].Decisions, receipt.Decisions) || !slices.Equal(history[0].Incidents, receipt.Incidents) {
		t.Fatalf("empty inventory grid incident was not durably indexed, error %v", err)
	}
	totals, err := store.Stats()
	if err != nil || totals.Receipts != 2 || totals.Unresolved[droneCargoFingerprint] != 1 ||
		totals.Unresolved[emptyGridFingerprint] != 1 {
		t.Fatalf("catalog update lost an earlier outcome or the empty grid incident, error %v", err)
	}
}
