using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Anomaly;
using Beacon.Core.Notifications;

namespace Beacon.Core.Services;

public class AnomalyDetectionService : IAnomalyDetectionService
{
    /// <summary>The longest look-back of a subscription's anomaly detection: a year.</summary>
    internal const int MaxLookbackDays = 365;

    private readonly IDbContextFactory<BeaconContext> _contextFactory;
    private readonly ILogger<AnomalyDetectionService> _logger;

    public AnomalyDetectionService(
        IDbContextFactory<BeaconContext> contextFactory,
        ILogger<AnomalyDetectionService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task<AnomalyEvaluationResult> EvaluateAnomalyAsync(
        int subscriptionId,
        int rowCount,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var config = await context.AnomalyConfigs
            .Where(x => x.SubscriptionId == subscriptionId && x.Enabled)
            .FirstOrDefaultAsync(cancellationToken);

        if (config == null)
        {
            return new AnomalyEvaluationResult
            {
                IsAnomaly = false,
                CurrentValue = rowCount,
                Explanation = "Anomaly detection not enabled for this subscription"
            };
        }

        var historicalMetrics = await GetHistoricalMetricsAsync(
            subscriptionId,
            config.LookbackDays,
            cancellationToken);

        if (historicalMetrics.Count < config.MinimumDataPoints)
        {
            return new AnomalyEvaluationResult
            {
                IsAnomaly = false,
                CurrentValue = rowCount,
                Explanation = $"Not enough historical data (need {config.MinimumDataPoints}, have {historicalMetrics.Count}). Building baseline...",
                HistoricalDataPoints = historicalMetrics.Count
            };
        }

        return config.DetectionMethod switch
        {
            AnomalyDetectionMethod.StandardDeviation => EvaluateStandardDeviation(rowCount, historicalMetrics, config),
            AnomalyDetectionMethod.IQR => EvaluateIQR(rowCount, historicalMetrics, config),
            AnomalyDetectionMethod.PercentageChange => EvaluatePercentageChange(rowCount, historicalMetrics, config),
            _ => throw new ArgumentException($"Unknown detection method: {config.DetectionMethod}")
        };
    }

    public async Task StoreBaselineAsync(
        int subscriptionId,
        decimal metricValue,
        DateTime executionTime,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var baseline = new AnomalyBaseline
        {
            SubscriptionId = subscriptionId,
            ExecutionTime = executionTime,
            MetricValue = metricValue
        };

        context.AnomalyBaselines.Add(baseline);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<decimal>> GetHistoricalMetricsAsync(
        int subscriptionId,
        int lookbackDays,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var cutoffDate = DateTime.UtcNow.AddDays(-lookbackDays);

        return await context.AnomalyBaselines
            .Where(x => x.SubscriptionId == subscriptionId && x.ExecutionTime >= cutoffDate)
            .OrderBy(x => x.ExecutionTime)
            .Select(x => x.MetricValue)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> RecordAnomalyEventAsync(
        int subscriptionId,
        AnomalyEvaluationResult evaluation,
        int? notificationId = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var anomalyEvent = new AnomalyEvent
        {
            SubscriptionId = subscriptionId,
            NotificationId = notificationId,
            DetectedTime = DateTime.UtcNow,
            CurrentValue = evaluation.CurrentValue,
            BaselineMean = evaluation.BaselineMean,
            BaselineStdDev = evaluation.BaselineStdDev,
            ZScore = evaluation.ZScore,
            Severity = evaluation.Severity,
            Explanation = evaluation.Explanation
        };

        context.AnomalyEvents.Add(anomalyEvent);
        await context.SaveChangesAsync(cancellationToken);

        return anomalyEvent.Id;
    }

    public async Task<AnomalyConfigData?> GetAnomalyConfigAsync(
        int subscriptionId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.AnomalyConfigs
            .Where(x => x.SubscriptionId == subscriptionId)
            .Select(x => new AnomalyConfigData
            {
                Id = x.Id,
                SubscriptionId = x.SubscriptionId,
                Enabled = x.Enabled,
                DetectionMethod = x.DetectionMethod,
                Sensitivity = x.Sensitivity,
                LookbackDays = x.LookbackDays,
                AlertOnIncrease = x.AlertOnIncrease,
                AlertOnDecrease = x.AlertOnDecrease,
                MinimumDataPoints = x.MinimumDataPoints
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<int> SaveAnomalyConfigAsync(
        AnomalyConfigData config,
        CancellationToken cancellationToken = default)
    {
        EnsureValid(config);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var existing = await context.AnomalyConfigs
            .Where(x => x.SubscriptionId == config.SubscriptionId)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing != null)
        {
            // Update existing configuration
            existing.Enabled = config.Enabled;
            existing.DetectionMethod = config.DetectionMethod;
            existing.Sensitivity = config.Sensitivity;
            existing.LookbackDays = config.LookbackDays;
            existing.AlertOnIncrease = config.AlertOnIncrease;
            existing.AlertOnDecrease = config.AlertOnDecrease;
            existing.MinimumDataPoints = config.MinimumDataPoints;

            await context.SaveChangesAsync(cancellationToken);

            return existing.Id;
        }

        // Create new configuration
        var newConfig = new AnomalyConfig
        {
            SubscriptionId = config.SubscriptionId,
            Enabled = config.Enabled,
            DetectionMethod = config.DetectionMethod,
            Sensitivity = config.Sensitivity,
            LookbackDays = config.LookbackDays,
            AlertOnIncrease = config.AlertOnIncrease,
            AlertOnDecrease = config.AlertOnDecrease,
            MinimumDataPoints = config.MinimumDataPoints
        };

        context.AnomalyConfigs.Add(newConfig);
        await context.SaveChangesAsync(cancellationToken);

        // EF populates the generated key on SaveChanges — no re-query needed
        return newConfig.Id;
    }

    /// <summary>
    /// Refuses (<see cref="InvalidOperationException"/>) anomaly settings out of range: a look-back of 1 to
    /// <see cref="MaxLookbackDays"/> days and at least one data point before detection alerts.
    /// </summary>
    internal static void EnsureValid(AnomalyConfigData config)
    {
        if (config.LookbackDays is < 1 or > MaxLookbackDays)
        {
            throw new InvalidOperationException($"Anomaly detection looks back between 1 and {MaxLookbackDays} days.");
        }

        if (!Enum.IsDefined(config.DetectionMethod))
        {
            throw new InvalidOperationException("The anomaly detection method is not a known method.");
        }

        if (!Enum.IsDefined(config.Sensitivity))
        {
            throw new InvalidOperationException("The anomaly sensitivity is not a known level.");
        }

        if (config.MinimumDataPoints < 1)
        {
            throw new InvalidOperationException("Anomaly detection needs at least 1 data point before it alerts.");
        }
    }

    /// <summary>
    /// Adds <paramref name="config"/> for <paramref name="subscription"/>, a new subscription, to <paramref name="context"/>:
    /// the caller's save stores both in one unit of work, the configuration's key taken from the subscription's.
    /// </summary>
    internal static void StageForNewSubscription(BeaconContext context, Subscription subscription, AnomalyConfigData config)
    {
        EnsureValid(config);

        context.AnomalyConfigs.Add(new AnomalyConfig
        {
            SubscriptionId = subscription.Id,
            Subscription = subscription,
            Enabled = config.Enabled,
            DetectionMethod = config.DetectionMethod,
            Sensitivity = config.Sensitivity,
            LookbackDays = config.LookbackDays,
            AlertOnIncrease = config.AlertOnIncrease,
            AlertOnDecrease = config.AlertOnDecrease,
            MinimumDataPoints = config.MinimumDataPoints
        });
    }

    // lookbackDays is clamped to 1..MaxChartDays: a smaller value reads one day, a larger one is cut to a year.
    private const int MaxChartDays = 365;

    public async Task<AnomalyChartData> GetAnomalyChartDataAsync(
        int subscriptionId,
        int lookbackDays,
        StoredRunScope runScope,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var config = await context.AnomalyConfigs
            .Where(x => x.SubscriptionId == subscriptionId && x.Enabled)
            .FirstOrDefaultAsync(cancellationToken);

        if (config == null)
        {
            // No anomaly detection configured - return empty chart data
            return new AnomalyChartData
            {
                HasAnomalyDetection = false
            };
        }

        // The window is bounded: an unbounded one would load every stored run of the subscription.
        var cutoffDate = DateTime.UtcNow.AddDays(-Math.Clamp(lookbackDays, 1, MaxChartDays));

        // Get query execution history with result counts: the stored runs the caller may read (StoredRunAccess)
        var executionHistory = await context.QueryExecutionHistory
            .Where(x => x.SubscriptionId == subscriptionId && x.CreatedTime >= cutoffDate)
            .WhereReadableWithin(context, runScope)
            .OrderBy(x => x.CreatedTime)
            .Select(x => new
            {
                x.Id,
                x.CreatedTime,
                x.ResultCount,
                x.NotificationStatus
            })
            .ToListAsync(cancellationToken);

        // Get anomaly events in the same period
        var anomalyEvents = await context.AnomalyEvents
            .Where(x => x.SubscriptionId == subscriptionId && x.DetectedTime >= cutoffDate)
            .OrderBy(x => x.DetectedTime)
            .Select(x => new
            {
                x.DetectedTime,
                x.CurrentValue,
                x.Severity
            })
            .ToListAsync(cancellationToken);

        // Get historical metrics for baseline calculation
        var historicalMetrics = await GetHistoricalMetricsAsync(subscriptionId, config.LookbackDays, cancellationToken);

        // Calculate baseline and thresholds
        (var baselineMean, var upperThreshold, var lowerThreshold) =
            historicalMetrics.Count >= config.MinimumDataPoints
                ? CalculateThresholds(historicalMetrics, config)
                : (null, null, null);

        // Both lists are ordered by time, so the first event within a minute of a run is found with one forward pass.
        var dataPoints = new List<AnomalyChartPoint>(executionHistory.Count);
        var firstCandidate = 0;

        foreach (var execution in executionHistory)
        {
            while (firstCandidate < anomalyEvents.Count
                && (anomalyEvents[firstCandidate].DetectedTime - execution.CreatedTime).TotalMinutes <= -1)
            {
                firstCandidate++;
            }

            var anomalyEvent = firstCandidate < anomalyEvents.Count
                && (anomalyEvents[firstCandidate].DetectedTime - execution.CreatedTime).TotalMinutes < 1
                    ? anomalyEvents[firstCandidate]
                    : null;

            dataPoints.Add(new AnomalyChartPoint
            {
                DateTime = execution.CreatedTime,
                ResultCount = execution.ResultCount,
                IsAnomaly = anomalyEvent != null,
                NotificationSent = execution.NotificationStatus == NotificationStatus.NotificationSent,
                AnomalySeverity = anomalyEvent?.Severity,
                QueryExecutionHistoryId = execution.Id
            });
        }

        return new AnomalyChartData
        {
            DataPoints = dataPoints,
            BaselineMean = baselineMean,
            UpperThreshold = upperThreshold,
            LowerThreshold = lowerThreshold,
            HasAnomalyDetection = true,
            DetectionMethod = config.DetectionMethod.ToString(),
            Sensitivity = config.Sensitivity.ToString()
        };
    }

    private AnomalyEvaluationResult EvaluateStandardDeviation(
        decimal currentValue,
        List<decimal> historicalMetrics,
        AnomalyConfig config)
    {
        var mean = historicalMetrics.Average();
        var variance = historicalMetrics.Sum(x => (x - mean) * (x - mean)) / historicalMetrics.Count;
        var stdDev = (decimal)Math.Sqrt((double)variance);

        var zScore = stdDev == 0 ? 0 : (currentValue - mean) / stdDev;
        var threshold = GetThresholdForSensitivity(config.Sensitivity);
        var isAnomaly = Math.Abs(zScore) > threshold && ShouldAlert(currentValue > mean, config);

        return new AnomalyEvaluationResult
        {
            IsAnomaly = isAnomaly,
            CurrentValue = currentValue,
            BaselineMean = mean,
            BaselineStdDev = stdDev,
            ZScore = zScore,
            Severity = CalculateSeverity(Math.Abs(zScore)),
            Explanation = GenerateStandardDeviationExplanation(currentValue, mean, stdDev, zScore, isAnomaly),
            HistoricalDataPoints = historicalMetrics.Count
        };
    }

    private AnomalyEvaluationResult EvaluateIQR(
        decimal currentValue,
        List<decimal> historicalMetrics,
        AnomalyConfig config)
    {
        var sorted = historicalMetrics.OrderBy(x => x).ToList();
        var q1Index = (int)(sorted.Count * 0.25);
        var q3Index = (int)(sorted.Count * 0.75);
        var q1 = sorted[q1Index];
        var q3 = sorted[q3Index];
        var iqr = q3 - q1;

        var lowerBound = q1 - 1.5m * iqr;
        var upperBound = q3 + 1.5m * iqr;
        var isOutOfBounds = currentValue < lowerBound || currentValue > upperBound;
        var isAnomaly = isOutOfBounds && ShouldAlert(currentValue > upperBound, config);

        return new AnomalyEvaluationResult
        {
            IsAnomaly = isAnomaly,
            CurrentValue = currentValue,
            BaselineMean = historicalMetrics.Average(),
            Severity = CalculateSeverityIQR(currentValue, lowerBound, upperBound, iqr),
            Explanation = GenerateIQRExplanation(currentValue, q1, q3, lowerBound, upperBound, isAnomaly),
            HistoricalDataPoints = historicalMetrics.Count
        };
    }

    private AnomalyEvaluationResult EvaluatePercentageChange(
        decimal currentValue,
        List<decimal> historicalMetrics,
        AnomalyConfig config)
    {
        var baseline = historicalMetrics.Average();

        if (baseline == 0)
        {
            return new AnomalyEvaluationResult
            {
                IsAnomaly = currentValue != 0,
                CurrentValue = currentValue,
                BaselineMean = baseline,
                Severity = currentValue != 0 ? "High" : "Low",
                Explanation = currentValue != 0
                    ? $"Current: {currentValue:N0}, Baseline: 0 (infinite change)"
                    : "Current: 0, Baseline: 0 (no change)",
                HistoricalDataPoints = historicalMetrics.Count
            };
        }

        var percentChange = Math.Abs((currentValue - baseline) / baseline);
        var thresholdPercent = GetPercentageThresholdForSensitivity(config.Sensitivity);
        var isAnomaly = percentChange > thresholdPercent && ShouldAlert(currentValue > baseline, config);

        return new AnomalyEvaluationResult
        {
            IsAnomaly = isAnomaly,
            CurrentValue = currentValue,
            BaselineMean = baseline,
            Severity = CalculateSeverityPercentage(percentChange),
            Explanation = GeneratePercentageExplanation(currentValue, baseline, percentChange, isAnomaly),
            HistoricalDataPoints = historicalMetrics.Count
        };
    }

    private bool ShouldAlert(bool isIncrease, AnomalyConfig config) =>
        isIncrease ? config.AlertOnIncrease : config.AlertOnDecrease;

    private (decimal? mean, decimal? upper, decimal? lower) CalculateThresholds(
        List<decimal> metrics,
        AnomalyConfig config)
    {
        var mean = metrics.Average();
        decimal? upper = null;
        decimal? lower = null;

        switch (config.DetectionMethod)
        {
            case AnomalyDetectionMethod.StandardDeviation:
                var variance = metrics.Sum(x => (x - mean) * (x - mean)) / metrics.Count;
                var stdDev = (decimal)Math.Sqrt((double)variance);
                var threshold = GetThresholdForSensitivity(config.Sensitivity);
                if (config.AlertOnIncrease) upper = mean + (threshold * stdDev);
                if (config.AlertOnDecrease) lower = mean - (threshold * stdDev);
                break;

            case AnomalyDetectionMethod.IQR:
                var sorted = metrics.OrderBy(x => x).ToList();
                var q1 = sorted[(int)(sorted.Count * 0.25)];
                var q3 = sorted[(int)(sorted.Count * 0.75)];
                var iqr = q3 - q1;
                if (config.AlertOnIncrease) upper = q3 + 1.5m * iqr;
                if (config.AlertOnDecrease) lower = q1 - 1.5m * iqr;
                break;

            case AnomalyDetectionMethod.PercentageChange:
                var percentThreshold = GetPercentageThresholdForSensitivity(config.Sensitivity);
                if (config.AlertOnIncrease) upper = mean * (1 + percentThreshold);
                if (config.AlertOnDecrease) lower = mean * (1 - percentThreshold);
                break;
        }

        return (mean, upper, lower);
    }

    private decimal GetThresholdForSensitivity(AnomalySensitivity sensitivity)
    {
        return sensitivity switch
        {
            AnomalySensitivity.High => 1.5m,    // More alerts
            AnomalySensitivity.Medium => 2.0m,   // Balanced
            AnomalySensitivity.Low => 3.0m,      // Fewer alerts
            _ => 2.0m
        };
    }

    private decimal GetPercentageThresholdForSensitivity(AnomalySensitivity sensitivity)
    {
        return sensitivity switch
        {
            AnomalySensitivity.High => 0.15m,    // 15% change
            AnomalySensitivity.Medium => 0.25m,   // 25% change
            AnomalySensitivity.Low => 0.40m,      // 40% change
            _ => 0.25m
        };
    }

    private string CalculateSeverity(decimal absZScore)
    {
        return absZScore switch
        {
            >= 4.0m => "Critical",
            >= 3.0m => "High",
            >= 2.0m => "Medium",
            _ => "Low"
        };
    }

    private string CalculateSeverityIQR(decimal current, decimal lower, decimal upper, decimal iqr)
    {
        var deviationMultiple = current < lower
            ? (lower - current) / (iqr == 0 ? 1 : iqr)
            : (current - upper) / (iqr == 0 ? 1 : iqr);

        return deviationMultiple switch
        {
            >= 3.0m => "Critical",
            >= 2.0m => "High",
            >= 1.0m => "Medium",
            _ => "Low"
        };
    }

    private string CalculateSeverityPercentage(decimal percentChange)
    {
        return percentChange switch
        {
            >= 1.0m => "Critical",  // 100%+ change
            >= 0.5m => "High",       // 50%+ change
            >= 0.25m => "Medium",    // 25%+ change
            _ => "Low"
        };
    }

    private string GenerateStandardDeviationExplanation(
        decimal current,
        decimal mean,
        decimal stdDev,
        decimal zScore,
        bool isAnomaly)
    {
        var direction = zScore > 0 ? "above" : "below";
        var status = isAnomaly ? "ANOMALY DETECTED" : "Within normal range";

        return $"{status}: Current: {current:N0}, Expected: {mean:N0}±{stdDev:N0}, " +
               $"Z-Score: {Math.Abs(zScore):N2}σ {direction} baseline";
    }

    private string GenerateIQRExplanation(
        decimal current,
        decimal q1,
        decimal q3,
        decimal lower,
        decimal upper,
        bool isAnomaly)
    {
        var status = isAnomaly ? "ANOMALY DETECTED" : "Within normal range";
        return $"{status}: Current: {current:N0}, Expected range: {lower:N0} to {upper:N0} " +
               $"(Q1: {q1:N0}, Q3: {q3:N0})";
    }

    private string GeneratePercentageExplanation(
        decimal current,
        decimal baseline,
        decimal percentChange,
        bool isAnomaly)
    {
        var direction = current > baseline ? "increase" : "decrease";
        var status = isAnomaly ? "ANOMALY DETECTED" : "Within normal range";

        return $"{status}: Current: {current:N0}, Baseline: {baseline:N0}, " +
               $"{percentChange:P0} {direction}";
    }
}
