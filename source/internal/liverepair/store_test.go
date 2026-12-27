package liverepair

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sync"
	"testing"

	bolt "go.etcd.io/bbolt"
)

func openTestStore(t *testing.T, path string) *Store {
	t.Helper()
	store, err := Open(path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = store.Close() })
	return store
}

func applyTestReceipt(t *testing.T, store *Store, c *Catalog, r Receipt) ApplyResult {
	t.Helper()
	result, err := store.Apply(c, r)
	if err != nil {
		t.Fatal(err)
	}
	return result
}

func TestStoreJournalsChangesAndSurvivesRestart(t *testing.T) {
	c := reviewedCatalog(t)
	receipt := receiptFixture(t, c)
	path := filepath.Join(t.TempDir(), "live-repairs.db")
	store := openTestStore(t, path)
	first := applyTestReceipt(t, store, c, receipt)
	if !first.Recorded || first.Replay || first.Gap != 0 || first.KitID != KitSHA256(receipt.Kit) {
		t.Fatalf("unexpected first record %+v", first)
	}
	receipt.Sequence, receipt.At, receipt.Decisions[0].Checks = 2, receipt.At+4, 5
	if result := applyTestReceipt(t, store, c, receipt); result.Recorded || result.Replay || result.Gap != 0 {
		t.Fatalf("identical heartbeat did not coalesce %+v", result)
	}
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	store = openTestStore(t, path)
	if result := applyTestReceipt(t, store, c, receipt); !result.Replay || result.Recorded || result.KitID != "" {
		t.Fatalf("database accepted a stale receipt after restart %+v", result)
	}
	receipt.Sequence, receipt.At, receipt.Dropped = 4, receipt.At+8, 1
	receipt.Incidents = []Incident{{Fingerprint: "inventory-callback-empty", Count: 2}}
	receipt.Decisions[0] = Decision{
		ID: "guest-callback", Revision: review(t, c, "guest-callback").Revision, State: "intervened", Reason: "handled", Checks: 8, Interventions: 1,
	}
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded || result.Replay || result.Gap != 1 {
		t.Fatalf("missed intervention or gap %+v", result)
	}
	receipt.Sequence, receipt.At = 5, receipt.At+4
	receipt.Incidents[0].Count = 3
	receipt.Decisions[0].Errors = 1
	receipt.Decisions[0].State, receipt.Decisions[0].Reason = "failed", "recurred"
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded {
		t.Fatal("repeat failure did not enter the journal")
	}
	receipt.Sequence, receipt.At = 6, receipt.At+4
	receipt.Incidents[0].Count--
	if _, err := store.Apply(c, receipt); !errors.Is(err, ErrStale) {
		t.Fatalf("accepted decreasing incident counts: %v", err)
	}
	records, err := store.Recent(50)
	if err != nil || len(records) != 3 {
		t.Fatalf("records %d, error %v", len(records), err)
	}
	if records[0].Sequence != 5 || records[0].Decisions[0].State != "failed" ||
		records[1].Sequence != 4 || records[1].Gap != 1 || records[2].Sequence != 1 {
		t.Fatalf("unexpected descending record order %+v", records)
	}
	if records[0].SessionKey != records[2].SessionKey || len(records[0].Kit) != 1 || records[0].Kit[0] != receipt.Kit[0] {
		t.Fatal("binding pseudonym or kit index missing")
	}
	query := HistoryQuery{
		KitID: first.KitID, SessionKey: records[0].SessionKey, RepairID: "guest-callback",
		Fingerprint: "inventory-callback-empty", Limit: 100,
	}
	history, err := store.History(query)
	if err != nil || len(history) != 2 || history[1].Sequence != 4 {
		t.Fatalf("filtered history %+v, error %v", history, err)
	}
	kits, err := store.KitsForBuild(receipt.Kit[0], 2)
	if err != nil || len(kits) != 1 || kits[0] != first.KitID {
		t.Fatalf("kit membership %v, error %v", kits, err)
	}
	totals, err := store.Stats()
	if err != nil || totals.Receipts != 4 || totals.Journaled != 3 || totals.Coalesced != 1 || totals.SequenceGaps != 1 ||
		totals.Dropped != 1 || totals.RuleFailures != 1 || totals.Unresolved["inventory-callback-empty"] != 3 {
		t.Fatalf("unexpected durable statistics %+v, error %v", totals, err)
	}
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	persisted, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	output, err := json.Marshal(records)
	if err != nil {
		t.Fatal(err)
	}
	if bytes.Contains(persisted, []byte(receipt.Session)) || bytes.Contains(output, []byte(receipt.Session)) {
		t.Fatal("raw binding escaped into durable data")
	}
}

func TestStoreKeepsBoundedIndexes(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	receipt := receiptFixture(t, c)
	firstBuild := receipt.Kit[0]
	applyTestReceipt(t, store, c, receipt)
	receipt.Decisions = nil
	for i := 1; i <= journalLimit+2; i++ {
		receipt.Session = fmt.Sprintf("%032x", i)
		receipt.Kit = []Build{{GUID: "test.plugin", Version: fmt.Sprintf("1.0.%d", i), SHA256: firstBuild.SHA256}}
		applyTestReceipt(t, store, c, receipt)
	}
	totals, err := store.Stats()
	if err != nil || totals.Journaled != journalLimit+3 || totals.RetiredRecords != 3 {
		t.Fatalf("history was not bounded %+v, %v", totals, err)
	}
	kits, err := store.KitsForBuild(firstBuild, 1)
	if err != nil || len(kits) != 0 {
		t.Fatalf("retired kit is still indexed %v, %v", kits, err)
	}
	if err := store.db.View(func(tx *bolt.Tx) error {
		for bucket, expected := range map[string]int{
			string(historyBucket): journalLimit, string(sequenceBucket): journalLimit, string(kitBucket): journalLimit,
			string(buildBucket): journalLimit, string(kitHistoryBucket): journalLimit, string(sessionBucket): sessionLimit,
		} {
			if got := tx.Bucket([]byte(bucket)).Stats().KeyN; got != expected {
				t.Errorf("%s stored %d keys, want %d", bucket, got, expected)
			}
		}
		for _, bucket := range [][]byte{catalogBucket, ruleBucket, fingerprintBucket} {
			if tx.Bucket(bucket).Stats().KeyN == 0 {
				t.Errorf("%s lacks the installed reviewed catalog", bucket)
			}
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
}

func TestStoreSummarizesRepeatedActivityAndKeepsLatestCounts(t *testing.T) {
	c := reviewedCatalog(t)
	path := filepath.Join(t.TempDir(), "live-repairs.db")
	store := openTestStore(t, path)
	receipt := receiptFixture(t, c)
	startAt := receipt.At
	applyTestReceipt(t, store, c, receipt)
	receipt.Sequence, receipt.At = 3, startAt+1
	receipt.Decisions[0] = Decision{
		ID: "guest-callback", Revision: review(t, c, "guest-callback").Revision, State: "intervened", Reason: "handled", Checks: 8, Interventions: 1,
	}
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded || result.Gap != 1 {
		t.Fatalf("first intervention was lost: %+v", result)
	}
	receipt.Sequence, receipt.At, receipt.Dropped = 5, startAt+2, 1
	receipt.Decisions[0].Errors = 1
	receipt.Incidents = []Incident{{Fingerprint: "inventory-callback-empty", Count: 1}}
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded {
		t.Fatalf("first failure and drop were lost: %+v", result)
	}
	firstFailureAt := receipt.At
	receipt.Sequence, receipt.At, receipt.Dropped = 7, startAt+3, 2
	receipt.Decisions[0].Checks, receipt.Decisions[0].Interventions, receipt.Decisions[0].Errors = 12, 3, 4
	receipt.Incidents[0].Count = 4
	if result := applyTestReceipt(t, store, c, receipt); result.Recorded || result.Gap != 1 {
		t.Fatalf("repeat counts crowded the journal: %+v", result)
	}
	history, err := store.Recent(10)
	if err != nil || len(history) != 3 || history[0].Sequence != 5 || history[0].Summary {
		t.Fatalf("early events disappeared: %+v, %v", history, err)
	}

	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	store = openTestStore(t, path)
	if err := store.db.View(func(tx *bolt.Tx) error {
		var saved checkpoint
		if err := readValue(tx.Bucket(sessionBucket), []byte(history[0].SessionKey), &saved); err != nil {
			return err
		}
		if saved.Last.Sequence != 7 || saved.Last.Decisions[0].Checks != 12 ||
			saved.Last.Decisions[0].Interventions != 3 || saved.Last.Decisions[0].Errors != 4 ||
			saved.Last.Dropped != 2 || !saved.PendingActivity || saved.PendingGap != 1 {
			t.Errorf("coalescing lost durable counters: %+v", saved)
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}

	// A heartbeat after the period publishes the pending totals, even when
	// the activity stopped with the coalesced checkpoint.
	receipt.Sequence, receipt.At = 9, firstFailureAt+checkpointPeriod
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded || result.Gap != 1 {
		t.Fatalf("pending counters were never summarized: %+v", result)
	}
	history, err = store.Recent(10)
	if err != nil || len(history) != 4 || !history[0].Summary || history[0].Gap != 2 ||
		history[0].Sequence != 9 || history[0].Incidents[0].Count != 4 {
		t.Fatalf("bad summary or gap roll-up: %+v, %v", history, err)
	}
	totals, err := store.Stats()
	if err != nil || totals.Receipts != 5 || totals.SequenceGaps != 4 || totals.Dropped != 2 ||
		totals.Summaries != 1 || totals.Coalesced != 1 || totals.Unresolved["inventory-callback-empty"] != 4 {
		t.Fatalf("incorrect totals for read frequency and actual dropped observations: %+v, %v", totals, err)
	}
}

func TestStoreDoesNotJournalSkippedSnapshotsAlone(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	receipt := receiptFixture(t, c)
	applyTestReceipt(t, store, c, receipt)
	for i := 0; i < 5; i++ {
		receipt.Sequence += 4
		receipt.At += checkpointPeriod
		if result := applyTestReceipt(t, store, c, receipt); result.Recorded || result.Gap != 3 {
			t.Fatalf("periodic polling gaps created a journal event: %+v", result)
		}
	}
	totals, err := store.Stats()
	if err != nil || totals.Journaled != 1 || totals.SequenceGaps != 15 || totals.Dropped != 0 {
		t.Fatalf("polling gap and dropped observation counts conflated: %+v, %v", totals, err)
	}
}

func TestStoreJournalsTransitionsAfterSustainedActivity(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	receipt := receiptFixture(t, c)
	receipt.Incidents = []Incident{{Fingerprint: "unknown", Count: 1}}
	applyTestReceipt(t, store, c, receipt)
	for i := 0; i < journalLimit+1; i++ {
		receipt.Sequence += 2
		receipt.At += checkpointPeriod
		receipt.Decisions[0].Checks++
		receipt.Incidents[0].Count++
		applyTestReceipt(t, store, c, receipt)
	}
	// Leave the current scope before the next periodic summary. The journal
	// retains the latest reported counts from the prior scope as a summary.
	receipt.Sequence++
	receipt.At++
	receipt.Decisions[0].Checks++
	receipt.Incidents[0].Count++
	if result := applyTestReceipt(t, store, c, receipt); result.Recorded {
		t.Fatalf("repeated activity bypassed the summary period: %+v", result)
	}
	previousChecks, previousSequence := receipt.Decisions[0].Checks, receipt.Sequence
	receipt.Sequence++
	receipt.At++
	receipt.Generation++
	receipt.Role = "host"
	receipt.Decisions[0].Checks = 0
	receipt.Decisions[0].State, receipt.Decisions[0].Reason = "blocked", "role-mismatch"
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded {
		t.Fatalf("host/guest transition was combined with other activity: %+v", result)
	}
	records, err := store.Recent(100)
	if err != nil || len(records) != summaryLimit+2 {
		t.Fatalf("history retained %d rows rather than %d: %v", len(records), summaryLimit+2, err)
	}
	oldest := records[len(records)-1]
	if oldest.Summary || oldest.Sequence != 1 || oldest.Incidents[0].Count != 1 {
		t.Fatalf("old summary displaced the first error: %+v", oldest)
	}
	transition, closing := records[0], records[1]
	if transition.Summary || transition.Role != "host" || transition.Decisions[0].Reason != "role-mismatch" ||
		!closing.Summary || closing.Role != "guest" || closing.Sequence != previousSequence ||
		closing.Decisions[0].Checks != previousChecks {
		t.Fatalf("lost the last guest checks or first host decision: %+v %+v", transition, closing)
	}
	totals, err := store.Stats()
	if err != nil || totals.Summaries-totals.RetiredSummaries != summaryLimit ||
		totals.RetiredRecords != totals.RetiredSummaries || totals.Unresolved["unknown"] != receipt.Incidents[0].Count {
		t.Fatalf("summary retention corrupted durable audit: %+v, %v", totals, err)
	}
}

func TestStoreRetiresSummariesBeforeDecisionsAtCapacity(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	receipt := receiptFixture(t, c)
	applyTestReceipt(t, store, c, receipt)
	for range journalLimit - 2 {
		receipt.Sequence++
		receipt.At++
		alternateRepairDecision(&receipt.Decisions[0])
		applyTestReceipt(t, store, c, receipt)
	}
	receipt.Sequence++
	receipt.At += checkpointPeriod
	receipt.Decisions[0].Checks++
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded {
		t.Fatalf("expected a summary in the final available slot: %+v", result)
	}
	summarySequence := receipt.Sequence
	receipt.Sequence++
	receipt.At++
	alternateRepairDecision(&receipt.Decisions[0])
	if result := applyTestReceipt(t, store, c, receipt); !result.Recorded {
		t.Fatalf("real decision was not written: %+v", result)
	}
	receipt.Sequence++
	receipt.At += checkpointPeriod
	receipt.Decisions[0].Checks++
	if result := applyTestReceipt(t, store, c, receipt); result.Recorded {
		t.Fatalf("summary displaced a real decision: %+v", result)
	}
	if err := store.db.View(func(tx *bolt.Tx) error {
		history := tx.Bucket(historyBucket)
		if count := history.Stats().KeyN; count != journalLimit {
			t.Fatalf("got %d retained entries, want %d", count, journalLimit)
		}
		var oldest Record
		if err := readValue(history, numberKey(1), &oldest); err != nil {
			return err
		}
		if oldest.Sequence != 1 || history.Get(numberKey(summarySequence)) != nil {
			t.Fatal("retention removed an early decision or kept the superseded summary")
		}
		return nil
	}); err != nil {
		t.Fatal(err)
	}
	totals, err := store.Stats()
	if err != nil || totals.Journaled != journalLimit+1 || totals.Summaries != 1 ||
		totals.RetiredRecords != 1 || totals.RetiredSummaries != 1 {
		t.Fatalf("retention counts disagree with durable journal: %+v, %v", totals, err)
	}
}

func alternateRepairDecision(decision *Decision) {
	if decision.State == "armed" {
		decision.State, decision.Reason = "blocked", "condition-inactive"
	} else {
		decision.State, decision.Reason = "armed", "active"
	}
}

func TestStoreRejectsStaleScopeOrDecisionCounters(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	first := receiptFixture(t, c)
	first.Generation = 2
	applyTestReceipt(t, store, c, first)

	for _, test := range []struct {
		name string
		edit func(*Receipt)
	}{
		{"old generation", func(r *Receipt) { r.Generation-- }},
		{"same generation scope changed", func(r *Receipt) {
			r.Role, r.Decisions[0].State, r.Decisions[0].Reason = "host", "blocked", "role-mismatch"
		}},
		{"stale rule counts", func(r *Receipt) { r.Decisions[0].Checks-- }},
	} {
		t.Run(test.name, func(t *testing.T) {
			next := receiptFixture(t, c)
			next.Sequence, next.Generation = 2, first.Generation
			test.edit(&next)
			if _, err := store.Apply(c, next); !errors.Is(err, ErrStale) {
				t.Fatalf("invalid checkpoint accepted: %v", err)
			}
		})
	}
	next := receiptFixture(t, c)
	next.Sequence, next.Generation = 2, first.Generation+1
	next.Role, next.Decisions[0].State, next.Decisions[0].Reason = "host", "blocked", "role-mismatch"
	next.Decisions[0].Checks = 0
	if result := applyTestReceipt(t, store, c, next); !result.Recorded || result.Gap > 0 {
		t.Fatalf("new scope failed to reset counters %+v", result)
	}
}

func TestStoreBusyAndUnknownDatabaseSchema(t *testing.T) {
	path := filepath.Join(t.TempDir(), "live-repairs.db")
	store := openTestStore(t, path)
	if competing, err := Open(path); !errors.Is(err, ErrBusy) {
		if competing != nil {
			_ = competing.Close()
		}
		t.Fatalf("unexpected competing open %v", err)
	}
	if err := store.db.Update(func(tx *bolt.Tx) error {
		return tx.Bucket(metaBucket).Put(schemaKey, numberKey(databaseSchema+1))
	}); err != nil {
		t.Fatal(err)
	}
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	reopened, err := Open(path)
	if reopened != nil {
		_ = reopened.Close()
	}
	if !errors.Is(err, ErrSchema) {
		t.Fatalf("future schema was treated as current: %v", err)
	}
}

func TestStoreRejectsNonFilesAndSymlinks(t *testing.T) {
	dir := t.TempDir()
	if store, err := Open(dir); store != nil || !errors.Is(err, ErrStorage) {
		t.Fatalf("directory accepted as database %v", err)
	}
	target, link := filepath.Join(dir, "real"), filepath.Join(dir, "link")
	data := []byte("unrelated file")
	if err := os.WriteFile(target, data, 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink(target, link); err != nil {
		t.Skip("test environment cannot create a symlink")
	}
	if store, err := Open(link); store != nil || !errors.Is(err, ErrStorage) {
		t.Fatalf("link accepted as database %v", err)
	}
	readback, err := os.ReadFile(target)
	if err != nil || !bytes.Equal(readback, data) {
		t.Fatalf("link target changed %v", err)
	}
}

func TestStoreConcurrentReadersAndWriters(t *testing.T) {
	c := reviewedCatalog(t)
	store := openTestStore(t, filepath.Join(t.TempDir(), "live-repairs.db"))
	baseline := receiptFixture(t, c)
	var workers sync.WaitGroup
	for i := range 12 {
		workers.Add(1)
		go func() {
			defer workers.Done()
			receipt := baseline
			receipt.Session = fmt.Sprintf("%032x", i)
			if r, err := store.Apply(c, receipt); err != nil || !r.Recorded {
				t.Errorf("writer %d result %+v, error %v", i, r, err)
			}
			if _, err := store.Recent(5); err != nil {
				t.Errorf("reader %d error %v", i, err)
			}
		}()
	}
	workers.Wait()
	if total, err := store.Stats(); err != nil || total.Receipts != 12 {
		t.Fatalf("lost concurrent receipts %+v, %v", total, err)
	}
}
