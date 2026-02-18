using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers.FastTree;
using Ft8Insights.Core.Models;

namespace Ft8Insights.ML.Training;

/// <summary>
/// Trains both the QSO Success Predictor and Response Recommender models
/// using ML.NET FastTree (gradient boosted decision trees).
/// </summary>
public class ModelTrainer
{
    private readonly MLContext _mlContext;

    public ModelTrainer(int? seed = 42)
    {
        _mlContext = new MLContext(seed);
    }

    /// <summary>
    /// Train the QSO success prediction model (binary classification).
    /// Returns the trained model and evaluation metrics.
    /// </summary>
    public (ITransformer model, BinaryClassificationMetrics metrics) TrainSuccessPredictor(
        List<QsoFeatureRow> data)
    {
        Console.WriteLine($"  Training success predictor on {data.Count:N0} rows...");

        var dataView = _mlContext.Data.LoadFromEnumerable(data);
        var split = _mlContext.Data.TrainTestSplit(dataView, testFraction: 0.2);

        // Rename QsoCompleted -> Label for ML.NET convention
        var pipeline = _mlContext.Transforms.CopyColumns("Label", "QsoCompleted")
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("BandEncoded", "Band"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("StageEncoded", "CurrentStage"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("LastSentEncoded", "LastSentType"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("LastRecvEncoded", "LastReceivedType"))
            .Append(_mlContext.Transforms.Concatenate("Features",
                "BandEncoded", "StageEncoded", "LastSentEncoded", "LastRecvEncoded",
                "HourUtc", "Snr", "SnrTrend", "RetryCount",
                "TimeSinceStart", "WaterfallDensity", "AvgBandSnr",
                "GridDistance", "IsCallingCQ", "MessageGap", "MessagesExchanged"))
            .Append(_mlContext.BinaryClassification.Trainers.FastTree(
                new FastTreeBinaryTrainer.Options
                {
                    NumberOfLeaves = 31,
                    MinimumExampleCountPerLeaf = 10,
                    NumberOfTrees = 100,
                    LearningRate = 0.1,
                    FeatureColumnName = "Features",
                    LabelColumnName = "Label"
                }));

        Console.WriteLine("  Fitting model...");
        var model = pipeline.Fit(split.TrainSet);

        Console.WriteLine("  Evaluating...");
        var predictions = model.Transform(split.TestSet);
        var metrics = _mlContext.BinaryClassification.Evaluate(predictions);

        return (model, metrics);
    }

    /// <summary>
    /// Train the response recommender model (multiclass classification).
    /// </summary>
    public (ITransformer model, MulticlassClassificationMetrics metrics) TrainResponseRecommender(
        List<ResponseFeatureRow> data)
    {
        Console.WriteLine($"  Training response recommender on {data.Count:N0} rows...");

        var dataView = _mlContext.Data.LoadFromEnumerable(data);
        var split = _mlContext.Data.TrainTestSplit(dataView, testFraction: 0.2);

        // Convert string RecommendedAction -> key Label for multiclass
        var pipeline = _mlContext.Transforms.Conversion.MapValueToKey("Label", "RecommendedAction")
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("BandEncoded", "Band"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("StageEncoded", "CurrentStage"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("LastSentEncoded", "LastSentType"))
            .Append(_mlContext.Transforms.Categorical.OneHotEncoding("LastRecvEncoded", "LastReceivedType"))
            .Append(_mlContext.Transforms.Concatenate("Features",
                "BandEncoded", "StageEncoded", "LastSentEncoded", "LastRecvEncoded",
                "HourUtc", "Snr", "SnrTrend", "RetryCount",
                "TimeSinceStart", "WaterfallDensity", "AvgBandSnr",
                "GridDistance", "IsCallingCQ", "MessageGap", "MessagesExchanged",
                "SuccessProbability"))
            .Append(_mlContext.MulticlassClassification.Trainers.OneVersusAll(
                _mlContext.BinaryClassification.Trainers.FastTree(
                    new FastTreeBinaryTrainer.Options
                    {
                        NumberOfLeaves = 31,
                        MinimumExampleCountPerLeaf = 5,
                        NumberOfTrees = 100,
                        LearningRate = 0.1
                    })))
            .Append(_mlContext.Transforms.Conversion.MapKeyToValue("PredictedLabel"));

        Console.WriteLine("  Fitting model...");
        var model = pipeline.Fit(split.TrainSet);

        Console.WriteLine("  Evaluating...");
        var predictions = model.Transform(split.TestSet);
        var metrics = _mlContext.MulticlassClassification.Evaluate(predictions);

        return (model, metrics);
    }

    /// <summary>
    /// Save a trained model to disk.
    /// </summary>
    public void SaveModel(ITransformer model, DataViewSchema schema, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _mlContext.Model.Save(model, schema, path);
        Console.WriteLine($"  Model saved to {path}");
    }

    /// <summary>
    /// Get the schema for success predictor data.
    /// </summary>
    public DataViewSchema GetSuccessSchema(List<QsoFeatureRow> data)
    {
        return _mlContext.Data.LoadFromEnumerable(data).Schema;
    }

    /// <summary>
    /// Get the schema for response recommender data.
    /// </summary>
    public DataViewSchema GetResponseSchema(List<ResponseFeatureRow> data)
    {
        return _mlContext.Data.LoadFromEnumerable(data).Schema;
    }
}
