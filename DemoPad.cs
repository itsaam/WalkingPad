namespace WalkingPad;

internal sealed class DemoPad(PadFamily family = PadFamily.Classic) : IPad
{
    private readonly Queue<PadReading> readings = new();
    private int speed;
    private int steps;
    private int metres;
    private int seconds;

    public string Name => "WalkingPad P1 · Simulation";
    public PadFamily Family => family;
    public SpeedRange? Limits => SpeedRange.Classic;
    public bool CanMove => true;
    public bool CanStop => true;
    internal int SpeedWriteCount { get; private set; }
    internal int StopWriteCount { get; private set; }
    internal bool HoldStopConfirmation { get; set; }
    internal bool Disconnected { get; private set; }
    public bool TryRead(out PadReading reading) => readings.TryDequeue(out reading);

    public Task PollAsync()
    {
        if (speed > 0)
        {
            seconds++;
            steps += (int)Math.Max(1, speed / 125m);
            metres = (int)Math.Round(seconds * speed / 360m);
        }
        readings.Enqueue(new(new(speed, steps, metres, null, seconds), DateTimeOffset.UtcNow));
        return Task.CompletedTask;
    }

    public Task StartAsync(int speed, CancellationToken token) => SetSpeedAsync(speed, token);
    public Task StopAsync(bool pause)
    {
        StopWriteCount++;
        if (!HoldStopConfirmation) ReportStopped();
        return PollAsync();
    }

    internal void ReportStopped() => speed = 0;

    public Task SetSpeedAsync(int speed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SpeedWriteCount++;
        this.speed = speed;
        return PollAsync();
    }

    public ValueTask DisposeAsync()
    {
        Disconnected = true;
        return ValueTask.CompletedTask;
    }
}
