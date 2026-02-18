using Microsoft.ML.Data;

namespace Ft8Insights.ML.Models;

/// <summary>
/// Prediction output for the success predictor.
/// </summary>
public class QsoSuccessPrediction
{
    [ColumnName("PredictedLabel")]
    public bool WillComplete { get; set; }

    public float Probability { get; set; }
    public float Score { get; set; }
}

/// <summary>
/// Prediction output for the response recommender.
/// </summary>
public class ResponsePrediction
{
    [ColumnName("PredictedLabel")]
    public string RecommendedAction { get; set; } = "";

    public float[] Score { get; set; } = Array.Empty<float>();
}
