using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using Steamworks;

namespace RitsuDeathCompat;

internal static class ReceivePath
{
    internal static void Install(Harmony harmony)
    {
        void Patch(Type type, string name, string patch)
        {
            var target = AccessTools.DeclaredMethod(type, name);
            if (Harmony.GetPatchInfo(target)?.Owners.Contains(harmony.Id) != true)
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ReceivePath), patch));
        }
        Patch(typeof(SteamUtil), nameof(SteamUtil.ProcessMessages), nameof(Receive));
        Patch(typeof(NetMessageBus), nameof(NetMessageBus.SendMessageToAllHandlers), nameof(DispatchLog));
    }

    private static IEnumerable<CodeInstruction> Receive(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        // Use the message the game already marshalled. Do not poll, copy, retain
        // or free any packet here. The original try/finally still owns it.
        var packet = original.GetMethodBody()!.LocalVariables
            .Single(v => v.LocalType == typeof(SteamNetworkingMessage_t));
        var receive = AccessTools.DeclaredMethod(typeof(INetHandler), nameof(INetHandler.OnPacketReceived));
        int call = code.FindIndex(op => op.Calls(receive));
        if (call < 0) throw new MissingMethodException(nameof(INetHandler.OnPacketReceived));
        code[call].opcode = OpCodes.Call;
        code[call].operand = AccessTools.DeclaredMethod(typeof(NetworkTiming), nameof(NetworkTiming.Dispatch));
        code.Insert(call, CodeInstruction.LoadLocal(packet.LocalIndex, useAddress: true));

        // Both the batch and packet logs use the logger passed as argument 2.
        var verbose = AccessTools.DeclaredMethod(typeof(Logger), nameof(Logger.VeryDebug));
        for (int end = call - 1; end > 0; end--)
        {
            if (!code[end].Calls(verbose)) continue;
            int logger = code.FindLastIndex(end, op => op.opcode == OpCodes.Ldarg_2);
            if (logger >= 0) GuardFormat(code, generator, logger + 1, end, false);
        }
        return code;
    }

    private static IEnumerable<CodeInstruction> DispatchLog(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator)
    {
        var code = instructions.ToList();
        var level = AccessTools.PropertyGetter(typeof(INetMessage), nameof(INetMessage.LogLevel));
        var print = AccessTools.DeclaredMethod(typeof(Logger), nameof(Logger.LogMessage),
            new[] { typeof(LogLevel), typeof(string), typeof(int) });
        int read = code.FindIndex(op => op.Calls(level));
        int end = code.FindIndex(op => op.Calls(print));
        if (read >= 0 && end > read) GuardFormat(code, generator, read + 1, end, true);
        return code;
    }

    // At start the stack contains a logger and, on the bus, the message's log
    // level. Read that property only once. Never jump around handler calls.
    private static void GuardFormat(List<CodeInstruction> code, ILGenerator generator,
        int start, int end, bool dynamicLevel)
    {
        if (end + 1 >= code.Count || start >= end) return;
        for (int i = start; i <= end; i++)
        {
            var op = code[i];
            if (op.labels.Count != 0 || op.blocks.Count != 0) return;
            if (i == end) break;
            if (op.operand is MethodBase m && (m.DeclaringType == typeof(DefaultInterpolatedStringHandler)
                || (m.DeclaringType == typeof(SteamNetworkingIdentity) && m.Name == "GetSteamID64")
                || (m.DeclaringType?.IsGenericType == true &&
                    m.DeclaringType.GetGenericTypeDefinition() == typeof(List<>) && m.Name == "get_Count"))) continue;
            if (op.opcode.FlowControl != FlowControl.Next) return;
        }
        var enabled = generator.DefineLabel();
        var done = generator.DefineLabel();
        var level = dynamicLevel ? generator.DeclareLocal(typeof(LogLevel)) : null;
        var checks = new List<CodeInstruction>();
        if (level != null) checks.Add(new CodeInstruction(OpCodes.Stloc, level));
        checks.Add(new CodeInstruction(OpCodes.Dup));
        checks.Add(level != null ? new CodeInstruction(OpCodes.Ldloc, level)
            : new CodeInstruction(OpCodes.Ldc_I4, (int)LogLevel.VeryDebug));
        checks.Add(new CodeInstruction(OpCodes.Callvirt, AccessTools.DeclaredMethod(typeof(Logger), nameof(Logger.WillLog))));
        checks.Add(new CodeInstruction(OpCodes.Brtrue, enabled));
        checks.Add(new CodeInstruction(OpCodes.Pop));
        checks.Add(new CodeInstruction(OpCodes.Br, done));
        if (level != null) checks.Add(new CodeInstruction(OpCodes.Ldloc, level).WithLabels(enabled));
        else code[start].labels.Add(enabled);
        code[end + 1].labels.Add(done);
        code.InsertRange(start, checks);
    }
}
