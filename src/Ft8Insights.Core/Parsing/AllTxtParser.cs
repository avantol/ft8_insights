using System.Text.RegularExpressions;
using Ft8Insights.Core.Models;

namespace Ft8Insights.Core.Parsing;

/// <summary>
/// Parses WSJT-X ALL.TXT files into structured Ft8Message objects.
/// Handles both modern (YYMMDD_HHMMSS) and older formats.
/// </summary>
public class AllTxtParser
{
    private static readonly Regex GridRegex = new(@"^[A-R]{2}\d{2}$", RegexOptions.Compiled);
    private static readonly Regex ReportRegex = new(@"^[+-]?\d{1,2}$", RegexOptions.Compiled);
    private static readonly Regex RogerReportRegex = new(@"^R[+-]\d{1,2}$", RegexOptions.Compiled);
    private static readonly Regex TimestampRegex = new(@"^\d{6}_\d{6}$", RegexOptions.Compiled);

    /// <summary>
    /// Parse ALL.TXT and yield each valid FT8 message.
    /// </summary>
    public IEnumerable<Ft8Message> Parse(string filePath)
    {
        using var reader = new StreamReader(filePath);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            line = line.TrimEnd('\r', ' ');
            if (string.IsNullOrWhiteSpace(line)) continue;

            var msg = TryParseLine(line);
            if (msg != null)
                yield return msg;
        }
    }

    /// <summary>
    /// Parse ALL.TXT and yield messages, reporting progress.
    /// </summary>
    public IEnumerable<Ft8Message> Parse(string filePath, Action<long> progressCallback, int progressIntervalLines = 1_000_000)
    {
        using var reader = new StreamReader(filePath);
        string? line;
        long lineNum = 0;
        while ((line = reader.ReadLine()) != null)
        {
            lineNum++;
            if (lineNum % progressIntervalLines == 0)
                progressCallback(lineNum);

            line = line.TrimEnd('\r', ' ');
            if (string.IsNullOrWhiteSpace(line)) continue;

            var msg = TryParseLine(line);
            if (msg != null)
                yield return msg;
        }
        progressCallback(lineNum);
    }

    private Ft8Message? TryParseLine(string line)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 8) return null;

        // Validate timestamp format: YYMMDD_HHMMSS
        if (!TimestampRegex.IsMatch(parts[0])) return null;

        var tsParts = parts[0].Split('_');

        // Validate direction
        if (parts[2] != "Tx" && parts[2] != "Rx") return null;

        // Validate mode
        if (parts[3] != "FT8" && parts[3] != "FT4" && parts[3] != "JT9" && parts[3] != "JT65")
            return null;

        if (!float.TryParse(parts[1], out var freq)) return null;
        if (!int.TryParse(parts[4], out var snr)) return null;
        if (!float.TryParse(parts[5], out var dt)) return null;
        if (!int.TryParse(parts[6], out var freqOff)) return null;

        var msgParts = parts[7..];

        var msg = new Ft8Message
        {
            Timestamp = parts[0],
            DatePart = tsParts[0],
            TimePart = tsParts[1],
            FrequencyMHz = freq,
            IsTx = parts[2] == "Tx",
            Mode = parts[3],
            Snr = snr,
            DeltaTime = dt,
            FrequencyOffset = freqOff,
            MessageParts = msgParts,
            RawMessage = string.Join(" ", msgParts)
        };

        ClassifyMessage(msg);
        return msg;
    }

    private void ClassifyMessage(Ft8Message msg)
    {
        var p = msg.MessageParts;
        if (p.Length == 0) return;

        // CQ message: CQ [modifier] CALL GRID
        if (p[0] == "CQ")
        {
            msg.Stage = QsoStage.CQ;
            // CQ WM8Q DN61  or  CQ DX WM8Q DN61  or  CQ DE WM8Q DN61
            if (p.Length >= 3 && GridRegex.IsMatch(p[^1]))
            {
                msg.CallerCall = p[^2];
                msg.Grid = p[^1];
            }
            else if (p.Length >= 2)
            {
                msg.CallerCall = p[^1];
            }
            return;
        }

        if (p.Length < 2) return;

        msg.CallerCall = p[0];
        msg.PartnerCall = p[1];

        if (p.Length == 2)
        {
            msg.Stage = QsoStage.Unknown;
            return;
        }

        var lastField = p[^1];

        // 73
        if (lastField == "73")
        {
            msg.Stage = QsoStage.Done73;
            return;
        }

        // RR73 or RRR
        if (lastField is "RR73" or "RRR")
        {
            msg.Stage = QsoStage.RR73;
            return;
        }

        // R+nn or R-nn (roger + report)
        if (RogerReportRegex.IsMatch(lastField))
        {
            msg.Stage = QsoStage.RReport;
            msg.SignalReport = int.Parse(lastField[1..]);
            return;
        }

        // +nn or -nn (signal report)
        if (ReportRegex.IsMatch(lastField))
        {
            msg.Stage = QsoStage.Report;
            msg.SignalReport = int.Parse(lastField);
            return;
        }

        // Grid square (initial call)
        if (GridRegex.IsMatch(lastField))
        {
            msg.Stage = QsoStage.Grid;
            msg.Grid = lastField;
            return;
        }

        msg.Stage = QsoStage.Unknown;
    }
}
