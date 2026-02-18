# FT8 QSO Response Optimizer — Implementation Plan

## Problem Statement

Given the FT8 message flow in ALL.TXT (10.16M lines, 160K+ mentioning WM8Q), build an ML model that recommends optimal responses to maximize successful QSO completion. The solution must be callable from C#.

## Key Data Insights (from exploration)

- **1,626 completed QSOs**, 453 failed (78% success rate for attempts with 2+ messages)
- Failed QSOs most often stall at **GRID stage** (251) or **REPORT stage** (127)
- Band success rates vary dramatically: 18.100 MHz = 94.7%, 21.074 MHz = 1.6%
- Avg SNR in failed QSOs (8.7 dB) is *higher* than completed (5.9 dB) — signal strength isn't the bottleneck; **strategy is**
- FT8 has a rigid state machine: CQ → GRID → REPORT → R_REPORT → RR73 → 73

## Architecture: Pure C# with ML.NET

No Python dependency. Everything in C# using Microsoft.ML (ML.NET).

```
ft8_insights/
├── Ft8Insights.sln
├── src/
│   ├── Ft8Insights.Core/           # Data models, parser, feature extraction
│   │   ├── Models/
│   │   │   ├── Ft8Message.cs       # Parsed FT8 message
│   │   │   ├── QsoSession.cs       # Complete QSO session (sequence of messages)
│   │   │   ├── QsoState.cs         # Enum: CQ, Grid, Report, RReport, RR73, Done
│   │   │   └── QsoFeatures.cs      # Feature vector for ML input
│   │   ├── Parsing/
│   │   │   └── AllTxtParser.cs     # Parse ALL.TXT into structured messages
│   │   ├── Features/
│   │   │   ├── QsoSessionExtractor.cs  # Group messages into QSO sessions
│   │   │   └── FeatureExtractor.cs     # Compute ML features from sessions
│   │   └── Ft8Insights.Core.csproj
│   │
│   ├── Ft8Insights.ML/             # ML training and inference
│   │   ├── Training/
│   │   │   └── ModelTrainer.cs     # Train both models using ML.NET
│   │   ├── Inference/
│   │   │   └── QsoAdvisor.cs       # Main API: "given state, recommend action"
│   │   ├── Models/
│   │   │   ├── QsoPrediction.cs    # Prediction output types
│   │   │   └── ResponseRecommendation.cs
│   │   └── Ft8Insights.ML.csproj
│   │
│   └── Ft8Insights.Cli/            # Console app for training + demo
│       ├── Program.cs
│       └── Ft8Insights.Cli.csproj
│
└── models/                          # Saved trained models (.zip)
```

## ML Model Design

### Model 1: QSO Success Predictor (Binary Classification)

**Question**: Given the current state of a QSO attempt, will it complete successfully?

**Features** (per decision point):
| Feature | Type | Description |
|---------|------|-------------|
| `QsoState` | Categorical | Current protocol stage (CQ/Grid/Report/RReport/RR73) |
| `Band` | Categorical | Frequency band (14.074, 7.074, etc.) |
| `HourUtc` | Numeric | Hour of day (0-23) |
| `Snr` | Numeric | Most recent SNR from partner |
| `SnrTrend` | Numeric | Change in SNR over last 2-3 messages |
| `RetryCount` | Numeric | Times we've repeated the same message |
| `TimeSinceStart` | Numeric | Seconds since first message in this QSO |
| `WaterfallDensity` | Numeric | How many other stations active in this time slot |
| `AvgBandSnr` | Numeric | Average SNR on this band in this hour (propagation proxy) |
| `PartnerGridDistance` | Numeric | Estimated km distance based on grid squares |
| `IsCallingCQ` | Bool | Are we the CQ caller or responder? |
| `MessageGap` | Numeric | Time gap between last two messages (detects fading) |

**Target**: `QsoCompleted` (bool)

**Algorithm**: FastTree (gradient boosted decision trees) — best for tabular data in ML.NET, fast training, interpretable.

### Model 2: Response Recommender (Multiclass Classification)

**Question**: What is the optimal next action?

**Actions** (output classes):
1. `SendGrid` — Send grid square (initial response to CQ or repeat)
2. `SendReport` — Send signal report
3. `SendRReport` — Send roger + report (R+nn)
4. `SendRR73` — Send RR73/RRR (roger roger, goodbye)
5. `Send73` — Send 73 (final goodbye)
6. `RetrySame` — Repeat the last message
7. `Abandon` — Stop this QSO attempt (partner not responding)
8. `SwitchBand` — Abandon and try a different band

**Features**: Same as Model 1, plus:
| Feature | Type | Description |
|---------|------|-------------|
| `LastSentType` | Categorical | What we last transmitted |
| `LastReceivedType` | Categorical | What partner last sent |
| `SuccessProbability` | Numeric | Output from Model 1 (chained) |

**Algorithm**: FastTree multiclass — same benefits, handles the action space well.

### Training Strategy

1. **Parse ALL.TXT** → extract all 10M messages into structured objects
2. **Group into QSO sessions** → identify WM8Q QSO attempts (start: CQ or first GRID, end: 73/RR73 or timeout)
3. **Label each decision point** within a session:
   - For completed QSOs: the action taken was "correct" (positive label)
   - For failed QSOs: the action taken was "incorrect" at the failure point
4. **Generate negative examples**: At each step, also sample what *would* have happened with alternative actions (using completed QSOs as counterfactuals)
5. **Split 80/20** train/test
6. **Train both models** and evaluate

### Waterfall Context Feature Engineering

The 10M non-WM8Q lines provide crucial context:
- **Band congestion**: Count messages per 15-second slot per band → feature
- **Propagation conditions**: Average SNR per band per hour → feature
- **Activity level**: Total stations heard → feature

This turns the "background noise" of 10M lines into valuable signal.

## C# API (How to Call It)

```csharp
// Load trained models
var advisor = new QsoAdvisor("models/success_predictor.zip", "models/response_recommender.zip");

// During a QSO, ask for advice
var state = new QsoState
{
    Band = "14.074",
    HourUtc = 22,
    CurrentStage = QsoStage.Report,
    LastSnr = -12,
    RetryCount = 1,
    TimeSinceStartSeconds = 45,
    WaterfallDensity = 35,
    PartnerCall = "DL1ABC",
    PartnerGrid = "JN49",
    MyGrid = "DN61"
};

// Get recommendation
QsoRecommendation result = advisor.GetRecommendation(state);
// result.Action = ResponseAction.SendRReport
// result.SuccessProbability = 0.82
// result.Confidence = 0.91
// result.Explanation = "Strong signal, standard progression, 82% chance of completion"

// Batch analysis: score an entire ALL.TXT file
var insights = advisor.AnalyzeLog("ALL.TXT");
// insights.TotalQsos, insights.OptimalBandByHour, insights.MissedOpportunities, etc.
```

## Implementation Steps

1. **Create solution and project structure** (dotnet new)
2. **Implement `AllTxtParser`** — parse ALL.TXT handling both formats + Windows line endings
3. **Implement `QsoSessionExtractor`** — group parsed messages into QSO sessions with outcome labels
4. **Implement `FeatureExtractor`** — compute all features from sessions + waterfall context
5. **Implement `ModelTrainer`** — ML.NET pipeline: data load → feature transform → FastTree train → evaluate → save
6. **Implement `QsoAdvisor`** — load models, expose prediction API
7. **Implement CLI** — train command + interactive demo
8. **Train and evaluate** on the actual ALL.TXT data

## NuGet Packages Required

- `Microsoft.ML` (core ML.NET)
- `Microsoft.ML.FastTree` (gradient boosted trees)

## Estimated Deliverables

- Full C# solution, buildable with `dotnet build`
- Training via `dotnet run --project src/Ft8Insights.Cli -- train --input ALL.TXT`
- Demo via `dotnet run --project src/Ft8Insights.Cli -- predict`
- `QsoAdvisor` class with clean API for integration into any C# application
