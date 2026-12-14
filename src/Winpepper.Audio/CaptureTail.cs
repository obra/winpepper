using System.Diagnostics;

namespace Winpepper.Audio;

public static class CaptureTail
{
    // The webcam delivered the cue ~350 ms late. Include two 50 ms capture periods.
    public const int MaxDelayMs = 450;

    internal static TimeSpan Remaining(TimeSpan elapsed)
        => TimeSpan.FromMilliseconds(MaxDelayMs - Math.Clamp(elapsed.TotalMilliseconds, 0, MaxDelayMs));

    public static async Task<(float[] Samples, int TailMs, int MicStopMs)> FinishSessionAsync(
        this IWarmAudioRecorder recorder, DateTimeOffset releasedAt, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            delay ??= Task.Delay;
            await delay(Remaining(DateTimeOffset.UtcNow - releasedAt), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            recorder.StopSession();
            throw;
        }
        var tailMs = (int)timer.ElapsedMilliseconds;
        timer.Restart();
        var samples = recorder.StopSession();
        return (samples, tailMs, (int)timer.ElapsedMilliseconds);
    }
}
