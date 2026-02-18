namespace Ft8Insights.Core.Models;

/// <summary>
/// A complete or attempted QSO session between two stations.
/// </summary>
public class QsoSession
{
    public string MyCall { get; set; } = "";
    public string PartnerCall { get; set; } = "";
    public string Band { get; set; } = "";
    public List<Ft8Message> Messages { get; set; } = new();
    public bool Completed { get; set; }
    public bool IAmCaller { get; set; }  // true if I called CQ

    public int MessageCount => Messages.Count;
    public string StartTime => Messages.FirstOrDefault()?.Timestamp ?? "";
    public string EndTime => Messages.LastOrDefault()?.Timestamp ?? "";

    public int DurationSeconds
    {
        get
        {
            if (Messages.Count < 2) return 0;
            return Messages[^1].SecondOfDay - Messages[0].SecondOfDay;
        }
    }

    public float AvgSnr
    {
        get
        {
            var rxMessages = Messages.Where(m => !m.IsTx).ToList();
            return rxMessages.Count > 0 ? (float)rxMessages.Average(m => m.Snr) : 0;
        }
    }

    public int RetryCount
    {
        get
        {
            int retries = 0;
            for (int i = 1; i < Messages.Count; i++)
            {
                if (Messages[i].Stage == Messages[i - 1].Stage &&
                    Messages[i].IsTx == Messages[i - 1].IsTx)
                    retries++;
            }
            return retries;
        }
    }
}
