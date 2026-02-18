using Ft8Insights.Core.Models;

namespace Ft8Insights.Core.Features;

/// <summary>
/// Extracts ML feature vectors from QSO sessions.
/// Generates training rows for both the success predictor and response recommender.
/// </summary>
public class FeatureExtractor
{
    private readonly Dictionary<(string band, int hour), WaterfallStats> _waterfallStats;

    // Maidenhead grid center coordinates (approximate) for distance calculation
    private static readonly Dictionary<char, double> GridLonBase = new()
    {
        ['A'] = -180, ['B'] = -160, ['C'] = -140, ['D'] = -120, ['E'] = -100,
        ['F'] = -80, ['G'] = -60, ['H'] = -40, ['I'] = -20, ['J'] = 0,
        ['K'] = 20, ['L'] = 40, ['M'] = 60, ['N'] = 80, ['O'] = 100,
        ['P'] = 120, ['Q'] = 140, ['R'] = 160
    };

    private static readonly Dictionary<char, double> GridLatBase = new()
    {
        ['A'] = -90, ['B'] = -80, ['C'] = -70, ['D'] = -60, ['E'] = -50,
        ['F'] = -40, ['G'] = -30, ['H'] = -20, ['I'] = -10, ['J'] = 0,
        ['K'] = 10, ['L'] = 20, ['M'] = 30, ['N'] = 40, ['O'] = 50,
        ['P'] = 60, ['Q'] = 70, ['R'] = 80
    };

    public FeatureExtractor(Dictionary<(string band, int hour), WaterfallStats> waterfallStats)
    {
        _waterfallStats = waterfallStats;
    }

    /// <summary>
    /// Generate training rows for the success predictor model.
    /// One row per decision point (each message in the QSO).
    /// </summary>
    public List<QsoFeatureRow> ExtractSuccessFeatures(List<QsoSession> sessions)
    {
        var rows = new List<QsoFeatureRow>();

        foreach (var session in sessions)
        {
            if (session.Messages.Count < 2) continue;

            for (int i = 0; i < session.Messages.Count; i++)
            {
                var msg = session.Messages[i];
                var row = BuildFeatureRow(session, i);
                row.QsoCompleted = session.Completed;
                rows.Add(row);
            }
        }

        return rows;
    }

    /// <summary>
    /// Generate training rows for the response recommender model.
    /// For completed QSOs, the "correct" action is what was actually sent.
    /// For failed QSOs, only label as "Abandon" when there's clear evidence
    /// the operator should have given up (high retry count + long elapsed time).
    /// </summary>
    public List<ResponseFeatureRow> ExtractResponseFeatures(List<QsoSession> sessions)
    {
        var rows = new List<ResponseFeatureRow>();

        foreach (var session in sessions)
        {
            if (session.Messages.Count < 2) continue;

            // Compute a per-session success probability proxy:
            // completed = 1.0, failed with many retries = low, failed early = moderate
            float sessionSuccessProxy = session.Completed ? 1.0f : 0f;
            if (!session.Completed)
            {
                // Scale by how "stuck" the session was: more retries = lower
                int totalRetries = session.RetryCount;
                sessionSuccessProxy = Math.Max(0.05f, 0.4f - totalRetries * 0.1f);
            }

            for (int i = 0; i < session.Messages.Count; i++)
            {
                var msg = session.Messages[i];
                if (!msg.IsTx) continue; // Only generate labels for our TX decisions

                var baseRow = BuildFeatureRow(session, i);
                string action;

                // Compute per-row success probability: degrades as retries increase
                int retriesSoFar = 0;
                for (int j = 1; j <= i; j++)
                {
                    if (session.Messages[j].Stage == session.Messages[j - 1].Stage &&
                        session.Messages[j].IsTx == session.Messages[j - 1].IsTx)
                        retriesSoFar++;
                }

                float rowSuccessProb;
                if (session.Completed)
                {
                    // Completed QSOs: high probability, slight decay for retries
                    rowSuccessProb = Math.Max(0.6f, 1.0f - retriesSoFar * 0.05f);
                    action = StageToAction(msg.Stage, IsRetry(session, i));
                }
                else if (i == session.Messages.Count - 1 && retriesSoFar >= 3)
                {
                    // Only label as Abandon when clearly stuck: last TX + 3+ retries
                    rowSuccessProb = Math.Max(0.05f, 0.2f - retriesSoFar * 0.05f);
                    action = ResponseAction.Abandon.ToString();
                }
                else if (i == session.Messages.Count - 1 && baseRow.TimeSinceStart > 120)
                {
                    // Or if the QSO has been going on for 2+ minutes without progress
                    rowSuccessProb = 0.15f;
                    action = ResponseAction.Abandon.ToString();
                }
                else
                {
                    // Mid-QSO or early failure: the action was still reasonable, just didn't work
                    rowSuccessProb = Math.Max(0.1f, 0.5f - retriesSoFar * 0.1f);
                    action = StageToAction(msg.Stage, IsRetry(session, i));
                }

                rows.Add(new ResponseFeatureRow
                {
                    Band = baseRow.Band,
                    HourUtc = baseRow.HourUtc,
                    CurrentStage = baseRow.CurrentStage,
                    Snr = baseRow.Snr,
                    SnrTrend = baseRow.SnrTrend,
                    RetryCount = baseRow.RetryCount,
                    TimeSinceStart = baseRow.TimeSinceStart,
                    WaterfallDensity = baseRow.WaterfallDensity,
                    AvgBandSnr = baseRow.AvgBandSnr,
                    GridDistance = baseRow.GridDistance,
                    IsCallingCQ = baseRow.IsCallingCQ,
                    MessageGap = baseRow.MessageGap,
                    LastSentType = baseRow.LastSentType,
                    LastReceivedType = baseRow.LastReceivedType,
                    MessagesExchanged = baseRow.MessagesExchanged,
                    SuccessProbability = rowSuccessProb,
                    RecommendedAction = action
                });
            }
        }

        return rows;
    }

    private QsoFeatureRow BuildFeatureRow(QsoSession session, int messageIndex)
    {
        var msg = session.Messages[messageIndex];
        var band = session.Band;
        var hour = msg.HourUtc;

        // SNR: use most recent RX SNR
        var recentRxSnrs = session.Messages
            .Take(messageIndex + 1)
            .Where(m => !m.IsTx)
            .Select(m => m.Snr)
            .ToList();

        float snr = recentRxSnrs.Count > 0 ? recentRxSnrs[^1] : 0;

        // SNR trend
        float snrTrend = 0;
        if (recentRxSnrs.Count >= 2)
            snrTrend = recentRxSnrs[^1] - recentRxSnrs[^2];

        // Retry count up to this point
        int retryCount = 0;
        for (int i = 1; i <= messageIndex; i++)
        {
            if (session.Messages[i].Stage == session.Messages[i - 1].Stage &&
                session.Messages[i].IsTx == session.Messages[i - 1].IsTx)
                retryCount++;
        }

        // Time since start
        float timeSinceStart = 0;
        if (messageIndex > 0)
        {
            timeSinceStart = msg.SecondOfDay - session.Messages[0].SecondOfDay;
            if (timeSinceStart < 0) timeSinceStart += 86400;
        }

        // Message gap
        float messageGap = 0;
        if (messageIndex > 0)
        {
            messageGap = msg.SecondOfDay - session.Messages[messageIndex - 1].SecondOfDay;
            if (messageGap < 0) messageGap += 86400;
        }

        // Waterfall context
        float waterfallDensity = 0;
        float avgBandSnr = 0;
        var wfKey = (band, hour);
        if (_waterfallStats.TryGetValue(wfKey, out var wf))
        {
            waterfallDensity = wf.Density;
            avgBandSnr = wf.AvgSnr;
        }

        // Grid distance
        float gridDistance = EstimateGridDistance(session);

        // Last sent/received types
        string lastSent = "None";
        string lastReceived = "None";
        for (int i = messageIndex - 1; i >= 0; i--)
        {
            if (session.Messages[i].IsTx && lastSent == "None")
                lastSent = session.Messages[i].Stage.ToString();
            if (!session.Messages[i].IsTx && lastReceived == "None")
                lastReceived = session.Messages[i].Stage.ToString();
            if (lastSent != "None" && lastReceived != "None") break;
        }

        return new QsoFeatureRow
        {
            Band = band,
            HourUtc = hour,
            CurrentStage = msg.Stage.ToString(),
            Snr = snr,
            SnrTrend = snrTrend,
            RetryCount = retryCount,
            TimeSinceStart = timeSinceStart,
            WaterfallDensity = waterfallDensity,
            AvgBandSnr = avgBandSnr,
            GridDistance = gridDistance,
            IsCallingCQ = session.IAmCaller ? 1f : 0f,
            MessageGap = messageGap,
            LastSentType = lastSent,
            LastReceivedType = lastReceived,
            MessagesExchanged = messageIndex + 1
        };
    }

    private float EstimateGridDistance(QsoSession session)
    {
        string? myGrid = null;
        string? partnerGrid = null;

        foreach (var msg in session.Messages)
        {
            if (msg.Grid != null)
            {
                if (msg.CallerCall == session.MyCall)
                    myGrid = msg.Grid;
                else
                    partnerGrid = msg.Grid;
            }
        }

        if (myGrid == null || partnerGrid == null) return 0;
        return CalculateGridDistance(myGrid, partnerGrid);
    }

    public static float CalculateGridDistance(string grid1, string grid2)
    {
        if (grid1.Length < 4 || grid2.Length < 4) return 0;

        var (lat1, lon1) = GridToLatLon(grid1);
        var (lat2, lon2) = GridToLatLon(grid2);

        // Haversine formula
        const double R = 6371; // Earth radius in km
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return (float)(R * c);
    }

    private static (double lat, double lon) GridToLatLon(string grid)
    {
        double lon = (grid[0] - 'A') * 20 - 180 + (grid[2] - '0') * 2 + 1;
        double lat = (grid[1] - 'A') * 10 - 90 + (grid[3] - '0') * 1 + 0.5;
        return (lat, lon);
    }

    private string StageToAction(QsoStage stage, bool isRetry)
    {
        if (isRetry) return ResponseAction.RetrySame.ToString();

        return stage switch
        {
            QsoStage.CQ => ResponseAction.SendCQ.ToString(),
            QsoStage.Grid => ResponseAction.SendGrid.ToString(),
            QsoStage.Report => ResponseAction.SendReport.ToString(),
            QsoStage.RReport => ResponseAction.SendRReport.ToString(),
            QsoStage.RR73 => ResponseAction.SendRR73.ToString(),
            QsoStage.Done73 => ResponseAction.Send73.ToString(),
            _ => ResponseAction.SendGrid.ToString()
        };
    }

    private bool IsRetry(QsoSession session, int index)
    {
        if (index == 0) return false;
        var prev = session.Messages[index - 1];
        var curr = session.Messages[index];
        return prev.Stage == curr.Stage && prev.IsTx == curr.IsTx;
    }
}
