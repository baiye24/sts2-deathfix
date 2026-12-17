using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using Constants = Steamworks.Constants;

namespace RitsuDeathCompat;

internal static class ClientRelay
{
    [ThreadStatic] private static bool sendingPlay;

    internal static void Install(Harmony harmony)
    {
        void Patch(Type type, string name, string patch, bool prefix = false)
        {
            var target = AccessTools.DeclaredMethod(type, name);
            if (Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) == true) return;
            var hook = new HarmonyMethod(typeof(ClientRelay), patch);
            if (prefix) harmony.Patch(target, prefix: hook);
            else harmony.Patch(target, transpiler: hook);
        }
        Patch(typeof(SteamClient), nameof(SteamClient.SendMessageToHost), nameof(SteamSend));
        Patch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue), nameof(Request));
        Patch(typeof(ActionQueueSynchronizer), "HandleActionEnqueuedMessage", nameof(Confirmed), true);
        if (!Environment.GetCommandLineArgs().Any(a => a is "-log" or "--verbose"))
            Patch(typeof(ActionQueueSet), nameof(ActionQueueSet.GetReadyAction), nameof(QuietPolls));
    }

    // Modify only the client request call after the game has dealt with turn
    // deferral. The original service still owns serialization and delivery.
    private static IEnumerable<CodeInstruction> Request(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var send = code.Single(op => op.opcode == OpCodes.Callvirt && op.operand is MethodInfo m &&
            m.DeclaringType == typeof(INetGameService) && m.Name == nameof(INetGameService.SendMessage) &&
            m.GetParameters().Length == 1 && m.IsGenericMethod &&
            m.GetGenericArguments()[0] == typeof(RequestEnqueueActionMessage));
        send.opcode = OpCodes.Call;
        send.operand = AccessTools.DeclaredMethod(typeof(ClientRelay), nameof(Send));
        return code;
    }

    private static void Send(INetGameService service, RequestEnqueueActionMessage message)
    {
        bool previous = sendingPlay;
        sendingPlay = service.Type == NetGameType.Client && message.action is NetPlayCardAction;
        try
        {
            long start = sendingPlay ? Stopwatch.GetTimestamp() : 0;
            service.SendMessage(message);
            if (sendingPlay && message.action is NetPlayCardAction play)
                NetworkTiming.Requested(service, play, start);
        }
        finally
        {
            sendingPlay = previous;
        }
    }

    private static IEnumerable<CodeInstruction> SteamSend(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var flags = AccessTools.DeclaredMethod(typeof(SteamUtil), nameof(SteamUtil.FlagsFromMode));
        int index = code.FindIndex(op => op.Calls(flags));
        if (index < 0) throw new MissingMethodException("Steam client send flags");
        code.Insert(index + 1, CodeInstruction.Call(typeof(ClientRelay), nameof(PlayFlags)));
        return code;
    }

    private static int PlayFlags(int original) =>
        sendingPlay && original == Constants.k_nSteamNetworkingSend_Reliable
            ? Constants.k_nSteamNetworkingSend_ReliableNoNagle : original;

    private static void Confirmed(ActionEnqueuedMessage __0)
    {
        if (__0.action is NetPlayCardAction play && LocalContext.NetId == __0.playerId)
            NetworkTiming.Confirmed(play);
    }

    // Only skip the three repetitive scan/empty messages. Keep all queue
    // decisions, cancellation, player choice and warning paths intact.
    private static IEnumerable<CodeInstruction> QuietPolls(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator)
    {
        var code = instructions.ToList();
        var verbose = AccessTools.DeclaredMethod(typeof(Logger), nameof(Logger.VeryDebug));
        var multiplayer = AccessTools.PropertyGetter(typeof(Entry), nameof(Entry.Multiplayer));
        for (int end = code.Count - 2; end > 0; end--)
        {
            if (!code[end].Calls(verbose)) continue;
            int field = code.FindLastIndex(end, op => op.opcode == OpCodes.Ldfld &&
                op.operand is FieldInfo { Name: "_logger" } f && f.FieldType == typeof(Logger));
            if (field < 1 || code[field - 1].opcode != OpCodes.Ldarg_0) continue;
            var body = code.GetRange(field + 1, end - field - 1);
            if (!body.Any(op => op.opcode == OpCodes.Ldstr && op.operand is
                "Attempting to find ready action" or " is empty" or "No action is ready")) continue;
            if (body.Any(op => op.labels.Count > 0 || op.blocks.Count > 0 ||
                (op.opcode.FlowControl != FlowControl.Next &&
                !(op.operand is MethodBase m && m.DeclaringType == typeof(DefaultInterpolatedStringHandler)))))
                continue;
            var done = generator.DefineLabel();
            code[end + 1].labels.Add(done);
            var check = new CodeInstruction(OpCodes.Call, multiplayer).MoveLabelsFrom(code[field - 1]);
            code.InsertRange(field - 1, new[] { check, new CodeInstruction(OpCodes.Brtrue, done) });
            end = field - 1;
        }
        return code;
    }
}
