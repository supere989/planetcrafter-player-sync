package desktop

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"maps"
	"os"
	"path"
	"path/filepath"
	"slices"
	"strings"
)

type r2OwnedBridgeRelease struct {
	version, archiveSHA, dllSHA string
}

// Only independently verified archive and DLL pairs qualify. The same-version
// entries cover the lab and production candidates installed on test profiles.
// Their recognition here never determines the target.
var r2OwnedBridgeSources = []r2OwnedBridgeRelease{
	{"1.1.5", "29a6e74aa9d9ed72420cfdaee703a3c75e79013e6d1a2d26535f688d499d39fe", "fe689f2878cb4441659ee14bc1063d7a658157cf99da935d4745e6e22baa8836"},
	{"1.1.6", "7862c989bebec6a0953c2d636edf50791164d8d3dd7d65d492a3054557a0b65c", vortexPrerequisiteLabBridgeSHA},
	{"1.1.6", "a8c48502ba6b41afb8944f4a21734369d090a49dfa51aa18a59317db51402134", vortexPrerequisiteRC5BridgeSHA},
	{"1.1.6", "4df393e8a6f2dccc6067647480469cacf29e8e60382cb068980c678916e3e89c", vortexPrerequisiteRC7BridgeSHA},
	{"1.1.6", "ac6508bc37220720062aeb8526d2f9f654fd7a3fe33fdc131f8d5cbbee7cab38", vortexPrerequisiteRC11BridgeSHA},
	{"1.1.6", "d3d77cf4b9b17526b39f1408001dfd46753a505598a236089c7eed65cdf633c3", vortexPrerequisiteNativeBridgeSHA},
	{"1.2.0", "ef70d2a61ea498474640c9b255b337f206f5961586cc16701357453710a54ee3", vortexPrerequisite120BridgeSHA},
	{"1.2.1", "24aba1319f2880b0440020ea4369fe7be889ef956431dbff5b460d941aaea581", vortexPrerequisite121BridgeSHA},
}

var errR2BridgePackage = errors.New("The manager's bridge package or cache could not be verified. Review the existing package in the selected profile.")

type r2BridgePackage struct {
	release         r2OwnedBridgeRelease
	record          r2BootstrapRecord
	cache, deployed r2BridgePackageFolder
}

type r2BridgePackageFolder struct {
	path  string
	files map[string][]byte
}

func (r r2OwnedBridgeRelease) name() string {
	return "PlayerSync-Bridge_" + r.archiveSHA[:12]
}

func (r r2OwnedBridgeRelease) cachePath() string {
	return path.Join("cache", r.name(), r.version)
}

func (r r2OwnedBridgeRelease) deployedPath(profile hostR2Profile) string {
	return path.Join(profile.bepinex, "plugins", r.name())
}

func r2BridgeTarget(bundle setupBundle) (r2OwnedBridgeRelease, error) {
	raw := bundle.Archives["thunderstore"]
	release := r2OwnedBridgeRelease{bundle.Version, setupDigest(raw), bundle.DLLSHA}
	files, err := unpackProvisionRelease(dependencyRelease{
		ID: dependencyBridge, Version: release.version, SHA256: release.archiveSHA,
	}, raw)
	if err != nil || len(files) != 1 || !bytes.Equal(bundle.DLL, files["BepInEx/"+manualSetupPath]) ||
		setupDigest(bundle.DLL) != release.dllSHA {
		return r2OwnedBridgeRelease{}, errors.New("The bundled Player Sync bridge archive failed verification. Reinstall the current Player Sync desktop build.")
	}
	return release, nil
}

func r2CachedBridgePackage(ctx context.Context, root *os.Root, profile hostR2Profile, release r2OwnedBridgeRelease) (r2BridgePackage, error) {
	folder, err := openVortexDirectories(root, filepath.FromSlash(path.Join(release.cachePath(), path.Dir("BepInEx/"+manualSetupPath))))
	if err != nil {
		return r2BridgePackage{}, errR2BridgePackage
	}
	defer folder.Close()
	dll, present, err := readProvisionFile(ctx, folder, bridgeDLL)
	if err != nil || !present || !managedLocalDLL(dll) || setupDigest(dll) != release.dllSHA {
		return r2BridgePackage{}, errR2BridgePackage
	}
	result, err := makeR2BridgePackage(profile, release, dll)
	if err != nil {
		return r2BridgePackage{}, err
	}
	if err := result.cache.verify(ctx, root, true); err != nil {
		return r2BridgePackage{}, err
	}
	return result, nil
}

func makeR2BridgePackage(profile hostR2Profile, release r2OwnedBridgeRelease, dll []byte) (r2BridgePackage, error) {
	result := r2BridgePackage{
		release:  release,
		cache:    r2BridgePackageFolder{release.cachePath(), map[string][]byte{}},
		deployed: r2BridgePackageFolder{release.deployedPath(profile), map[string][]byte{}},
	}
	plan := r2BootstrapPlan{profile: profile.profile, files: map[string][]byte{}, loader: map[string][]byte{}}
	if err := plan.add(dependencyRelease{ID: dependencyBridge, Version: release.version, SHA256: release.archiveSHA},
		map[string][]byte{"BepInEx/" + manualSetupPath: dll}); err != nil {
		return r2BridgePackage{}, err
	}
	for name, data := range plan.files {
		if member, ok := strings.CutPrefix(name, result.cache.path+"/"); ok {
			result.cache.files[member] = data
		} else if member, ok := strings.CutPrefix(name, result.deployed.path+"/"); ok {
			result.deployed.files[member] = data
		} else {
			return r2BridgePackage{}, errR2BridgePackage
		}
	}
	if len(plan.records) != 1 || len(result.cache.files) != 3 || len(result.deployed.files) != 2 {
		return r2BridgePackage{}, errR2BridgePackage
	}
	result.record = plan.records[0]
	return result, nil
}

// The transaction can also read its own interrupted installation. In that
// state an absent file is allowed, but every present member still needs proof.
func (f r2BridgePackageFolder) verify(ctx context.Context, root *os.Root, complete bool) error {
	info, err := root.Lstat(f.path)
	if !complete && errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	if err != nil || !info.IsDir() || bridgeReparse(info) {
		return errR2BridgePackage
	}
	dir, err := openVortexDirectories(root, filepath.FromSlash(f.path))
	if err != nil {
		return errR2BridgePackage
	}
	defer dir.Close()
	if opened, err := dir.Stat("."); err != nil || !os.SameFile(opened, info) {
		return errR2BridgePackage
	}
	parents := map[string]bool{".": true}
	for name := range f.files {
		for parent := path.Dir(name); parent != "."; parent = path.Dir(parent) {
			parents[parent] = true
		}
	}
	count := 0
	err = fs.WalkDir(dir.FS(), ".", func(name string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if entry.IsDir() && parents[name] {
			return nil
		}
		expected, found := f.files[name]
		if !found {
			return errR2BridgePackage
		}
		leaf, err := openVortexDirectories(dir, filepath.FromSlash(path.Dir(name)))
		if err != nil {
			return errR2BridgePackage
		}
		defer leaf.Close()
		actual, present, err := readProvisionFile(ctx, leaf, path.Base(name))
		if err != nil || !present || !bytes.Equal(actual, expected) &&
			(name != "manifest.json" || !sameR2BridgeLegacyManifest(actual, expected)) {
			return errR2BridgePackage
		}
		count++
		return nil
	})
	if err != nil || complete && count != len(f.files) {
		return errR2BridgePackage
	}
	return ctx.Err()
}

// r2modman writes its legacy cache manifest in package field order. Player
// Sync's bootstrap emits the same object in Go's sorted map order. Accept
// these two exact byte forms, without admitting missing or additional fields.
func sameR2BridgeLegacyManifest(actual, expected []byte) bool {
	var native struct {
		Name         string   `json:"name"`
		Version      string   `json:"version_number"`
		Website      string   `json:"website_url"`
		Description  string   `json:"description"`
		Dependencies []string `json:"dependencies"`
	}
	if json.Unmarshal(expected, &native) != nil {
		return false
	}
	ordered, err := json.Marshal(native)
	return err == nil && bytes.Equal(actual, ordered)
}

func (f r2BridgePackageFolder) publish(ctx context.Context, root *os.Root, guard func() error) error {
	if err := f.verify(ctx, root, false); err != nil {
		return err
	}
	var dirs []hostR2CreatedDir
	var files []hostR2Applied
	for _, name := range slices.Sorted(maps.Keys(f.files)) {
		if err := guard(); err != nil {
			return err
		}
		dest := path.Join(f.path, name)
		if name == "manifest.json" {
			actual, present, err := readProvisionFile(ctx, root, dest)
			if err != nil {
				return errR2BridgePackage
			}
			if present && sameR2BridgeLegacyManifest(actual, f.files[name]) {
				continue
			}
		}
		if err := ensureHostR2Parents(root, path.Dir(dest), &dirs); err != nil {
			return err
		}
		if err := publishR2BootstrapFile(ctx, root, dest, f.files[name], true, &files); err != nil {
			return err
		}
	}
	return f.verify(ctx, root, true)
}

func (f r2BridgePackageFolder) removeDeployment(ctx context.Context, root *os.Root, guard func() error) error {
	if err := f.verify(ctx, root, false); err != nil {
		return err
	}
	dir, err := openVortexDirectories(root, filepath.FromSlash(f.path))
	if _, statErr := root.Lstat(f.path); errors.Is(statErr, fs.ErrNotExist) {
		if dir != nil {
			dir.Close()
		}
		return nil
	}
	if err != nil {
		return errR2BridgePackage
	}
	defer dir.Close()
	for _, name := range slices.Sorted(maps.Keys(f.files)) {
		if err := guard(); err != nil {
			return err
		}
		info, statErr := dir.Lstat(name)
		if errors.Is(statErr, fs.ErrNotExist) {
			continue
		}
		if statErr != nil {
			return statErr
		}
		actual, fileErr := sessionSourceFileWithIdentity(ctx, dir, nil, name, addonDLLLimit, info)
		if fileErr != nil || !bytes.Equal(actual, f.files[name]) {
			return errR2BridgePackage
		}
		if err := dir.Remove(name); err != nil {
			return err
		}
	}
	info, err := dir.Stat(".")
	current, statErr := root.Lstat(f.path)
	if err != nil || statErr != nil || !os.SameFile(info, current) || bridgeReparse(current) {
		return errR2BridgePackage
	}
	return root.Remove(f.path)
}

// This only covers the precise local-import row emitted when r2modman
// reserializes known Player Sync dependencies. Cache and deployed attestation
// remain compulsory at the call sites that need file ownership proof.
func knownR2BootstrapNativeName(name string, version hostR2PackageVersion) bool {
	switch name {
	case "PlayerSync-BepInEx_" + bepInExBootstrapSHA256[:12]:
		return version == (hostR2PackageVersion{Major: 5, Minor: 4, Patch: 2306})
	case "PlayerSync-ModConfMenu_" + menuArchiveSHA256V5[:12]:
		return version == (hostR2PackageVersion{Major: 5})
	}
	versionText := fmt.Sprintf("%d.%d.%d", version.Major, version.Minor, version.Patch)
	if bundle, err := checkCompiledBridge(); err == nil && bundle.Version == versionText {
		target := r2OwnedBridgeRelease{archiveSHA: setupDigest(bundle.Archives["thunderstore"])}
		if name == target.name() {
			return true
		}
	}
	return slices.ContainsFunc(r2OwnedBridgeSources, func(source r2OwnedBridgeRelease) bool {
		return source.version == versionText && source.name() == name
	})
}
