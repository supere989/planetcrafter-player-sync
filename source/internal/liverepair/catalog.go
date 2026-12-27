// Package liverepair describes reviewed in-memory repairs and stores the
// desktop's bounded, local evidence for their decisions.
package liverepair

import (
	"bytes"
	"crypto/sha256"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"slices"
	"strings"
)

const (
	SchemaVersion = 1
	ReceiptLimit  = 128 << 10
	KitLimit      = 256
	decisionLimit = 64
)

var (
	ErrInvalid = errors.New("invalid live repair data")
	ErrSchema  = errors.New("unsupported live repair schema")
	ErrCatalog = errors.New("live repair catalog differs")
	ErrStale   = errors.New("live repair receipt went backwards")
	ErrBusy    = errors.New("live repair database is busy")
	ErrStorage = errors.New("live repair database unavailable")
)

//go:embed catalog.json
var catalogJSON []byte

// Build is the verified identity of one enabled plugin. It carries no path,
// package manager state, display name, or executable code.
type Build struct {
	GUID    string `json:"guid"`
	Version string `json:"version"`
	SHA256  string `json:"sha256"`
}

func (build Build) matches(other Build) bool {
	return strings.EqualFold(build.GUID, other.GUID) && build.Version == other.Version &&
		strings.EqualFold(build.SHA256, other.SHA256)
}

// Rule selects a compiled handler. Its dependencies are an exact subset of
// the current kit. Changing them or the behavior requires a reviewed revision.
type Rule struct {
	ID           string   `json:"id"`
	Revision     int      `json:"revision"`
	Handler      string   `json:"handler"`
	Title        string   `json:"title"`
	Roles        []string `json:"roles"`
	Activation   string   `json:"activation"`
	ConfigKey    string   `json:"configKey"`
	Requires     []Build  `json:"requires"`
	Alternatives []Build  `json:"alternatives,omitempty"`
	Fingerprints []string `json:"fingerprints"`
	Conflicts    []string `json:"conflicts"`
	Provenance   string   `json:"provenance"`
	Revoked      bool     `json:"revoked"`
}

// Catalog is the shared reviewed data embedded in both applications. Digest
// covers the exact bytes and is used to require agreement between applications.
type Catalog struct {
	Schema     int    `json:"schema"`
	Revision   int    `json:"revision"`
	GameModule string `json:"gameModule"`
	Repairs    []Rule `json:"repairs"`
	Digest     string `json:"-"`
}

// Load returns the embedded, validated catalog. Treat it as immutable.
func Load() (*Catalog, error) {
	return parseCatalog(catalogJSON)
}

func parseCatalog(data []byte) (*Catalog, error) {
	var catalog Catalog
	if err := decodeObject(data, &catalog); err != nil {
		return nil, err
	}
	if catalog.Schema != SchemaVersion {
		return nil, ErrSchema
	}
	if catalog.Revision < 1 || !validModule(catalog.GameModule) ||
		len(catalog.Repairs) == 0 || len(catalog.Repairs) > decisionLimit {
		return nil, ErrInvalid
	}

	// Rule, handler, and setting identifiers are shared with compiled hooks.
	// Catalog additions must extend the bridge and this list in the same review.
	handlers := map[string]string{
		"guest-callback":       "PreserveGuestInventoryCallbacks",
		"architect-ghost":      "GuardArchitectGhostLifetime",
		"inventory-prefetch":   "GuardInventoryPrefetchLifetime",
		"manual-mining-key":    "PreferAutoMineManualC",
		"menu-font-diagnostic": "GuardModConfMenuFontDiagnostic",
		"storage-display":      "GuardStorageDisplayLifetime",
		"drone-delivery":       "GuardDroneDeliveryMoves",
		"inventory-empty-grid": "GuardEmptyInventoryGrid",
	}
	seen := make(map[string]bool, len(catalog.Repairs))
	fingerprints := make(map[string]bool, len(catalog.Repairs))
	for _, rule := range catalog.Repairs {
		if rule.Revision < 1 || rule.Handler != rule.ID || handlers[rule.Handler] == "" ||
			handlers[rule.Handler] != rule.ConfigKey || seen[rule.ID] ||
			rule.Activation != "preventive" || len(rule.Title) == 0 || len(rule.Title) > 100 ||
			len(rule.Provenance) == 0 || len(rule.Provenance) > 256 ||
			len(rule.Requires) == 0 || len(rule.Requires) > 16 ||
			len(rule.Roles) == 0 || len(rule.Roles) > 4 ||
			len(rule.Fingerprints) == 0 || len(rule.Fingerprints) > 8 ||
			len(rule.Conflicts) > decisionLimit {
			return nil, ErrInvalid
		}
		seen[rule.ID] = true
		required, ok := canonicalKit(rule.Requires)
		if !ok {
			return nil, ErrInvalid
		}
		if len(rule.Alternatives) > 0 {
			if _, ok := canonicalKit(rule.Alternatives); !ok {
				return nil, ErrInvalid
			}
			for _, alternative := range rule.Alternatives {
				if !slices.ContainsFunc(required, func(primary Build) bool {
					return strings.EqualFold(primary.GUID, alternative.GUID)
				}) {
					return nil, ErrInvalid
				}
			}
		}
		for i, role := range rule.Roles {
			if !validRole(role) || role == "unassigned" || slices.Contains(rule.Roles[:i], role) {
				return nil, ErrInvalid
			}
		}
		if (rule.Handler == "storage-display" || rule.Handler == "drone-delivery" || rule.Handler == "inventory-empty-grid") &&
			(len(rule.Roles) != 3 || slices.Contains(rule.Roles, "menu")) {
			return nil, ErrInvalid
		}
		for _, fingerprint := range rule.Fingerprints {
			if !validFingerprint(fingerprint) || fingerprint == "unknown" || fingerprints[fingerprint] {
				return nil, ErrInvalid
			}
			fingerprints[fingerprint] = true
		}
	}
	for _, rule := range catalog.Repairs {
		for i, conflict := range rule.Conflicts {
			other, found := catalog.Lookup(conflict)
			if !found || conflict == rule.ID || slices.Contains(rule.Conflicts[:i], conflict) ||
				!slices.Contains(other.Conflicts, rule.ID) {
				return nil, ErrInvalid
			}
		}
	}

	catalog.Digest = digest(data)
	return &catalog, nil
}

func (c *Catalog) Lookup(id string) (Rule, bool) {
	for _, rule := range c.Repairs {
		if rule.ID == id {
			return rule, true
		}
	}
	return Rule{}, false
}

// KitSHA256 fingerprints the same sorted build tuples as the game bridge.
// The exact UTF-8 input for each row is guid, tab, version, tab, sha256, LF.
// GUIDs and hex digits are lowercase. Invalid and duplicate builds return "".
func KitSHA256(kit []Build) string {
	normalized, ok := canonicalKit(kit)
	if !ok {
		return ""
	}
	return kitDigest(normalized)
}

func kitDigest(normalized []Build) string {
	var canonical strings.Builder
	for _, build := range normalized {
		canonical.WriteString(build.GUID)
		canonical.WriteByte('\t')
		canonical.WriteString(build.Version)
		canonical.WriteByte('\t')
		canonical.WriteString(build.SHA256)
		canonical.WriteByte('\n')
	}
	return digest([]byte(canonical.String()))
}

func canonicalKit(kit []Build) ([]Build, bool) {
	if len(kit) > KitLimit {
		return nil, false
	}
	normalized := make([]Build, len(kit))
	for i, build := range kit {
		if !validToken(build.GUID, 128, "_.-") || !validToken(build.Version, 64, "_.+-") ||
			!validHex(strings.ToLower(build.SHA256), sha256.Size*2) {
			return nil, false
		}
		build.GUID = strings.ToLower(build.GUID)
		build.SHA256 = strings.ToLower(build.SHA256)
		normalized[i] = build
	}
	slices.SortFunc(normalized, func(a, b Build) int { return strings.Compare(a.GUID, b.GUID) })
	for i := 1; i < len(normalized); i++ {
		if normalized[i-1].GUID == normalized[i].GUID {
			return nil, false
		}
	}
	return normalized, true
}

// Match previews applicability for known rules with at least one dependency
// present. It never claims a handler is armed. The bridge additionally checks
// the actual game assembly, hook probes, enabled preferences and live role.
func (c *Catalog) Match(kit []Build, role string) []Decision {
	normalized, ok := canonicalKit(kit)
	if !ok || !validRole(role) {
		return nil
	}
	builds := make(map[string]Build, len(normalized))
	for _, build := range normalized {
		builds[build.GUID] = build
	}

	var results []Decision
	for _, rule := range c.Repairs {
		present, exact := 0, 0
		for _, required := range rule.Requires {
			build, found := builds[strings.ToLower(required.GUID)]
			if found {
				present++
				if required.matches(build) || slices.ContainsFunc(rule.Alternatives, build.matches) {
					exact++
				}
			}
		}
		if present == 0 {
			continue
		}

		decision := Decision{ID: rule.ID, Revision: rule.Revision, State: "blocked"}
		switch {
		case rule.Revoked:
			decision.Reason = "revoked"
		case !slices.Contains(rule.Roles, role):
			decision.Reason = "role-mismatch"
		case exact != present:
			decision.Reason = "build-mismatch"
		case present != len(rule.Requires):
			decision.Reason = "missing-mod"
		default:
			decision.State, decision.Reason = "eligible", "matched"
		}
		results = append(results, decision)
	}

	for i, decision := range results {
		if decision.State != "eligible" {
			continue
		}
		rule, _ := c.Lookup(decision.ID)
		for _, other := range results {
			if (other.State == "eligible" || other.Reason == "conflict") && slices.Contains(rule.Conflicts, other.ID) {
				results[i].State, results[i].Reason = "blocked", "conflict"
				break
			}
		}
	}
	return results
}

func validModule(value string) bool {
	if len(value) != 36 || value[8] != '-' || value[13] != '-' || value[18] != '-' || value[23] != '-' {
		return false
	}
	return validHex(strings.ReplaceAll(value, "-", ""), 32)
}

func validHex(value string, length int) bool {
	if len(value) != length {
		return false
	}
	for i := range len(value) {
		ch := value[i]
		if (ch < '0' || ch > '9') && (ch < 'a' || ch > 'f') {
			return false
		}
	}
	return true
}

func validToken(value string, limit int, extra string) bool {
	if value == "" || len(value) > limit {
		return false
	}
	for i := range len(value) {
		ch := value[i]
		if (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') {
			continue
		}
		if !strings.ContainsRune(extra, rune(ch)) {
			return false
		}
	}
	return true
}

func digest(data []byte) string {
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

func validRole(role string) bool {
	switch role {
	case "host", "guest", "solo", "menu", "unassigned":
		return true
	}
	return false
}

func validFingerprint(fingerprint string) bool {
	switch fingerprint {
	case "inventory-callback-empty", "architect-ghost-destroyed", "inventory-prefetch-destroyed",
		"manual-mining-key-conflict", "font-missing-color", "storage-display-refresh", "drone-cargo-destroyed",
		"inventory-grid-empty", "unknown":
		return true
	}
	return false
}

// decodeObject rejects duplicate keys before typed decoding. Both the Unity
// bridge and Go use case-insensitive field matching by default.
func decodeObject(data []byte, output any) error {
	if len(data) == 0 || len(data) > ReceiptLimit {
		return ErrInvalid
	}
	check := json.NewDecoder(bytes.NewReader(data))
	check.UseNumber()
	token, err := check.Token()
	if err != nil || token != json.Delim('{') || !uniqueChildren(check, token, 0) {
		return ErrInvalid
	}
	if _, err := check.Token(); err != io.EOF {
		return ErrInvalid
	}
	decode := json.NewDecoder(bytes.NewReader(data))
	decode.DisallowUnknownFields()
	if err := decode.Decode(output); err != nil {
		return ErrInvalid
	}
	return nil
}

func uniqueChildren(decoder *json.Decoder, token json.Token, depth int) bool {
	open, isDelimiter := token.(json.Delim)
	if !isDelimiter {
		return true
	}
	if depth >= 12 || (open != '{' && open != '[') {
		return false
	}
	var seen map[string]bool
	if open == '{' {
		seen = make(map[string]bool)
	}
	for decoder.More() {
		if open == '{' {
			name, err := decoder.Token()
			key, ok := name.(string)
			key = strings.ToLower(key)
			if err != nil || !ok || !validToken(key, 128, "_") || seen[key] {
				return false
			}
			seen[key] = true
		}
		value, err := decoder.Token()
		if err != nil || !uniqueChildren(decoder, value, depth+1) {
			return false
		}
	}
	close, err := decoder.Token()
	return err == nil && ((open == '{' && close == json.Delim('}')) || (open == '[' && close == json.Delim(']')))
}
