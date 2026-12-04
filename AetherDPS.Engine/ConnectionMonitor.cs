using System.Net;
using System.Net.NetworkInformation;
using AionDpsMeter.Services.PacketCapture;
using AionDpsMeter.Services.Services.Session;

namespace AetherDPS.Engine;

public readonly record struct PingSample(DateTime At, int Ms);

public sealed record ConnectionStats(
    int? Current, double? Average, int? Min, int? Max, double? Jitter,
    IReadOnlyList<PingSample> Spikes, double SpikeThreshold, long Segments, long Retransmits, double RetransmitPercent);

public sealed record ProbeResult(string Target, IPAddress? Address, double? AverageMs, int Lost, int Sent)
{
    public bool Reachable => AverageMs is not null;
    public double LossPercent => Sent > 0 ? Lost * 100.0 / Sent : 0;
}

public enum Verdict { AllesOk, Heimnetz, Anbieter, Spielserver, KeineDaten }

public sealed record Diagnosis(Verdict Verdict, bool IsWifi, ProbeResult Router, ProbeResult Internet, ProbeResult GameServer);

/// <summary>Messung im Hintergrund: Antwortzeit von Router und Internet, null = keine Antwort, -1 = nicht gemessen.</summary>
public readonly record struct ProbeSample(DateTime At, int? RouterMs, int? InternetMs);

public enum LagCause { Unbekannt, Heimnetz, Anbieter, Spielserver }

/// <summary>Eine Lag-Spitze (aufeinanderfolgende hohe Ping-Werte) mit der Ursache aus den Hintergrund-Messungen.</summary>
public sealed record LagEvent(DateTime Start, DateTime End, int PeakMs, LagCause Cause);

/// <summary>
/// Verbindungs-Monitor: sammelt den Spiel-Ping (aus den Serverzeit-Paketen, läuft passiv
/// mit) und prüft auf Knopfdruck per ICMP, ob ein Problem im Heimnetz, beim Anbieter
/// oder auf dem Weg zum Spielserver liegt. Verbessert die Route nicht – zeigt nur, wo es hakt.
/// </summary>
public sealed class ConnectionMonitor
{
    public static readonly TimeSpan History = TimeSpan.FromMinutes(15);
    private const string InternetReference = "1.1.1.1";

    private readonly IPacketCaptureDevice capture;
    private readonly Lock gate = new();
    private readonly List<PingSample> samples = [];
    private readonly List<ProbeSample> probes = [];
    private CancellationTokenSource? background;

    public ConnectionMonitor(CombatSessionManager sessions, IPacketCaptureDevice capture)
    {
        this.capture = capture;
        sessions.PingUpdated += (_, ms) => Add(new PingSample(DateTime.Now, ms));
    }

    public void Add(PingSample sample)
    {
        if (sample.Ms is < 0 or > 5000) return;
        lock (gate)
        {
            samples.Add(sample);
            var cutoff = sample.At - History;
            int old = samples.FindIndex(s => s.At >= cutoff);
            if (old > 0) samples.RemoveRange(0, old);
        }
    }

    public IReadOnlyList<PingSample> Samples() { lock (gate) return samples.ToList(); }

    public void AddProbe(ProbeSample sample)
    {
        lock (gate)
        {
            probes.Add(sample);
            var cutoff = sample.At - History;
            int old = probes.FindIndex(p => p.At >= cutoff);
            if (old > 0) probes.RemoveRange(0, old);
        }
    }

    /// <summary>Antwortzeit eines ICMP-Pings in ms, null = keine Antwort. Für Tests austauschbar.</summary>
    public Func<IPAddress, Task<int?>> Probe { get; set; } = PingOnceAsync;

    public bool BackgroundChecks => background is not null;

    /// <summary>
    /// Alle 2 s Router und Internet (1.1.1.1) anpingen, solange das Spiel verbunden ist (Ping kam in den letzten 15 s).
    /// Damit bekommt jede Lag-Spitze im Nachhinein eine Ursache, ohne dass man im richtigen Moment prüfen muss.
    /// </summary>
    public void StartBackgroundChecks()
    {
        if (background is not null) return;
        var cts = background = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            IPAddress? gateway = null;
            var gatewayAt = DateTime.MinValue;
            var internet = IPAddress.Parse(InternetReference);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, cts.Token);
                    PingSample? last;
                    lock (gate) last = samples.Count > 0 ? samples[^1] : null;
                    if (last is not { } l || DateTime.Now - l.At > TimeSpan.FromSeconds(15)) continue;
                    if (DateTime.Now - gatewayAt > TimeSpan.FromMinutes(1))
                    {
                        gateway = FindGateway().Gateway;
                        gatewayAt = DateTime.Now;
                    }
                    var at = DateTime.Now;
                    var router = gateway is null ? Task.FromResult<int?>(-1) : Probe(gateway);
                    var net = Probe(internet);
                    await Task.WhenAll(router, net);
                    AddProbe(new ProbeSample(at, router.Result, net.Result));
                }
                catch (OperationCanceledException) { }
                catch (Exception) { }   // Netz weg o. Ä.: nächste Runde
            }
        });
    }

    public void StopBackgroundChecks()
    {
        background?.Cancel();
        background = null;
    }

    /// <summary>Lag-Spitzen der letzten 15 Minuten, älteste zuerst, je mit Ursache.</summary>
    public IReadOnlyList<LagEvent> LagEvents()
    {
        List<PingSample> all;
        List<ProbeSample> checks;
        lock (gate)
        {
            all = samples.ToList();
            checks = probes.ToList();
        }
        double threshold = SpikeThreshold(all);
        var events = new List<LagEvent>();
        DateTime start = default, end = default;
        int peak = 0;
        foreach (var s in all)
        {
            if (s.Ms < threshold) continue;
            if (peak > 0 && s.At - end <= TimeSpan.FromSeconds(5))
            {
                end = s.At;
                peak = Math.Max(peak, s.Ms);
                continue;
            }
            if (peak > 0) events.Add(new LagEvent(start, end, peak, Classify(start, end, checks)));
            start = end = s.At;
            peak = s.Ms;
        }
        if (peak > 0) events.Add(new LagEvent(start, end, peak, Classify(start, end, checks)));
        return events;
    }

    /// <summary>Lag-Spitze, die in die Sekunden vor <paramref name="at"/> fällt (für den Todes-Rückblick).</summary>
    public LagEvent? LagBefore(DateTime at, TimeSpan window) =>
        LagEvents().LastOrDefault(e => e.End >= at - window && e.Start <= at);

    /// <summary>
    /// Ursache einer Spitze: Hakte schon der Router (WLAN, Heimnetz)? Sonst das Internet (Anbieter)?
    /// Waren beide ruhig, lag es auf dem Weg zum Spielserver oder am Server selbst.
    /// </summary>
    public static LagCause Classify(DateTime start, DateTime end, IReadOnlyList<ProbeSample> checks)
    {
        var during = checks.Where(p => p.At >= start - TimeSpan.FromSeconds(3) && p.At <= end + TimeSpan.FromSeconds(2)).ToList();
        if (during.Count == 0) return LagCause.Unbekannt;

        static double Baseline(IEnumerable<int?> values, double fallback)
        {
            var known = values.Where(v => v is >= 0).Select(v => (double)v!.Value).Order().ToList();
            return known.Count >= 5 ? known[known.Count / 2] : fallback;
        }
        double router = Baseline(checks.Select(p => p.RouterMs), 5);
        double internet = Baseline(checks.Select(p => p.InternetMs), 25);

        // -1 = Router nicht gemessen (keine Gateway-Adresse), zählt nicht als Verlust
        if (during.Any(p => p.RouterMs is null || p.RouterMs > router + Math.Max(20, router * 3))) return LagCause.Heimnetz;
        if (during.Any(p => p.InternetMs is null || p.InternetMs > internet + Math.Max(40, internet))) return LagCause.Anbieter;
        return LagCause.Spielserver;
    }

    private static double SpikeThreshold(List<PingSample> all)
    {
        if (all.Count < 5) return double.MaxValue;
        var sorted = all.Select(s => s.Ms).Order().ToList();
        double median = sorted[sorted.Count / 2];
        return Math.Max(median * 2, median + 40);
    }

    private static async Task<int?> PingOnceAsync(IPAddress address)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, 800);
            return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or InvalidOperationException)
        {
            return null;
        }
    }

    public IPAddress? ServerAddress => (capture as CaptureDevice)?.ServerAddress;

    public ConnectionStats Stats(DateTime? now = null)
    {
        var at = now ?? DateTime.Now;
        List<PingSample> all, lastMinute;
        lock (gate)
        {
            all = samples.ToList();
            lastMinute = samples.Where(s => s.At >= at.AddMinutes(-1)).ToList();
        }

        var window = lastMinute.Count >= 3 ? lastMinute : all;
        double? avg = window.Count > 0 ? window.Average(s => s.Ms) : null;
        double? jitter = window.Count > 1
            ? window.Zip(window.Skip(1), (a, b) => Math.Abs(b.Ms - a.Ms)).Average()
            : null;

        // Spitze = deutlich über dem üblichen Wert (Median über alles, robust gegen Ausreißer)
        double threshold = SpikeThreshold(all);
        var spikes = all.Where(s => s.Ms >= threshold).TakeLast(20).ToList();

        var device = capture as CaptureDevice;
        long segments = device?.TcpSegments ?? 0, retrans = device?.TcpRetransmits ?? 0;
        return new ConnectionStats(
            all.Count > 0 ? all[^1].Ms : null, avg,
            window.Count > 0 ? window.Min(s => s.Ms) : null,
            window.Count > 0 ? window.Max(s => s.Ms) : null,
            jitter, spikes, threshold, segments, retrans,
            segments > 0 ? retrans * 100.0 / segments : 0);
    }

    /// <summary>Router, Internet und Spielserver je 5× anpingen und eine Einschätzung ableiten.</summary>
    public async Task<Diagnosis> DiagnoseAsync(CancellationToken token = default)
    {
        var (gateway, isWifi) = FindGateway();
        var routerTask = ProbeAsync("router", gateway, token);
        var internetTask = ProbeAsync("internet", IPAddress.Parse(InternetReference), token);
        var serverTask = ProbeAsync("server", ServerAddress, token);
        await Task.WhenAll(routerTask, internetTask, serverTask);

        var router = routerTask.Result;
        var internet = internetTask.Result;
        var server = serverTask.Result;
        var stats = Stats();

        Verdict verdict;
        if (!router.Reachable && !internet.Reachable) verdict = Verdict.KeineDaten;
        else if (router.LossPercent > 0 || router.AverageMs > (isWifi ? 15 : 5)) verdict = Verdict.Heimnetz;
        else if (internet.LossPercent > 0 || internet.AverageMs > 60) verdict = Verdict.Anbieter;
        else if (stats.Spikes.Count > 3 || stats.RetransmitPercent > 1 || stats.Average > 100) verdict = Verdict.Spielserver;
        else verdict = Verdict.AllesOk;

        return new Diagnosis(verdict, isWifi, router, internet, server);
    }

    private static async Task<ProbeResult> ProbeAsync(string target, IPAddress? address, CancellationToken token)
    {
        const int count = 5;
        if (address is null) return new ProbeResult(target, null, null, 0, 0);
        using var ping = new Ping();
        var times = new List<long>();
        int lost = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(address, 1000);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
                else lost++;
            }
            catch (PingException)
            {
                lost++;
            }
            await Task.Delay(200, token);
        }
        return new ProbeResult(target, address, times.Count > 0 ? times.Average() : null, lost, count);
    }

    /// <summary>Standard-Gateway der aktiven Verbindung (= dein Router) und ob es WLAN ist.</summary>
    private static (IPAddress? Gateway, bool IsWifi) FindGateway()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Nic: n, Gw: n.GetIPProperties().GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))))
            .Where(x => x.Gw is not null)
            .ToList();
        var best = candidates.FirstOrDefault();
        return (best.Gw, best.Nic?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
    }
}
