using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

// Test doubles model Unity's destroyed reference and the shape of the Harmony patch.
namespace UnityEngine {
    public class GameObject {}
    public class Component {
        public bool destroyed;
        public GameObject live = new GameObject();
        public GameObject gameObject => destroyed ? throw new NullReferenceException() : live;
        public static bool operator ==(Component a, Component b) =>
            (a is null || a.destroyed) == (b is null || b.destroyed);
        public static bool operator !=(Component a, Component b) => !(a == b);
        public override int GetHashCode() => base.GetHashCode();
        public override bool Equals(object o) => ReferenceEquals(this, o);
    }
}
namespace BepInEx.Logging {
    public class ManualLogSource {
        public string Last = "";
        public void LogInfo(string s) => Last = s;
        public void LogWarning(string s) {}
    }
}
namespace BepInEx {
    public class BaseUnityPlugin { public Logging.ManualLogSource Logger = new(); }
    public class BepInPlugin : Attribute { public BepInPlugin(string a,string b,string c) {} }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple=true)]
    public class BepInDependency : Attribute {
        public enum DependencyFlags { SoftDependency }
        public BepInDependency(string a,DependencyFlags f) {}
    }
}
namespace BepInEx.Bootstrap {
    public class Mod {
        public object Instance = new();
        public Mod Metadata => this;
        public Version Version = new("1.6.2");
    }
    public class Chainloader {
        public static System.Collections.Generic.Dictionary<string,Mod> PluginInfos = new();
    }
}
namespace HarmonyLib {
    public class CodeInstruction {
        public OpCode opcode;
        public object operand;
        public object label = new();
        public CodeInstruction(OpCode op, object arg) {opcode = op; operand = arg;}
    }
    public class HarmonyMethod { public HarmonyMethod(Type type, string name) {} }
    public class Harmony {
        public Harmony(string id) {}
        public void Patch(MethodInfo m, HarmonyMethod transpiler) {}
        public void UnpatchSelf() {}
    }
}
class Program {
    static int tests;
    static void Check(bool ok) {
        if (!ok) throw new Exception("check failed " + (tests+1));
        tests++;
    }
    static void Main() {
        var plugins = BepInEx.Bootstrap.Chainloader.PluginInfos;
        var guard = new ArchitectPreviewGuard();
        var awake = typeof(ArchitectPreviewGuard).GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance);
        plugins["local.planetcrafter.playersync"] = new() { Version = new Version("1.2.1") };
        awake.Invoke(guard, null);
        Check(guard.Logger.Last.StartsWith("Deferring"));
        plugins["local.planetcrafter.playersync"].Version = new Version("1.2.2");
        guard.Logger.Last = "";
        awake.Invoke(guard, null);
        Check(guard.Logger.Last.StartsWith("Deferring"));
        plugins.Clear();
        awake.Invoke(guard, null);
        Check(guard.Logger.Last.StartsWith("Inactive"));
        plugins["davemuziek.planetcrafter.architect"] = new() { Version = new Version("1.6.3") };
        guard.Logger.Last = "";
        awake.Invoke(guard, null);
        Check(guard.Logger.Last.StartsWith("Inactive"));
        plugins.Clear();
        var getter = typeof(Component).GetProperty("gameObject").GetMethod;
        foreach (var opcode in new[]{OpCodes.Call, OpCodes.Callvirt}) {
            var call = new CodeInstruction(opcode, getter);
            var label = call.label;
            var code = ArchitectPreviewGuard.Rewrite(new[]{call}).Single();
            Check(code.label == label && code.opcode == OpCodes.Call);
            var dm = new DynamicMethod("preview", typeof(GameObject), new[]{typeof(Component)});
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(code.opcode, (MethodInfo)code.operand);
            il.Emit(OpCodes.Ret);
            var run = dm.CreateDelegate<Func<Component, GameObject>>();
            var preview = new Component();
            Check(run(preview) == preview.live);
            Check(run(null) == null);
            preview.destroyed = true;
            Check(run(preview) == null);
            for (int n=0; n<116; ++n) Check(run(preview) == null);
        }
        var other = new CodeInstruction(OpCodes.Call, typeof(object).GetMethod("GetHashCode"));
        Check(ArchitectPreviewGuard.Rewrite(new[]{other}).Single() == other);
        var duplicate = new CodeInstruction(OpCodes.Callvirt, getter);
        Check(ArchitectPreviewGuard.Rewrite(new[]{duplicate,duplicate}).All(x => x.operand == (object)getter));
        Console.WriteLine(tests + " guard checks passed");
    }
}
