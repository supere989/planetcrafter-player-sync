package desktop

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"runtime"
	"strings"
	"time"

	vortexextension "planetcrafter-player-sync/vortex-extension"
)

const (
	vortexConnectorIndex = "index.js"
	vortexConnectorInfo  = "info.json"
)

var (
	vortexConnectorID         = regexp.MustCompile(`(?i)^(playersync-vortex-profiles|planetcrafter-player-sync-vortex-profiles(?:-[0-9]+\.[0-9]+\.[0-9]+)?)$`)
	errVortexConnectorReview  = errors.New("Open Vortex Extensions and review Player Sync Profiles. Automatic repair requires one verified installation.")
	errVortexConnectorInUse   = errors.New("Quit Vortex to finish updating its Player Sync Profiles extension.")
	errVortexConnectorChanged = errors.New("The Vortex extension changed during repair. Review Player Sync Profiles in Vortex before continuing.")
)

type vortexConnectorHashes struct{ index, info string }

func (h vortexConnectorHashes) recognizedOld() bool {
	// These pairs identify the prior connector builds approved for automatic upgrade.
	// A file from one release must never authorize changes to another.
	switch h {
	case (vortexConnectorHashes{
		"a80665caf60d24aeb4a0e6ea361502001f08a561c8c73834a050a9c8cf1ca2b4",
		"bec66d0c88c6a8175de15bf0c5947c1c99281b31ed6555c07d47aef5550442dc",
	}), (vortexConnectorHashes{
		"31e36e721fef3a6426bd660765ec60c35343d13d161b1c262fe90ab846e64ed3",
		"cad0123eed033ccd1cb7708460b50650459d72d55ff297b2c9b55663147ff664",
	}), (vortexConnectorHashes{
		"cece4fb5396e73e9192104d26eab76d88f7083ea977e824fd594555556c1fc50",
		"b8610a9130187bdd5ccc410b31942aac1f9e55d1cb33a0d04e44792df526280b",
	}), (vortexConnectorHashes{
		"f66d4605437c7562c450106ed372c4b824f1ba900718e5dcc39c888850098b42",
		"47cf568fb301576136cae917e3aabc20af2e96e4225bd939be60dcd087c04a4f",
	}), (vortexConnectorHashes{
		"71434ca0a65e9ddf3587403b00053d6f8c65e7f53b3c82619d42d7d1e7637552",
		"f5665fb0fcea6ca58535fa93e1e75e0c860bce4f484ed6dc8eaaa4ba5eeb899f",
	}), (vortexConnectorHashes{
		"31736dbdacd0fed191fc91555ddacebc1e868e3357552d515411121aa27d2e54",
		"a080a8f8409fb71f79abd482b33f0f109e02fb7667ecc934e79e73ecb6460bbf",
	}), (vortexConnectorHashes{
		"c8fceb1fd45a755ea9e20e0f17b5e5ee80d1dfd744243c9ab3efc4bfc8baa7be",
		"b6b0e5c2e92a1b2c172551aefd206151bc664eadb05cdda21771c8b39f69f263",
	}), (vortexConnectorHashes{
		"613e2cb022040928efc03f3102c128bd7ef1e4b672cdb9a948fd62fa681d7ac9",
		"d071427343a346601148ebdec88c952c35f35c7260e11e6888427475d89fb2dc",
	}):
		return true
	default:
		return false
	}
}

type vortexConnectorFiles struct{ index, info []byte }

func (f vortexConnectorFiles) hashes() vortexConnectorHashes {
	return vortexConnectorHashes{setupDigest(f.index), setupDigest(f.info)}
}

func bundledVortexConnector() vortexConnectorFiles {
	index, info := vortexextension.Files()
	return vortexConnectorFiles{[]byte(index), []byte(info)}
}

type vortexConnectorInstallation struct {
	name   string
	folder fs.FileInfo
	files  vortexConnectorFiles
}

type vortexConnectorRepair struct {
	manager installedManager
	plugins string
	process vortexBootstrapProcess
	source  vortexConnectorInstallation
}

// An installed and currently enabled connector must have published support
// during this Vortex process. Leave a disabled or unidentified copy alone.
func prepareVortexConnectorRepair(manager installedManager) (*vortexConnectorRepair, error) {
	if runtime.GOOS != "windows" || manager.ID != "vortex" ||
		!filepath.IsAbs(manager.Executable) || !strings.EqualFold(filepath.Base(manager.Executable), "Vortex.exe") {
		return nil, errVortexConnectorReview
	}
	config, err := os.UserConfigDir()
	if err != nil || !filepath.IsAbs(config) {
		return nil, errVortexConnectorReview
	}
	plugins := filepath.Join(config, "Vortex", "plugins")
	installed, err := findVortexConnector(plugins)
	if err != nil {
		return nil, errVortexConnectorReview
	}
	digests := installed.files.hashes()
	if digests == bundledVortexConnector().hashes() {
		return nil, nil
	}
	if !digests.recognizedOld() {
		return nil, errVortexConnectorReview
	}
	process := runningVortexBootstrapProcess(manager.Executable)
	supportDir, err := vortexHostFolder()
	if err != nil {
		return nil, errVortexConnectorReview
	}
	defer supportDir.Close()
	var support vortexBootstrapSupport
	if readVortexHostJSON(supportDir, vortexBootstrapVersionFile, &support) != nil ||
		support.Schema != 1 || !vortexBootstrapStamp(time.Now(), process, support.UpdatedMS) {
		return nil, errVortexConnectorReview
	}
	if err := checkVortexConnectorDisableMarker(plugins, installed.name); err != nil {
		return nil, err
	}
	return &vortexConnectorRepair{manager, plugins, process, installed}, nil
}

func checkVortexConnectorDisableMarker(plugins, name string) error {
	// Vortex can skip a crashing extension on the next startup using this
	// marker. It owns the marker and this updater never clears it.
	marker := filepath.Join(filepath.Dir(plugins), "temp", "__disable_"+name)
	if _, err := os.Lstat(marker); !errors.Is(err, os.ErrNotExist) {
		return errVortexConnectorReview
	}
	return nil
}

func readVortexConnectorFile(folder *os.Root, name string, limit int64) ([]byte, error) {
	before, err := folder.Lstat(name)
	if err != nil {
		return nil, err
	}
	if !before.Mode().IsRegular() || bridgeReparse(before) || before.Size() <= 0 || before.Size() > limit {
		return nil, errVortexConnectorReview
	}
	f, err := setupOpenDLL(folder, name, before)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	if linked, err := bridgeHardLink(f, before); linked || err != nil {
		return nil, errVortexConnectorReview
	}
	data, err := io.ReadAll(io.LimitReader(f, before.Size()+1))
	opened, statErr := f.Stat()
	after, lookup := folder.Lstat(name)
	if err != nil || statErr != nil || lookup != nil || int64(len(data)) != before.Size() ||
		bridgeReparse(after) || !sameVortexFile(before, opened) || !sameVortexFile(before, after) {
		return nil, errVortexConnectorChanged
	}
	if linked, err := bridgeHardLink(f, opened); linked || err != nil {
		return nil, errVortexConnectorChanged
	}
	return data, nil
}

func findVortexConnector(plugins string) (vortexConnectorInstallation, error) {
	root, err := openVortexAbsoluteDirectory(plugins)
	if err != nil {
		return vortexConnectorInstallation{}, err
	}
	defer root.Close()
	children, err := readSteamLaunchDirectory(root, ".", 1024)
	if err != nil {
		return vortexConnectorInstallation{}, err
	}
	var found vortexConnectorInstallation
	for _, child := range children {
		name := child.Name()
		before, err := root.Lstat(name)
		if err != nil || bridgeReparse(before) {
			return vortexConnectorInstallation{}, errVortexConnectorReview
		}
		if !before.IsDir() && !vortexConnectorID.MatchString(name) {
			continue
		}
		candidate, err := inspectVortexConnectorFolder(root, name, before)
		if err != nil {
			return vortexConnectorInstallation{}, err
		}
		if candidate.name != "" {
			if found.name != "" {
				return vortexConnectorInstallation{}, errVortexConnectorReview
			}
			found = candidate
		}
	}
	if found.name == "" {
		return found, errVortexConnectorReview
	}
	return found, nil
}

func inspectVortexConnectorFolder(root *os.Root, name string, identity fs.FileInfo) (vortexConnectorInstallation, error) {
	folder, err := openVortexDirectories(root, name)
	if err != nil {
		return vortexConnectorInstallation{}, err
	}
	defer folder.Close()
	info, err := readVortexConnectorFile(folder, vortexConnectorInfo, 16<<10)
	expectedName := vortexConnectorID.MatchString(name)
	if !expectedName {
		if errors.Is(err, os.ErrNotExist) {
			return vortexConnectorInstallation{}, nil
		}
		if err != nil {
			return vortexConnectorInstallation{}, err
		}
		var metadata struct{ Name, Author string }
		if json.Unmarshal(info, &metadata) != nil {
			return vortexConnectorInstallation{}, errVortexConnectorReview
		}
		if !strings.EqualFold(metadata.Name, "Planet Crafter Player Sync Profiles") ||
			!strings.EqualFold(metadata.Author, "supere989") {
			return vortexConnectorInstallation{}, nil
		}
		// Recognize the metadata under other folder names too, so that an
		// additional installed copy cannot be missed during repair.
		return vortexConnectorInstallation{}, errVortexConnectorReview
	}
	children, listErr := readSteamLaunchDirectory(folder, ".", 2)
	if err != nil || listErr != nil || len(children) != 2 {
		return vortexConnectorInstallation{}, errVortexConnectorReview
	}
	index, err := readVortexConnectorFile(folder, vortexConnectorIndex, 1<<20)
	after, lookup := root.Lstat(name)
	if err != nil || lookup != nil || bridgeReparse(after) || !os.SameFile(identity, after) {
		return vortexConnectorInstallation{}, errVortexConnectorReview
	}
	return vortexConnectorInstallation{name: name, folder: identity, files: vortexConnectorFiles{index, info}}, nil
}

func (repair *vortexConnectorRepair) awaitExitAndInstall(ctx context.Context, confirm func() error) error {
	ticker := time.NewTicker(250 * time.Millisecond)
	defer ticker.Stop()
	timeout := time.NewTimer(40 * time.Second)
	defer timeout.Stop()
	for {
		running, err := vortexConnectorProcessRunning(ctx)
		if err != nil {
			return err
		}
		if !running {
			break
		}
		if current := runningVortexBootstrapProcess(repair.manager.Executable); current.pid != 0 && current != repair.process {
			return errVortexConnectorChanged
		}
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-timeout.C:
			return errVortexConnectorInUse
		case <-ticker.C:
		}
	}
	guard := func() error {
		if err := confirm(); err != nil {
			return err
		}
		running, err := vortexConnectorProcessRunning(ctx)
		if err != nil {
			return err
		}
		if running {
			return errVortexConnectorInUse
		}
		return checkVortexConnectorDisableMarker(repair.plugins, repair.source.name)
	}
	stillClosed := func() bool {
		// Canceling the Host or Join request must not prevent rollback.
		// Restarting Vortex must prevent any further file replacement.
		running, err := vortexConnectorProcessRunning(context.Background())
		return err == nil && !running
	}
	return repair.replace(bundledVortexConnector(), guard, stillClosed)
}

func recordVortexConnectorStage(dir *os.Root, name string, data []byte) error {
	file, err := dir.OpenFile(name, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return err
	}
	_, writeErr := file.Write(data)
	if err := errors.Join(writeErr, file.Sync(), file.Close()); err != nil {
		_ = dir.Remove(name)
		return err
	}
	return nil
}

func (repair *vortexConnectorRepair) replace(target vortexConnectorFiles, guard func() error, stillClosed func() bool) error {
	installed, err := findVortexConnector(repair.plugins)
	if err != nil || installed.name != repair.source.name || !os.SameFile(repair.source.folder, installed.folder) ||
		installed.files.hashes() != repair.source.files.hashes() {
		return errVortexConnectorChanged
	}
	parent, err := openVortexAbsoluteDirectory(filepath.Dir(repair.plugins))
	if err != nil {
		return errVortexConnectorChanged
	}
	defer parent.Close()
	relative := filepath.Join(filepath.Base(repair.plugins), installed.name)
	folder, err := openVortexDirectories(parent, relative)
	if err != nil {
		return errVortexConnectorChanged
	}
	defer folder.Close()
	sameDestination := func() bool {
		current, err := openVortexAbsoluteDirectory(filepath.Join(repair.plugins, installed.name))
		if err != nil {
			return false
		}
		defer current.Close()
		identity, err := current.Stat(".")
		return err == nil && os.SameFile(installed.folder, identity)
	}
	// Stage only new bytes in the Vortex data directory outside plugins.
	// Each rename publishes a complete file. The old bytes stay in memory
	// for immediate rollback if a later rename or verification fails.
	var nonce [16]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		return errVortexConnectorReview
	}
	prefix := ".playersync-connector-" + hex.EncodeToString(nonce[:])
	indexStage, infoStage := prefix+"-js", prefix+"-json"
	if err := recordVortexConnectorStage(parent, indexStage, target.index); err != nil {
		return errVortexConnectorReview
	}
	defer parent.Remove(indexStage)
	if err := recordVortexConnectorStage(parent, infoStage, target.info); err != nil {
		return errVortexConnectorReview
	}
	defer parent.Remove(infoStage)

	indexPath, infoPath := filepath.Join(relative, vortexConnectorIndex), filepath.Join(relative, vortexConnectorInfo)
	writable := func(index, info string) error {
		if err := guard(); err != nil {
			return err
		}
		if !sameDestination() || !vortexConnectorMatches(folder, index, info) {
			return errVortexConnectorChanged
		}
		return nil
	}
	before, after := installed.files.hashes(), target.hashes()
	if err := writable(before.index, before.info); err != nil {
		return err
	}
	if err := parent.Rename(indexStage, indexPath); err != nil {
		return errVortexConnectorReview
	}
	err = writable(after.index, before.info)
	if err == nil {
		err = parent.Rename(infoStage, infoPath)
		if err == nil && sameDestination() && vortexConnectorMatches(folder, after.index, after.info) {
			return nil
		}
	}
	// If the metadata rename made it through, both new files are exposed.
	// Avoid overwriting an externally changed tree when rolling back.
	if !stillClosed() || !sameDestination() || !vortexConnectorMatches(folder, after.index, before.info) ||
		recordVortexConnectorStage(parent, indexStage, installed.files.index) != nil ||
		!stillClosed() ||
		parent.Rename(indexStage, indexPath) != nil || !vortexConnectorMatches(folder, before.index, before.info) {
		return errors.New("Player Sync could not finish or restore the Vortex extension. Reinstall Player Sync Profiles in Vortex before continuing.")
	}
	return errors.New("The Vortex extension update stopped and the previous files were restored. Try again with Vortex idle.")
}

func vortexConnectorMatches(folder *os.Root, indexHash, infoHash string) bool {
	index, indexErr := readVortexConnectorFile(folder, vortexConnectorIndex, 1<<20)
	info, infoErr := readVortexConnectorFile(folder, vortexConnectorInfo, 16<<10)
	return indexErr == nil && infoErr == nil && setupDigest(index) == indexHash && setupDigest(info) == infoHash
}
