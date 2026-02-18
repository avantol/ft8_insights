using Ft8Insights.Core.Models;

namespace Ft8Insights.Core.Features;

/// <summary>
/// Groups parsed FT8 messages into QSO sessions for a given callsign.
/// A QSO session is a sequence of exchanges between the target callsign
/// and a single partner, bounded by CQ calls or timeouts.
/// </summary>
public class QsoSessionExtractor
{
    private const int SessionTimeoutSeconds = 300; // 5 min gap = new session

    public string MyCall { get; }

    public QsoSessionExtractor(string myCall)
    {
        MyCall = myCall.ToUpperInvariant();
    }

    /// <summary>
    /// Extract all QSO sessions involving MyCall from the message stream.
    /// Also collects waterfall context statistics.
    /// </summary>
    public ExtractionResult Extract(IEnumerable<Ft8Message> messages)
    {
        var activeSessions = new Dictionary<string, QsoSession>();
        var completedSessions = new List<QsoSession>();
        var bandHourSnr = new Dictionary<(string band, int hour), List<int>>();
        var bandHourDensity = new Dictionary<(string band, int hour), int>();

        foreach (var msg in messages)
        {
            // Collect waterfall context for ALL messages (propagation stats)
            var key = (msg.FrequencyMHz.ToString("F3"), msg.HourUtc);
            if (!bandHourSnr.ContainsKey(key))
            {
                bandHourSnr[key] = new List<int>();
                bandHourDensity[key] = 0;
            }
            bandHourSnr[key].Add(msg.Snr);
            bandHourDensity[key]++;

            // Only process messages involving MyCall
            if (!InvolvesMyCall(msg)) continue;

            // Skip self-echo RX lines (WSJT-X logs your own TX as RX too)
            if (!msg.IsTx && msg.CallerCall == MyCall && msg.PartnerCall != null)
            {
                // This is an echo — we already have the TX version
                // But we still want to process it if it's from a partner
            }

            var partner = GetPartner(msg);
            if (partner == null || partner == "CQ") continue;

            // Check for session timeout
            if (activeSessions.TryGetValue(partner, out var existing))
            {
                var lastMsg = existing.Messages[^1];
                var gap = msg.SecondOfDay - lastMsg.SecondOfDay;
                // Handle midnight wraparound
                if (gap < 0) gap += 86400;

                if (gap > SessionTimeoutSeconds)
                {
                    // Session timed out - finalize it
                    FinalizeSession(existing);
                    completedSessions.Add(existing);
                    activeSessions.Remove(partner);
                }
            }

            if (!activeSessions.ContainsKey(partner))
            {
                activeSessions[partner] = new QsoSession
                {
                    MyCall = MyCall,
                    PartnerCall = partner,
                    Band = msg.FrequencyMHz.ToString("F3"),
                    IAmCaller = msg.Stage == QsoStage.CQ && msg.CallerCall == MyCall
                };
            }

            activeSessions[partner].Messages.Add(msg);

            // Check for QSO completion
            if (msg.Stage is QsoStage.Done73 or QsoStage.RR73)
            {
                var session = activeSessions[partner];
                session.Completed = true;
                FinalizeSession(session);
                completedSessions.Add(session);
                activeSessions.Remove(partner);
            }
        }

        // Finalize remaining active sessions as incomplete
        foreach (var session in activeSessions.Values)
        {
            FinalizeSession(session);
            completedSessions.Add(session);
        }

        // Compute aggregated waterfall stats
        var waterfallStats = new Dictionary<(string band, int hour), WaterfallStats>();
        foreach (var kvp in bandHourSnr)
        {
            var snrs = kvp.Value;
            waterfallStats[kvp.Key] = new WaterfallStats
            {
                AvgSnr = (float)snrs.Average(),
                MessageCount = snrs.Count,
                Density = bandHourDensity[kvp.Key]
            };
        }

        return new ExtractionResult
        {
            Sessions = completedSessions,
            WaterfallStats = waterfallStats
        };
    }

    private bool InvolvesMyCall(Ft8Message msg)
    {
        return msg.CallerCall == MyCall || msg.PartnerCall == MyCall ||
               msg.RawMessage.Contains(MyCall);
    }

    private string? GetPartner(Ft8Message msg)
    {
        if (msg.CallerCall == MyCall && msg.PartnerCall != null)
            return msg.PartnerCall;
        if (msg.PartnerCall == MyCall && msg.CallerCall != null)
            return msg.CallerCall;
        // CQ from MyCall
        if (msg.Stage == QsoStage.CQ && msg.CallerCall == MyCall)
            return null; // No partner yet
        return null;
    }

    private void FinalizeSession(QsoSession session)
    {
        // Determine if I was the CQ caller based on the first meaningful message
        if (session.Messages.Count > 0)
        {
            var first = session.Messages[0];
            session.IAmCaller = first.Stage == QsoStage.CQ && first.CallerCall == MyCall;
        }
    }
}

public class WaterfallStats
{
    public float AvgSnr { get; set; }
    public int MessageCount { get; set; }
    public int Density { get; set; }
}

public class ExtractionResult
{
    public List<QsoSession> Sessions { get; set; } = new();
    public Dictionary<(string band, int hour), WaterfallStats> WaterfallStats { get; set; } = new();
}
