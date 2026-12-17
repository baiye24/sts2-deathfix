using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using Steamworks;

namespace RitsuDeathCompat;

internal static class HostRelay
{
    // SendMessage serializes once and sends synchronously to each ready peer.
    // Scope the flag to that call only, never to the whole turn or connection.
    [ThreadStatic] private static bool sendingCard;

    internal static void Install(Harmony harmony)
    {
        void Patch(Type type, string name)
        {
            var target = AccessTools.DeclaredMethod(type, name);
            if (Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) != true)
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(HostRelay), nameof(Optimize)));
        }

        Patch(typeof(ActionQueueSynchronizer), "HandleRequestEnqueueActionMessage");
        Patch(typeof(SteamHost), nameof(SteamHost.SendMessageToClient));
        Patch(typeof(ActionQueueSynchronizer), "EnqueueAction");
    }

    private static IEnumerable<CodeInstruction> Optimize(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        bool steam = original.DeclaringType == typeof(SteamHost);
        if (steam)
        {
            var flags = AccessTools.DeclaredMethod(typeof(SteamUtil), nameof(SteamUtil.FlagsFromMode));
            int index = code.FindIndex(op => op.Calls(flags));
            if (index < 0) throw new MissingMethodException("Steam send flags");
            code.Insert(index + 1, CodeInstruction.Call(typeof(HostRelay), nameof(CardFlags)));
        }
        else if (original.Name == "EnqueueAction")
        {
            // Match the typed broadcast only. Leave message creation and the
            // subsequent EnqueueOrHoldUntilCombatEnd call exactly where they are.
            var send = code.Single(op => op.opcode == OpCodes.Callvirt &&
                op.operand is MethodInfo m && m.DeclaringType == typeof(INetGameService) &&
                m.Name == nameof(INetGameService.SendMessage) && m.GetParameters().Length == 1 &&
                m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(ActionEnqueuedMessage));
            send.opcode = OpCodes.Call;
            send.operand = AccessTools.DeclaredMethod(typeof(HostRelay), nameof(Broadcast));
        }

        GuardHostLog(code, generator, steam);
        return code;
    }

    private static void Broadcast(INetGameService service, ActionEnqueuedMessage message)
    {
        bool previous = sendingCard;
        sendingCard = message.action is NetPlayCardAction && service.Type == NetGameType.Host;
        try
        {
            service.SendMessage(message);
            if (sendingCard) NetworkTiming.CardSent(service, message.playerId);
        }
        finally
        {
            sendingCard = previous;
        }
    }

    private static int CardFlags(int original) =>
        sendingCard && original == Constants.k_nSteamNetworkingSend_Reliable
            ? Constants.k_nSteamNetworkingSend_ReliableNoNagle
            : original;

    // The first debug statement on each of these paths is host-only. Avoid
    // resolving card models and building timestamped text the logger would drop.
    // Leave the shared local enqueue log, warnings and errors untouched.
    private static void GuardHostLog(List<CodeInstruction> code, ILGenerator generator, bool steam)
    {
        var log = AccessTools.DeclaredMethod(typeof(Logger), steam ? nameof(Logger.VeryDebug) : nameof(Logger.Debug));
        int end = code.FindIndex(op => op.Calls(log));
        if (end < 2 || end + 1 == code.Count) return;
        int field = code.FindLastIndex(end, op => op.opcode == OpCodes.Ldfld &&
            op.operand is FieldInfo { Name: "_logger" } f && f.FieldType == typeof(Logger));
        if (field < 0) return;

        // Only branch around the original straight-line string interpolation.
        for (int i = field + 1; i < end; i++)
        {
            var op = code[i];
            if (op.labels.Count != 0 || op.blocks.Count != 0) return;
            if (op.operand is MethodBase m && (m.DeclaringType == typeof(DefaultInterpolatedStringHandler)
                || (m.DeclaringType == typeof(Log) && m.Name == "get_Timestamp"))) continue;
            if (op.opcode.FlowControl != FlowControl.Next) return;
        }
        var format = generator.DefineLabel();
        var done = generator.DefineLabel();
        code[field + 1].labels.Add(format);
        code[end + 1].labels.Add(done);
        code.InsertRange(field + 1, new[]
        {
            new CodeInstruction(OpCodes.Dup),
            new CodeInstruction(OpCodes.Ldc_I4, (int)(steam ? LogLevel.VeryDebug : LogLevel.Debug)),
            new CodeInstruction(OpCodes.Callvirt, AccessTools.DeclaredMethod(typeof(Logger), nameof(Logger.WillLog))),
            new CodeInstruction(OpCodes.Brtrue, format),
            new CodeInstruction(OpCodes.Pop),
            new CodeInstruction(OpCodes.Br, done)
        });
    }
}
