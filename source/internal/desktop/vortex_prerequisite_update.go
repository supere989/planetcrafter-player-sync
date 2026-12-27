package desktop

import (
	"context"
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

const (
	vortexUpgradeRequestFile = "vortex-upgrade-request.json"
	vortexUpgradeClaimFile   = "vortex-upgrade-claim.json"
	vortexUpgradeResultFile  = "vortex-upgrade-result.json"
	vortexUpgradeSupportFile = "vortex-upgrade-support.json"
	vortexUpgradeJournalFile = "vortex-upgrade-journal.json"
	vortexUpgradeReceiptBase = "vortex-upgrade-receipt-"
	vortexUpgradeSchema      = 2
	vortexUpgradeZIPSize     = 15791809
	vortexUpgradeZIPSHA      = "dd024a59858ebb5250aa195fad2846105d42a757a7112b0521304c2a4fc116cd"
)

type vortexUpgradeRequest struct {
	vortexHostRequest
	SHA256   string `json:"sha256"`
	Size     int    `json:"size"`
	Source   string `json:"source"`
	Manifest string `json:"manifest"`
}

type vortexUpgradeResult struct {
	Schema    int    `json:"schema"`
	ID        string `json:"id"`
	Status    string `json:"status"`
	UpdatedMS int64  `json:"updated_ms"`
	Source    string `json:"source,omitempty"`
	Manifest  string `json:"manifest"`
	Profile   string `json:"profile"`
}

type vortexUpgradeSupport struct {
	vortexBootstrapSupport
	Manifest string `json:"manifest"`
}

type vortexUpgradePlan struct {
	manager installedManager
	profile vortexGameProfiles
	process vortexBootstrapProcess
	source  string
	prior   vortexPrerequisiteBuild
	confirm bool
	finish  bool
	pins    string
	// An automatic repair belongs to the single Host or Join request that
	// discovered it. Manual setup uses a separately reserved Vortex job.
	initialization *initializationJob
	verified       *vortexUpgradeVerification
}

type vortexUpgradeVerification struct {
	profile  vortexGameProfiles
	revision configRevision
}

type vortexUpgradeView struct {
	Phase   string `json:"phase"`
	Message string `json:"message"`
}

// Protected by App.mu. The worker's settings and profile revisions are local to
// the one attempt and must be checked again before handing work to Vortex.
type vortexUpgradeJob struct {
	root string
	view vortexUpgradeView
}

var errVortexUpgradeReview = errors.New("Vortex still has a Player Sync prerequisite update to review. Open Vortex and check its active profile before trying again.")

func vortexUpgradeIdle(dir *os.Root, now time.Time) error {
	var request vortexUpgradeRequest
	err := readVortexHostJSON(dir, vortexUpgradeRequestFile, &request)
	if !errors.Is(err, os.ErrNotExist) && (err != nil || !expiredVortexUpgradeRequest(request, now)) {
		return errVortexUpgradeReview
	}
	// The connector claims work by renaming the request. Inspect claim and
	// journal after the request so the rename cannot disappear between reads.
	for _, name := range []string{vortexUpgradeClaimFile, vortexUpgradeJournalFile} {
		if _, err := dir.Lstat(name); !errors.Is(err, os.ErrNotExist) {
			return errVortexUpgradeReview
		}
	}
	return nil
}

func expiredVortexUpgradeRequest(request vortexUpgradeRequest, now time.Time) bool {
	// An old unclaimed request cannot deploy. Claims and journals of every
	// version still block until Vortex verifies the deployment.
	return (request.Schema == 1 || request.Schema == vortexUpgradeSchema) && vortexHostNonce.MatchString(request.ID) &&
		request.Expires > 0 && request.Expires <= now.UnixMilli()
}

func (a *App) reviewVortexSetupAction(view *setupView, bundle setupBundle) {
	if view.VortexUpdate != nil && view.VortexUpdate.Phase == "pending" {
		view.Action, view.Format, view.Reason = "", "", view.VortexUpdate.Message
		return
	}
	if runtime.GOOS != "windows" || view.Manager != "vortex" {
		return
	}
	finish := view.InstalledMatches && view.F7Path == manualSetupPath && bundle.DLLSHA == vortexPrerequisiteNewBridgeSHA &&
		compatibleLaunchBridge(view.setupInspection)
	if view.Action != "export" && !finish {
		return
	}
	gamePath := filepath.Dir(view.Root)
	profile, saved := currentVortexProfileGame(gamePath)
	pins := ""
	prior, _ := knownVortexPrerequisiteSource(view.InstalledSHA256)
	if finish {
		if !saved.Fresh {
			if err := durableVortexUpgradeLaunchGuard(); err != nil {
				view.vortexReview = true
				view.Reason = err.Error()
			}
			return
		}
		var needed bool
		var err error
		prior, pins, needed, err = a.reviewVortexPinRecovery(view.Root, profile.ActiveID)
		if err != nil {
			view.vortexReview = true
			view.Action, view.Format, view.Reason = "", "", err.Error()
			return
		}
		if !needed {
			return
		}
	}
	pinned := finish || prior.knownSource() &&
		bundle.DLLSHA == vortexPrerequisiteNewBridgeSHA && view.F7Path == manualSetupPath
	combined, err := vortexCombinedPrerequisites(gamePath, profile, view.F7Path)
	if err != nil && view.F7Path == "" && !prior.knownSource() {
		return
	}
	if !combined && err == nil {
		return
	}
	// A bridge ZIP would create a second copy when the Vortex package owns
	// the bridge and its loader or menu. An uncertain owner also needs review.
	view.vortexReview = true
	view.Action, view.Format = "", ""
	// A closed manager can have an expired snapshot. Offer recovery so the
	// worker can reopen it and reverify the last selected profile and package.
	view.AutomaticRepair = !finish && pinned && !saved.Fresh
	if err != nil && !(pinned && vortexMustConfirmDeployment(profile)) {
		view.Reason = err.Error()
		return
	}
	if !pinned {
		view.Reason = "Review the Player Sync Prerequisites package in Vortex. Keep it enabled to retain its loader and menu files."
		return
	}
	if err := hostVortexLaunchGuard(view.Root); err != nil {
		view.Reason = err.Error()
		return
	}
	// This is a read-only eligibility hint. The Host or Join worker verifies
	// the connector and profile again before making any changes.
	view.AutomaticRepair = !finish
	manager, err := installedVortexManager()
	if err != nil {
		view.Reason = err.Error()
		return
	}
	process := runningVortexBootstrapProcess(manager.Executable)
	dir, err := vortexHostFolder()
	if err != nil {
		view.Reason = "Open Vortex with the current Player Sync Profiles extension, then check dependencies again."
		return
	}
	defer dir.Close()
	if !vortexUpgradeCapability(dir, process, time.Now()) {
		view.Reason = vortexConnectorReviewMessage(bundle.Version)
		return
	}
	if !saved.Fresh || !vortexBootstrapStamp(time.Now(), process, saved.UpdatedMS) ||
		!sameHostVortexProfile(profile, profile) || !vortexHostNonce.MatchString(profile.HostScope) || profile.HostBusy {
		view.Reason = "Open the selected Planet Crafter profile in Vortex, finish the current deployment, then check dependencies again."
		return
	}
	if vortexMustConfirmDeployment(profile) {
		if !finish {
			var err error
			pins, err = a.captureVortexBridgePins(view.Root, profile.ActiveID, prior.bridgeSHA, bundle.DLLSHA)
			if err != nil {
				view.Reason = err.Error()
				return
			}
		}
		view.upgradePlan = &vortexUpgradePlan{manager: manager, profile: profile, process: process, prior: prior, confirm: true, pins: pins}
		view.Action = "confirm-vortex"
		view.Reason = "Confirm your active Vortex deployment before reviewing the Player Sync bridge update."
		return
	}
	game, err := openVortexAbsoluteDirectory(gamePath)
	if err != nil {
		view.Reason = "Player Sync could not verify the Vortex game folder."
		return
	}
	defer game.Close()
	var source string
	if finish {
		source, err = verifiedVortexPrerequisiteTarget(game, profile, bundle)
		if err == nil {
			err = vortexFinishReceipt(dir, source, profile.ActiveID, prior, time.Now())
		}
	} else {
		source, _, err = verifiedVortexPrerequisiteUpdate(game, profile, bundle, prior)
		if err == nil {
			pins, err = a.captureVortexBridgePins(view.Root, profile.ActiveID, prior.bridgeSHA, bundle.DLLSHA)
		}
	}
	if err != nil {
		view.Reason = err.Error()
		return
	}
	view.upgradePlan = &vortexUpgradePlan{manager: manager, profile: profile, process: process, source: source, prior: prior, finish: finish, pins: pins}
	if finish {
		view.Action = "finish-vortex"
		view.Reason = "Vortex already updated the mod. Save that version in your active Player Sync profile."
		return
	}
	view.Action = "update-vortex"
	view.Reason = "Vortex can update the Player Sync bridge in your active profile. It keeps the previous package available."
}

// Use the retained receipt for this nonce-derived package. The connector's
// latest result may already describe an operation in a different profile.
func vortexFinishReceipt(dir *os.Root, source, profile string, prior vortexPrerequisiteBuild, now time.Time) error {
	if !vortexPrerequisiteSource.MatchString(source) || !vortexProfileIDPattern.MatchString(profile) || !prior.knownSource() {
		return errors.New("Player Sync could not identify the verified Vortex prerequisite update.")
	}
	id := strings.TrimPrefix(source, "PlayerSync-Prerequisites-")
	var result vortexUpgradeResult
	if err := readVortexHostJSON(dir, vortexUpgradeReceiptBase+id+".json", &result); err != nil ||
		result.Schema != vortexUpgradeSchema || result.ID != id || result.Status != "settled" ||
		result.Source != source || result.Manifest != prior.manifest || result.Profile != profile ||
		result.UpdatedMS <= 0 || result.UpdatedMS > now.Add(5*time.Second).UnixMilli() {
		return errors.New("Player Sync could not verify a completed Vortex update for the active profile. Review its deployment in Vortex.")
	}
	return nil
}

func vortexUpgradeCapability(dir *os.Root, process vortexBootstrapProcess, now time.Time) bool {
	var support vortexUpgradeSupport
	return readVortexHostJSON(dir, vortexUpgradeSupportFile, &support) == nil &&
		support.Schema == vortexUpgradeSchema && support.Manifest == vortexPrerequisiteNewManifest &&
		vortexBootstrapStamp(now, process, support.UpdatedMS)
}

// Called with operations held by the setup handler. Reserve the operation
// before dispatch. The worker does its file checks and Vortex wait off-thread.
func (a *App) startVortexUpgrade(view setupView, bundle setupBundle) (vortexUpgradeView, error) {
	if view.upgradePlan == nil {
		return vortexUpgradeView{}, errors.New("check dependencies and review the current Vortex update first")
	}
	if !a.launchMu.TryLock() {
		return vortexUpgradeView{}, errors.New("finish the current game launch before updating through Vortex")
	}
	defer a.launchMu.Unlock()
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.sessionParent == nil || a.sessionParent.Err() != nil {
		return vortexUpgradeView{}, errors.New("the desktop monitor is unavailable")
	}
	if a.suggestionDeploymentBlockedLocked() || a.suggestionDeploymentActiveLocked() {
		return vortexUpgradeView{}, errors.New("close Planet Crafter and finish any session preparation before updating through Vortex")
	}
	release, ok := a.beginDesktopOperation()
	if !ok {
		return vortexUpgradeView{}, errors.New("Player Sync is preparing to restart")
	}
	ctx, cancel := context.WithTimeout(a.sessionParent, vortexBootstrapWait+30*time.Second)
	settingsRevision := a.diskRevision
	jobView := vortexUpgradeView{Phase: "pending", Message: "Checking the active profile and preparing the verified package for Vortex."}
	if view.upgradePlan.confirm {
		jobView.Message = "Asking Vortex to confirm the active deployment."
	} else if view.upgradePlan.finish {
		jobView.Message = "Verifying the deployed bridge and the active Player Sync profile."
	}
	a.vortexUpgrade = vortexUpgradeJob{root: view.Root, view: jobView}
	a.counters["Vortex prerequisite updates queued"]++
	a.record(event{time.Now().UTC(), "info", "Player Sync", jobView.Message})
	go func() {
		defer cancel()
		defer release()
		err := a.runVortexUpgrade(ctx, view.Root, settingsRevision, *view.upgradePlan, bundle)
		a.finishVortexUpgrade(view.upgradePlan.confirm, err)
	}()
	return jobView, nil
}

func (a *App) finishVortexUpgrade(confirm bool, err error) {
	a.mu.Lock()
	defer a.mu.Unlock()
	phase, level, message := "settled", "info", "Your active profile and the Player Sync mod in Vortex now match."
	if confirm {
		message = "Vortex confirmed the active deployment."
	}
	if err != nil {
		phase, level, message = "blocked", "warn", redact(err.Error())
	}
	a.vortexUpgrade.view = vortexUpgradeView{Phase: phase, Message: message}
	a.counters["Vortex prerequisite updates "+phase]++
	a.record(event{time.Now().UTC(), level, "Player Sync", message})
	a.signalRefresh()
}

func (a *App) checkVortexUpgradeLocal(ctx context.Context, root string, settingsRevision configRevision,
	plan vortexUpgradePlan, bundle setupBundle) error {
	if err := ctx.Err(); err != nil {
		return err
	}
	if running, err := a.launchGameRunning(ctx); err != nil || running {
		return errors.New("close Planet Crafter before updating through Vortex")
	}
	a.operations.Lock()
	defer a.operations.Unlock()
	if a.diskRevision != settingsRevision {
		return errors.New("the installation settings changed. Review the Vortex update again")
	}
	if err := a.verifySavedManager(root, "vortex"); err != nil {
		return err
	}
	if !plan.confirm {
		pins, err := a.captureVortexBridgePins(root, plan.profile.ActiveID, plan.prior.bridgeSHA, bundle.DLLSHA)
		if err != nil {
			return err
		}
		if pins != plan.pins {
			return errors.New("the active Player Sync profile changed. Check dependencies and review the update again")
		}
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.Root != root || selectedManager(a.config, root) != "vortex" ||
		a.gameLaunch != nil || a.pendingSteamLaunchLocked(time.Now()) {
		return errors.New("the installation or pending launch changed before the Vortex update")
	}
	if plan.initialization != nil {
		if err := a.checkInitializationLocked(plan.initialization); err != nil {
			return err
		}
		if plan.initialization.view.Phase != "repairing" || a.vortexUpgrade.view.Phase == "pending" ||
			a.isolatedPlay != nil || a.guestPackageRecoveryActiveLocked() {
			return errors.New("the automatic Vortex repair is no longer active")
		}
		return a.automaticRepairSuggestionsLocked(plan.initialization, "Automatic Vortex recovery")
	}
	if a.vortexUpgrade.root != root || a.vortexUpgrade.view.Phase != "pending" {
		return errors.New("the reviewed Vortex update is no longer active")
	}
	return a.initializationCompetingLocked()
}

func (a *App) runVortexUpgrade(ctx context.Context, root string, settingsRevision configRevision,
	plan vortexUpgradePlan, bundle setupBundle) error {
	if !a.desktopProvisionAllowed() {
		return errors.New("confirm the Player Sync desktop update before updating through Vortex")
	}
	if err := a.checkVortexUpgradeLocal(ctx, root, settingsRevision, plan, bundle); err != nil {
		return err
	}
	if err := hostVortexLaunchGuard(root); err != nil {
		return err
	}
	gamePath := filepath.Dir(root)
	if err := verifyProvisionGameBinary(gamePath); err != nil {
		return errors.New("Player Sync could not verify the Windows game executable")
	}
	game, err := openVortexAbsoluteDirectory(gamePath)
	if err != nil {
		return errors.New("Player Sync could not verify the Vortex game folder")
	}
	defer game.Close()
	dir, err := vortexHostFolder()
	if err != nil {
		return errors.New("Player Sync could not open the Vortex connector folder")
	}
	defer dir.Close()
	checkManager := func() error {
		current, view := currentVortexProfileGame(gamePath)
		now := time.Now()
		if runningVortexBootstrapProcess(plan.manager.Executable) != plan.process ||
			!vortexUpgradeCapability(dir, plan.process, now) || !view.Fresh || !vortexBootstrapStamp(now, plan.process, view.UpdatedMS) ||
			!sameHostVortexProfile(plan.profile, current) || current.HostBusy || current.HostScope != plan.profile.HostScope ||
			(!plan.confirm && current.DeployedID != current.ActiveID) {
			return errors.New("Vortex restarted, changed profiles or changed the active deployment. Review the profile and try again")
		}
		return nil
	}
	if err := checkManager(); err != nil {
		return err
	}
	if plan.confirm {
		confirmed, err := a.confirmVortexDeployment(ctx, dir, root, plan.manager, plan.profile, plan.process)
		if err == nil && plan.verified != nil {
			*plan.verified = vortexUpgradeVerification{profile: confirmed, revision: settingsRevision}
		}
		return err
	}
	if plan.finish {
		if err := vortexFinishReceipt(dir, plan.source, plan.profile.ActiveID, plan.prior, time.Now()); err != nil {
			return err
		}
		return a.commitVortexUpgradePins(ctx, root, dir, game, plan.source, settingsRevision, plan.profile, plan, bundle)
	}
	source, files, err := verifiedVortexPrerequisiteUpdate(game, plan.profile, bundle, plan.prior)
	if err != nil {
		return err
	}
	if source != plan.source {
		return errors.New("the verified Vortex prerequisite package changed")
	}
	archive, err := encodeVortexBootstrapArchive(files)
	if err != nil || len(archive) != vortexUpgradeZIPSize || setupDigest(archive) != vortexUpgradeZIPSHA {
		return errors.New("the prepared Vortex ZIP does not match the reviewed update package")
	}
	id, err := newFriendID()
	if err != nil {
		return errors.New("Player Sync could not identify this Vortex update")
	}
	name := vortexBootstrapArchiveName(id)
	if err := writeVortexBootstrapFile(dir, name, archive); err != nil {
		return errors.New("Player Sync could not stage the verified Vortex package")
	}
	defer func() {
		if vortexUpgradeIdle(dir, time.Now()) == nil {
			_ = dir.Remove(name)
		}
	}()
	if err := a.checkVortexUpgradeLocal(ctx, root, settingsRevision, plan, bundle); err != nil {
		return err
	}
	if err := checkManager(); err != nil {
		return err
	}
	if err := hostVortexLaunchGuard(root); err != nil {
		return err
	}
	if err := retireUnclaimedVortexUpgrade(dir, time.Now()); err != nil {
		return err
	}
	request := vortexUpgradeRequest{
		vortexHostRequest: vortexHostRequest{Schema: vortexUpgradeSchema, ID: id, Scope: plan.profile.HostScope,
			Game: plan.profile.GameID, Profile: plan.profile.ActiveID, Manager: plan.profile.Instance,
			Expires: time.Now().Add(vortexHostExpiry).UnixMilli()},
		SHA256: vortexUpgradeZIPSHA, Size: vortexUpgradeZIPSize, Source: source, Manifest: plan.prior.manifest,
	}
	payload, err := json.Marshal(request)
	if err != nil {
		return errors.New("Player Sync could not prepare the Vortex update request")
	}
	if err := writeVortexBootstrapFile(dir, vortexUpgradeRequestFile, payload); err != nil {
		return errors.New("Vortex already has a pending Player Sync update")
	}
	defer func() {
		var pending vortexUpgradeRequest
		if readVortexHostJSON(dir, vortexUpgradeRequestFile, &pending) == nil && pending == request {
			_ = dir.Remove(vortexUpgradeRequestFile)
		}
	}()
	a.flag("Vortex prerequisite requests published", "info", "Handed the verified prerequisite package to Vortex for the active profile.")
	verified, err := a.awaitVortexUpgrade(ctx, dir, game, plan, request)
	if err != nil {
		return err
	}
	return a.commitVortexUpgradePins(ctx, root, dir, game, "PlayerSync-Prerequisites-"+request.ID,
		settingsRevision, verified, plan, bundle)
}

func (a *App) commitVortexUpgradePins(ctx context.Context, root string, dir, game *os.Root, expectedSource string,
	settingsRevision configRevision, verified vortexGameProfiles, plan vortexUpgradePlan, bundle setupBundle) error {
	if err := a.checkVortexUpgradeLocal(ctx, root, settingsRevision, plan, bundle); err != nil {
		return err
	}
	source, err := verifiedVortexPrerequisiteTarget(game, verified, bundle)
	if err != nil || source != expectedSource || !compatibleLaunchBridge(inspectSetup(root, "vortex", "")) {
		return errors.New("Player Sync could not verify the updated Vortex deployment. Check dependencies before launching")
	}
	a.operations.Lock()
	defer a.operations.Unlock()
	if a.diskRevision != settingsRevision {
		return errors.New("Vortex deployed the new bridge, but the selected installation changed before its profile could be updated")
	}
	if err := a.verifySavedManager(root, "vortex"); err != nil {
		return err
	}
	if err := hostVortexLaunchGuard(root); err != nil {
		return err
	}
	current, view := currentVortexProfileGame(filepath.Dir(root))
	if !vortexViewerProfileCurrent(verified, current, view, plan.process, time.Now()) ||
		current.HostScope != verified.HostScope || runningVortexBootstrapProcess(plan.manager.Executable) != plan.process ||
		!vortexUpgradeCapability(dir, plan.process, time.Now()) {
		return errors.New("Vortex changed profiles before Player Sync could update the profile's bridge pin")
	}
	if err := vortexFinishReceipt(dir, expectedSource, current.ActiveID, plan.prior, time.Now()); err != nil {
		return err
	}
	if err := a.advanceVortexBridgePins(root, current.ActiveID, plan.prior.bridgeSHA, bundle.DLLSHA, plan.pins); err != nil {
		return err
	}
	if plan.verified != nil {
		// The existing pin transaction may also update the startup
		// ownership record. Export only that transaction's exact revision.
		*plan.verified = vortexUpgradeVerification{profile: current, revision: a.diskRevision}
	}
	return nil
}

func retireUnclaimedVortexUpgrade(dir *os.Root, now time.Time) error {
	if err := vortexUpgradeIdle(dir, now); err != nil {
		return err
	}
	var expired vortexUpgradeRequest
	err := readVortexHostJSON(dir, vortexUpgradeRequestFile, &expired)
	if errors.Is(err, os.ErrNotExist) {
		return vortexUpgradeIdle(dir, now)
	}
	if err != nil || !expiredVortexUpgradeRequest(expired, now) {
		return errVortexUpgradeReview
	}
	if err := dir.Remove(vortexUpgradeRequestFile); err != nil {
		return errVortexUpgradeReview
	}
	return vortexUpgradeIdle(dir, now)
}

func validVortexUpgradeResult(request vortexUpgradeRequest, result vortexUpgradeResult, now time.Time) bool {
	if request.Schema != vortexUpgradeSchema || result.Schema != vortexUpgradeSchema || result.ID != request.ID ||
		result.Manifest != request.Manifest || result.Profile != request.Profile ||
		result.UpdatedMS < request.Expires-vortexHostExpiry.Milliseconds() ||
		result.UpdatedMS > now.Add(5*time.Second).UnixMilli() {
		return false
	}
	switch result.Status {
	case "settled":
		return result.Source == "PlayerSync-Prerequisites-"+request.ID
	case "accepted", "refused", "failed", "rolled-back", "review":
		return result.Source == ""
	}
	return false
}

func (a *App) awaitVortexUpgrade(ctx context.Context, dir, game *os.Root, plan vortexUpgradePlan,
	request vortexUpgradeRequest) (vortexGameProfiles, error) {
	ticker := time.NewTicker(350 * time.Millisecond)
	defer ticker.Stop()
	accepted := false
	for {
		now := time.Now()
		var result vortexUpgradeResult
		if readVortexHostJSON(dir, vortexUpgradeResultFile, &result) == nil && validVortexUpgradeResult(request, result, now) {
			switch result.Status {
			case "accepted":
				if !accepted {
					a.flag("Vortex prerequisite requests accepted", "info", "Vortex accepted the verified package and is checking its deployment.")
					accepted = true
				}
			case "refused":
				return vortexGameProfiles{}, errors.New("Vortex declined the update because its profile or deployment changed. Check the active profile before trying again")
			case "failed":
				return vortexGameProfiles{}, errors.New("Vortex could not stage the update. Review the Mods screen in Vortex and check dependencies again")
			case "rolled-back":
				return vortexGameProfiles{}, errors.New("Vortex restored the previous package after the update failed. Review the Mods screen and check dependencies again")
			case "review":
				return vortexGameProfiles{}, errVortexUpgradeReview
			case "settled":
				accepted = true
				current, view := currentVortexProfileGame(game.Name())
				if view.UpdatedMS >= result.UpdatedMS && !current.HostBusy && vortexUpgradeIdle(dir, now) == nil {
					if !vortexViewerProfileCurrent(plan.profile, current, view, plan.process, now) ||
						runningVortexBootstrapProcess(plan.manager.Executable) != plan.process {
						return vortexGameProfiles{}, errors.New("Vortex changed profiles before its update could be verified")
					}
					final, err := readVortexProfileGame(game.Name())
					if err != nil || !sameHostVortexProfile(current, final) || final.HostScope != current.HostScope ||
						final.DeployedID != current.DeployedID || final.HostBusy {
						return vortexGameProfiles{}, errors.New("Vortex changed the active deployment during verification")
					}
					return final, nil
				}
			}
		}
		if !accepted && now.UnixMilli() > request.Expires+1000 && vortexUpgradeIdle(dir, now) == nil {
			return vortexGameProfiles{}, errors.New("Vortex did not accept the update. Check that the current Player Sync Profiles extension is running")
		}
		select {
		case <-ctx.Done():
			return vortexGameProfiles{}, errors.New("Vortex did not confirm the update. Review the active deployment in Vortex before trying again")
		case <-ticker.C:
		}
	}
}
