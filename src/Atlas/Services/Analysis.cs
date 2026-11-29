using Atlas.Models;
namespace Atlas.Services;
public sealed record SessionAnalysis(string Id, string Participant, string Task, double Duration, int Clicks, int Keys, int Scrolls, double MouseDistance, int MouseSamples, int BrowserEvents, int WindowChanges, int Comments, string Status);
public static class Analysis
{
    public static SessionAnalysis Calculate(Session session, IReadOnlyList<RecordedEvent> source, int comments)
    {
        double distance = 0;
        RecordedEvent? previous = null;
        int samples = 0;
        foreach (var value in source.Where(x => x.Kind == "move" && x.Time >= 0 && x.Time <= session.Duration))
        {
            if (!session.Contains(value.X, value.Y)) { previous = null; continue; }
            if (previous != null && value.Time - previous.Time <= .5)
                distance += Math.Sqrt(Math.Pow(value.X - previous.X, 2) + Math.Pow(value.Y - previous.Y, 2));
            previous = value;
            samples++;
        }
        return new(session.Id, session.Participant, session.Task, session.Duration,
            source.Count(x => x.Kind == "click"), source.Count(x => x.Kind == "key"),
            source.Count(x => x.Kind == "scroll"), Math.Round(distance), samples,
            source.Count(x => x.Kind == "browser"), source.Count(x => x.Kind == "window"), comments, session.Status);
    }
}
