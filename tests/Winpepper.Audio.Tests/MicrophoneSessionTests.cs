#if WINDOWS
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
        var finishing = recorder.FinishSessionAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        selected = "second";
        recorder.RefreshMicrophone();
        sources.Count.ShouldBe(1);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        sources[0].RaiseFrame([2]);
        (await finishing).ShouldBe(new float[] { 1, 2 });
        streamed.ShouldBe(new float[] { 1, 2 });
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
        recorder.RefreshMicrophone();
        recorder.StartSession(1000).ShouldBe(0);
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
        var stopping = recorder.FinishSessionAsync(DateTimeOffset.UtcNow, shutdown.Token);
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopping);
        source.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task RapidRestartDoesNotRepeatTail()
    {
        var source = new FakeCaptureSource();
        using var recorder = new WarmWasapiRecorder(true, () => "explicit", _ => source);
        recorder.StartSession(1000);
        source.RaiseFrame([1, 2]);
        (await recorder.FinishSessionAsync(DateTimeOffset.UtcNow.AddSeconds(-1), CancellationToken.None))
            .ShouldBe(new float[] { 1, 2 });
        source.RaiseFrame([3]);
        recorder.StartSession(1000);
        recorder.StopSession().ShouldBe(new float[] { 3 });
    }
}
#endif
