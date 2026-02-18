namespace Ft8Insights.Core.Models;

/// <summary>
/// Feature vector for the QSO Success Predictor model.
/// Each row represents a decision point within a QSO attempt.
/// </summary>
public class QsoFeatureRow
{
    public string Band { get; set; } = "";
    public float HourUtc { get; set; }
    public string CurrentStage { get; set; } = "";
    public float Snr { get; set; }
    public float SnrTrend { get; set; }
    public float RetryCount { get; set; }
    public float TimeSinceStart { get; set; }
    public float WaterfallDensity { get; set; }
    public float AvgBandSnr { get; set; }
    public float GridDistance { get; set; }
    public float IsCallingCQ { get; set; }
    public float MessageGap { get; set; }
    public string LastSentType { get; set; } = "";
    public string LastReceivedType { get; set; } = "";
    public float MessagesExchanged { get; set; }
    public bool QsoCompleted { get; set; }
}

/// <summary>
/// Feature vector for the Response Recommender model.
/// </summary>
public class ResponseFeatureRow
{
    public string Band { get; set; } = "";
    public float HourUtc { get; set; }
    public string CurrentStage { get; set; } = "";
    public float Snr { get; set; }
    public float SnrTrend { get; set; }
    public float RetryCount { get; set; }
    public float TimeSinceStart { get; set; }
    public float WaterfallDensity { get; set; }
    public float AvgBandSnr { get; set; }
    public float GridDistance { get; set; }
    public float IsCallingCQ { get; set; }
    public float MessageGap { get; set; }
    public string LastSentType { get; set; } = "";
    public string LastReceivedType { get; set; } = "";
    public float MessagesExchanged { get; set; }
    public float SuccessProbability { get; set; }
    public string RecommendedAction { get; set; } = "";
}
