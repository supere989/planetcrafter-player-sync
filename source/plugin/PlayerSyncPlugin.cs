using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using ModConfMenu.Core;
using ModConfMenu.Model;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Rendering;
using UnityEngine.UI;

[assembly: System.Reflection.AssemblyVersion(PlanetCrafterPlayerSync.PlayerSyncPlugin.PluginVersion)]
[assembly: System.Reflection.AssemblyFileVersion(PlanetCrafterPlayerSync.PlayerSyncPlugin.PluginVersion)]

namespace PlanetCrafterPlayerSync
{
    [BepInPlugin(Guid, "PlanetCrafter Player Sync", PluginVersion)]
    [BepInDependency("modconfmenu")]
    public sealed class PlayerSyncPlugin : BaseUnityPlugin
    {
        private const string Guid = "local.planetcrafter.playersync";
        internal const string PluginVersion = "1.2.2";
        private const int MaxSummary = 1000;
        private const int MaxCaptureWidth = 960;
        private const int MaxCaptureHeight = 540;

        private bool registered;
        private bool shown;
        private bool busy;
        private bool attachLog;
        private bool attachScreenshot;
        private bool restoreMenu;
        private string kind;
        private string summary = "";
        private string message;
        private Vector2 guardScroll;
        private Task<SaveResult> save;
        private int opened, queued, failed, cancelled;
        private GUIStyle titleStyle, descriptionStyle;
        private GUIStyle repairNoticeStyle;
        private RepairChannel.Command lastRepairNotice;
        private string repairNoticeCaption;
        private GUIContent repairNoticeText;
        private int repairNoticesShown;
        private readonly RepairReviewGate repairReview = new RepairReviewGate();
        private bool repairRequestSlot, repairLocalControlsReady;
        private bool recipeRequestSlot, recipeUndoSlot;
        private bool moduleRequestSlot;
        private RepairChannel.Command recipePreviewRequest;
        private string recipePreview;
        private int repairEmptyFrame = -1;
        private int repairPointerSamples;
        private const int MaxRepairPointerSamples = 24;
        private static readonly PropertyInfo ReviewEventButton = typeof(Event).GetProperty("button");
        private static readonly PropertyInfo ReviewEventKey = typeof(Event).GetProperty("keyCode");
        // Unity's KeyDown/KeyUp values are stable. The thin build references
        // expose only the mouse and repaint names.
        private const EventType ReviewKeyDown = (EventType)4;
        private const EventType ReviewKeyUp = (EventType)5;
        private static readonly PropertyInfo ReviewAnyKey = typeof(Keyboard).GetProperty("anyKey");
        private const BindingFlags CurrentDevice = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
        private static readonly PropertyInfo ReviewMouse = typeof(Mouse).GetProperty("current", CurrentDevice);
        private static readonly PropertyInfo ReviewGamepad =
            typeof(Keyboard).Assembly.GetType("UnityEngine.InputSystem.Gamepad", false)?.GetProperty("current", CurrentDevice);
        private static readonly string[] ReviewMouseExtras = { "rightButton", "middleButton", "forwardButton", "backButton" };
        private ModMenuInputShield inputShield;
        private CollisionGuards guards;
        private LiveRepairRuntime liveRepairs;
        private BindingWindow bindingWindow;
        private BindingPublisher bindingPublisher;
        private RuntimeModPublisher runtimeModPublisher;
        private ProfileStatePublisher profileStatePublisher;
        private SessionInventory sessionInventory;
        private SessionWindow sessionWindow;
        private SessionNetwork sessionNetwork;
        private SteamFriendBridge steamFriends;
        private SteamPlayBridge steamPlay;
        private SteamInviteBridge steamInvite;
        private ResearchMode research;
        private bool? researchRequested;
        private CapturedBugWindow capturedBugWindow;
        private bool showCapturedBugs;
        private AssistantWindow assistantWindow;
        private ConfigEntry<bool> enableErrorPopup, autoReportErrors, shareModDiagnostics;
        private ErrorPrompt errorPrompt;
        private DroneCargoObserver droneCargo;
        private bool ErrorPromptInteractive => ModConfMenuCore.IsOpen && !shown && !busy;

        private void OnEnable()
        {
            inputShield = new ModMenuInputShield(Logger, "overlay");
            bindingPublisher = new BindingPublisher(Paths.BepInExRootPath, Logger);
            runtimeModPublisher = new RuntimeModPublisher(Paths.BepInExRootPath, bindingPublisher.Session, Logger);
            profileStatePublisher = new ProfileStatePublisher(Paths.BepInExRootPath, bindingPublisher.Session, Logger);
            enableErrorPopup = Config.Bind("Reporting", "EnableErrorPopup", true,
                "Show a five-second alert for each kind of error once per game launch.");
            autoReportErrors = Config.Bind("Reporting", "AutoReportErrors", false,
                "Send redacted error summaries to playersync.active-iq.com. Cancel or save locally when an alert is shown. Enable ShareModDiagnostics to report with alerts off.");
            shareModDiagnostics = Config.Bind("Reporting", "ShareModDiagnostics", false,
                "With AutoReportErrors, include mod and log counts, gameplay activity, selected multiplayer verification failures, and recognized mod runtime states and recent changes from before the error. Your local last-error snapshot stays available with sharing off. Debug log text and screenshots are excluded.");
            errorPrompt = new ErrorPrompt(Logger, Paths.BepInExRootPath, () => bindingPublisher?.Session);
            errorPrompt.Configure(enableErrorPopup.Value, autoReportErrors.Value, shareModDiagnostics.Value);
            droneCargo = new DroneCargoObserver(Logger, errorPrompt.CaptureForIncidents);
            Logger.LogInfo("Player Sync error listener ready.");
            guards = new CollisionGuards(Config, Logger);
            liveRepairs = new LiveRepairRuntime(Paths.BepInExRootPath, bindingPublisher.Session, Logger, guards,
                (id, version, module) => sessionInventory?.VerifiedModuleHash(id, version, module));
            bindingWindow = new BindingWindow(Logger, () => sessionInventory?.VerifiedRepairKit);
            steamFriends = new SteamFriendBridge(Config, bindingPublisher.Session, Logger);
            steamPlay = new SteamPlayBridge(bindingPublisher.Session, Logger);
            sessionInventory = new SessionInventory(Config, Logger, errorPrompt.CaptureForIncidents);
            var enableInvites = Config.Bind("Multiplayer", "SyncSteamInvitations", true,
                "Hold Steam invitations until the Player Sync desktop verifies the session. Reload the game after changing this option.");
            if (enableInvites.Value)
                steamInvite = new SteamInviteBridge(bindingPublisher.Session, sessionInventory, Logger, errorPrompt.CaptureForIncidents);
            sessionWindow = new SessionWindow(sessionInventory);
            sessionNetwork = new SessionNetwork(Paths.BepInExRootPath, Logger,
                () => sessionInventory?.Current, () => sessionInventory?.ShareManifest == true, bindingPublisher.Session);
            research = new ResearchMode(Application.persistentDataPath, Logger);
            researchRequested = Config.Bind("Research", "Enabled", false,
                "Record local research telemetry when the game starts. Use Research recording in ModConfMenu to pause or start it during play.").Value;
            capturedBugWindow ??= new CapturedBugWindow(Paths.BepInExRootPath, Logger);
            assistantWindow ??= new AssistantWindow(Logger);
        }

        private void Start()
        {
            HudPowerDisplay.StartDisplay(Config, Logger);
            var bug = Register("bug", "Report a bug", "报告问题", 0);
            var repair = Register("repair", "Request a repair", "请求修复", 1);
            var status = Register("guards", "View collision guards", "查看冲突处理", 2);
            var bindings = Register("bindings", "Key bindings", "按键绑定", 3);
            var multiplayer = Register("session", "Session compatibility", "多人会话兼容性", 4);
            var friends = Register("steam-friends", "Steam Friends support", "Steam 好友支持", 5);
            var recording = Register("research", "Research recording", "研究记录", 6);
            var assistant = Register("assistant", "AI Assistant", "AI 助手", 7);
            var suggestions = Register("suggestions", "Suggested Mods and Patches", "推荐模组和补丁", 8);
            registered = bug || repair || status || bindings || multiplayer || friends || recording || assistant || suggestions;
            if (!suggestions)
                Logger.LogWarning("The ModConfMenu suggestions action could not be registered.");
            if (!assistant)
                Logger.LogWarning("The ModConfMenu AI Assistant action could not be registered.");
            if (!recording)
                Logger.LogWarning("The ModConfMenu research recording action could not be registered.");
            if (bug && repair)
                Logger.LogInfo("F7 report actions ready. Report a bug lists captured bugs.");
            else
                Logger.LogError("Some ModConfMenu report actions could not be registered.");
            if (!status)
                Logger.LogWarning("The ModConfMenu collision guard status action could not be registered.");
            if (bindings)
                Logger.LogInfo("ModConfMenu Key bindings action ready.");
            else
                Logger.LogWarning("The ModConfMenu Key bindings action could not be registered.");
            if (!multiplayer)
                Logger.LogWarning("The ModConfMenu Session compatibility action could not be registered.");
            if (friends)
                Logger.LogInfo("ModConfMenu Steam Friends support action ready.");
            else
                Logger.LogWarning("The ModConfMenu Steam Friends support action could not be registered.");
        }

        private bool Register(string actionKind, string label, string labelZh, int order)
        {
            return ModConfMenuCore.RegisterAction(Guid, new ModAction
            {
                Id = actionKind,
                LabelEn = label,
                LabelZh = labelZh,
                Order = order,
                Invoke = () => Open(actionKind)
            });
        }

        private void Open(string actionKind)
        {
            if (busy || shown)
                return;
            ClearRepairReview();
            kind = actionKind;
            titleStyle = descriptionStyle = null;
            summary = "";
            message = null;
            guardScroll = Vector2.zero;
            attachLog = attachScreenshot = false;
            showCapturedBugs = kind == "bug";
            if (showCapturedBugs) capturedBugWindow.Open();
            if (kind == "bindings") bindingWindow?.Open();
            if (kind == "session") sessionWindow?.Open();
            if (kind == "assistant") assistantWindow.Open(bindingPublisher?.Session);
            SetShown(true);
            opened++;
        }

        private void Update()
        {
            if (researchRequested.HasValue)
            {
                research?.SetRecording(researchRequested.Value);
                if (research?.Recording == true)
                {
                    if (steamInvite == null) ResearchMode.Record("invite", "hook-status", tag: "disabled");
                    else steamInvite.RecordResearchStatus();
                    ResearchMode.Record("compatibility", "hook-status", a: sessionNetwork?.HooksReady == true ? 1 : 0);
                }
                researchRequested = null;
            }
            sessionInventory?.Tick();
            if (sessionInventory?.SettingsReview?.Saving != true)
            {
                guards?.Tick(Time.unscaledTime);
                bindingWindow?.Tick(guards, Time.unscaledTime);
            }
            liveRepairs?.Tick(sessionInventory, Time.unscaledTime);
            bindingPublisher?.Tick(bindingWindow?.CurrentRows);
            RuntimeModSampler.Tick();
            runtimeModPublisher?.Tick(RuntimeModSampler.Current, RuntimeModSampler.LastError);
            profileStatePublisher?.Tick();
            capturedBugWindow?.Tick();
            sessionNetwork?.Tick();
            steamFriends?.Tick();
            steamPlay?.Tick();
            steamInvite?.Tick(sessionNetwork);
            research?.Tick(sessionInventory?.Current);
            if (shown && !busy && !ModConfMenuCore.IsOpen)
                Close();
            if (shown)
                UpdateInputShield();
            assistantWindow?.Tick(Time.unscaledTime);
            if (errorPrompt != null)
            {
                errorPrompt.Configure(enableErrorPopup.Value, autoReportErrors.Value, shareModDiagnostics.Value);
                droneCargo?.Tick(Time.unscaledTime);
                errorPrompt.Tick(shown || busy);
            }
            UpdateRepairReview();
            if (save == null || !save.IsCompleted)
                return;
            var result = save.IsFaulted
                ? SaveResult.Failed($"Draft worker failed ({save.Exception.GetBaseException().GetType().Name}).")
                : save.GetAwaiter().GetResult();
            save = null;
            busy = false;
            if (restoreMenu)
            {
                restoreMenu = false;
                ModConfMenuCore.Open();
            }
            SetShown(true);
            if (result.Error != null)
            {
                ReportFailure(result.Error);
                return;
            }
            queued++;
            summary = "";
            message = "Draft saved. Open Player Sync to review and send it.";
            if (result.Note != null)
                message += " " + result.Note;
            Logger.LogInfo($"Draft queued id={result.Id} kind={kind} {Counts()}" +
                (result.Note == null ? "" : " " + result.Note));
        }

        private void OnGUI()
        {
            bool friendNotice = !shown && !busy && steamFriends?.HasIncoming == true;
            bool inviteNotice = !shown && !busy && steamInvite?.HasNotice == true;
            bool errorNotice = errorPrompt?.ShouldDraw == true;
            var repairNotice = !shown && RepairReviewHasPriority &&
                Event.current?.type == EventType.Repaint && !ModConfMenuCore.IsOpen &&
                !friendNotice && !inviteNotice && !errorNotice ? liveRepairs?.Pending : null;
            if (!shown && (busy || !errorNotice) && !friendNotice && !inviteNotice && repairNotice == null)
                return;

            var oldMatrix = GUI.matrix;
            var oldColor = GUI.color;
            var oldDepth = GUI.depth;
            var oldEnabled = GUI.enabled;
            try
            {
                if (shown)
                    DrawPanel();
                else
                {
                    if (errorNotice) errorPrompt.Draw(ErrorPromptInteractive);
                    if (friendNotice)
                    {
                        GUI.matrix = Matrix4x4.identity;
                        GUI.color = Color.white;
                        GUI.Box(new Rect((Screen.width - 390f) / 2f, 64, 390, 28),
                            "Steam Friend support request. Open ModConfMenu to review.");
                    }
                    if (inviteNotice)
                    {
                        GUI.matrix = Matrix4x4.identity;
                        GUI.color = Color.white;
                        steamInvite.DrawNotice();
                    }
                    if (repairNotice != null)
                        DrawRepairNotice(repairNotice);
                }
            }
            finally
            {
                GUI.matrix = oldMatrix;
                GUI.color = oldColor;
                GUI.depth = oldDepth;
                GUI.enabled = oldEnabled;
            }
        }

        private void DrawRepairNotice(RepairChannel.Command pending)
        {
            GUI.matrix = Matrix4x4.identity;
            GUI.color = Color.white;
            repairNoticeStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, richText = false };
            if (!ReferenceEquals(lastRepairNotice, pending))
            {
                lastRepairNotice = pending;
                repairNoticeCaption = DescribeRepairRequest(pending) + "\nOpen ModConfMenu to review in Player Sync.";
                repairNoticeText = new GUIContent(repairNoticeCaption);
                ResearchMode.Record("repair", "notice-shown", a: ++repairNoticesShown, tag: pending.origin);
            }
            float width = Mathf.Min(470f, Screen.width - 24f);
            var textWidth = width - 24f;
            float height = repairNoticeStyle.CalcHeight(repairNoticeText, textWidth);
            float x = (Screen.width - width) / 2f;
            GUI.Box(new Rect(x, 16, width, height + 16f), "");
            GUI.Label(new Rect(x + 12f, 24, textWidth, height), repairNoticeCaption, repairNoticeStyle);
            repairReview.PaintNotice(pending, Time.frameCount, Time.realtimeSinceStartupAsDouble);
        }

        private bool RepairReviewHasPriority => !busy && errorPrompt?.ShouldDraw != true &&
            steamInvite?.HasNotice != true && steamFriends?.HasIncoming != true && liveRepairs?.CheckingApproval != true;

        private static long ReviewUtc => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private void UpdateRepairReview()
        {
            bool menu = ModConfMenuCore.IsOpen;
            var pending = liveRepairs?.Pending;
            bool priority = RepairReviewHasPriority;
            int frame = Time.frameCount;
            long utc = ReviewUtc;
            var transition = repairReview.ObserveMenu(menu, priority && !shown, pending, frame,
                Time.realtimeSinceStartupAsDouble, utc);
            if (transition != RepairReviewGate.MenuTransition.None)
            {
                ResearchMode.Record("repair", "review-menu", tag: transition.ToString());
                if (menu)
                    ResearchMode.Record("repair", "review-menu-evidence", a: repairReview.LastNoticeFrames,
                        b: repairReview.LastNoticeMilliseconds, tag: repairReview.LastOpeningCause.ToString());
            }
            if (transition == RepairReviewGate.MenuTransition.Route)
                Open("guards");

            bool reviewing = shown && kind == "guards" && menu;
            bool held = reviewing && (pending != null || repairRequestSlot) && ReviewInputHeld();
            var review = repairReview.ObserveReview(pending, reviewing && priority, held, frame, utc);
            if (review != RepairReviewGate.ReviewTransition.None)
                ResearchMode.Record("repair", "review-input", tag: review.ToString());
            if (!reviewing || !priority || pending != null || !repairRequestSlot)
            {
                repairEmptyFrame = -1;
                repairLocalControlsReady = false;
            }
            else if (repairEmptyFrame < 0)
                repairEmptyFrame = frame;
            else if (frame > repairEmptyFrame && !held)
                repairLocalControlsReady = true;
        }

        private void ClearRepairReview()
        {
            if (repairReview.ClearReview())
                ResearchMode.Record("repair", "review-input", tag: "Closed");
            repairRequestSlot = false;
            recipeRequestSlot = recipeUndoSlot = false;
            moduleRequestSlot = false;
            recipePreviewRequest = null;
            recipePreview = null;
            repairEmptyFrame = -1;
            repairLocalControlsReady = false;
            repairPointerSamples = 0;
        }

        private static ButtonControl Control(object device, string property) =>
            device?.GetType().GetProperty(property)?.GetValue(device) as ButtonControl;

        private static Mouse CurrentReviewMouse => ReviewMouse?.GetValue(null) as Mouse;

        private static IEnumerable GamepadControls()
        {
            object pad = ReviewGamepad?.GetValue(null);
            return pad?.GetType().GetProperty("allControls")?.GetValue(pad) as IEnumerable;
        }

        private static bool ReviewInputHeld()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && (!(ReviewAnyKey?.GetValue(keyboard) is ButtonControl anyKey) || anyKey.isPressed))
                return true;
            var mouse = CurrentReviewMouse;
            if (mouse != null)
            {
                if (mouse.leftButton?.isPressed == true) return true;
                foreach (string name in ReviewMouseExtras)
                    if (Control(mouse, name)?.isPressed == true) return true;
            }
            var controls = GamepadControls();
            if (controls != null)
                foreach (var control in controls)
                    if (control is ButtonControl button && button.isPressed) return true;
            return false;
        }

        private static bool FreshReviewSubmit(string key)
        {
            string control = key == "Return" ? "enterKey" : key == "KeypadEnter" ? "numpadEnterKey" :
                key == "Space" ? "spaceKey" : null;
            if (control != null && Control(Keyboard.current, control)?.wasPressedThisFrame == true)
                return true;
            if (control == null && key?.StartsWith("Joystick", StringComparison.Ordinal) != true)
                return false;
            var controls = GamepadControls();
            if (controls != null)
                foreach (var candidate in controls)
                    if (candidate is ButtonControl button && button.wasPressedThisFrame) return true;
            return false;
        }

        private static string RepairRequestAction(RepairChannel.Command pending) =>
            RepairChannel.IsModule(pending)
                ? pending.operation == "withdraw" ? "Undo module" : "Run repair module"
                : RepairChannel.IsRecipe(pending)
                ? pending.operation == "withdraw" ? "Restore display" : "Apply HUD update"
                : pending.operation == "withdraw" ? "Pause" : "Resume";

        private string DescribeRepairRequest(RepairChannel.Command pending)
        {
            if (RepairChannel.IsModule(pending))
                return pending.operation == "withdraw"
                    ? $"This desktop asks to undo repair module {pending.repairId}."
                    : $"This desktop requests signed repair module {pending.repairId}, revision {pending.revision}.";
            if (RepairChannel.IsRecipe(pending))
                return pending.operation == "withdraw"
                    ? "This desktop asks to restore the baseline HUD power display."
                    : $"This desktop offers HUD power display update {pending.revision}.";
            string origin = pending.origin == "remote" ? "Paired helper" : "This desktop";
            string action = RepairRequestAction(pending).ToLowerInvariant();
            return $"{origin} asks to {action} {liveRepairs.Title(pending.repairId)}.";
        }

        private void DrawPanel()
        {
            GUI.depth = -100;
            bool bindings = kind == "bindings";
            bool multiplayer = kind == "session";
            bool friends = kind == "steam-friends";
            bool assistant = kind == "assistant";
            bool wide = bindings || showCapturedBugs || multiplayer || friends || assistant;
            float formWidth = wide ? 840f : 600f;
            float formHeight = wide ? 530f : 380f;
            var scale = Mathf.Max(0.3f, Mathf.Min(1f, Screen.width / (formWidth + 40f), Screen.height / (formHeight + 30f)));
            var width = formWidth * scale;
            var height = formHeight * scale;
            GUI.matrix = Matrix4x4.TRS(new Vector2((Screen.width - width) / 2f, (Screen.height - height) / 2f),
                Quaternion.identity, new Vector3(scale, scale, 1f));
            var panel = new Rect(0, 0, formWidth, formHeight);
            GUI.color = new Color(0.106f, 0.114f, 0.133f, 0.99f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = new Color(0.91f, 0.71f, 0.31f);
            GUI.DrawTexture(new Rect(0, 0, formWidth, 3), Texture2D.whiteTexture);
            GUI.color = Color.white;
            if (titleStyle == null)
            {
                titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold };
                descriptionStyle = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14, richText = false };
            }
            bool status = kind == "guards";
            string title = kind switch
            {
                "bindings" => "Key bindings",
                "session" => "Session compatibility",
                "steam-friends" => "Steam Friends support",
                "assistant" => "AI Assistant",
                "suggestions" => "Suggested Mods and Patches",
                "research" => "Research recording",
                "guards" => "Collision guards",
                "bug" => "Report a bug",
                _ => "Request a repair"
            };
            GUI.Label(new Rect(18, 12, formWidth - 100f, 33), title, titleStyle);
            var previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && !busy;
            if (GUI.Button(new Rect(formWidth - 50f, 12, 32, 28), "X"))
            {
                Close();
                return;
            }
            if (bindings)
            {
                bindingWindow?.Draw();
                return;
            }
            if (multiplayer)
            {
                sessionWindow?.Draw(descriptionStyle, sessionNetwork?.HooksReady == true,
                    sessionNetwork?.LastRejection, sessionNetwork?.CanRetry == true ? (Action)RetryJoin : null,
                    sessionNetwork?.LastRuntimeHost, sessionNetwork?.LastRuntimeGuest, sessionNetwork?.HostExtras);
                return;
            }
            if (friends)
            {
                steamFriends?.Draw(descriptionStyle);
                return;
            }
            if (assistant)
            {
                assistantWindow.Draw(descriptionStyle);
                return;
            }
            if (kind == "suggestions")
            {
                GUI.Label(new Rect(18, 62, formWidth - 36, 42),
                    steamInvite?.SuggestionsStatus ?? "Open the Player Sync desktop to check for suggestions.",
                    descriptionStyle);
                GUI.Label(new Rect(18, 116, formWidth - 36, 72),
                    "Open Suggested Mods and Patches in the Player Sync desktop to review updates. " +
                    "Choose Later to play with your current setup.", descriptionStyle);
                return;
            }
            if (kind == "research")
            {
                bool active = research?.Recording == true;
                bool cleaning = research?.CanStart == false;
                GUI.Label(new Rect(18, 60, formWidth - 36, 42),
                    active ? "Recording locally during play." : cleaning ? "Finishing the recording." : "Research recording is off.",
                    descriptionStyle);
                GUI.Label(new Rect(18, 106, formWidth - 36, 90),
                    research?.Status ?? "Recording unavailable.", descriptionStyle);
                GUI.Label(new Rect(18, 205, formWidth - 36, 70),
                    "Logs are in the game user-data folder under PlayerSync/Research. This switch lasts for the current game process.",
                    descriptionStyle);
                GUI.enabled = previousEnabled && !busy && !cleaning;
                if (GUI.Button(new Rect(18, 300, 180, 36), active ? "Stop recording" : "Start recording"))
                    researchRequested = !active;
                GUI.enabled = previousEnabled;
                return;
            }
            if (showCapturedBugs)
            {
                capturedBugWindow.Draw(descriptionStyle, bindingPublisher?.Session, ShowManualBugReport);
                return;
            }
            if (status)
            {
                DrawGuardStatus();
                return;
            }
            GUI.Label(new Rect(18, 51, 561, 34),
                "Name the mod, describe what happened and include steps to reproduce it.", descriptionStyle);
            summary = GUI.TextArea(new Rect(18, 86, 564, 125), summary, MaxSummary);
            attachLog = GUI.Toggle(new Rect(18, 222, 555, 22), attachLog, "Attach recent BepInEx log");
            attachScreenshot = GUI.Toggle(new Rect(18, 248, 555, 22), attachScreenshot, "Attach screenshot of the game");
            GUI.Label(new Rect(18, 276, 564, 36), "Review attachments in Player Sync before sending.", descriptionStyle);
            GUI.enabled = previousEnabled && !busy && !string.IsNullOrWhiteSpace(summary);
            if (GUI.Button(new Rect(450, 332, 132, 30), "Queue draft"))
                Queue();
            GUI.enabled = previousEnabled;
            GUI.Label(new Rect(18, 320, 420, 53), busy ? "Preparing draft…" : message ?? "", descriptionStyle);
        }

        private void DrawGuardStatus()
        {
            string details = (guards?.Status() ?? "Collision guards unavailable.") + "\n" + HudPowerDisplay.Status;
            if (droneCargo != null) details += "\n\n" + droneCargo.Status;
            float detailsHeight = descriptionStyle.CalcHeight(new GUIContent(details), 540f);
            var pending = liveRepairs?.Pending;
            repairRequestSlot |= pending != null || liveRepairs?.CheckingApproval == true;
            recipeRequestSlot |= RepairChannel.IsRecipe(pending);
            moduleRequestSlot |= RepairChannel.IsModule(pending);
            int recipeRevision = liveRepairs?.ActiveRecipeRevision ?? 0;
            recipeUndoSlot |= recipeRevision > 0;
            var modules = liveRepairs?.ActiveModules ?? Array.Empty<RepairChannel.ModuleRevision>();
            bool moduleCleanupFailed = liveRepairs?.ModuleCleanupUnverified == true;
            int ruleCount = liveRepairs?.RuleCount ?? 0;
            float reviewHeight = moduleRequestSlot ? 164 : recipeRequestSlot ? 126 : 78;
            float repairHeight = 30 + 52 * ruleCount + (repairRequestSlot ? reviewHeight : 0) +
                (recipeUndoSlot ? 38 : 0) + 38 * modules.Length + (moduleCleanupFailed ? 42 : 0);
            guardScroll = GUI.BeginScrollView(new Rect(18, 58, 564, 250), guardScroll,
                new Rect(0, 0, 540, detailsHeight + repairHeight));
            bool previous = GUI.enabled;
            try
            {
                float y = 0;
                GUI.Label(new Rect(0, y, 540, 28), liveRepairs?.Status ?? "Live repairs unavailable.", descriptionStyle);
                y += 30;
                if (repairRequestSlot)
                {
                    DrawRepairReview(pending, y, previous);
                    GUI.enabled = previous;
                    y += reviewHeight;
                }
                if (recipeUndoSlot)
                {
                    GUI.Label(new Rect(0, y, 404, 34), recipeRevision > 0 ?
                        $"HUD power display update {recipeRevision} is active." : "HUD power display restored.", descriptionStyle);
                    GUI.enabled = previous && recipeRevision > 0 && RepairReviewHasPriority &&
                        (!repairRequestSlot || pending == null && repairLocalControlsReady);
                    if (GUI.Button(new Rect(421, y, 112, 28), "Undo HUD update"))
                        liveRepairs?.UndoRecipe(recipeRevision);
                    GUI.enabled = previous;
                    y += 38;
                }
                if (moduleCleanupFailed)
                {
                    GUI.Label(new Rect(0, y, 540, 38),
                        "Repair module cleanup could not be verified. Restart Planet Crafter.", descriptionStyle);
                    y += 42;
                }
                foreach (var module in modules)
                {
                    GUI.Label(new Rect(0, y, 404, 34),
                        $"{module.id} · revision {module.revision}" + (module.Quarantined ? " · cleanup unverified" : ""),
                        descriptionStyle);
                    GUI.enabled = previous && !module.Quarantined && RepairReviewHasPriority &&
                        (!repairRequestSlot || pending == null && repairLocalControlsReady);
                    if (GUI.Button(new Rect(421, y, 112, 28), "Undo module"))
                        liveRepairs?.UndoModule(module);
                    GUI.enabled = previous;
                    y += 38;
                }
                for (int i = 0; i < ruleCount; i++)
                {
                    GUI.Label(new Rect(0, y, 412, 48), liveRepairs.Describe(i), descriptionStyle);
                    GUI.enabled = previous && liveRepairs.CanToggle(i) &&
                        (!repairRequestSlot || (pending == null && repairLocalControlsReady));
                    if (GUI.Button(new Rect(424, y + 5, 109, 28), liveRepairs.Paused(i) ? "Resume" : "Pause"))
                        liveRepairs.Toggle(i);
                    GUI.enabled = previous;
                    y += 52;
                }
                GUI.Label(new Rect(0, y, 540, detailsHeight), details, descriptionStyle);
            }
            finally
            {
                GUI.enabled = previous;
                GUI.EndScrollView();
            }
            GUI.Label(new Rect(18, 319, 564, 44), liveRepairs?.LocalNote ??
                "Pause applies to this world. Change defaults under Collision guards in ModConfMenu.", descriptionStyle);
        }

        private void DrawRepairReview(RepairChannel.Command pending, float y, bool previous)
        {
            bool checking = liveRepairs?.CheckingApproval == true;
            string caption = pending != null ? DescribeRepairRequest(pending) :
                checking ? "Checking repair files…" : "The repair request is no longer pending.";
            GUI.Label(new Rect(0, y, 540, 34), caption, descriptionStyle);
            if (!ReferenceEquals(recipePreviewRequest, pending))
            {
                recipePreviewRequest = pending;
                recipePreview = pending?.module != null
                    ? pending.module.summary + "\nThis DLL runs code with Planet Crafter’s permissions. Run it only if you trust the signer."
                    : pending?.recipe == null ? null : PreviewHudRecipe(pending.recipe);
            }
            if (recipePreview != null)
                GUI.Label(new Rect(0, y + 34, 540, moduleRequestSlot ? 84 : 46), recipePreview, descriptionStyle);
            float buttonsY = y + (moduleRequestSlot ? 124 : recipeRequestSlot ? 84 : 36);
            var approve = new Rect(0, buttonsY, 126, 28);
            var decline = new Rect(136, buttonsY, 90, 28);
            var input = Event.current;
            var type = input.type;
            bool pointer = type == EventType.MouseDown || type == EventType.MouseUp;
            bool left = pointer && ReviewEventButton?.GetValue(input) is int mouseButton && mouseButton == 0;
            bool nativeInput = type == ReviewKeyDown || type == ReviewKeyUp;
            string nativeKey = nativeInput ? ReviewEventKey?.GetValue(input)?.ToString() : null;
            bool freshNativeDown = type == ReviewKeyDown && FreshReviewSubmit(nativeKey);
            long utc = ReviewUtc;
            bool eligible = previous && RepairReviewHasPriority && ModConfMenuCore.IsOpen;
            var localHit = pointer && approve.Contains(input.mousePosition) ? RepairReviewGate.Action.Approve :
                pointer && decline.Contains(input.mousePosition) ? RepairReviewGate.Action.Decline : RepairReviewGate.Action.None;
            if (type == ReviewKeyDown)
                repairReview.NativeDown(pending, nativeKey, freshNativeDown, eligible, utc);

            bool armed = repairReview.Allows(pending, eligible, utc);
            GUI.enabled = armed;
            // DoControl consumes MouseDown when its own scroll-adjusted hit
            // test takes capture. Trust that event path for both ends of the
            // click rather than requiring another input system's frame flag.
            bool approved = GUI.Button(approve, pending == null ? "Unavailable" : RepairRequestAction(pending));
            bool approveCaptured = type == EventType.MouseDown && input.type != EventType.MouseDown;
            bool declined = GUI.Button(decline, "Decline");
            bool declineCaptured = type == EventType.MouseDown && !approveCaptured && input.type != EventType.MouseDown;
            GUI.enabled = previous;
            var action = approved ? RepairReviewGate.Action.Approve :
                declined ? RepairReviewGate.Action.Decline : RepairReviewGate.Action.None;
            if (type == EventType.Repaint &&
                repairReview.PaintReview(pending, eligible, Time.frameCount, utc))
                ResearchMode.Record("repair", "review-input", tag: "Painted");

            if (type == EventType.MouseDown)
            {
                var target = approveCaptured ? RepairReviewGate.Action.Approve :
                    declineCaptured ? RepairReviewGate.Action.Decline : RepairReviewGate.Action.None;
                var result = repairReview.PointerDown(pending, target, left, eligible, Time.frameCount, utc);
                RecordRepairPointer("review-pointer-down", localHit, target, armed, result);
            }
            bool invoke;
            if (type == EventType.MouseUp)
            {
                var result = repairReview.PointerUp(pending, action, left, eligible, utc);
                RecordRepairPointer("review-pointer-up", localHit, action, armed, result, releasing: true);
                invoke = result == RepairReviewGate.PointerResult.Matched;
            }
            else
                invoke = nativeInput && repairReview.NativeSubmit(pending, action, nativeKey, freshNativeDown,
                    type == ReviewKeyUp, eligible, utc);
            if (invoke && RepairReviewHasPriority && ReferenceEquals(liveRepairs.Pending, pending))
            {
                ResearchMode.Record("repair", "review-action", tag: action.ToString());
                liveRepairs.Confirm(pending, action == RepairReviewGate.Action.Approve);
            }
        }

        private static string PreviewHudRecipe(LiveRecipe recipe)
        {
            const string example = "45962 kW - 42190 kW = 3772 kW";
            var rendered = recipe.Compile(ReviewUtc)?.Format(example);
            return rendered != null && rendered != example ? "Example display · " + rendered :
                "Display format · " + recipe.output;
        }

        private void RecordRepairPointer(string name, RepairReviewGate.Action localHit, RepairReviewGate.Action button,
            bool armed, RepairReviewGate.PointerResult result, bool releasing = false)
        {
            if (!ResearchMode.Observing || repairPointerSamples >= MaxRepairPointerSamples ||
                (localHit == RepairReviewGate.Action.None && button == RepairReviewGate.Action.None &&
                 !(releasing && result == RepairReviewGate.PointerResult.NoButton)))
                return;
            repairPointerSamples++;
            ResearchMode.Record("repair", name, a: (int)localHit, b: (int)button, c: armed ? 1 : 0, tag: result.ToString());
        }

        private void ShowManualBugReport()
        {
            capturedBugWindow.Close();
            showCapturedBugs = false;
        }

        private void RetryJoin() => sessionNetwork?.RetryJoin(() =>
        {
            Close();
            ModConfMenuCore.Close();
        });

        private void Close()
        {
            SetShown(false);
            ClearRepairReview();
            if (showCapturedBugs) capturedBugWindow.Close();
            if (kind == "assistant") assistantWindow.Close();
            if (!busy && !string.IsNullOrWhiteSpace(summary))
            {
                cancelled++;
                Logger.LogInfo("Unsaved report closed. " + Counts());
            }
            summary = "";
        }

        private void SetShown(bool value)
        {
            shown = value;
            UpdateInputShield();
        }

        private void UpdateInputShield()
        {
            if (shown && ModConfMenuCore.IsOpen)
                inputShield?.Show(Vector2.zero, Vector2.one);
            else
                inputShield?.Hide();
        }

        private void Queue()
        {
            var input = new DraftInput(Paths.BepInExRootPath, kind, summary.Trim(), attachLog);
            busy = true;
            message = null;
            if (attachScreenshot)
            {
                SetShown(false);
                restoreMenu = ModConfMenuCore.IsOpen;
                ModConfMenuCore.Close();
                StartCoroutine(Capture(input));
                return;
            }
            Write(input, null);
        }

        private IEnumerator Capture(DraftInput input)
        {
            yield return new WaitForEndOfFrame();
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                RestoreAfterCaptureFailure(input, "Screenshot readback unavailable on this graphics device.");
                yield break;
            }
            RenderTexture frame = null;
            RenderTexture scaled = null;
            try
            {
                int screenWidth = Mathf.Max(1, Screen.width);
                int screenHeight = Mathf.Max(1, Screen.height);
                float scale = Mathf.Min(1f, MaxCaptureWidth / (float)screenWidth, MaxCaptureHeight / (float)screenHeight);
                int width = Mathf.Max(1, Mathf.FloorToInt(screenWidth * scale));
                int height = Mathf.Max(1, Mathf.FloorToInt(screenHeight * scale));
                frame = RenderTexture.GetTemporary(screenWidth, screenHeight, 0, RenderTextureFormat.ARGB32);
                scaled = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
                ScreenCapture.CaptureScreenshotIntoRenderTexture(frame);
                Graphics.Blit(frame, scaled);
                var readbackTexture = scaled;
                AsyncGPUReadback.Request(readbackTexture, 0, TextureFormat.RGBA32, result =>
                {
                    try
                    {
                        if (result.hasError)
                            RestoreAfterCaptureFailure(input, "Screenshot readback failed.");
                        else
                            Write(input, new Screenshot(result.GetData<byte>().ToArray(), width, height));
                    }
                    catch (Exception error)
                    {
                        RestoreAfterCaptureFailure(input, $"Screenshot capture failed ({error.GetType().Name}).");
                    }
                    finally
                    {
                        RenderTexture.ReleaseTemporary(readbackTexture);
                    }
                });
                scaled = null;
            }
            catch (Exception error)
            {
                RestoreAfterCaptureFailure(input, $"Screenshot capture failed ({error.GetType().Name}).");
            }
            finally
            {
                if (frame)
                    RenderTexture.ReleaseTemporary(frame);
                if (scaled)
                    RenderTexture.ReleaseTemporary(scaled);
            }
        }

        private void RestoreAfterCaptureFailure(DraftInput input, string error)
        {
            if (!this)
                return;
            busy = false;
            if (restoreMenu)
            {
                restoreMenu = false;
                ModConfMenuCore.Open();
            }
            attachScreenshot = false;
            summary = input.Summary;
            ReportFailure(error + " Select a screenshot again to retry or queue without it.");
        }

        private void Write(DraftInput input, Screenshot screenshot)
        {
            save = Task.Run(() => DraftWriter.Save(input, screenshot));
        }

        private void ReportFailure(string error)
        {
            failed++;
            message = error;
            SetShown(true);
            Logger.LogWarning(error + " " + Counts());
        }

        private string Counts() => $"opened={opened} queued={queued} failed={failed} cancelled={cancelled}";

        private void OnDestroy()
        {
            inputShield?.Dispose();
            inputShield = null;
            if (registered)
                ModConfMenuCore.UnregisterActions(Guid);
            if (busy)
                Logger.LogWarning("The game closed while preparing a draft. Check the desktop for the result.");
        }

        private void OnDisable()
        {
            SetShown(false);
            inputShield?.Dispose();
            inputShield = null;
            assistantWindow?.Close();
            steamFriends?.Dispose();
            steamFriends = null;
            steamPlay?.Dispose();
            steamPlay = null;
            steamInvite?.Dispose();
            steamInvite = null;
            sessionNetwork?.Dispose();
            sessionNetwork = null;
            liveRepairs?.Dispose();
            liveRepairs = null;
            repairReview.Reset();
            ClearRepairReview();
            lastRepairNotice = null;
            repairNoticeCaption = null;
            repairNoticeText = null;
            sessionInventory?.Dispose();
            sessionInventory = null;
            sessionWindow = null;
            capturedBugWindow?.StopAfterCurrent();
            droneCargo?.Dispose();
            droneCargo = null;
            errorPrompt?.Dispose();
            errorPrompt = null;
            HudPowerDisplay.StopDisplay(Logger);
            guards?.Dispose();
            guards = null;
            research?.Dispose();
            research = null;
            researchRequested = null;
            runtimeModPublisher?.Dispose();
            runtimeModPublisher = null;
            RuntimeModSampler.Reset();
            profileStatePublisher?.Dispose();
            profileStatePublisher = null;
            bindingPublisher?.Dispose();
            bindingPublisher = null;
            bindingWindow = null;
        }
    }

    // The IMGUI panel has no uGUI raycaster. Sharing the vendor's raycaster
    // gives our owned blocker deterministic depth over its Backdrop while
    // avoiding equal sorting orders across separate canvases.
    internal sealed class ModMenuInputShield : IDisposable
    {
        private const double ProbeInterval = 0.25;
        private const BindingFlags PrivateDeclared = BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;
        private static readonly FieldInfo PanelField =
            typeof(ModConfMenuCore).GetField("_panel", BindingFlags.Static | PrivateDeclared);
        private static readonly FieldInfo RootField = PanelField?.FieldType.GetField("_root",
            BindingFlags.Instance | PrivateDeclared | BindingFlags.Public);
        private static readonly MethodInfo LastSibling =
            typeof(Transform).GetMethod("SetAsLastSibling", PublicInstance, null, Type.EmptyTypes, null);
        private static readonly MethodInfo SiblingIndex =
            typeof(Transform).GetMethod("GetSiblingIndex", PublicInstance, null, Type.EmptyTypes, null);
        private static readonly PropertyInfo Parent = typeof(Transform).GetProperty("parent", PublicInstance);
        private static readonly PropertyInfo ChildCount = typeof(Transform).GetProperty("childCount", PublicInstance);

        private readonly ManualLogSource log;
        private readonly string surface;
        private GameObject root, blocker;
        private RectTransform bounds;
        private Vector2 currentMin, currentMax;
        private bool geometrySet, disposed;
        private double nextProbe;
        private string unavailable;
        private int probes, attached, detached, reordered, omitted;

        internal ModMenuInputShield(ManualLogSource log, string surface)
        {
            this.log = log;
            this.surface = surface;
        }

        internal void Show(Vector2 min, Vector2 max)
        {
            if (disposed) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= nextProbe || (geometrySet && (!root || !blocker || !bounds)))
            {
                nextProbe = now + ProbeInterval;
                Bind();
            }
            if (!blocker || !bounds) return;
            if (!geometrySet || min.x != currentMin.x || min.y != currentMin.y ||
                max.x != currentMax.x || max.y != currentMax.y)
            {
                bounds.anchorMin = currentMin = min;
                bounds.anchorMax = currentMax = max;
                bounds.offsetMin = bounds.offsetMax = Vector2.zero;
                geometrySet = true;
            }
            if (!blocker.activeSelf)
                blocker.SetActive(true);
        }

        private void Bind()
        {
            probes++;
            try
            {
                if (PanelField?.FieldType.FullName != "ModConfMenu.Presentation.Panel" ||
                    PanelField.FieldType.Assembly != typeof(ModConfMenuCore).Assembly ||
                    RootField?.FieldType != typeof(GameObject) ||
                    LastSibling?.ReturnType != typeof(void) || SiblingIndex?.ReturnType != typeof(int) ||
                    Parent?.PropertyType != typeof(Transform) || ChildCount?.PropertyType != typeof(int))
                {
                    Refuse("unsupported-layout");
                    return;
                }
                object panel = PanelField.GetValue(null);
                var candidate = panel == null ? null : RootField.GetValue(panel) as GameObject;
                if (!candidate || !(candidate.transform is RectTransform) ||
                    !candidate.GetComponent<Canvas>() || !candidate.GetComponent<GraphicRaycaster>())
                {
                    Refuse("menu-root-unavailable");
                    return;
                }
                if (!ReferenceEquals(candidate, root) || !blocker || !bounds ||
                    (Transform)Parent.GetValue(bounds) != candidate.transform)
                {
                    Remove();
                    root = candidate;
                    blocker = new GameObject("Player Sync " + surface + " pointer blocker", typeof(RectTransform), typeof(Image));
                    blocker.SetActive(false);
                    bounds = blocker.GetComponent<RectTransform>();
                    bounds.SetParent(root.transform, false);
                    var image = blocker.GetComponent<Image>();
                    image.color = Color.clear;
                    image.canvasRenderer.cullTransparentMesh = false;
                    image.raycastTarget = true;
                    LastSibling.Invoke(bounds, null);
                    attached++;
                    ResearchMode.Record("ui-shield", "attached", a: attached, b: probes, tag: surface);
                    if (attached == 1 || unavailable != null)
                        log.LogInfo($"ModConfMenu input shield attached. surface={surface} attachments={attached}");
                }
                else if ((int)SiblingIndex.Invoke(bounds, null) != (int)ChildCount.GetValue(root.transform) - 1)
                {
                    LastSibling.Invoke(bounds, null);
                    ResearchMode.Record("ui-shield", "reordered", a: ++reordered, b: probes, tag: surface);
                }
                unavailable = null;
            }
            catch (Exception)
            {
                Refuse("root-probe-failed");
            }
        }

        private void Refuse(string reason)
        {
            Remove();
            omitted++;
            if (unavailable == reason) return;
            unavailable = reason;
            ResearchMode.Record("ui-shield", "unavailable", a: omitted, b: probes, tag: surface + "/" + reason);
            log.LogWarning($"ModConfMenu input shield unavailable. surface={surface} reason={reason} attempts={probes}");
        }

        private void Remove()
        {
            if (!ReferenceEquals(blocker, null))
            {
                if (blocker)
                {
                    blocker.SetActive(false);
                    UnityEngine.Object.Destroy(blocker);
                }
                ResearchMode.Record("ui-shield", "detached", a: ++detached, b: probes, tag: surface);
            }
            blocker = root = null;
            bounds = null;
            geometrySet = false;
        }

        internal void Hide()
        {
            Remove();
            nextProbe = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Hide();
            if (probes != 0)
                log.LogInfo($"ModConfMenu input shield stopped. surface={surface} attempts={probes} " +
                    $"attachments={attached} removals={detached} resorted={reordered} omitted={omitted}");
        }
    }
}
