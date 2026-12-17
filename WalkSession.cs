using System.Text.Json;

namespace WalkingPad;

internal sealed class WalkSession
{
    private readonly Counter steps = new();
    private readonly Counter distance = new();
    private readonly Counter energy = new();
    private DateTimeOffset? previousSpeedAt;
    private DateTimeOffset? previousReadingAt;
    private bool moving;

    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset? StartedAt { get; private set; }
    public TimeSpan ActiveTime { get; private set; }
    public int? Steps => steps.Total;
    public int? Metres => distance.Total;
    public int? Kcal => energy.Total;
    public bool Interrupted { get; private set; }

    public void Observe(PadSample sample, DateTimeOffset at)
    {
        if (previousReadingAt is { } last && at < last) return;
        previousReadingAt = at;
        bool nowMoving = sample.Speed is int speed ? speed > 0 : moving;
        if (nowMoving) StartedAt ??= at;
        bool count = nowMoving || moving;
        steps.Observe(sample.Steps, count);
        distance.Observe(sample.Metres, count);
        energy.Observe(sample.Kcal, count);
        if (sample.Speed is null) return;

        if (moving && previousSpeedAt is { } previous)
        {
            var interval = at - previous;
            if (interval > TimeSpan.Zero && interval <= TimeSpan.FromSeconds(4))
                ActiveTime += interval;
            if (interval > TimeSpan.FromSeconds(4)) Interrupted = true;
        }
        moving = nowMoving;
        previousSpeedAt = at;
    }

    public void BreakLink()
    {
        moving = false;
        previousSpeedAt = null;
        previousReadingAt = null;
        steps.Rebase();
        distance.Rebase();
        energy.Rebase();
        Interrupted |= StartedAt is not null;
    }

    public int? EstimatedKcal(decimal? weightKg)
    {
        if (Kcal is { } native) return native;
        if (weightKg is { } weight && Metres is { } metres)
            return (int)Math.Round(0.5m * weight * metres / 1000m);
        return null;
    }

    public async Task SaveAsync(string directory, string padName, PadFamily family, decimal? weightKg)
    {
        if (StartedAt is not { } start) return;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{Id:N}.json");
        string pending = path + ".tmp";
        var result = new
        {
            id = Id, device = padName, protocol = family.ToString(), startedAt = start,
            endedAt = DateTimeOffset.UtcNow, activeSeconds = Math.Round(ActiveTime.TotalSeconds, 1),
            steps = Steps, distanceMetres = Metres, calories = EstimatedKcal(weightKg),
            caloriesEstimated = Kcal is null && weightKg is not null && Metres is not null,
            telemetryInterrupted = Interrupted
        };
        await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(result));
        File.Move(pending, path, overwrite: true);
    }

    private sealed class Counter
    {
        private int? previous;
        public int? Total { get; private set; }

        public void Observe(int? next, bool count)
        {
            if (next is not { } value) return;
            Total ??= 0;
            if (count && previous is { } last)
                Total += value >= last ? value - last : value;
            previous = value;
        }

        public void Rebase() => previous = null;
    }
}
