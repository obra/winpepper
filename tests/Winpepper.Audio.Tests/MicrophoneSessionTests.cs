using Shouldly;
using Xunit;

namespace Winpepper.Audio.Tests;

public class MicrophoneSessionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchWaitsForDelayedSpeechAndNeverReplaysOldAudio(bool warm)
    {
        string selected = "first";
        var sources = new List<FakeCaptureSource>();
        using var recorder = new WarmWasapiRecorder(warm, () => selected, id =>
        {
            var source = new FakeCaptureSource(id!);
            sources.Add(source);
            return source;
        });
        var streamed = new List<float>();
        recorder.FramesAvailable += frame => streamed.AddRange(frame.ToArray());
        sources.Count.ShouldBe(warm ? 1 : 0);
        recorder.StartSession(1000);
        sources.Single().DeviceId.ShouldBe("first");
        sources[0].RaiseFrame([1]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishing = recorder.FinishSessionAsync(DateTimeOffset.UtcNow, CancellationToken.None,
            (_, _) => release.Task);
        selected = "second";
        recorder.RefreshMicrophone();
        sources.Count.ShouldBe(1);
        finishing.IsCompleted.ShouldBeFalse();
        sources[0].RaiseFrame([2]);
        release.SetResult();
        (await finishing).Samples.ShouldBe(new float[] { 1, 2 });
        streamed.ShouldBe(new float[] { 1, 2 });
        sources.Count.ShouldBe(1);
        recorder.RefreshMicrophone();
        sources.Count.ShouldBe(warm ? 2 : 1);
        sources[0].RaiseFrame([3]);
        recorder.StartSession(1000);
        sources[1].DeviceId.ShouldBe("second");
        sources[1].RaiseFrame([4]);
        recorder.StopSession().ShouldBe(new float[] { 4 });
    }

    [Fact]
    public void WarmSwitchDropsStalePrerollAndDoesNotFallBackToAnotherDevice()
    {
        string selected = "first";
        var sources = new List<FakeCaptureSource>();
        using var recorder = new WarmWasapiRecorder(true, () => selected, id =>
        {
            var source = new FakeCaptureSource(id ?? "default") { ThrowOnStart = id == "missing" };
            sources.Add(source);
            return source;
        });
        sources.Single().RaiseFrame(new float[1600]);
        selected = "missing";
        recorder.StartSession(1000).ShouldBe(0);
        sources.Count.ShouldBe(2);
        sources.Skip(1).All(s => s.DeviceId == "missing").ShouldBeTrue();
        recorder.StopSession().ShouldBeEmpty();
        selected = "";
        recorder.RefreshMicrophone();
        sources.Last().DeviceId.ShouldBe("default");
    }

    [Fact]
    public async Task ShutdownDuringTailEndsCapture()
    {
        var source = new FakeCaptureSource();
        using var recorder = new WarmWasapiRecorder(false, () => "explicit", _ => source);
        recorder.StartSession(0);
        using var shutdown = new CancellationTokenSource();
        var stopping = recorder.FinishSessionAsync(DateTimeOffset.UtcNow, shutdown.Token,
            (_, token) => Task.Delay(Timeout.Infinite, token));
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopping);
        source.Disposed.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-50, 450)]
    [InlineData(0, 450)]
    [InlineData(310, 140)]
    [InlineData(500, 0)]
    public void TailCountsOnlyTimeStillOwed(int elapsed, int remaining)
        => CaptureTail.Remaining(TimeSpan.FromMilliseconds(elapsed)).TotalMilliseconds.ShouldBe(remaining);

    [Fact]
    public void StartupReportsUnavailablePinnedMicrophone()
    {
        using var recorder = new WarmWasapiRecorder(true, () => "missing",
            id => new FakeCaptureSource(id!) { ThrowOnStart = true }, deferStart: true);
        int faults = 0;
        recorder.CaptureFaulted += _ => faults++;
        recorder.StartPrewarm();
        faults.ShouldBe(1);
    }

    [Fact]
    public async Task RapidRestartDoesNotRepeatTail()
    {
        var source = new FakeCaptureSource();
        using var recorder = new WarmWasapiRecorder(true, () => "explicit", _ => source);
        recorder.StartSession(1000);
        source.RaiseFrame([1, 2]);
        (await recorder.FinishSessionAsync(DateTimeOffset.UtcNow.AddSeconds(-1), CancellationToken.None))
            .Samples.ShouldBe(new float[] { 1, 2 });
        source.RaiseFrame([3]);
        recorder.StartSession(1000);
        recorder.StopSession().ShouldBe(new float[] { 3 });
    }

    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(Milliseconds);
    }

    [Fact]
    public async Task DelayAndTeardownAreMeasuredSeparately()
    {
        var clock = new Clock { Milliseconds = 130 };
        var source = new FakeCaptureSource { OnDispose = () => clock.Milliseconds += 17 };
        using var recorder = new WarmWasapiRecorder(false, () => "mic", _ => source);
        recorder.StartSession(0);
        var result = await recorder.FinishSessionAsync(DateTimeOffset.UnixEpoch, CancellationToken.None,
            (duration, _) =>
            {
                duration.ShouldBe(TimeSpan.FromMilliseconds(320));
                clock.Milliseconds += 325;
                return Task.CompletedTask;
            }, clock);
        result.TailMs.ShouldBe(325);
        result.MicStopMs.ShouldBe(17);
    }

    [Fact]
    public void DefaultDriftRebuildsOnlyWhenFollowingWindows()
    {
        string selected = "";
        string current = "a";
        var sources = new List<FakeCaptureSource>();
        using var recorder = new WarmWasapiRecorder(true, () => selected, id =>
        {
            var source = new FakeCaptureSource(id ?? current);
            sources.Add(source);
            return source;
        }, defaultDevice: () => current);
        sources.Single().RaiseFrame([1]);
        current = "b";
        recorder.StartSession(1000);
        recorder.StopSession().ShouldBeEmpty();
        selected = "b";
        recorder.RefreshMicrophone();
        current = "c";
        recorder.StartSession(1000);
        sources.Select(s => s.DeviceId).ShouldBe(new[] { "a", "b", "b" });
        recorder.StopSession();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EndpointAndSelectionChangesRecoverOnceOnFirstFrame(bool switchFirst)
    {
        Action notify = null!;
        string selected = "missing";
        var sources = new List<FakeCaptureSource>();
        using var recorder = new WarmWasapiRecorder(true, () => selected, id =>
        {
            var source = new FakeCaptureSource(id!) { ThrowOnStart = id == "missing" };
            sources.Add(source);
            return source;
        }, watch: handler => { notify = handler; return new CancellationTokenSource(); });
        var recovered = 0;
        recorder.CaptureRecovered += () => recovered++;
        selected = "working";
        if (switchFirst) recorder.RefreshMicrophone();
        notify();
        recorder.RefreshMicrophone();
        sources.Select(s => s.DeviceId).ShouldBe(new[] { "missing", "working" });
        recovered.ShouldBe(0);
        sources[1].RaiseFrame([1]);
        recovered.ShouldBe(1);
        notify();
        sources[1].RaiseFrame([2]);
        recovered.ShouldBe(1);
        sources.Count.ShouldBe(2);
    }

    [Fact]
    public void IdleStopDoesNotEraseFreshPreroll()
    {
        var source = new FakeCaptureSource();
        using var recorder = new WarmWasapiRecorder(true, () => "mic", _ => source);
        source.RaiseFrame([1]);
        recorder.StopSession().ShouldBeEmpty();
        recorder.StartSession(1000);
        recorder.StopSession().ShouldBe(new float[] { 1 });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectionRacingEndpointOrRetryKeepsRetryingUntilFramesArrive(bool endpoint)
    {
        string selected = "gone";
        Action notify = null!;
        var attempts = new List<FakeCaptureSource>();
        var retries = new Queue<Action>();
        var now = DateTime.UtcNow;
        using var recorder = new WarmWasapiRecorder(true, () => selected, id =>
        {
            // Both old attempts fail. The new mic fails once, then starts without frames.
            var source = new FakeCaptureSource(id!) { ThrowOnStart = attempts.All(x => x.DeviceId != id) || id == "gone" };
            attempts.Add(source);
            return source;
        }, watch: handler => { notify = handler; return new CancellationTokenSource(); },
            recovery: new CaptureRecoveryPolicy(clock: () => now),
            schedule: (_, retry) => retries.Enqueue(retry));
        if (!endpoint) notify();
        selected = "new";
        if (endpoint) notify(); else retries.Dequeue()();
        attempts.Last().DeviceId.ShouldBe("new");
        attempts.Last().Started.ShouldBeFalse();
        retries.Dequeue()();
        attempts.Last().Started.ShouldBeTrue();
        var wedged = attempts.Last();
        notify(); // same burst
        attempts.Last().ShouldBeSameAs(wedged);
        now = now.AddSeconds(1);
        notify();
        attempts.Last().ShouldNotBeSameAs(wedged);
        var healthy = attempts.Last();
        healthy.RaiseFrame([1]);
        while (retries.TryDequeue(out var retry)) retry();
        attempts.Last().ShouldBeSameAs(healthy);
    }

    [Fact]
    public void FrameLessRecoveryIsBoundedAndCanRestartOnHotkey()
    {
        var retries = new Queue<Action>();
        Action notify = null!;
        int count = 0;
        var now = DateTime.UtcNow;
        using var recorder = new WarmWasapiRecorder(true, () => "mic",
            id => new FakeCaptureSource(id!) { ThrowOnStart = ++count == 1 },
            watch: handler => { notify = handler; return new CancellationTokenSource(); },
            recovery: new CaptureRecoveryPolicy(clock: () => now),
            schedule: (_, retry) => retries.Enqueue(retry));
        notify();
        for (int i = 0; i < CaptureRecoveryPolicy.MaxScheduledRetries; ++i)
            retries.Dequeue()();
        retries.ShouldBeEmpty();
        count.ShouldBe(2 + CaptureRecoveryPolicy.MaxScheduledRetries);
        now = now.AddSeconds(3);
        recorder.StartSession(0);
        count.ShouldBe(3 + CaptureRecoveryPolicy.MaxScheduledRetries);
        recorder.StopSession();
    }
}
