using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using Steamworks;

namespace RitsuDeathCompat;

internal static class NetworkTiming
{
    private struct Delivery
    {
        internal INetGameService? Service;
        internal ulong Sender;
        internal long Started, Sent, Requested, Confirmed;
    }

    [ThreadStatic] private static Delivery current;
    private static readonly ConditionalWeakTable<INetGameService, Session> Sessions = new();
    private static bool unavailable;

    private sealed class Session
    {
        internal readonly Dictionary<uint, Peer> Peers = new();
        internal readonly Dictionary<(uint Card, uint? Target), long> Requests = new();
    }

    // Only store timestamps. An unmatched request is never replayed or retried.
    internal static void Requested(INetGameService service, NetPlayCardAction play, long start)
    {
        if (unavailable) return;
        var pending = Sessions.GetValue(service, static _ => new Session()).Requests;
        if (pending.Count >= 32) pending.Clear();
        pending[(play.card.CombatCardIndex, play.targetId)] = start;
    }

    internal static void Confirmed(NetPlayCardAction play)
    {
        if (current.Service == null || !Sessions.TryGetValue(current.Service, out var session) ||
            !session.Requests.Remove((play.card.CombatCardIndex, play.targetId), out long start)) return;
        long now = Stopwatch.GetTimestamp();
        if (now - start > 30 * Stopwatch.Frequency) return;
        current.Requested = start;
        current.Confirmed = now;
    }

    // Called only when the host has returned from the original card broadcast.
    // Host-local plays, other players and deferred actions outside this dispatch
    // do not supply a synchronous request-to-broadcast measurement.
    internal static void CardSent(INetGameService service, ulong owner)
    {
        if (ReferenceEquals(current.Service, service) && current.Sender == owner)
            current.Sent = Stopwatch.GetTimestamp();
    }

    internal static void Dispatch(INetHandler handler, ulong sender, byte[] bytes, NetTransferMode mode,
        int channel, in SteamNetworkingMessage_t packet)
    {
        if (unavailable || handler is not INetGameService service)
        {
            handler.OnPacketReceived(sender, bytes, mode, channel);
            return;
        }
        var previous = current;
        current = new Delivery { Service = service, Sender = sender, Started = Stopwatch.GetTimestamp() };
        Delivery sample;
        try
        {
            handler.OnPacketReceived(sender, bytes, mode, channel);
            sample = current;
        }
        finally
        {
            current = previous;
        }

        // No packet data leaves the original callback. Collect statistics only
        // after successful dispatch, and keep instrumentation failures isolated.
        long ended = Stopwatch.GetTimestamp();
        try
        {
            var peers = Sessions.GetValue(service, static _ => new Session()).Peers;
            uint key = packet.m_conn.m_HSteamNetConnection;
            if (!peers.TryGetValue(key, out var peer))
                peers[key] = peer = new Peer(peers.Count + 1, ended);
            peer.Observe(service, packet.m_conn, packet.m_usecTimeReceived.m_SteamNetworkingMicroseconds,
                sample, ended);
        }
        catch (Exception ex)
        {
            unavailable = true;
            Log.Warn("[RitsuDeathCompat.Net] Timing unavailable. " + ex.GetType().Name);
        }
    }

    internal struct Metric
    {
        internal int Count;
        private double sum, peak;
        internal readonly double Average => Count == 0 ? 0 : sum / Count;
        internal readonly double Peak => peak;

        internal void Add(double ms)
        {
            Count++;
            sum += ms;
            peak = Math.Max(peak, ms);
        }

        public override readonly string ToString() => Count == 0 ? "n/a" :
            FormattableString.Invariant($"{sum / Count:F3}/{peak:F3}");
    }

    private sealed class Peer(int number, long start)
    {
        private long nextReport = start + 10 * Stopwatch.Frequency;
        private long nextSample, nextStatus;
        private Metric inbox, dispatch, reply, ack;
        private readonly SteamLink link = new();
        private SteamNetConnectionRealTimeStatus_t steam = new() { reserved = new uint[16] };
        private SteamNetConnectionRealTimeLaneStatus_t lane = new() { reserved = new uint[10] };

        internal void Observe(INetGameService service, HSteamNetConnection connection,
            long receivedUs, Delivery sample, long ended)
        {
            dispatch.Add(Stopwatch.GetElapsedTime(sample.Started, ended).TotalMilliseconds);
            if (sample.Sent != 0)
                reply.Add(Stopwatch.GetElapsedTime(sample.Started, sample.Sent).TotalMilliseconds);
            if (sample.Confirmed != 0)
                ack.Add(Stopwatch.GetElapsedTime(sample.Requested, sample.Confirmed).TotalMilliseconds);

            if (ended >= nextSample && receivedUs > 0)
            {
                nextSample = ended + Stopwatch.Frequency / 4;
                // Use Steam's own clock for packet age. Remove elapsed local work
                // to estimate the interval before OnPacketReceived started.
                long ageUs = SteamNetworkingUtils.GetLocalTimestamp().m_SteamNetworkingMicroseconds - receivedUs;
                double work = Stopwatch.GetElapsedTime(sample.Started).TotalMilliseconds;
                if (ageUs >= 0) inbox.Add(Math.Max(0, ageUs / 1000d - work));
            }
            if (ended < nextStatus) return;
            nextStatus = ended + Stopwatch.Frequency;
            if (!service.IsConnected || service.IsGameLoading ||
                service.Type is not (NetGameType.Host or NetGameType.Client))
            {
                Pause(ended);
                return;
            }
            var game = service.GetStatsForPeer(sample.Sender);
            if (game?.RemoteIsLoading == true)
            {
                Pause(ended);
                return;
            }
            var result = SteamNetworkingSockets.GetConnectionRealTimeStatus(connection, ref steam, 0, ref lane);
            bool valid = result == EResult.k_EResultOK &&
                steam.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected;
            float heartbeat = game?.LastReceivedTime != null && game.PingMsec > 0 ? game.PingMsec : -1;
            link.Update(connection, ended, valid, in steam, inbox, dispatch, reply, ack);
            link.Show(number, heartbeat);
            if (ended < nextReport) return;
            nextReport = ended + 10 * Stopwatch.Frequency;
            var gameRtt = heartbeat > 0 ? heartbeat.ToString("F1", CultureInfo.InvariantCulture) : "n/a";
            Log.Info($"[RitsuDeathCompat.Net] {service.Type} peer={number} steamRttMs={link.Rtt} gameRttMs={gameRtt} " +
                $"inboxMs={inbox} dispatchMs={dispatch} replyMs={reply} plays={reply.Count} packets={dispatch.Count} " +
                $"ackMs={ack} acks={ack.Count} {link.Summary()}");
            link.ResetWindow();
            inbox = dispatch = reply = ack = default;
        }

        private void Pause(long now)
        {
            nextReport = now + 10 * Stopwatch.Frequency;
            link.ResetWindow(paused: true);
            inbox = dispatch = reply = ack = default;
        }
    }
}
