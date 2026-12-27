package desktop

import (
	"errors"
	"net/http"
	"os"
	"time"
)

const DesktopVersion = "1.2.2"

type desktopAttention struct {
	Phase string `json:"phase"`
	Token string `json:"token"`
}

func (a *App) desktopInfo(w http.ResponseWriter, r *http.Request) {
	info := struct {
		Product   string             `json:"product"`
		Protocol  int                `json:"protocol"`
		Version   string             `json:"version"`
		PID       int                `json:"pid"`
		FullAuto  bool               `json:"fullAuto"`
		Edition   string             `json:"edition,omitempty"`
		CSRF      string             `json:"csrf"`
		Attention []desktopAttention `json:"attention,omitempty"`

		// Protocol 5 request decoders reject unknown fields. A bridge may
		// send extensions only after discovering them on this local monitor.
		InviteSessionSettings bool `json:"inviteSessionSettings"`
		InvitePreparedJoin    bool `json:"invitePreparedJoin"`
	}{
		Product: "planetcrafter-player-sync", Protocol: DesktopProtocol, Version: DesktopVersion,
		PID:      os.Getpid(),
		FullAuto: bundledSetupAvailable(), Edition: DesktopEdition, CSRF: a.csrf,
		InviteSessionSettings: true,
		InvitePreparedJoin:    true,
	}
	if r.URL.Query().Get("attention") == "1" {
		a.mu.Lock()
		info.Attention = a.desktopAttentionLocked(time.Now())
		a.mu.Unlock()
	}
	writeJSON(w, http.StatusOK, info)
}

// Return only actionable phases and a token used to deduplicate them. Never
// include the session view's peer, code, paths, file names or message.
func (a *App) desktopAttentionLocked(now time.Time) []desktopAttention {
	current := a.guestSession
	if current == nil || current.steam == nil || current.ctx == nil ||
		!a.sessionScopeLocked(current) || !steamInviteCurrentPhase(current.view.Phase) {
		return nil
	}
	candidates := []*guestSession{current}
	if host := current.steam.host; host != nil {
		if host.paused || !a.gameOpen {
			return nil
		}
		candidates = host.peers
	}
	var attention []desktopAttention
	for _, s := range candidates {
		if len(attention) == steamHostPeerLimit {
			break
		}
		if s == nil || s.ctx == nil || s.steam == nil || !s.view.SteamInvite ||
			!a.sessionScopeLocked(s) || !now.Before(s.steam.deadline) || !bindingSessionID.MatchString(s.view.Generation) {
			continue
		}
		phase, role := s.view.Phase, s.view.Role
		if !(role == "host" && phase == "steamConfirm" ||
			role == "guest" && phase == "reviewing") {
			continue
		}
		attention = append(attention, desktopAttention{Phase: phase, Token: setupDigest([]byte(s.view.Generation + "\x00" + phase))})
	}
	return attention
}

type desktopShellEvent struct {
	info string
	warn bool
}

var desktopShellEvents = map[string]desktopShellEvent{
	"attached":                           {"Desktop opened using the running monitor.", false},
	"started":                            {"Desktop started its monitor.", false},
	"hidden":                             {"Desktop hidden. Monitoring continues in the background.", false},
	"reopened":                           {"Desktop reopened from the background.", false},
	"blocked":                            {"Desktop blocked a navigation, permission or download.", true},
	"link-copied":                        {"Desktop copied a link after confirmation.", false},
	"link-opened":                        {"Desktop opened a link after confirmation.", false},
	"window-error":                       {"A desktop window or system integration operation failed.", true},
	"zoom-applied":                       {"Desktop applied the selected zoom preset.", false},
	"attention-shown":                    {"The desktop displayed a Steam session notification.", false},
	"attention-opened":                   {"The desktop opened Player Sync from a Steam session notification.", false},
	"attention-failed":                   {"The desktop could not display a Steam session notification.", true},
	"attention-read-failed":              {"The desktop could not check for Steam sessions needing attention.", true},
	"attention-suppressed":               {"The desktop notification limit was reached.", true},
	"profile-vault-key-transport-failed": {"Desktop could not authenticate with the profile record monitor.", true},
}

func (a *App) desktopEvent(w http.ResponseWriter, r *http.Request) {
	var form struct {
		Event string `json:"event"`
		Count uint64 `json:"count"`
	}
	r.Body = http.MaxBytesReader(w, r.Body, 512)
	if !readJSON(w, r, &form) {
		return
	}
	description, ok := desktopShellEvents[form.Event]
	if !ok || form.Count < 1 || form.Count > 1024 {
		writeError(w, http.StatusBadRequest, errors.New("invalid desktop event"))
		return
	}
	level := "info"
	if description.warn {
		level = "warn"
	}
	a.mu.Lock()
	a.counters["Desktop "+form.Event] += form.Count
	a.record(event{time.Now().UTC(), level, "Player Sync", description.info})
	a.mu.Unlock()
	writeJSON(w, http.StatusOK, result{OK: true})
}
