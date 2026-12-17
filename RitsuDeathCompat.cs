using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

[assembly: AssemblyVersion("1.6.0.0")]

namespace RitsuDeathCompat;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private const string Id = "local.sts2.ritsudeathcompat";
    private const string Core = "com.ritsukage.sts2-RitsuLib.framework-core";
    private const string Dispatcher = "STS2RitsuLib.Lifecycle.Patches.EmptyModelHookDispatchPatch";
    private const string Index = "STS2RitsuLib.Performance.ModelHookIndex";
    private const string IndexPatch =
        "STS2RitsuLib.Performance.Patches.HookListenerIndexPatches+HookMethodQueryScopePatch";

    // The native death path drains the player's piles before end-of-turn cleanup.
    // These are Hook dispatchers, not the model methods implementing mod effects.
    private static readonly HashSet<string> Dispatchers = new(StringComparer.Ordinal)
    {
        nameof(Hook.BeforeDeath), nameof(Hook.AfterDeath), nameof(Hook.AfterDiedToDoom),
        nameof(Hook.ShouldDie), nameof(Hook.ShouldCreatureBeRemovedFromCombatAfterDeath),
        nameof(Hook.ShouldPowerBeRemovedOnDeath), nameof(Hook.AfterCardChangedPiles),
        nameof(Hook.BeforeSideTurnEnd), nameof(Hook.AfterSideTurnEnd),
        nameof(Hook.BeforeFlush), nameof(Hook.AfterFlush)
    };

    private static Func<AbstractModel, int, bool>? originalSkip;
    private static Func<IEnumerable<AbstractModel>, int, IEnumerable<AbstractModel>>? originalScope;
    private static readonly Dictionary<MethodBase, int> Sites = new();
    private static readonly AsyncLocal<bool> InDeathCleanup = new();
    private static readonly MethodInfo PileBody =
        AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(typeof(Hook), nameof(Hook.AfterCardChangedPiles)));

    public static void Initialize()
    {
        // A local mod can load before Workshop items. Don't require RitsuLib in profiles
        // where the user has turned it off, and never turn it on behind their back.
        if (ModManager.GetLoadedMods().Any(m => m.manifest?.id == "STS2-RitsuLib"))
            Apply();
        else
            ModManager.OnModDetected += AfterMod;
    }

    private static void AfterMod(Mod mod)
    {
        if (mod.manifest?.id != "STS2-RitsuLib" || mod.state != ModLoadState.Loaded) return;
        ModManager.OnModDetected -= AfterMod;
        Apply();
    }

    private static void Apply()
    {
        var result = Install();
        if (result.Count == 0)
            Log.Warn("[RitsuDeathCompat] No matching RitsuLib dispatch optimizations found for death cleanup.");
        else
            Log.Info("[RitsuDeathCompat] 1.6.0 installed for Host/Client. Pile fallback: death cleanup only. " +
                     string.Join(", ", result.Select(x => x.Key + "=" + x.Value)));

        try
        {
            ClientFeedback.Install(new Harmony(Id));
            Log.Info("[RitsuDeathCompat] 1.6.0 local card feedback installed.");
        }
        catch (Exception ex)
        {
            Log.Warn("[RitsuDeathCompat] Card UI patch incomplete. " + ex.Message);
        }

        try
        {
            HostRelay.Install(new Harmony(Id));
            Log.Info("[RitsuDeathCompat] 1.6.0 host card relay installed (Steam ReliableNoNagle).");
        }
        catch (Exception ex)
        {
            Log.Warn("[RitsuDeathCompat] Host card relay patch incomplete. " + ex.Message);
        }

        try
        {
            ReceivePath.Install(new Harmony(Id));
            Log.Info("[RitsuDeathCompat] 1.6.0 Steam receive timing installed. Hold F8 during a multiplayer run for link status.");
        }
        catch (Exception ex)
        {
            Log.Warn("[RitsuDeathCompat] Receive patch incomplete. " + ex.Message);
        }

        try
        {
            ClientRelay.Install(new Harmony(Id));
            Log.Info("[RitsuDeathCompat] 1.6.0 client card requests installed (Steam ReliableNoNagle).");
        }
        catch (Exception ex)
        {
            Log.Warn("[RitsuDeathCompat] Client card patch incomplete. " + ex.Message);
        }
    }

    internal static Dictionary<string, int> Install()
    {
        var harmony = new Harmony(Id);
        var patch = new HarmonyMethod(typeof(Entry), nameof(RestoreDispatch))
        {
            after = new[] { Core }, priority = Priority.Last
        };
        var counts = new Dictionary<string, int>();
        foreach (var method in typeof(Hook).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (!Dispatchers.Contains(method.Name)) continue;
            // Async hooks actually iterate the listener list in the compiler-generated MoveNext.
            var body = method.IsDefined(typeof(AsyncStateMachineAttribute), false)
                ? AccessTools.AsyncMoveNext(method) : method;
            if (body == null) continue;
            var info = Harmony.GetPatchInfo(body);
            if (info == null || !info.Transpilers.Any(p => p.owner == Core &&
                    p.PatchMethod.DeclaringType?.FullName is Dispatcher or IndexPatch)) continue;
            if (body == PileBody)
            {
                var cleanup = AccessTools.DeclaredMethod(typeof(CombatManager),
                    nameof(CombatManager.RemoveDeadPlayerCardsFromCombat));
                if (Harmony.GetPatchInfo(cleanup)?.Owners.Contains(Id) != true)
                    harmony.Patch(cleanup,
                        prefix: new HarmonyMethod(typeof(Entry), nameof(EnterCleanup)),
                        finalizer: new HarmonyMethod(typeof(Entry), nameof(LeaveCleanup)));
            }
            if (!info.Owners.Contains(Id)) harmony.Patch(body, transpiler: patch);
            if (Sites.TryGetValue(body, out var n) && n > 0) counts[method.Name] = n;
        }
        return counts;
    }

    // Both immediate and deferred player deaths use this async method. Its continuations
    // capture the execution context. Restore the caller's previous value as soon as it
    // gets the Task, so concurrent draws, discards and plays keep the original fast path.
    private static void EnterCleanup(out bool __state)
    {
        __state = InDeathCleanup.Value;
        if (!__state && Multiplayer) InDeathCleanup.Value = true;
    }

    private static void LeaveCleanup(bool __state)
    {
        if (InDeathCleanup.Value != __state) InDeathCleanup.Value = __state;
    }

    // Change only the two optimization calls inserted by RitsuLib. Keep labels, exception
    // regions, all original awaits, other mods' patches and RitsuLib event publication intact.
    private static IEnumerable<CodeInstruction> RestoreDispatch(
        IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        bool pile = original == PileBody;
        int n = 0;
        foreach (var op in code)
        {
            if (op.opcode != OpCodes.Call || op.operand is not MethodInfo callee ||
                callee.DeclaringType?.Assembly.GetName().Name != "STS2-RitsuLib.Runtime") continue;
            switch (callee.DeclaringType.FullName, callee.Name)
            {
                case (Dispatcher, "ShouldSkip"):
                    originalSkip ??= callee.CreateDelegate<Func<AbstractModel, int, bool>>();
                    op.operand = AccessTools.DeclaredMethod(typeof(Entry),
                        pile ? nameof(ShouldSkipPile) : nameof(ShouldSkip));
                    n++;
                    break;
                case (Index, "ScopeByQueryId"):
                    originalScope ??= callee.CreateDelegate<Func<IEnumerable<AbstractModel>, int, IEnumerable<AbstractModel>>>();
                    op.operand = AccessTools.DeclaredMethod(typeof(Entry),
                        pile ? nameof(ScopePile) : nameof(Scope));
                    n++;
                    break;
            }
        }
        Sites[original] = n;
        return code;
    }

    internal static bool Multiplayer =>
        RunManager.Instance?.NetService?.Type is NetGameType.Host or NetGameType.Client;

    private static bool ShouldSkip(AbstractModel model, int slot) =>
        !Multiplayer && originalSkip!(model, slot);

    private static IEnumerable<AbstractModel> Scope(IEnumerable<AbstractModel> listeners, int query) =>
        Multiplayer ? listeners : originalScope!(listeners, query);

    private static bool ShouldSkipPile(AbstractModel model, int slot) =>
        !InDeathCleanup.Value && originalSkip!(model, slot);

    private static IEnumerable<AbstractModel> ScopePile(IEnumerable<AbstractModel> listeners, int query) =>
        InDeathCleanup.Value ? listeners : originalScope!(listeners, query);
}
