package desktop

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
)

// The Vortex prerequisite bundle contains the pinned BepInEx 5.4.23.6
// loader, Nexus ModConfMenu 5 and a Player Sync bridge. The target manifest
// differs only in PlayerSyncPlugin.dll.
const (
	vortexPrerequisiteOldManifest      = "44fb884b2ec0b4b5ce3860500a269e6f409dbd50c92ea2ffe505ceb55a17af60"
	vortexPrerequisite115Manifest      = "1757a41ef1ebb81b88a5a42de2a84506fd65e74b43b09164175697af86581243"
	vortexPrerequisiteLabManifest      = "ba1c8e41aed4d905350ac372d10c6287680e652a53e282ed9538bdaf925a53cd"
	vortexPrerequisiteRC5Manifest      = "f5a579afb4e31edc4efc12a297513afa75f678ee9a29a540b801a549bd848bbf"
	vortexPrerequisiteRC7Manifest      = "1cb944c7a0840ef018544fae2f6452716a67ef88b421664da9f7fc90f2db9b29"
	vortexPrerequisiteRC11Manifest     = "854443360b4d3ed0e93a9a9515b48434864539a39a9b866d71922d4670a0e2dc"
	vortexPrerequisiteNativeManifest   = "f3cfaaa3ad8e56ea6f88cff4a4c1c989a302af5558f473e367b11e5f36dfccb0"
	vortexPrerequisite120Manifest      = "2f01f8e7a7718ed8ca5334bce21f60687fddda28f3559e480a1cad84de9b2ed0"
	vortexPrerequisite121Manifest      = "021da66b8d08ec5a1c7cbd1ffbbbe58752c4411ca037150eeb060890b277be47"
	vortexPrerequisiteNewManifest      = "cfffdee3178fc5e53239f87e3a3f0d0a32d2e7ca4692017d07c245ac21f647ca"
	vortexPrerequisiteOldBridgeSHA     = "56e3d5e340bca7fe4f1b09b20edce78791cb61acec2f549c85bedbc76ea65426"
	vortexPrerequisite115BridgeSHA     = "fe689f2878cb4441659ee14bc1063d7a658157cf99da935d4745e6e22baa8836"
	vortexPrerequisiteLabBridgeSHA     = "64003ed407fca8e1a42ea1e964ad7dad1fbef40401e25e559d574282ea8910b4"
	vortexPrerequisiteRC5BridgeSHA     = "9d69fa6933281248a6a6ff4a0fb2728da7baf89653800530407bef4f0af458bd"
	vortexPrerequisiteRC7BridgeSHA     = "c88986a85a0cd073deb93a066b650b7d6c0cd7d01f477e493fa29c92e9387b78"
	vortexPrerequisiteRC11BridgeSHA    = "a838b5fba2a0688bb931e870cd2ec2e692eb2c2c5ed3218b3d9fa275421a4e9e"
	vortexPrerequisiteNativeBridgeSHA  = "72f376b8ce92bc80b1f1f3abb1448134c0a2acd27211a8d69ac49064ed51f0df"
	vortexPrerequisite120BridgeSHA     = "fb658ddb3052b672a4d6b9ac28477ee8bd70413d9bb117b5f4fa7b5098f74739"
	vortexPrerequisite121BridgeSHA     = "8626fbfc7694522a350b054d1efc25be709933389a0df24b5ea802198e8fcccf"
	vortexPrerequisiteNewBridgeSHA     = "ed94a5331c98f7e5b6056389fd51791ad65c4fd6f08f86b33fb245202a0d3a6f"
	vortexPrerequisiteOldBridgeVersion = "1.1.1"
	vortexPrerequisiteBridge           = "BepInEx/" + manualSetupPath
	vortexPrerequisiteCount            = 33
)

var vortexPrerequisiteSource = regexp.MustCompile(`^PlayerSync-Prerequisites-[0-9a-f]{32}$`)
var errVortexPrerequisiteTree = errors.New("The staged Vortex prerequisite package contains missing, extra or unsupported files.")

type vortexPrerequisiteBuild struct {
	version   string
	bridgeSHA string
	manifest  string
}

func knownVortexPrerequisiteSource(bridgeSHA string) (vortexPrerequisiteBuild, bool) {
	switch bridgeSHA {
	case vortexPrerequisiteOldBridgeSHA:
		return vortexPrerequisiteBuild{vortexPrerequisiteOldBridgeVersion, bridgeSHA, vortexPrerequisiteOldManifest}, true
	case vortexPrerequisite115BridgeSHA:
		return vortexPrerequisiteBuild{"1.1.5", bridgeSHA, vortexPrerequisite115Manifest}, true
	case vortexPrerequisiteLabBridgeSHA:
		return vortexPrerequisiteBuild{"1.1.6", bridgeSHA, vortexPrerequisiteLabManifest}, true
	case vortexPrerequisiteRC5BridgeSHA:
		return vortexPrerequisiteBuild{"1.1.6", bridgeSHA, vortexPrerequisiteRC5Manifest}, true
	case vortexPrerequisiteRC7BridgeSHA:
		return vortexPrerequisiteBuild{"1.1.6", bridgeSHA, vortexPrerequisiteRC7Manifest}, true
	case vortexPrerequisiteRC11BridgeSHA:
		return vortexPrerequisiteBuild{"1.1.6", bridgeSHA, vortexPrerequisiteRC11Manifest}, true
	case vortexPrerequisiteNativeBridgeSHA:
		return vortexPrerequisiteBuild{"1.1.6", bridgeSHA, vortexPrerequisiteNativeManifest}, true
	case vortexPrerequisite120BridgeSHA:
		return vortexPrerequisiteBuild{"1.2.0", bridgeSHA, vortexPrerequisite120Manifest}, true
	case vortexPrerequisite121BridgeSHA:
		return vortexPrerequisiteBuild{"1.2.1", bridgeSHA, vortexPrerequisite121Manifest}, true
	default:
		return vortexPrerequisiteBuild{}, false
	}
}

func (build vortexPrerequisiteBuild) knownSource() bool {
	known, ok := knownVortexPrerequisiteSource(build.bridgeSHA)
	return ok && build == known
}

func (build vortexPrerequisiteBuild) matchesPin(pin packItem) bool {
	return pin.SHA256 == build.bridgeSHA && (pin.Version == "" || pin.Version == build.version)
}

func verifiedVortexPrerequisiteUpdate(game *os.Root, profile vortexGameProfiles, bridge setupBundle, prior vortexPrerequisiteBuild) (string, map[string][]byte, error) {
	if !validVortexPrerequisiteBridge(bridge) {
		return "", nil, errors.New("This desktop does not have the verified Player Sync bridge for the Vortex prerequisite update.")
	}
	if !prior.knownSource() {
		return "", nil, errors.New("The current Vortex prerequisite package is outside the verified update.")
	}
	return planVortexPrerequisiteUpdate(game, profile, bridge.DLL, vortexPrerequisiteCount, prior, vortexPrerequisiteNewManifest)
}

func verifiedVortexPrerequisiteTarget(game *os.Root, profile vortexGameProfiles, bridge setupBundle) (string, error) {
	if !validVortexPrerequisiteBridge(bridge) {
		return "", errors.New("This desktop does not have the verified Player Sync bridge for the Vortex prerequisite update.")
	}
	source, _, err := readVerifiedVortexPrerequisitePackage(game, profile, vortexPrerequisiteCount, vortexPrerequisiteNewManifest)
	return source, err
}

func validVortexPrerequisiteBridge(bridge setupBundle) bool {
	return bridge.Version == DesktopVersion && bridge.DLLSHA == vortexPrerequisiteNewBridgeSHA && setupDigest(bridge.DLL) == bridge.DLLSHA
}

func planVortexPrerequisiteUpdate(game *os.Root, profile vortexGameProfiles, bridge []byte, count int, prior vortexPrerequisiteBuild, target string) (string, map[string][]byte, error) {
	source, files, err := readVerifiedVortexPrerequisitePackage(game, profile, count, prior.manifest)
	if err != nil {
		return "", nil, err
	}
	if setupDigest(files[vortexPrerequisiteBridge]) != prior.bridgeSHA {
		return "", nil, errors.New("The deployed bridge differs from the reviewed Vortex prerequisite package.")
	}
	files[vortexPrerequisiteBridge] = slices.Clone(bridge)
	if vortexPrerequisiteDigest(files) != target {
		return "", nil, errors.New("The updated Vortex prerequisite package differs from the verified target build.")
	}
	return source, files, nil
}

func readVerifiedVortexPrerequisitePackage(game *os.Root, profile vortexGameProfiles, count int, manifest string) (string, map[string][]byte, error) {
	if profile.GameID != "planetcrafter" || profile.ActiveID == "" || profile.ActiveID != profile.DeployedID ||
		profile.HostBusy || !sameVortexDirectory(profile.Path, game.Name()) {
		return "", nil, errors.New("Deploy the active Vortex profile before updating its prerequisites.")
	}
	staging, err := openVortexAbsoluteDirectory(profile.StagingPath)
	if err != nil {
		return "", nil, errors.New("Player Sync could not verify the Vortex staging folder.")
	}
	defer staging.Close()
	members, err := vortexBootstrapManifestMembers(game, profile, staging.Name(), map[string][]byte{vortexPrerequisiteBridge: nil})
	source := members[steamPathKey(filepath.FromSlash(vortexPrerequisiteBridge))].source
	if err != nil || !vortexPrerequisiteSource.MatchString(source) {
		return "", nil, errors.New("The deployed Player Sync bridge does not belong to a supported Vortex prerequisite package.")
	}
	pack, err := openVortexDirectories(staging, source)
	if err != nil {
		return "", nil, errors.New("The deployed Vortex prerequisite package is missing or redirected.")
	}
	defer pack.Close()
	files, err := readVortexPrerequisiteTree(pack, count)
	if err != nil {
		return "", nil, err
	}
	if len(files[vortexPrerequisiteBridge]) == 0 || vortexPrerequisiteDigest(files) != manifest {
		return "", nil, errors.New("The staged Vortex prerequisite package differs from the verified build.")
	}
	members, err = vortexBootstrapManifestMembers(game, profile, staging.Name(), files)
	if err != nil || len(members) != count {
		return "", nil, errors.New("The Vortex deployment records do not cover the verified prerequisite package.")
	}
	for name := range files {
		member := members[steamPathKey(filepath.FromSlash(name))]
		if member.method != "hardlink_activator" {
			return "", nil, errors.New("This prerequisite update requires a Vortex hardlink deployment.")
		}
		if member.source != source || member.staging != filepath.Join(source, filepath.FromSlash(name)) {
			return "", nil, errors.New("Vortex deploys a prerequisite file from a different staged path.")
		}
	}
	if owner, err := verifyVortexBootstrapFiles(game, profile, files); err != nil || owner != source {
		return "", nil, errors.New("The active Vortex profile did not deploy all files from the verified prerequisite package.")
	}
	if !vortexPrerequisiteClaimsMatch(game, source, count) {
		return "", nil, errors.New("The prerequisite package has unexpected Vortex deployment records. Review its deployment in Vortex.")
	}
	return source, files, nil
}

// The ordinary bootstrap proof covers the wanted paths. Replacing a package
// also removes its old deployment, so reject additional claims from its owner.
func vortexPrerequisiteClaimsMatch(game *os.Root, source string, count int) bool {
	seen := 0
	for _, name := range []string{".", "BepInEx", "BepInEx/plugins", "BepInEx/core", "BepInEx/patchers"} {
		if _, err := game.Lstat(filepath.FromSlash(name)); errors.Is(err, os.ErrNotExist) {
			continue
		}
		dir, err := openVortexDirectories(game, filepath.FromSlash(name))
		if err != nil {
			return false
		}
		found, err := countVortexPrerequisiteClaims(dir, source)
		dir.Close()
		if err != nil {
			return false
		}
		seen += found
	}
	return seen == count
}

func countVortexPrerequisiteClaims(dir *os.Root, source string) (int, error) {
	names, err := vortexManifestNames(dir)
	if err != nil {
		return 0, err
	}
	count := 0
	for _, name := range names {
		manifest, err := readVortexDeployment(dir, name)
		if err != nil {
			return 0, err
		}
		for _, member := range manifest.Files {
			if strings.EqualFold(member.Source, source) {
				count++
			}
		}
	}
	return count, nil
}

// Include names, lengths and digests for every file. All paths are already
// normalized and the component path rules exclude tabs and newlines.
func vortexPrerequisiteDigest(files map[string][]byte) string {
	hash := sha256.New()
	for _, name := range slices.Sorted(maps.Keys(files)) {
		data := files[name]
		fmt.Fprintf(hash, "%s\t%d\t%s\n", name, len(data), setupDigest(data))
	}
	return hex.EncodeToString(hash.Sum(nil))
}

func readVortexPrerequisiteTree(pack *os.Root, count int) (map[string][]byte, error) {
	files := make(map[string][]byte, count)
	seen := make(map[string]bool, 2*count)
	identities := make([]fs.FileInfo, 0, count)
	var total int64
	var walk func(*os.Root, string) error
	walk = func(dir *os.Root, prefix string) error {
		folder, err := dir.Open(".")
		if err != nil {
			return errVortexPrerequisiteTree
		}
		entries, readErr := folder.ReadDir(provisionMemberLimit + 1)
		closeErr := folder.Close()
		if len(entries) == 0 || len(entries) > provisionMemberLimit || closeErr != nil ||
			readErr != nil && !errors.Is(readErr, io.EOF) {
			return errVortexPrerequisiteTree
		}
		for _, entry := range entries {
			leaf := entry.Name()
			name := prefix + leaf
			key := strings.ToLower(name)
			if !vortexRelative(name) || !validProvisionPath(name) || seen[key] || len(seen) >= provisionMemberLimit {
				return errVortexPrerequisiteTree
			}
			seen[key] = true
			info, err := dir.Lstat(leaf)
			if err != nil || bridgeReparse(info) {
				return errVortexPrerequisiteTree
			}
			if info.IsDir() {
				child, err := openVortexDirectories(dir, leaf)
				if err != nil {
					return errVortexPrerequisiteTree
				}
				walkErr := walk(child, name+"/")
				child.Close()
				if walkErr != nil {
					return walkErr
				}
				continue
			}
			if len(files) == count || !info.Mode().IsRegular() || info.Size() <= 0 ||
				info.Size() > provisionFileLimit || total+info.Size() > provisionSetLimit {
				return errVortexPrerequisiteTree
			}
			for _, previous := range identities {
				if os.SameFile(previous, info) {
					return errVortexPrerequisiteTree
				}
			}
			data, err := readVortexPrerequisiteMember(dir, leaf, info)
			if err != nil {
				return err
			}
			files[name] = data
			identities = append(identities, info)
			total += info.Size()
		}
		return nil
	}
	if err := walk(pack, ""); err != nil || len(files) != count {
		return nil, errVortexPrerequisiteTree
	}
	return files, nil
}

func readVortexPrerequisiteMember(dir *os.Root, name string, expected fs.FileInfo) ([]byte, error) {
	f, err := setupOpenDLL(dir, name, expected)
	if err != nil {
		return nil, errVortexPrerequisiteTree
	}
	defer f.Close()
	data, readErr := io.ReadAll(io.LimitReader(f, expected.Size()+1))
	opened, statErr := f.Stat()
	latest, lookupErr := dir.Lstat(name)
	if readErr != nil || int64(len(data)) != expected.Size() || statErr != nil || lookupErr != nil ||
		!sameVortexFile(expected, opened) || !sameVortexFile(expected, latest) || bridgeReparse(latest) {
		return nil, errVortexPrerequisiteTree
	}
	return data, nil
}
