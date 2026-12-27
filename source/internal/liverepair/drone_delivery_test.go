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

const droneDeliveryRule = "drone-delivery"
const droneCargoFingerprint = "drone-cargo-destroyed"
const storageRepairCatalogSHA256 = "ff8d0fa96b898c4aeb22116005249453a96a4ae009a16b6917cbd61c3aeb30ad"

func TestDroneDeliveryCatalogRequiresReviewedPair(t *testing.T) {
	c := reviewedCatalog(t)
	rule := review(t, c, droneDeliveryRule)
	architect := review(t, c, "architect-ghost").Requires[0]
	stacking := review(t, c, "guest-callback").Requires[0]
	if c.Revision != 6 || len(c.Repairs) != 8 || c.Repairs[6].ID != droneDeliveryRule ||
		rule.Revision != 1 || rule.Handler != droneDeliveryRule || rule.ConfigKey != "GuardDroneDeliveryMoves" ||
		rule.Activation != "preventive" || rule.Revoked || len(rule.Conflicts) != 0 ||
		!slices.Equal(rule.Roles, []string{"host", "guest", "solo"}) ||
		!slices.Equal(rule.Requires, []Build{architect, stacking}) ||
		!slices.Equal(rule.Fingerprints, []string{droneCargoFingerprint}) {
		t.Fatal("the drone rule must require the reviewed pair in an active world")
	}
	wrongStacking := stacking
	wrongStacking.SHA256 = strings.Repeat("f", 64)
	wrongArchitect := architect
	wrongArchitect.Version = "1.6.3"
	for _, row := range []struct {
		name, role, want string
		kit              []Build
	}{
		{"host", "host", "matched", []Build{architect, stacking}},
		{"guest", "guest", "matched", []Build{stacking, architect}},
		{"solo", "solo", "matched", []Build{architect, stacking}},
		{"menu cannot arm", "menu", "role-mismatch", []Build{architect, stacking}},
		{"unknown role", "unassigned", "role-mismatch", []Build{architect, stacking}},
		{"ARCHITECT alone", "host", "missing-mod", []Build{architect}},
		{"Inventory Stacking alone", "host", "missing-mod", []Build{stacking}},
		{"same version with modified binary", "host", "build-mismatch", []Build{architect, wrongStacking}},
		{"other ARCHITECT version", "host", "build-mismatch", []Build{wrongArchitect, stacking}},
	} {
		t.Run(row.name, func(t *testing.T) {
			decisions := c.Match(row.kit, row.role)
			index := slices.IndexFunc(decisions, func(d Decision) bool { return d.ID == droneDeliveryRule })
			if index < 0 || decisions[index].Reason != row.want ||
				(decisions[index].State == "eligible") != (row.want == "matched") {
				t.Fatalf("unexpected drone delivery decision: %+v", decisions)
			}
		})
	}
	c.Repairs[6].Roles = []string{"host", "guest", "menu"}
	raw, err := json.Marshal(c)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := parseCatalog(raw); !errors.Is(err, ErrInvalid) {
		t.Fatal("an altered catalog authorized a menu repair")
	}
}

func droneDeliveryReceipt(t *testing.T, current *Catalog) Receipt {
	t.Helper()
	r := receiptFixture(t, current)
	r.Session = "41079d56aa2c42119deaa594be3f90ea"
	r.Role = "host"
	r.Kit = slices.Clone(review(t, current, droneDeliveryRule).Requires)
	r.Decisions = []Decision{{ID: droneDeliveryRule, Revision: 1, State: "armed", Reason: "active", Checks: 3}}
	r.Incidents = []Incident{{Fingerprint: droneCargoFingerprint, Count: 1}}
	return r
}

func TestDroneDeliveryReceiptValidatesWorldAndFingerprint(t *testing.T) {
	current := reviewedCatalog(t)
	for _, row := range []struct {
		name   string
		change func(*Receipt)
		want   error
	}{
		{"reviewed", func(_ *Receipt) {}, nil},
		{"paused", func(r *Receipt) { r.Decisions[0].State, r.Decisions[0].Reason = "withdrawn", "operator-disabled" }, nil},
		{"partial kit", func(r *Receipt) { r.Kit = r.Kit[:1] }, ErrInvalid},
		{"menu cannot arm", func(r *Receipt) { r.Role = "menu" }, ErrInvalid},
		{"changed game cannot arm", func(r *Receipt) { r.GameModule = "00000000-0000-0000-0000-000000000001" }, ErrInvalid},
		{"raw incident not accepted", func(r *Receipt) { r.Incidents[0].Fingerprint += " guessed" }, ErrInvalid},
		{"old catalog not current", func(r *Receipt) { r.CatalogSHA256 = storageRepairCatalogSHA256 }, ErrCatalog},
	} {
		t.Run(row.name, func(t *testing.T) {
			receipt := droneDeliveryReceipt(t, current)
			row.change(&receipt)
			if err := current.ValidateReceipt(receipt); !errors.Is(err, row.want) {
				t.Fatalf("receipt validation got %v, want %v", err, row.want)
			}
		})
	}
}

func TestDroneDeliveryCatalogUpgradeKeepsPriorHistory(t *testing.T) {
	current := reviewedCatalog(t)
	prior := historicalCatalog(t, 2)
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
	oldReceipt := storageDisplayReceipt(t, prior)
	oldRecord := applyTestReceipt(t, older, prior, oldReceipt)
	if err := older.Close(); err != nil {
		t.Fatal(err)
	}

	store := openTestStore(t, path)
	oldHistory, err := store.History(HistoryQuery{KitID: oldRecord.KitID, RepairID: storageDisplayRule,
		Fingerprint: storageDisplayFingerprint})
	if err != nil || len(oldHistory) != 1 || oldHistory[0].CatalogSHA256 != prior.Digest ||
		!slices.Equal(oldHistory[0].Decisions, oldReceipt.Decisions) {
		t.Fatalf("opening the current catalog lost revision 2 history, error %v", err)
	}
	receipt := droneDeliveryReceipt(t, current)
	newRecord := applyTestReceipt(t, store, current, receipt)
	history, err := store.History(HistoryQuery{KitID: newRecord.KitID, RepairID: droneDeliveryRule,
		Fingerprint: droneCargoFingerprint})
	if err != nil || !newRecord.Recorded || len(history) != 1 || history[0].CatalogSHA256 != current.Digest ||
		!slices.Equal(history[0].Decisions, receipt.Decisions) || !slices.Equal(history[0].Incidents, receipt.Incidents) {
		t.Fatalf("confirmed drone loss was not durably indexed, error %v", err)
	}
	totals, err := store.Stats()
	if err != nil || totals.Receipts != 2 || totals.Unresolved[storageDisplayFingerprint] != 1 ||
		totals.Unresolved[droneCargoFingerprint] != 1 {
		t.Fatalf("catalog update lost an earlier outcome or a confirmed loss, error %v", err)
	}
}
