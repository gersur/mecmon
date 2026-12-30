using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class UpsSamplerTests
{
    [Fact]
    public async Task PollOnce_success_updates_state_with_the_fresh_snapshot()
    {
        var snapshot = TestDriver.CreateSnapshot();
        var driver = new TestDriver(_ => ValueTask.FromResult(snapshot));
        var sampler = new UpsSampler(driver);

        var state = await sampler.PollOnceAsync(CancellationToken.None);

        Assert.Same(snapshot, state.Latest);
        Assert.True(state.HasSample);
        Assert.False(state.IsStale);
        Assert.Null(state.LastError);
        Assert.Same(state, sampler.State);
    }

    [Fact]
    public async Task PollOnce_failure_marks_stale_and_keeps_the_previous_snapshot()
    {
        var snapshot = TestDriver.CreateSnapshot();
        var shouldFail = false;
        var driver = new TestDriver(_ => shouldFail
            ? throw new UpsProtocolException("bad reply")
            : ValueTask.FromResult(snapshot));
        var sampler = new UpsSampler(driver);
        _ = await sampler.PollOnceAsync(CancellationToken.None);

        shouldFail = true;
        var state = await sampler.PollOnceAsync(CancellationToken.None);

        Assert.Same(snapshot, state.Latest);
        Assert.True(state.IsStale);
        Assert.Equal("bad reply", state.LastError);
    }

    [Fact]
    public async Task PollOnce_first_failure_has_no_snapshot()
    {
        var driver = new TestDriver(_ => throw new UpsTransportException("offline"));
        var sampler = new UpsSampler(driver);

        var state = await sampler.PollOnceAsync(CancellationToken.None);

        Assert.Null(state.Latest);
        Assert.False(state.HasSample);
        Assert.True(state.IsStale);
        Assert.Equal("offline", state.LastError);
    }

    [Fact]
    public async Task PollOnce_cancellation_propagates_without_marking_stale()
    {
        var driver = new TestDriver();
        var sampler = new UpsSampler(driver);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await sampler.PollOnceAsync(cts.Token));
        Assert.False(sampler.State.IsStale);
    }

    [Fact]
    public async Task RunAsync_polls_immediately_and_repeats_on_the_interval()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var polls = 0;
        var firstPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new TestDriver(_ =>
        {
            var poll = Interlocked.Increment(ref polls);
            if (poll == 1)
            {
                firstPoll.TrySetResult();
            }
            else if (poll == 2)
            {
                secondPoll.TrySetResult();
            }

            return ValueTask.FromResult(TestDriver.CreateSnapshot());
        });
        var sampler = new UpsSampler(driver, TimeSpan.FromSeconds(1), time);
        using var cts = new CancellationTokenSource();

        var running = sampler.RunAsync(cts.Token);
        await firstPoll.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!secondPoll.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        Assert.True(secondPoll.Task.IsCompleted);
        cts.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Volatile.Read(ref polls));
        Assert.True(sampler.State.HasSample);
        Assert.False(sampler.State.IsStale);
    }

    [Fact]
    public async Task RunAsync_stops_cleanly_when_cancelled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new TestDriver(_ =>
        {
            started.TrySetResult();
            return ValueTask.FromResult(TestDriver.CreateSnapshot());
        });
        var sampler = new UpsSampler(driver);
        using var cts = new CancellationTokenSource();

        var running = sampler.RunAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await running.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Constructor_validates_driver_and_interval()
    {
        Assert.Throws<ArgumentNullException>(() => new UpsSampler(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UpsSampler(new TestDriver(), TimeSpan.FromMilliseconds(999)));
        Assert.Equal(TimeSpan.FromSeconds(2), UpsSampler.DefaultInterval);
        Assert.Equal(TimeSpan.FromSeconds(1), UpsSampler.MinimumInterval);
    }
}
