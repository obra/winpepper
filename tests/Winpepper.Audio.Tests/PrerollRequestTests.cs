using Shouldly;
using Winpepper.Audio;
using Xunit;

namespace Winpepper.Audio.Tests;

public class PrerollRequestTests
{
    [Fact]
    public void ComputeRequestMs_ZeroLag_RequestsBasePreroll()
    {
        // No lag, no previous stop this process: the request is exactly the
        // single-source base constant.
        PrerollRequest.ComputeRequestMs(0, msSinceCaptureEnd: null, soundsEnabled: true)
            .ShouldBe(StartCueGateMask.WarmPrerollMs);
        PrerollRequest.ComputeRequestMs(0, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(1000);
    }

    [Fact]
    public void ComputeRequestMs_TypicalLag_AddsLagOneToOne()
    {
        // M2: lag eats pre-keydown coverage 1:1 (617 ms lag event, log
        // session c9a80f2b, 2026-08-03: 617 ms lag + retrigger -> 240 ms
        // unrecorded hole), so every observed ms is requested back.
        PrerollRequest.ComputeRequestMs(30, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(1030);
        PrerollRequest.ComputeRequestMs(617, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(1617);
    }

    [Fact]
    public void ComputeRequestMs_HugeLag_ClampsToWhatTheRingCanServe()
    {
        // Observed max lag 3241 ms (annotated-log population n=1340,
        // 2026-07-29 -> 08-04); the 2 s ring can serve at most base 1000 +
        // 1000, so the lag contribution clamps. cap=1000 covers all but
        // 5/1340 sessions (0.37%); the worst event leaves up to ~2.2 s
        // uncompensated — accepted residual (see the class doc).
        PrerollRequest.ComputeRequestMs(3241, msSinceCaptureEnd: null, soundsEnabled: true)
            .ShouldBe(PrerollRequest.MaxRequestMs);
        PrerollRequest.ComputeRequestMs(5000, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(2000);
    }

    [Fact]
    public void ComputeRequestMs_NegativeLag_ContributesNothing()
    {
        // Clock skew can make hook->handler deltas negative; never shrink
        // the base request because of it.
        PrerollRequest.ComputeRequestMs(-50, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(1000);
    }

    [Fact]
    public void ComputeRequestMs_RecentStop_BoundsTheReachBack()
    {
        // Exclude the delayed cue even after the old 500 ms guard expires.
        PrerollRequest.ComputeRequestMs(617, 700, true).ShouldBe(0);
        PrerollRequest.ComputeRequestMs(617, msSinceCaptureEnd: 900, soundsEnabled: true).ShouldBe(150);
    }

    [Fact]
    public void ComputeRequestMs_TightRetrigger_RequestsNothing()
    {
        // Tight retrigger: min(1617, max(0, 300 - 750)) = 0 — everything
        // before prevStop + guard is the previous dictation or its beep.
        PrerollRequest.ComputeRequestMs(617, msSinceCaptureEnd: 300, soundsEnabled: true).ShouldBe(0);
    }

    [Fact]
    public void ComputeRequestMs_SoundsOff_BoundsAtTheStopHotkeyItself()
    {
        // No cue when sounds are off — no guard, the bound is the stop
        // hotkey itself: min(1000 + 0, 700 - 0) = 700.
        PrerollRequest.ComputeRequestMs(0, msSinceCaptureEnd: 700, soundsEnabled: false).ShouldBe(700);
    }

    [Fact]
    public void ComputeRequestMs_NoPreviousStop_IsUnbounded()
    {
        // null = no previous stop this process: nothing in the ring belongs
        // to an earlier dictation -> no bound. 1000 + 30 = 1030.
        PrerollRequest.ComputeRequestMs(30, msSinceCaptureEnd: null, soundsEnabled: true).ShouldBe(1030);
    }

    [Fact]
    public void ComputeRequestMs_StaleStop_HasNoEffect()
    {
        // A stop 60 s ago: min(1030, 60000 - 750) = 1030 — the bound is
        // inert for any non-retrigger start.
        PrerollRequest.ComputeRequestMs(30, msSinceCaptureEnd: 60000, soundsEnabled: true).ShouldBe(1030);
    }

    [Fact]
    public void StopCueGuardMs_IsLatencyPlusCuePlusDecay()
    {
        // 450 (maximum input latency) + ~150 (stop cue — stop.wav is
        // byte-equivalent to start.wav, measured 2026-08-04) + 150
        // (CueDecayMarginMs) = 750.
        PrerollRequest.StopCueGuardMs.ShouldBe(750);
    }

    [Fact]
    public void MaxRequestMs_IsBasePlusCap()
    {
        // Keep in lockstep with WarmWasapiRecorder.RingCapacitySamples (2 s):
        // MaxRequestMs must never exceed what a full ring can seed.
        PrerollRequest.MaxRequestMs.ShouldBe(
            StartCueGateMask.WarmPrerollMs + PrerollRequest.LagCompensationCapMs);
        PrerollRequest.MaxRequestMs.ShouldBe(2000);
    }

    [Theory]
    [InlineData(1000, 0, 0, 450)]   // delayed speech, sounds off
    [InlineData(1000, 150, 0, 450)] // old start cue, no stop cue on cancel
    [InlineData(100, 150, 0, 650)]  // cancelled start cue still in flight
    [InlineData(100, 0, 700, 700)]  // prior stop cue must remain protected
    public void CancelBlocksOnlyAudioStillInFlight(int ageMs, int cueMs, int priorMs, int expectedMs)
    {
        var now = DateTimeOffset.UnixEpoch;
        var clean = PrerollRequest.AfterCancel(now, now.AddMilliseconds(-ageMs), cueMs,
            now.AddMilliseconds(priorMs));
        clean.ShouldBe(now.AddMilliseconds(expectedMs));
        PrerollRequest.ComputeRequestMs(0, (int)(now - clean).TotalMilliseconds, false).ShouldBe(0);
        PrerollRequest.ComputeRequestMs(0, (int)(now.AddMilliseconds(expectedMs + 40) - clean).TotalMilliseconds,
            false).ShouldBe(40);
    }
}
