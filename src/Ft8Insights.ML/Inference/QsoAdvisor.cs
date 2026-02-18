using Microsoft.ML;
using Ft8Insights.Core.Models;
using Ft8Insights.ML.Models;

namespace Ft8Insights.ML.Inference;

/// <summary>
/// Main API for FT8 QSO response optimization.
/// Loads trained models and provides real-time recommendations.
/// </summary>
public class QsoAdvisor : IDisposable
{
    private readonly MLContext _mlContext;
    private readonly PredictionEngine<QsoFeatureRow, QsoSuccessPrediction> _successEngine;
    private readonly PredictionEngine<ResponseFeatureRow, ResponsePrediction> _responseEngine;

    /// <summary>
    /// If the success predictor gives a probability above this threshold,
    /// the recommender will NOT output Abandon — it will pick the correct
    /// next protocol step instead. Default: 0.30 (30%).
    /// </summary>
    public float AbandonThreshold { get; set; } = 0.30f;

    /// <summary>
    /// Initialize the advisor by loading trained models from disk.
    /// </summary>
    /// <param name="successModelPath">Path to the success predictor .zip model</param>
    /// <param name="responseModelPath">Path to the response recommender .zip model</param>
    public QsoAdvisor(string successModelPath, string responseModelPath)
    {
        _mlContext = new MLContext();

        var successModel = _mlContext.Model.Load(successModelPath, out _);
        var responseModel = _mlContext.Model.Load(responseModelPath, out _);

        _successEngine = _mlContext.Model.CreatePredictionEngine<QsoFeatureRow, QsoSuccessPrediction>(successModel);
        _responseEngine = _mlContext.Model.CreatePredictionEngine<ResponseFeatureRow, ResponsePrediction>(responseModel);
    }

    /// <summary>
    /// Get a recommendation for the current QSO state.
    /// This is the main entry point for real-time use.
    /// </summary>
    public QsoRecommendation GetRecommendation(QsoContext context)
    {
        // Build feature row for success prediction
        var successFeatures = new QsoFeatureRow
        {
            Band = context.Band,
            HourUtc = context.HourUtc,
            CurrentStage = context.CurrentStage.ToString(),
            Snr = context.LastSnr,
            SnrTrend = context.SnrTrend,
            RetryCount = context.RetryCount,
            TimeSinceStart = context.TimeSinceStartSeconds,
            WaterfallDensity = context.WaterfallDensity,
            AvgBandSnr = context.AvgBandSnr,
            GridDistance = context.GridDistanceKm,
            IsCallingCQ = context.IsCallingCQ ? 1f : 0f,
            MessageGap = context.LastMessageGapSeconds,
            LastSentType = context.LastSentStage.ToString(),
            LastReceivedType = context.LastReceivedStage.ToString(),
            MessagesExchanged = context.MessagesExchanged
        };

        // Predict success probability
        var successPrediction = _successEngine.Predict(successFeatures);

        // Build feature row for response recommendation
        var responseFeatures = new ResponseFeatureRow
        {
            Band = successFeatures.Band,
            HourUtc = successFeatures.HourUtc,
            CurrentStage = successFeatures.CurrentStage,
            Snr = successFeatures.Snr,
            SnrTrend = successFeatures.SnrTrend,
            RetryCount = successFeatures.RetryCount,
            TimeSinceStart = successFeatures.TimeSinceStart,
            WaterfallDensity = successFeatures.WaterfallDensity,
            AvgBandSnr = successFeatures.AvgBandSnr,
            GridDistance = successFeatures.GridDistance,
            IsCallingCQ = successFeatures.IsCallingCQ,
            MessageGap = successFeatures.MessageGap,
            LastSentType = successFeatures.LastSentType,
            LastReceivedType = successFeatures.LastReceivedType,
            MessagesExchanged = successFeatures.MessagesExchanged,
            SuccessProbability = successPrediction.Probability
        };

        var responsePrediction = _responseEngine.Predict(responseFeatures);

        // Parse the action
        Enum.TryParse<ResponseAction>(responsePrediction.RecommendedAction, out var action);

        // Post-processing guard: override Abandon when success probability is above threshold
        // Only recommend Abandon when the success predictor agrees the QSO is likely to fail
        if (action == ResponseAction.Abandon && successPrediction.Probability >= AbandonThreshold)
        {
            // Success predictor says this QSO is viable — pick the next-best non-Abandon action
            action = GetNextProtocolStep(context.CurrentStage);
        }

        // Generate explanation
        string explanation = GenerateExplanation(context, successPrediction.Probability, action);

        return new QsoRecommendation
        {
            Action = action,
            SuccessProbability = successPrediction.Probability,
            Confidence = responsePrediction.Score?.Length > 0
                ? responsePrediction.Score.Max()
                : 0,
            Explanation = explanation,
            AllActionScores = GetActionScores(responsePrediction)
        };
    }

    /// <summary>
    /// Batch analysis: evaluate an entire log file and return insights.
    /// </summary>
    public LogInsights AnalyzeDecisionPoints(List<QsoFeatureRow> decisionPoints)
    {
        var insights = new LogInsights();
        int correctPredictions = 0;

        foreach (var dp in decisionPoints)
        {
            var prediction = _successEngine.Predict(dp);
            if (prediction.WillComplete == dp.QsoCompleted)
                correctPredictions++;

            if (prediction.WillComplete && !dp.QsoCompleted)
                insights.MissedOpportunities++;
            if (!prediction.WillComplete && dp.QsoCompleted)
                insights.UnexpectedSuccesses++;
        }

        insights.TotalDecisionPoints = decisionPoints.Count;
        insights.AccuracyPercent = decisionPoints.Count > 0
            ? 100.0f * correctPredictions / decisionPoints.Count
            : 0;

        return insights;
    }

    private string GenerateExplanation(QsoContext ctx, float successProb, ResponseAction action)
    {
        var parts = new List<string>();

        if (successProb >= 0.8f)
            parts.Add("High chance of completion");
        else if (successProb >= 0.5f)
            parts.Add("Moderate chance of completion");
        else if (successProb >= 0.2f)
            parts.Add("Low chance — consider retrying or switching");
        else
            parts.Add("Very low chance — recommend abandoning");

        if (ctx.LastSnr >= 0)
            parts.Add($"signal is good ({ctx.LastSnr:+0;-0} dB)");
        else if (ctx.LastSnr >= -10)
            parts.Add($"signal is moderate ({ctx.LastSnr:+0;-0} dB)");
        else
            parts.Add($"signal is weak ({ctx.LastSnr:+0;-0} dB)");

        if (ctx.RetryCount > 2)
            parts.Add($"already retried {ctx.RetryCount}x");

        return string.Join("; ", parts);
    }

    private Dictionary<ResponseAction, float> GetActionScores(ResponsePrediction prediction)
    {
        var result = new Dictionary<ResponseAction, float>();
        var actions = Enum.GetValues<ResponseAction>();

        if (prediction.Score != null)
        {
            for (int i = 0; i < Math.Min(prediction.Score.Length, actions.Length); i++)
            {
                result[actions[i]] = prediction.Score[i];
            }
        }

        return result;
    }

    /// <summary>
    /// Determine the correct next FT8 protocol step based on current stage.
    /// Used as fallback when Abandon is overridden by the success threshold.
    /// </summary>
    private static ResponseAction GetNextProtocolStep(QsoStage currentStage)
    {
        return currentStage switch
        {
            QsoStage.CQ => ResponseAction.SendGrid,      // heard CQ, respond with grid
            QsoStage.Grid => ResponseAction.SendReport,   // sent grid, expect/send report
            QsoStage.Report => ResponseAction.SendRReport, // got report, send R+report
            QsoStage.RReport => ResponseAction.SendRR73,   // got R+report, send RR73
            QsoStage.RR73 => ResponseAction.Send73,        // got RR73, send 73
            QsoStage.Done73 => ResponseAction.Send73,      // done
            _ => ResponseAction.RetrySame                  // unknown: retry
        };
    }

    public void Dispose()
    {
        _successEngine?.Dispose();
        _responseEngine?.Dispose();
    }
}

/// <summary>
/// Input context for a real-time QSO recommendation.
/// </summary>
public class QsoContext
{
    public string Band { get; set; } = "";
    public float HourUtc { get; set; }
    public QsoStage CurrentStage { get; set; }
    public float LastSnr { get; set; }
    public float SnrTrend { get; set; }
    public float RetryCount { get; set; }
    public float TimeSinceStartSeconds { get; set; }
    public float WaterfallDensity { get; set; }
    public float AvgBandSnr { get; set; }
    public float GridDistanceKm { get; set; }
    public bool IsCallingCQ { get; set; }
    public float LastMessageGapSeconds { get; set; }
    public QsoStage LastSentStage { get; set; }
    public QsoStage LastReceivedStage { get; set; }
    public float MessagesExchanged { get; set; }
    public string? PartnerCall { get; set; }
    public string? PartnerGrid { get; set; }
    public string? MyGrid { get; set; }
}

/// <summary>
/// The recommendation output from QsoAdvisor.
/// </summary>
public class QsoRecommendation
{
    public ResponseAction Action { get; set; }
    public float SuccessProbability { get; set; }
    public float Confidence { get; set; }
    public string Explanation { get; set; } = "";
    public Dictionary<ResponseAction, float> AllActionScores { get; set; } = new();
}

/// <summary>
/// Batch analysis results.
/// </summary>
public class LogInsights
{
    public int TotalDecisionPoints { get; set; }
    public float AccuracyPercent { get; set; }
    public int MissedOpportunities { get; set; }
    public int UnexpectedSuccesses { get; set; }
}
