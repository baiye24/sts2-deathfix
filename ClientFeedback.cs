using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;

namespace RitsuDeathCompat;

// Work only on the local UI. The game owns every request, confirmation and cancellation.
internal static class ClientFeedback
{
    internal static void Install(Harmony harmony)
    {
        void Patch(MethodInfo target, string method, bool postfix = false)
        {
            if (Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) == true) return;
            var patch = new HarmonyMethod(typeof(ClientFeedback), method);
            if (postfix) harmony.Patch(target, postfix: patch);
            else harmony.Patch(target, transpiler: patch);
        }

        Patch(AccessTools.DeclaredMethod(typeof(NCardPlay), "Cleanup"), nameof(ShowPending), true);
        Patch(AccessTools.DeclaredMethod(typeof(NPlayerHand), "RefreshLayout"), nameof(ReuseHand));
        Patch(AccessTools.DeclaredMethod(typeof(NCardPlayQueue), "TweenCardToQueuePosition"), nameof(ShortenTween));
        Patch(AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(typeof(NHandCardHolder), "AnimPosition")),
            nameof(QuickerMovement));
    }

    // Cleanup(true) runs after TryManualPlay succeeds. Each submitted card already
    // has a native holder on the hand itself, in drag order. Leave it there so the
    // game can take the card on confirmation or return it to the hand on cancel.
    private static void ShowPending(NCardPlay __instance, bool __0)
    {
        if (!__0 || RunManager.Instance?.NetService?.Type != NetGameType.Client) return;
        try
        {
            var submitted = __instance.Holder;
            var hand = NPlayerHand.Instance;
            if (hand == null || !hand.IsAwaitingPlay(submitted) ||
                !GodotObject.IsInstanceValid(submitted) || !submitted.IsInsideTree() ||
                submitted.GetParent() != hand) return;

            var pending = new List<NHandCardHolder>();
            foreach (var child in hand.GetChildren())
                if (child is NHandCardHolder holder && hand.IsAwaitingPlay(holder))
                    pending.Add(holder);

            var size = hand.GetViewport().GetVisibleRect().Size;
            float spacing = Math.Min(110f, 0.38f * size.X / Math.Max(1, pending.Count - 1));
            submitted.SetScaleInstantly(Vector2.One * 0.34f);
            for (int i = 0; i < pending.Count; i++)
            {
                float offset = (i - (pending.Count - 1) * 0.5f) * spacing;
                var target = new Vector2(size.X * 0.5f + offset, size.Y * 0.58f);
                if (pending[i].TargetPosition != target) pending[i].SetTargetPosition(target);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[RitsuDeathCompat] Pending card display skipped. " + ex.Message);
        }
    }

    // ActiveHolders traverses the scene tree and allocates a new list on every
    // read. Share one snapshot within this synchronous layout call only.
    private static IEnumerable<CodeInstruction> ReuseHand(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator)
    {
        var getter = AccessTools.PropertyGetter(typeof(NPlayerHand), nameof(NPlayerHand.ActiveHolders));
        var read = AccessTools.DeclaredMethod(typeof(ClientFeedback), nameof(LayoutCards));
        var snapshot = generator.DeclareLocal(getter.ReturnType);
        foreach (var op in instructions)
        {
            if (op.Calls(getter))
            {
                op.opcode = OpCodes.Ldloca;
                op.operand = snapshot;
                yield return op;
                yield return new CodeInstruction(OpCodes.Call, read);
            }
            else yield return op;
        }
    }

    private static IReadOnlyList<NHandCardHolder> LayoutCards(NPlayerHand hand,
        ref IReadOnlyList<NHandCardHolder>? snapshot)
    {
        if (snapshot != null) return snapshot;
        var cards = hand.ActiveHolders;
        if (Entry.Multiplayer) snapshot = cards;
        return cards;
    }

    // The queue's position, scale and opacity tweens run in parallel. They
    // don't drive game actions. Leave all other animations and timers alone.
    private static IEnumerable<CodeInstruction> ShortenTween(IEnumerable<CodeInstruction> instructions)
    {
        var duration = AccessTools.DeclaredMethod(typeof(ClientFeedback), nameof(QueueSeconds));
        foreach (var op in instructions)
        {
            yield return op;
            if (op.opcode == OpCodes.Ldc_R8 && op.operand is double seconds && (float)seconds == 0.35f)
                yield return new CodeInstruction(OpCodes.Call, duration);
        }
    }

    private static double QueueSeconds(double original) => RunManager.Instance?.NetService?.Type switch
    {
        NetGameType.Client => 0.08,
        NetGameType.Host => 0.12,
        _ => original
    };

    // Change just the position interpolation rate. The original frame clamp,
    // hitbox checks, drag targets and animation cancellation still apply.
    private static IEnumerable<CodeInstruction> QuickerMovement(IEnumerable<CodeInstruction> instructions)
    {
        var rate = AccessTools.DeclaredMethod(typeof(ClientFeedback), nameof(MovementRate));
        foreach (var op in instructions)
        {
            yield return op;
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 7f)
                yield return new CodeInstruction(OpCodes.Call, rate);
        }
    }

    private static float MovementRate(float original) => Entry.Multiplayer ? 14f : original;
}
