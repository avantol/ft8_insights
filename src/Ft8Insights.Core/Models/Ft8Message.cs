namespace Ft8Insights.Core.Models;

/// <summary>
/// The stage within an FT8 QSO protocol exchange.
/// </summary>
public enum QsoStage
{
    CQ,         // CQ WM8Q DN61
    Grid,       // WM8Q K9AVT DM62  (initial call with grid)
    Report,     // K9AVT WM8Q +15   (signal report)
    RReport,    // WM8Q K9AVT R+15  (roger + report)
    RR73,       // K9AVT WM8Q RR73  (roger roger 73)
    Done73,     // WM8Q K9AVT 73    (final goodbye)
    Unknown
}

/// <summary>
/// The recommended action for the next transmission.
/// </summary>
public enum ResponseAction
{
    SendCQ,         // Call CQ
    SendGrid,       // Send grid square (respond to CQ or initial call)
    SendReport,     // Send signal report
    SendRReport,    // Send roger + report (R+nn)
    SendRR73,       // Send RR73/RRR
    Send73,         // Send 73
    RetrySame,      // Repeat the last message
    Abandon         // Stop this QSO attempt
}

/// <summary>
/// A single parsed FT8 message from ALL.TXT.
/// </summary>
public class Ft8Message
{
    public string Timestamp { get; set; } = "";
    public string DatePart { get; set; } = "";    // YYMMDD
    public string TimePart { get; set; } = "";    // HHMMSS
    public float FrequencyMHz { get; set; }
    public bool IsTx { get; set; }
    public string Mode { get; set; } = "FT8";
    public int Snr { get; set; }
    public float DeltaTime { get; set; }
    public int FrequencyOffset { get; set; }
    public string[] MessageParts { get; set; } = Array.Empty<string>();
    public string RawMessage { get; set; } = "";

    // Derived fields
    public QsoStage Stage { get; set; } = QsoStage.Unknown;
    public string? CallerCall { get; set; }     // First callsign in message
    public string? PartnerCall { get; set; }    // Second callsign
    public string? Grid { get; set; }           // Grid square if present
    public int? SignalReport { get; set; }       // Numeric signal report if present

    public int HourUtc => int.TryParse(TimePart.AsSpan(0, 2), out var h) ? h : 0;
    public int SecondOfDay
    {
        get
        {
            if (TimePart.Length < 6) return 0;
            int.TryParse(TimePart.AsSpan(0, 2), out var h);
            int.TryParse(TimePart.AsSpan(2, 2), out var m);
            int.TryParse(TimePart.AsSpan(4, 2), out var s);
            return h * 3600 + m * 60 + s;
        }
    }
}
