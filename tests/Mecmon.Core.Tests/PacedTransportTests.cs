using Mecmon.Core;
using Microsoft.Extensions.Time.Testing;

namespace Mecmon.Core.Tests;

public sealed class PacedTransportTests
{
    [Fact]
    public async Task Enforces_minimum_interval_between_requests()
    {
        var time = new FakeTimeProvider();
        var inner = new TestHidTransport();
        await using var wrapped = PacedTransport.Wrap(
            inner,
            new DriverPacing(TimeSpan.FromMilliseconds(500), 1),
            time);
        var hid = Assert.IsAssignableFrom<IHidTransport>(wrapped);

        _ = await hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None);
        var second = hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None).AsTask();

        Assert.False(second.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(second.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        _ = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, inner.Requests.Count);
    }

    [Fact]
    public async Task Allows_requests_without_waiting_after_interval_elapsed()
    {
        var time = new FakeTimeProvider();
        var inner = new TestHidTransport();
        await using var wrapped = PacedTransport.Wrap(
            inner,
            new DriverPacing(TimeSpan.FromMilliseconds(500), 1),
            time);
        var hid = Assert.IsAssignableFrom<IHidTransport>(wrapped);

        _ = await hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None);
        time.Advance(TimeSpan.FromMilliseconds(600));
        var second = hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None).AsTask();

        Assert.True(second.IsCompleted);
        await second;
        Assert.Equal(2, inner.Requests.Count);
    }

    [Fact]
    public async Task Enforces_single_flight_and_records_max_concurrency_one()
    {
        var time = new FakeTimeProvider();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;
        var lockObject = new object();
        var inner = new TestHidTransport(async (_, _, ct) =>
        {
            lock (lockObject)
            {
                active++;
                maxActive = Math.Max(maxActive, active);
            }

            firstStarted.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            lock (lockObject)
            {
                active--;
            }

            return UsbStringDescriptor.Encode("UPS No Ack");
        });
        await using var wrapped = PacedTransport.Wrap(inner, new DriverPacing(TimeSpan.Zero, 1), time);
        var hid = Assert.IsAssignableFrom<IHidTransport>(wrapped);

        var first = hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None).AsTask();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None).AsTask();

        Assert.Single(inner.Requests);
        Assert.False(second.IsCompleted);

        releaseFirst.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, inner.Requests.Count);
        Assert.Equal(1, maxActive);
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_interval_releases_the_slot()
    {
        var time = new FakeTimeProvider();
        var inner = new TestHidTransport();
        await using var wrapped = PacedTransport.Wrap(
            inner,
            new DriverPacing(TimeSpan.FromMilliseconds(500), 1),
            time);
        var hid = Assert.IsAssignableFrom<IHidTransport>(wrapped);
        using var cts = new CancellationTokenSource();

        _ = await hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None);
        var canceled = hid.GetStringDescriptorAsync(0x03, 0x66, cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceled);

        time.Advance(TimeSpan.FromMilliseconds(600));
        _ = await hid.GetStringDescriptorAsync(0x03, 0x66, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, inner.Requests.Count);
    }

    [Fact]
    public async Task Dispose_disposes_the_inner_transport_once()
    {
        var inner = new TestHidTransport();
        var wrapped = PacedTransport.Wrap(inner, new DriverPacing(TimeSpan.Zero, 1), new FakeTimeProvider());

        await wrapped.DisposeAsync();
        await wrapped.DisposeAsync();

        Assert.Equal(1, inner.DisposeCount);
    }

    [Fact]
    public async Task Serial_transport_is_wrapped_and_paced()
    {
        var inner = new TestSerialTransport();
        await using var wrapped = PacedTransport.Wrap(inner, new DriverPacing(TimeSpan.Zero, 1), new FakeTimeProvider());
        var serial = Assert.IsAssignableFrom<ISerialTransport>(wrapped);

        await serial.WriteAsync(new byte[] { 0x51, 0x31, 0x0d }, CancellationToken.None);

        Assert.Single(inner.Writes);
    }

    [Fact]
    public void Wrap_validates_arguments()
    {
        var inner = new TestHidTransport();
        var pacing = new DriverPacing(TimeSpan.Zero, 1);

        Assert.Throws<ArgumentNullException>(() => PacedTransport.Wrap(null!, pacing));
        Assert.Throws<ArgumentNullException>(() => PacedTransport.Wrap(inner, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => PacedTransport.Wrap(inner, new DriverPacing(TimeSpan.FromMilliseconds(-1), 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PacedTransport.Wrap(inner, new DriverPacing(TimeSpan.Zero, 0)));
    }
}
