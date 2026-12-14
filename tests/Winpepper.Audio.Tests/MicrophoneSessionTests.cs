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
}
