using System;
using System.Diagnostics;
using System.Globalization;
using Steamworks;
using Metric = RitsuDeathCompat.NetworkTiming.Metric;

namespace RitsuDeathCompat;

// One instance per live Steam connection. Only the existing receive path calls
// Update. No independent timer, polling thread or changes to the connection.
internal sealed class SteamLink
{
    private const long SecondGap = 3;
    private static long nextRefresh;
    private long nextRoute, lastSample, slowSince;
    private int ping = -1;
    private uint pop;
    private string route = "unknown", relay = "n/a", refresh = "none";
    private Metric jitter, queue;
    private int pendingPeak = -1, unackedPeak = -1;
    private string cause = "采样中";
    private readonly LinkDisplay display = new();

    internal string Rtt => ping >= 0 ? ping.ToString(CultureInfo.InvariantCulture) : "n/a";

    internal void Update(HSteamNetConnection connection, long now, bool valid,
        in SteamNetConnectionRealTimeStatus_t status, in Metric inbox, in Metric dispatch,
        in Metric reply, in Metric ack)
    {
        if (lastSample != 0 && now - lastSample > SecondGap * Stopwatch.Frequency)
            ResetWindow(paused: true);
        lastSample = now;
        if (now >= nextRoute)
        {
            nextRoute = now + 10 * Stopwatch.Frequency;
            ReadRoute(connection);
        }

        int previous = ping;
        ping = valid ? status.m_nPing : -1;
        if (ping >= 0 && previous >= 0) jitter.Add(Math.Abs(ping - previous));
        if (valid)
        {
            long us = status.m_usecQueueTime.m_SteamNetworkingMicroseconds;
            if (us >= 0) queue.Add(us / 1000d);
            pendingPeak = Math.Max(pendingPeak, status.m_cbPendingReliable + status.m_cbPendingUnreliable);
            unackedPeak = Math.Max(unackedPeak, status.m_cbSentUnackedReliable);
        }

        // Timing intervals overlap. Do not subtract the two differently
        // smoothed RTTs, or treat client wait time as proof of a slow host.
        bool local = inbox.Peak >= 80 || dispatch.Peak >= 50 || reply.Peak >= 40;
        bool backlog = queue.Peak >= 25;
        bool unstable = jitter.Count >= 3 && jitter.Average >= 30;
        bool high = ping >= 180;
        cause = (local || backlog) && (high || unstable) ? "多项偏高" :
            backlog ? "发送排队" : reply.Peak >= 40 ? "房主回包慢" :
            dispatch.Peak >= 50 ? "本机处理慢" : local ? "本机收包滞后" :
            ping < 0 ? "链路数据不足" : unstable ? "网络波动" : high ? "链路延迟高" :
            ack.Count > 0 && ack.Average > Math.Max(150, ping + 80) ? "确认慢，原因待定" :
            jitter.Count < 2 ? "采样中" : "未见明显异常";

        if (!high || local || backlog || route != "SDR")
            slowSince = 0;
        else if (slowSince == 0)
            slowSince = now;
        else if (now - slowSince >= 30 * Stopwatch.Frequency && now >= nextRefresh)
            MaybeRefresh(now);
    }

    private void ReadRoute(HSteamNetConnection connection)
    {
        string kind = "unknown";
        uint id = 0;
        try
        {
            if (SteamNetworkingSockets.GetConnectionInfo(connection, out var info) &&
                info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected)
            {
                id = info.m_idPOPRelay.m_SteamNetworkingPOPID;
                kind = id != 0 ? "SDR" :
                    (info.m_nFlags & Constants.k_nSteamNetworkConnectionInfoFlags_Relayed) != 0 ? "relayed" :
                    (info.m_nFlags & Constants.k_nSteamNetworkConnectionInfoFlags_LoopbackBuffers) != 0 ?
                        "loopback" : "non-relayed";
            }
        }
        catch (Exception) { kind = "unknown"; }
        if (id == pop && kind == route) return;
        route = kind;
        pop = id;
        relay = PopCode(id);
        ping = -1;
        jitter = default;
        slowSince = 0;
    }

    // Valve's POP ID packs the optional fourth letter in the high byte.
    private static string PopCode(uint id)
    {
        if (id == 0) return "n/a";
        Span<char> code = stackalloc char[4];
        code[0] = (char)((id >> 16) & 255);
        code[1] = (char)((id >> 8) & 255);
        code[2] = (char)(id & 255);
        code[3] = (char)(id >> 24);
        if (code[3] == 0) code = code[..3];
        foreach (char c in code)
            if (!char.IsAsciiLetterOrDigit(c)) return id.ToString(CultureInfo.InvariantCulture);
        return new string(code);
    }

    private void MaybeRefresh(long now)
    {
        // Steam chooses routes. Request a stale-data refresh only for sustained
        // high latency on a known relay. Share one cooldown across all peers.
        nextRefresh = now + 600 * Stopwatch.Frequency;
        try
        {
            refresh = SteamNetworkingUtils.CheckPingDataUpToDate(180f) ? "fresh" : "requested-or-running";
        }
        catch (Exception) { refresh = "unavailable"; }
    }

    internal void ResetWindow(bool paused = false)
    {
        jitter = queue = default;
        pendingPeak = unackedPeak = -1;
        refresh = "none";
        if (paused)
        {
            slowSince = nextRoute = lastSample = 0;
            ping = -1;
        }
    }

    internal string Summary() =>
        $"route={route} relayPop={relay} jitterMs={jitter} sendQueueMs={queue} " +
        $"pendingPeakBytes={Bytes(pendingPeak)} unackedPeakBytes={Bytes(unackedPeak)} " +
        $"hint={cause} pingRefresh={refresh}";

    private static string Bytes(int value) => value >= 0 ? value.ToString(CultureInfo.InvariantCulture) : "n/a";

    internal void Show(int number, float heartbeat) =>
        display.Update(number, route, relay, ping, heartbeat, jitter, queue, pendingPeak, cause);
}
