using System.Diagnostics;
using Ft8Insights.Core.Features;
using Ft8Insights.Core.Models;
using Ft8Insights.Core.Parsing;
using Ft8Insights.ML.Inference;
using Ft8Insights.ML.Training;

const string DefaultMyCall = "WM8Q";
const string DefaultInputFile = "ALL.TXT";
const string SuccessModelPath = "models/success_predictor.zip";
const string ResponseModelPath = "models/response_recommender.zip";

if (args.Length == 0)
{
    PrintUsage();
    return;
}

switch (args[0].ToLower())
{
    case "train":
        Train(args);
        break;
    case "predict":
        Predict(args);
        break;
    case "analyze":
        Analyze(args);
        break;
    default:
        PrintUsage();
        break;
}

void PrintUsage()
{
    Console.WriteLine("FT8 Insights - QSO Response Optimizer");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  ft8insights train [--input ALL.TXT] [--call WM8Q]");
    Console.WriteLine("    Parse ALL.TXT, extract features, train models.");
    Console.WriteLine();
    Console.WriteLine("  ft8insights predict --band 14.074 --snr -5 --stage Report [--call WM8Q]");
    Console.WriteLine("    Get a response recommendation for the given QSO state.");
    Console.WriteLine();
    Console.WriteLine("  ft8insights analyze [--input ALL.TXT] [--call WM8Q]");
    Console.WriteLine("    Analyze the log and report insights.");
}

void Train(string[] args)
{
    var inputFile = GetArg(args, "--input") ?? DefaultInputFile;
    var myCall = GetArg(args, "--call") ?? DefaultMyCall;

    Console.WriteLine($"=== FT8 Insights Model Training ===");
    Console.WriteLine($"Input: {inputFile}");
    Console.WriteLine($"Callsign: {myCall}");
    Console.WriteLine();

    var sw = Stopwatch.StartNew();

    // Step 1: Parse ALL.TXT
    Console.WriteLine("[1/5] Parsing ALL.TXT...");
    var parser = new AllTxtParser();
    var allMessages = new List<Ft8Message>();
    foreach (var msg in parser.Parse(inputFile, lineNum =>
        Console.Write($"\r  Parsed {lineNum:N0} lines...")))
    {
        allMessages.Add(msg);
    }
    Console.WriteLine($"\r  Parsed {allMessages.Count:N0} valid messages in {sw.Elapsed.TotalSeconds:F1}s");

    // Step 2: Extract QSO sessions
    Console.WriteLine("\n[2/5] Extracting QSO sessions...");
    var extractor = new QsoSessionExtractor(myCall);
    var result = extractor.Extract(allMessages);

    var sessions = result.Sessions;
    var completed = sessions.Count(s => s.Completed);
    var failed = sessions.Count(s => !s.Completed && s.MessageCount >= 2);
    Console.WriteLine($"  Total sessions: {sessions.Count:N0}");
    Console.WriteLine($"  Completed QSOs: {completed:N0}");
    Console.WriteLine($"  Failed attempts (2+ msgs): {failed:N0}");

    // Filter to sessions with enough data
    var trainableSessions = sessions.Where(s => s.MessageCount >= 2).ToList();
    Console.WriteLine($"  Trainable sessions: {trainableSessions.Count:N0}");

    // Step 3: Extract features
    Console.WriteLine("\n[3/5] Extracting features...");
    var featureExtractor = new FeatureExtractor(result.WaterfallStats);

    var successFeatures = featureExtractor.ExtractSuccessFeatures(trainableSessions);
    Console.WriteLine($"  Success predictor rows: {successFeatures.Count:N0}");

    var responseFeatures = featureExtractor.ExtractResponseFeatures(trainableSessions);
    Console.WriteLine($"  Response recommender rows: {responseFeatures.Count:N0}");

    if (successFeatures.Count < 10)
    {
        Console.WriteLine("\n  ERROR: Not enough training data. Need at least 10 feature rows.");
        return;
    }

    // Step 4: Train models
    Console.WriteLine("\n[4/5] Training models...");
    var trainer = new ModelTrainer();

    Console.WriteLine("\n  --- Success Predictor ---");
    var (successModel, successMetrics) = trainer.TrainSuccessPredictor(successFeatures);
    Console.WriteLine($"  Accuracy:  {successMetrics.Accuracy:P2}");
    Console.WriteLine($"  AUC:       {successMetrics.AreaUnderRocCurve:F4}");
    Console.WriteLine($"  F1 Score:  {successMetrics.F1Score:F4}");
    Console.WriteLine($"  Precision: {successMetrics.PositivePrecision:P2}");
    Console.WriteLine($"  Recall:    {successMetrics.PositiveRecall:P2}");

    Console.WriteLine("\n  --- Response Recommender ---");
    var (responseModel, responseMetrics) = trainer.TrainResponseRecommender(responseFeatures);
    Console.WriteLine($"  Macro Accuracy:  {responseMetrics.MacroAccuracy:P2}");
    Console.WriteLine($"  Micro Accuracy:  {responseMetrics.MicroAccuracy:P2}");
    Console.WriteLine($"  Log Loss:        {responseMetrics.LogLoss:F4}");

    if (responseMetrics.PerClassLogLoss != null)
    {
        Console.WriteLine($"  Per-class log loss:");
        for (int i = 0; i < responseMetrics.PerClassLogLoss.Count; i++)
            Console.WriteLine($"    Class {i}: {responseMetrics.PerClassLogLoss[i]:F4}");
    }

    // Step 5: Save models
    Console.WriteLine("\n[5/5] Saving models...");
    trainer.SaveModel(successModel, trainer.GetSuccessSchema(successFeatures), SuccessModelPath);
    trainer.SaveModel(responseModel, trainer.GetResponseSchema(responseFeatures), ResponseModelPath);

    Console.WriteLine($"\nTraining complete in {sw.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine($"Models saved to: {SuccessModelPath}, {ResponseModelPath}");
}

void Predict(string[] args)
{
    if (!File.Exists(SuccessModelPath) || !File.Exists(ResponseModelPath))
    {
        Console.WriteLine("Models not found. Run 'train' first.");
        return;
    }

    var band = GetArg(args, "--band") ?? "14.074";
    var snr = float.Parse(GetArg(args, "--snr") ?? "-5");
    var stageStr = GetArg(args, "--stage") ?? "Grid";       //LastReceivedStage
    var hour = float.Parse(GetArg(args, "--hour") ?? DateTime.UtcNow.Hour.ToString());
    var retries = float.Parse(GetArg(args, "--retries") ?? "0");
    var myGrid = GetArg(args, "--mygrid") ?? "DN61";
    var partnerGrid = GetArg(args, "--grid") ?? "";
    //avt 2/13/26
    var waterfallDensity = float.Parse(GetArg(args, "--wfdensity") ?? "250");    //# of msgs per hour on the band
    var avgBandSnr = float.Parse(GetArg(args, "--avgsnr") ?? "-5");
    var lastSentStage = GetArg(args, "--sentstage") ?? "Grid";
    var lastMessageGapSeconds = float.Parse(GetArg(args, "--msggap") ?? "15");
    var elapsed = float.Parse(GetArg(args, "--elapsed") ?? "0");
    var timeSinceStartSeconds = elapsed >= 15 ? elapsed : retries * 15;
    var messagesExchanged = float.Parse(GetArg(args, "--msgcount") ?? "0"); //actual count of messages exchanged so far
    var isCallingCQ = (GetArg(args, "--iscq") ?? "false") == "true";        //qso initiated by me sending QSO, otherwise it's me responding to another station
    var snrTrend = float.Parse(GetArg(args, "--snrtrend") ?? "0");          //change in SNR from previous rec'd msg
    //avt 2/13/26

    Enum.TryParse<QsoStage>(stageStr, true, out var stage);
    Enum.TryParse<QsoStage>(lastSentStage, true, out var sentStage);

    float gridDist = 0;
    if (!string.IsNullOrEmpty(partnerGrid) && partnerGrid.Length >= 4)
        gridDist = FeatureExtractor.CalculateGridDistance(myGrid, partnerGrid);

    using var advisor = new QsoAdvisor(SuccessModelPath, ResponseModelPath);

    var context = new QsoContext
    {
        Band = band,
        HourUtc = hour,
        CurrentStage = stage,
        LastSnr = snr,
        SnrTrend = snrTrend,
        RetryCount = retries,
        TimeSinceStartSeconds = timeSinceStartSeconds,
        WaterfallDensity = waterfallDensity,
        AvgBandSnr = avgBandSnr,
        GridDistanceKm = gridDist,
        IsCallingCQ = isCallingCQ,
        LastMessageGapSeconds = lastMessageGapSeconds,
        LastSentStage = sentStage,
        LastReceivedStage = stage,
        MessagesExchanged = messagesExchanged > 0 ? messagesExchanged : 2 + retries,
        PartnerGrid = partnerGrid,
        MyGrid = myGrid
    };

    var recommendation = advisor.GetRecommendation(context);

    Console.WriteLine("=== QSO Response Recommendation ===");
    Console.WriteLine($"  Band:    {band} MHz");
    Console.WriteLine($"  SNR:     {snr:+0;-0} dB");
    Console.WriteLine($"  Stage:   {stage}");
    Console.WriteLine($"  Hour:    {hour:F0} UTC");
    Console.WriteLine($"  Retries: {retries:F0}");
    if (gridDist > 0)
        Console.WriteLine($"  Distance: {gridDist:F0} km ({myGrid} -> {partnerGrid})");
    Console.WriteLine();
    Console.WriteLine($"  RECOMMENDED ACTION: {recommendation.Action}");
    Console.WriteLine($"  Success Probability: {recommendation.SuccessProbability:P1}");
    Console.WriteLine($"  Confidence: {recommendation.Confidence:P1}");
    Console.WriteLine($"  Explanation: {recommendation.Explanation}");
    Console.WriteLine();

    if (recommendation.AllActionScores.Count > 0)
    {
        Console.WriteLine("  All action scores:");
        foreach (var (action, score) in recommendation.AllActionScores.OrderByDescending(x => x.Value))
            Console.WriteLine($"    {action,-15} {score:F3}");
    }
}

void Analyze(string[] args)
{
    var inputFile = GetArg(args, "--input") ?? DefaultInputFile;
    var myCall = GetArg(args, "--call") ?? DefaultMyCall;

    if (!File.Exists(SuccessModelPath) || !File.Exists(ResponseModelPath))
    {
        Console.WriteLine("Models not found. Run 'train' first.");
        return;
    }

    Console.WriteLine($"=== Analyzing {inputFile} for {myCall} ===");

    var parser = new AllTxtParser();
    var allMessages = parser.Parse(inputFile, lineNum =>
        Console.Write($"\r  Parsed {lineNum:N0} lines...")).ToList();
    Console.WriteLine($"\r  Parsed {allMessages.Count:N0} valid messages");

    var extractor = new QsoSessionExtractor(myCall);
    var result = extractor.Extract(allMessages);
    var sessions = result.Sessions.Where(s => s.MessageCount >= 2).ToList();

    var featureExtractor = new FeatureExtractor(result.WaterfallStats);
    var features = featureExtractor.ExtractSuccessFeatures(sessions);

    using var advisor = new QsoAdvisor(SuccessModelPath, ResponseModelPath);
    var insights = advisor.AnalyzeDecisionPoints(features);

    Console.WriteLine($"\n  Decision points analyzed: {insights.TotalDecisionPoints:N0}");
    Console.WriteLine($"  Model accuracy: {insights.AccuracyPercent:F1}%");
    Console.WriteLine($"  Missed opportunities: {insights.MissedOpportunities:N0}");
    Console.WriteLine($"  Unexpected successes: {insights.UnexpectedSuccesses:N0}");

    // Band/hour recommendations
    Console.WriteLine("\n  --- Optimal Bands by Hour (UTC) ---");
    var bandHourSuccess = new Dictionary<(string band, int hour), (int success, int total)>();

    foreach (var session in sessions)
    {
        if (session.Messages.Count == 0) continue;
        var band = session.Band;
        var hour = session.Messages[0].HourUtc;
        var key = (band, hour);
        if (!bandHourSuccess.ContainsKey(key))
            bandHourSuccess[key] = (0, 0);
        var (s, t) = bandHourSuccess[key];
        bandHourSuccess[key] = (s + (session.Completed ? 1 : 0), t + 1);
    }

    var hourGroups = bandHourSuccess
        .GroupBy(x => x.Key.hour)
        .OrderBy(g => g.Key);

    foreach (var hourGroup in hourGroups)
    {
        var bestBand = hourGroup
            .Where(x => x.Value.total >= 3)
            .OrderByDescending(x => (float)x.Value.success / x.Value.total)
            .FirstOrDefault();

        if (bestBand.Key != default)
        {
            var rate = 100f * bestBand.Value.success / bestBand.Value.total;
            Console.WriteLine($"    {hourGroup.Key:D2}:00 UTC -> {bestBand.Key.band} MHz ({rate:F0}% success, {bestBand.Value.total} QSOs)");
        }
    }
}

string? GetArg(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}
