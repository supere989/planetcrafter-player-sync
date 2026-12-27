package desktop

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
)

type setupInspection struct {
	f7View
	Root             string `json:"root"`
	Manager          string `json:"manager"`
	BepInEx          bool   `json:"bepinex"`
	VortexDeployment bool   `json:"vortex_deployment,omitempty"`
	ModConfMenu      bool   `json:"modconfmenu"`
	InstalledSHA256  string `json:"installed_sha256"`
	InstalledVersion string `json:"installed_version"`
	Problem          string `json:"problem"`
}

type setupCandidate struct {
	Path          string `json:"path"`
	Manager       string `json:"manager"`
	BepInEx       bool   `json:"bepinex"`
	GameFolder    bool   `json:"game_folder,omitempty"`
	Uninitialized bool   `json:"uninitialized,omitempty"`
}

type setupLocation struct {
	pattern string
	manager string
}

// The managed custom attribute stores its first two strings with length
// prefixes. Including the display name excludes references to the GUID.
const bridgePluginAttribute = "\x01\x00\x1elocal.planetcrafter.playersync\x19PlanetCrafter Player Sync"

var errExtraSetupBridge = errors.New("a renamed or disabled Player Sync DLL is present")
var errDuplicateMenu = errors.New("multiple ModConfMenu DLLs are deployed")
var errDisabledMenu = errors.New("ModConfMenu is disabled")

const setupScanChunk = 32 << 10

func localSetupLocations() []setupLocation {
	userConfig, _ := os.UserConfigDir()
	if userConfig == "" {
		return nil
	}
	return []setupLocation{
		{filepath.Join(userConfig, "r2modmanPlus-local", "ThePlanetCrafter", "profiles", "*"), "r2modman"},
		{filepath.Join(userConfig, "Thunderstore Mod Manager", "DataFolder", "ThePlanetCrafter", "profiles", "*"), "thunderstore"},
	}
}

func discoverSetupCandidates() ([]setupCandidate, int) {
	return scanSetupDiscovery(localSetupLocations(), discoverySteamRoots())
}

func scanSetupDiscovery(locations []setupLocation, steamRoots []string) ([]setupCandidate, int) {
	candidates := scanSetupLocations(locations)
	seenRoots := make(map[string]bool)
	seenPaths := make(map[string]bool)
	for _, candidate := range candidates {
		seenPaths[steamPathKey(candidate.Path)] = true
	}
	issues := 0
	for _, path := range steamRoots {
		if !filepath.IsAbs(path) {
			continue
		}
		steamRoot, err := filepath.EvalSymlinks(path)
		if err != nil {
			if !errors.Is(err, os.ErrNotExist) {
				issues++
			}
			continue
		}
		key := steamPathKey(steamRoot)
		if seenRoots[key] {
			continue
		}
		seenRoots[key] = true
		games, incomplete := steamGames(steamRoot)
		issues += incomplete
		for _, game := range games {
			candidate, ok := scanSetupLocation(game.dir, "unknown")
			if !ok {
				issues++
				continue
			}
			key := steamPathKey(candidate.Path)
			if !seenPaths[key] {
				candidate.GameFolder = true
				candidates = append(candidates, candidate)
				seenPaths[key] = true
			}
		}
	}
	return candidates, issues
}

func scanSetupLocations(locations []setupLocation) []setupCandidate {
	candidates := make([]setupCandidate, 0)
	seen := make(map[string]bool)
	for _, location := range locations {
		paths, _ := filepath.Glob(location.pattern)
		for _, path := range paths {
			candidate, ok := scanSetupLocation(path, location.manager)
			if key := steamPathKey(candidate.Path); ok && !seen[key] {
				seen[key] = true
				candidates = append(candidates, candidate)
			}
		}
	}
	return candidates
}

func scanSetupLocation(path, manager string) (setupCandidate, bool) {
	if root, err := resolveRoot(path); err == nil {
		dir, err := os.OpenRoot(root)
		if err != nil {
			return setupCandidate{}, false
		}
		defer dir.Close()
		installed, _ := setupBepInEx(dir)
		if manager == "unknown" && setupVortexMarkers(root) {
			manager = "vortex"
		}
		if !installed && allowVortexRead(manager) {
			links := currentVortexLinks(dir)
			defer links.close()
			installed, _ = setupBepInExWithLinks(dir, links)
		}
		return setupCandidate{Path: root, Manager: manager, BepInEx: installed}, true
	}
	path, err := filepath.EvalSymlinks(path)
	if err != nil {
		return setupCandidate{}, false
	}
	info, err := os.Stat(path)
	if err != nil || !info.IsDir() {
		return setupCandidate{}, false
	}
	if manager == "unknown" {
		exe, err := os.Stat(filepath.Join(path, "Planet Crafter.exe"))
		if err != nil || !exe.Mode().IsRegular() {
			return setupCandidate{}, false
		}
		// Only a confirmed absence counts. Managed profiles live elsewhere.
		_, err = os.Lstat(filepath.Join(path, "BepInEx"))
		if errors.Is(err, os.ErrNotExist) {
			return setupCandidate{Path: path, Manager: manager, Uninitialized: true}, true
		}
		if err != nil {
			return setupCandidate{}, false
		}
	}
	return setupCandidate{Path: path, Manager: manager}, true
}

func setupVortexMarkers(root string) bool {
	for _, dir := range []string{root, filepath.Dir(root), filepath.Join(root, "plugins"), filepath.Join(root, "patchers")} {
		for _, name := range []string{"vortex.deployment.json", ".vortex.deployment.json", "__folder_managed_by_vortex"} {
			if _, err := os.Lstat(filepath.Join(dir, name)); err == nil {
				return true
			}
		}
		folder, err := openLocalInstallRoot(dir)
		if err == nil {
			names, _ := vortexManifestNames(folder)
			folder.Close()
			if len(names) != 0 {
				return true
			}
		}
	}
	return false
}

func vortexLoaderProblem(root, file string) string {
	game, view := currentVortexProfileGame(filepath.Dir(root))
	if !view.Fresh && view.Problem != "" {
		return view.Problem
	}
	if game.ActiveID == "" || game.ActiveID != game.DeployedID {
		return "Deploy the active profile in Vortex, then check dependencies again."
	}
	return "Player Sync could not verify the Vortex link for " + file + ". Redeploy the profile in Vortex and check dependencies again."
}

func inspectSetup(rootPath, manager, owner string) setupInspection {
	v := setupInspection{Root: rootPath, Manager: manager}
	if rootPath == "" {
		return v
	}
	root, err := os.OpenRoot(rootPath)
	if err != nil {
		v.Problem = "The selected BepInEx folder could not be opened."
		return v
	}
	defer root.Close()
	var links *vortexLinkInventory
	if allowVortexRead(manager) {
		links = currentVortexLinks(root)
		defer links.close()
		v.VortexDeployment = links != nil
	}
	v.BepInEx, err = setupBepInExWithLinks(root, links)
	if err != nil {
		v.Problem = "The BepInEx loader could not be verified."
		if allowVortexRead(manager) && setupVortexMarkers(rootPath) {
			if info, statErr := root.Lstat("core/BepInEx.dll"); statErr == nil && vortexFileSymlink(info) {
				v.Problem = vortexLoaderProblem(rootPath, "BepInEx.dll")
			}
		}
		return v
	}
	if !v.BepInEx {
		return v
	}
	v.f7View = inspectF7(root, owner, true)
	if links != nil && v.F7Ownership == "ambiguous" {
		// For setup inspection only, recognize a verified external bridge
		// among Vortex leaf links. Claims and file writes use the strict scan.
		path, _, candidateErr := bridgeCandidate(root, links)
		if candidateErr == nil && path != "" {
			if info, statErr := root.Lstat(path); statErr == nil && links.knownLeaf(path, info) {
				v.F7Path, v.F7Ownership = path, "external"
				v.F7Problem = "Vortex tracks this bridge. Use Vortex to update it."
			}
		}
	}
	v.ModConfMenu, err = scanSetupPlugins(root, v.F7Path, links)
	switch {
	case errors.Is(err, errExtraSetupBridge):
		v.Problem = "A renamed or disabled Player Sync DLL is present. Review it in your mod manager before installing another copy."
	case errors.Is(err, errDuplicateMenu):
		v.Problem = "Multiple ModConfMenu.dll files are deployed. Keep one enabled copy in your mod manager."
	case errors.Is(err, errDisabledMenu):
		v.Problem = "ModConfMenu.dll.disabled was found. Enable ModConfMenu in your mod manager instead of installing another copy."
	case err != nil:
		v.Problem = "The plugin inventory could not be verified. Check for duplicate ModConfMenu DLLs, unreadable files, or redirected deployments."
	}
	if v.F7Path != "" {
		if linked, statErr := root.Lstat(v.F7Path); links != nil && statErr == nil && vortexFileSymlink(linked) {
			v.InstalledSHA256, _, err = linkedVortexDigest(links, v.F7Path, addonDLLLimit)
		} else {
			v.InstalledSHA256, err = setupPluginDigest(root, v.F7Path)
		}
		if err != nil {
			v.issue("The installed Player Sync DLL could not be verified.")
		}
		v.InstalledVersion = knownSetupBridgeVersion(v.InstalledSHA256)
	}
	return v
}

func setupBepInEx(root *os.Root) (bool, error) {
	return setupBepInExWithLinks(root, nil)
}

func setupBepInExWithLinks(root *os.Root, links *vortexLinkInventory) (bool, error) {
	for _, path := range []string{"plugins", "core"} {
		info, err := root.Lstat(path)
		if errors.Is(err, os.ErrNotExist) {
			return false, nil
		}
		if err != nil || !info.IsDir() || bridgeReparse(info) {
			return false, errors.New("BepInEx directory is unreadable or redirected")
		}
	}
	info, err := root.Lstat("core/BepInEx.dll")
	if errors.Is(err, os.ErrNotExist) {
		return false, nil
	}
	if err == nil && links != nil && vortexFileSymlink(info) {
		_, _, readErr := linkedVortexDigest(links, "core/BepInEx.dll", addonDLLLimit)
		return readErr == nil, readErr
	}
	if err != nil || !info.Mode().IsRegular() || info.Size() == 0 || bridgeReparse(info) {
		return false, errors.New("BepInEx loader is unreadable or redirected")
	}
	return true, nil
}

func scanSetupPlugins(root *os.Root, canonicalBridge string, links *vortexLinkInventory) (bool, error) {
	count, mods := 0, 0
	disabledMenu := false
	var scanned int64
	const scanLimit = 256 << 20
	buf := make([]byte, setupScanChunk+len(bridgePluginAttribute)-1)
	err := fs.WalkDir(root.FS(), "plugins", func(path string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		count++
		if count > 12000 {
			return errors.New("plugin inventory exceeds its scan limit")
		}
		name := strings.ToLower(entry.Name())
		if name == "modconfmenu.dll.disabled" {
			disabledMenu = true
		}
		if name == strings.ToLower(bridgeDLL)+".disabled" {
			return errExtraSetupBridge
		}
		if !strings.HasSuffix(name, ".dll") && !strings.HasSuffix(name, ".dll.disabled") {
			return nil
		}
		// Resolve identity from the pinned deployment root. A Windows
		// directory enumeration may only have name and attribute data.
		info, err := root.Lstat(path)
		if err != nil {
			return err
		}
		if path == canonicalBridge {
			return nil
		}
		if links != nil && vortexFileSymlink(info) {
			n, err := links.read(path, scanLimit-scanned, func(f io.Reader, size int64) error {
				return checkSetupBridgeAttribute(f, buf, size)
			})
			if err != nil {
				return err
			}
			if name == "modconfmenu.dll" && n > 0 {
				mods++
			}
			scanned += n
			return nil
		}
		if bridgeReparse(info) {
			// os.Root constrains the resolved target to this BepInEx tree.
			info, err = root.Stat(path)
		}
		if err != nil || !info.Mode().IsRegular() || info.Size() > addonDLLLimit {
			return errors.New("plugin DLL is unreadable or redirected")
		}
		if name == "modconfmenu.dll" && info.Size() > 0 {
			mods++
		}
		scanned += info.Size()
		if scanned > scanLimit {
			return errors.New("plugin inventory exceeds its read limit")
		}
		f, err := setupOpenDLL(root, path, info)
		if err != nil {
			return err
		}
		defer f.Close()
		return checkSetupBridgeAttribute(f, buf, info.Size())
	})
	if err != nil {
		return false, err
	}
	if mods > 1 {
		return false, errDuplicateMenu
	}
	if mods == 0 && disabledMenu {
		return false, errDisabledMenu
	}
	return mods == 1, nil
}

func checkSetupBridgeAttribute(r io.Reader, buf []byte, size int64) error {
	overlap := 0
	for size > 0 {
		read := int(min(size, int64(setupScanChunk)))
		data := buf[:overlap+read]
		if _, err := io.ReadFull(r, data[overlap:]); err != nil {
			return errors.New("plugin DLL changed during scan")
		}
		if bytes.Contains(data, []byte(bridgePluginAttribute)) {
			return errExtraSetupBridge
		}
		overlap = min(len(bridgePluginAttribute)-1, len(data))
		copy(buf, data[len(data)-overlap:])
		size -= int64(read)
	}
	return nil
}

func setupPluginDigest(root *os.Root, path string) (string, error) {
	info, err := root.Stat(path)
	if err != nil {
		return "", err
	}
	if !info.Mode().IsRegular() || info.Size() == 0 || info.Size() > addonDLLLimit {
		return "", errors.New("Player Sync DLL is redirected or not a regular file")
	}
	f, err := setupOpenDLL(root, path, info)
	if err != nil {
		return "", err
	}
	defer f.Close()
	digest := sha256.New()
	n, err := io.Copy(digest, io.LimitReader(f, info.Size()+1))
	if err != nil || n != info.Size() {
		return "", errors.New("Player Sync DLL changed during verification")
	}
	return hex.EncodeToString(digest.Sum(nil)), nil
}

func setupOpenDLL(root *os.Root, path string, expected fs.FileInfo) (*os.File, error) {
	f, err := root.Open(path)
	if err != nil {
		return nil, err
	}
	info, err := f.Stat()
	if err != nil || !info.Mode().IsRegular() || !os.SameFile(info, expected) || info.Size() != expected.Size() {
		f.Close()
		return nil, errors.New("plugin DLL changed during inspection")
	}
	return f, nil
}

func knownSetupBridgeVersion(digest string) string {
	switch digest {
	case "":
		return ""
	case "f4efefa4d3750472e9eb93961806a12cbd6f457c2f6632ef0fbc3a3321b8c204":
		return "0.2.0"
	case "17aec2624955a3608b2352710fc51525de9a6d841304e71db92df1fa9fc2fd11":
		return "0.3.2"
	case "292384843a9621678227445d45a2b2e55d593cb61ad5bd4fa0e711d7e491d0a2":
		return "1.1.0" // Published RC6, recognized for upgrades only.
	case "8b3c593a40517f678f8f1e5b0ad21afa010571484be43d3a4c3956c437014803":
		return "1.1.1" // Private candidate R, recognized for upgrades only.
	case "3db710226d7c3e896defdcb58a707b62535bfadbb72c6a9c1c06147a93291a65":
		return "1.1.2" // Previous private kit, recognized for upgrades only.
	// Published bridge DLLs verified against the original ModConfMenu ZIPs.
	// Recognition permits an upgrade review, never session admission.
	case "aae43a16a68757889aae9625b5696db341dc7e31e5c71c9f8b9fb3a2855203c3":
		return "1.1.3"
	case "39f0f55c84f28e99f87da9a53ea2281a5130dafb8bbc8406bcd192e56683805b":
		return "1.1.4"
	case "fe689f2878cb4441659ee14bc1063d7a658157cf99da935d4745e6e22baa8836":
		return "1.1.5"
	case vortexPrerequisite120BridgeSHA:
		return "1.2.0"
	case vortexPrerequisite121BridgeSHA:
		return "1.2.1"
	}
	if bundle, err := checkCompiledBridge(); err == nil && digest == bundle.DLLSHA {
		return bundle.Version
	}
	if release, ok := findModpackRelease(modpackID(bridgeDLL), digest); ok {
		return release.version
	}
	return ""
}
