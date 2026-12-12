using System.IO;
using Atlas.Models;

namespace Atlas.Services;

internal sealed record TargetClick(int Point, int Round, double Elapsed, double X, double Y);

internal sealed record PointError(int Point, int Clicks, int ValidTrials, int Samples,
    double? DeltaX, double? DeltaY, double? Distance);

internal static class GazeValidation
{
    internal const int PointCount = 9;
    internal const int Rounds = 3;
    internal const string ClickFile = "atlas-gaze-validation-clicks.json";

    internal static PointError[] Compare(Session session, IEnumerable<TargetClick> clicks, List<RecordedEvent> gaze)
    {
        var trials = clicks.ToLookup(click => click.Point);
        return Enumerable.Range(1, PointCount).Select(point =>
        {
            var estimates = new List<(double X, double Y)>();
            int sampleCount = 0;
            foreach (var trial in trials[point])
            {
                double clickTime = trial.Elapsed - session.VideoOffset;
                var samples = gaze.Where(g => g.Time >= clickTime - .5 && g.Time <= clickTime).ToArray();
                sampleCount += samples.Length;
                if (samples.Length < 3) continue;
                estimates.Add((Median(samples.Select(g => g.X)) - trial.X, Median(samples.Select(g => g.Y)) - trial.Y));
            }
            return estimates.Count == 0 ? new PointError(point, trials[point].Count(), 0, sampleCount, null, null, null)
                : new PointError(point, trials[point].Count(), estimates.Count, sampleCount,
                    Median(estimates.Select(e => e.X)), Median(estimates.Select(e => e.Y)),
                    Median(estimates.Select(e => Math.Sqrt(e.X * e.X + e.Y * e.Y))));
        }).ToArray();
    }

    private static double Median(IEnumerable<double> input)
    {
        var sorted = input.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    internal static void Export(string path, IEnumerable<PointError> results)
    {
        using var csv = new StreamWriter(path);
        csv.WriteLine("point,clicks,valid_trials,valid_samples,median_gaze_minus_click_x_px,median_gaze_minus_click_y_px,median_distance_px");
        foreach (var row in results)
            csv.WriteLine(FormattableString.Invariant(
                $"{row.Point},{row.Clicks},{row.ValidTrials},{row.Samples},{row.DeltaX:F2},{row.DeltaY:F2},{row.Distance:F2}"));
    }
}
