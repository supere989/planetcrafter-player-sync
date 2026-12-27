using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

[BepInPlugin(Id, "Architect Preview Guard", "1.0.2")]
[BepInDependency("local.planetcrafter.playersync", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(Architect, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class ArchitectPreviewGuard : BaseUnityPlugin
{
    const string Id = "local.planetcrafter.architectpreviewguard";
    const string Architect = "davemuziek.planetcrafter.architect";
    const string Helper = "ARCHITECT.StructuredDeployment.ReflectionHelper";
    static ManualLogSource log;
    static long checkedCount, expired;
    static bool matched;
    Harmony harmony;

    void Awake()
    {
        log = Logger;
        if (Chainloader.PluginInfos.TryGetValue("local.planetcrafter.playersync", out var bridge) &&
            bridge.Instance != null && bridge.Metadata.Version >= new Version(1, 2, 1))
        {
            log.LogInfo("Deferring preview protection to PlayerSync.");
            return;
        }
        if (!Chainloader.PluginInfos.TryGetValue(Architect, out var mod) ||
            mod.Instance == null || mod.Metadata.Version.ToString() != "1.6.2")
        {
            log.LogInfo("Inactive. Only ARCHITECT 1.6.2 needs this build of the guard.");
            return;
        }
        try
        {
            var helper = mod.Instance.GetType().Assembly.GetType(Helper, true);
            var target = helper.GetMethod("GetGhostGameObject", BindingFlags.Public | BindingFlags.Static);
            if (target == null || target.ReturnType != typeof(GameObject) ||
                target.GetParameters().Length != 1 ||
                target.GetParameters()[0].ParameterType.FullName != "SpaceCraft.PlayerBuilder")
                throw new MissingMethodException("Unexpected placement helper signature.");
            harmony = new Harmony(Id);
            matched = false;
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ArchitectPreviewGuard), nameof(Rewrite)));
            if (!matched) throw new InvalidOperationException("Expected one preview getter.");
            log.LogInfo("Active for ARCHITECT 1.6.2. GetGhostGameObject checks Unity object lifetime.");
        }
        catch (Exception e)
        {
            Detach();
            log.LogWarning("Preview guard inactive. " + e.GetType().Name + " " + e.Message);
        }
    }

    // Change only the getter in the private patch copy. Retain all branch labels,
    // exception markers, the original reflection lookup and its existing null path.
    public static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        var getter = typeof(Component).GetProperty("gameObject").GetGetMethod();
        var hits = code.FindAll(i => (i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt)
            && getter.Equals(i.operand));
        matched = hits.Count == 1;
        if (matched)
        {
            hits[0].opcode = OpCodes.Call;
            hits[0].operand = typeof(ArchitectPreviewGuard).GetMethod(nameof(LivePreview));
        }
        else log?.LogWarning("Skipped unfamiliar preview helper. Getter count=" + hits.Count);
        return code;
    }

    public static GameObject LivePreview(Component preview)
    {
        checkedCount++;
        if (preview != null) return preview.gameObject;
        expired++;
        if (expired == 1 || expired % 500 == 0) Stats();
        return null;
    }

    static void Stats() => log?.LogInfo($"previewChecks={checkedCount} expiredPreviewsSkipped={expired}");

    void Detach()
    {
        harmony?.UnpatchSelf();
        harmony = null;
    }

    void OnDestroy()
    {
        if (harmony == null) return;
        Detach();
        Stats();
    }
}
