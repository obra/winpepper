namespace Winpepper.Audio;

public static class CaptureTail
{
    // The webcam delivered the cue ~350 ms late. Include two 50 ms capture periods.
    public const int MaxDelayMs = 450;

    internal static TimeSpan Remaining(TimeSpan elapsed)
        => TimeSpan.FromMilliseconds(MaxDelayMs - Math.Clamp(elapsed.TotalMilliseconds, 0, MaxDelayMs));

    public static async Task<(float[] Samples, int TailMs, int MicStopMs)> FinishSessionAsync(
        this IWarmAudioRecorder recorder, DateTimeOffset releasedAt, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        clock ??= TimeProvider.System;
        var started = clock.GetTimestamp();
        try
        {
            delay ??= Task.Delay;
            await delay(Remaining(clock.GetUtcNow() - releasedAt), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            recorder.StopSession();
            throw;
        }
        var stop = clock.GetTimestamp();
        var tailMs = (int)clock.GetElapsedTime(started, stop).TotalMilliseconds;
        var samples = recorder.StopSession();
        return (samples, tailMs, (int)clock.GetElapsedTime(stop).TotalMilliseconds);
    }
}
