using Mecmon.Core;
using Mecmon.Drivers.Mec0003;

namespace Mecmon.Driver.Tests;

public sealed class Mec0003DriverConformanceTests
{
    [Fact]
    public async Task ReadStatusAsync_maps_nominal_capture_and_tokens()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Nominal);
        await using var driver = CreateDriver(transport);
        var before = TimeProvider.System.GetUtcNow();

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.InRange(snapshot.Timestamp, before, TimeProvider.System.GetUtcNow());
        Assert.Equal(237.0, snapshot.InputVoltage);
        Assert.Equal(0.0, snapshot.InputFaultVoltage);
        Assert.Equal(237.0, snapshot.OutputVoltage);
        Assert.Equal(37, snapshot.LoadPercent);
        Assert.Equal(50.0, snapshot.FrequencyHz);
        Assert.Equal(13.4, snapshot.BatteryVoltage);
        Assert.Equal(29.0, snapshot.TemperatureC);
        Assert.Null(snapshot.BatteryChargePercent);
        Assert.Null(snapshot.RuntimeRemaining);
        Assert.Equal(UpsFlags.LineInteractive, snapshot.Flags);
        Assert.Contains("OL", snapshot.StatusTokens);
        Assert.DoesNotContain("OB", snapshot.StatusTokens);
        Assert.Equal(
            new[]
            {
                (TestProtocol.FirmwareIndex, TestProtocol.DescriptorLength),
                (TestProtocol.StatusIndex, TestProtocol.DescriptorLength),
            },
            transport.Requests);
    }

    [Fact]
    public async Task ReadStatusAsync_reads_identity_once()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Nominal);
        await using var driver = CreateDriver(transport);

        Assert.Equal(UpsIdentity.Unknown, driver.Identity);

        _ = await driver.ReadStatusAsync(CancellationToken.None);
        _ = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.Equal("V3.8", driver.Identity.Firmware);
        Assert.Null(driver.Identity.Model);
        Assert.Null(driver.Identity.Serial);
        Assert.Null(driver.Identity.Manufacturer);
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal(TestProtocol.StatusIndex, transport.Requests[2].Index);
    }

    [Fact]
    public async Task ReadStatusAsync_reports_self_test_flags_and_tokens()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1SelfTestRunning);
        await using var driver = CreateDriver(transport);

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.True(snapshot.Flags.HasFlag(UpsFlags.OnBattery));
        Assert.True(snapshot.Flags.HasFlag(UpsFlags.SelfTest));
        Assert.Contains("OB", snapshot.StatusTokens);
        Assert.Contains("CAL", snapshot.StatusTokens);
    }

    [Fact]
    public async Task ReadStatusAsync_retries_a_quirked_reply()
    {
        var statusCalls = 0;
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device, (index, _) => index switch
        {
            TestProtocol.FirmwareIndex => TestProtocol.Descriptor(TestProtocol.FirmwareV38),
            TestProtocol.StatusIndex => ++statusCalls == 1
                ? TestProtocol.Descriptor(TestProtocol.Q1Quirk)
                : TestProtocol.Descriptor(TestProtocol.Q1Nominal),
            _ => throw new InvalidOperationException(TestProtocol.FormatUnexpectedIndex(index)),
        });
        await using var driver = CreateDriver(transport);

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.Equal("OL", Assert.Single(snapshot.StatusTokens));
        Assert.Equal(2, statusCalls);
    }

    [Fact]
    public async Task ReadStatusAsync_retries_an_all_zero_reply()
    {
        var statusCalls = 0;
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device, (index, _) => index switch
        {
            TestProtocol.FirmwareIndex => TestProtocol.Descriptor(TestProtocol.FirmwareV38),
            TestProtocol.StatusIndex => ++statusCalls == 1
                ? TestProtocol.Descriptor(TestProtocol.Q1AllZero)
                : TestProtocol.Descriptor(TestProtocol.Q1Nominal),
            _ => throw new InvalidOperationException(TestProtocol.FormatUnexpectedIndex(index)),
        });
        await using var driver = CreateDriver(transport);

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.Equal(37, snapshot.LoadPercent);
        Assert.Equal(2, statusCalls);
    }

    [Fact]
    public async Task ReadStatusAsync_throws_when_all_attempts_are_invalid()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Quirk);
        await using var driver = CreateDriver(transport);

        await Assert.ThrowsAsync<UpsProtocolException>(async () => await driver.ReadStatusAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ReadStatusAsync_throws_when_all_attempts_are_all_zero()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1AllZero);
        await using var driver = CreateDriver(transport);

        await Assert.ThrowsAsync<UpsProtocolException>(async () => await driver.ReadStatusAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ReadStatusAsync_propagates_cancellation_before_any_request()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device);
        await using var driver = CreateDriver(transport);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await driver.ReadStatusAsync(cts.Token));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ReadStatusAsync_propagates_transport_cancellation()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device, (_, _) => throw new OperationCanceledException());
        await using var driver = CreateDriver(transport);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await driver.ReadStatusAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(UpsCommandKind.BatteryTestQuick, 0x04, 0x66)]
    [InlineData(UpsCommandKind.BatteryTestDeep, 0x05, 0x66)]
    [InlineData(UpsCommandKind.ToggleBeeper, 0x07, 0x66)]
    [InlineData(UpsCommandKind.CancelTest, 0x0b, 0x66)]
    [InlineData(UpsCommandKind.CancelOutputOff, 0x0b, 0x66)]
    public async Task ExecuteAsync_maps_fixed_commands(UpsCommandKind kind, int expectedIndex, int expectedLength)
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);

        var result = await driver.ExecuteAsync(CommandFor(kind), CancellationToken.None);

        Assert.Equal(CommandResultStatus.Ok, result.Status);
        var request = Assert.Single(transport.Requests);
        Assert.Equal((ushort)expectedIndex, request.Index);
        Assert.Equal((ushort)expectedLength, request.Length);
    }

    [Theory]
    [InlineData(1, 0x65)]
    [InlineData(9, 0x6d)]
    [InlineData(10, 0x74)]
    [InlineData(19, 0x7d)]
    [InlineData(59, 0xbd)]
    [InlineData(60, 0xc4)]
    [InlineData(99, 0xfd)]
    public async Task ExecuteAsync_encodes_timed_battery_test_length(int minutes, int expectedLength)
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);

        var result = await driver.ExecuteAsync(UpsCommand.TimedBatteryTest(minutes), CancellationToken.None);

        Assert.Equal(CommandResultStatus.Ok, result.Status);
        var request = Assert.Single(transport.Requests);
        Assert.Equal(TestProtocol.TimedSelfTestIndex, request.Index);
        Assert.Equal((ushort)expectedLength, request.Length);
    }

    [Theory]
    [InlineData("30s", 0x18)]
    [InlineData("35s", 0x28)]
    [InlineData("40s", 0x38)]
    [InlineData("47s", 0x48)]
    [InlineData("53s", 0x58)]
    [InlineData("60s", 0x68)]
    [InlineData("2m", 0x78)]
    [InlineData("3m", 0x88)]
    [InlineData("4m", 0x98)]
    [InlineData("5m", 0xa8)]
    [InlineData("6m", 0xb8)]
    [InlineData("7m", 0xc8)]
    [InlineData("8m", 0xd8)]
    [InlineData("9m", 0xe8)]
    public async Task OutputOff_maps_delay_grid_to_index(string id, int expectedIndex)
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);
        var delay = driver.Capabilities.OutputOffDelays.Single(option => option.Id == id);

        var result = await driver.ExecuteAsync(UpsCommand.OutputOffAfter(delay), CancellationToken.None);

        Assert.Equal(CommandResultStatus.Ok, result.Status);
        var request = Assert.Single(transport.Requests);
        Assert.Equal((ushort)expectedIndex, request.Index);
        Assert.Equal(TestProtocol.DescriptorLength, request.Length);
    }

    [Fact]
    public async Task OutputOff_without_delay_fails_without_sending()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);

        var result = await driver.ExecuteAsync(UpsCommand.OutputOff, CancellationToken.None);

        Assert.Equal(CommandResultStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task OutputOff_with_mismatched_delay_time_fails_without_sending()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);
        var forged = new DelayOption("3m", TimeSpan.FromSeconds(1));

        var result = await driver.ExecuteAsync(UpsCommand.OutputOffAfter(forged), CancellationToken.None);

        Assert.Equal(CommandResultStatus.Failed, result.Status);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Timed_test_capability_placeholder_fails_without_sending()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);

        var result = await driver.ExecuteAsync(UpsCommand.BatteryTestTimed, CancellationToken.None);

        Assert.Equal(CommandResultStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ReadStatusAsync_retries_malformed_descriptor_bytes()
    {
        var statusCalls = 0;
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device, (index, _) => index switch
        {
            TestProtocol.FirmwareIndex => TestProtocol.Descriptor(TestProtocol.FirmwareV38),
            TestProtocol.StatusIndex => ++statusCalls == 1
                ? new byte[] { 0x06, 0x00, 0x28, 0x00, 0x29, 0x00 }
                : TestProtocol.Descriptor(TestProtocol.Q1Nominal),
            _ => throw new InvalidOperationException(TestProtocol.FormatUnexpectedIndex(index)),
        });
        await using var driver = CreateDriver(transport);

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        Assert.Equal(37, snapshot.LoadPercent);
        Assert.Equal(2, statusCalls);
    }

    [Fact]
    public async Task OutputOff_with_unknown_delay_fails_without_sending()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);
        var unknown = new DelayOption("unknown", TimeSpan.FromSeconds(1));

        var result = await driver.ExecuteAsync(UpsCommand.OutputOffAfter(unknown), CancellationToken.None);

        Assert.Equal(CommandResultStatus.Failed, result.Status);
        Assert.Contains("unknown", result.Reason, StringComparison.Ordinal);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_validates_arguments_and_cancellation()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device).WithDefault(TestProtocol.NoAck);
        await using var driver = CreateDriver(transport);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await driver.ExecuteAsync(null!, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await driver.ExecuteAsync(UpsCommand.BatteryTestQuick, cts.Token));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Capabilities_describe_the_mec0003_protocol()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device);
        await using var driver = CreateDriver(transport);

        var capabilities = driver.Capabilities;

        Assert.Equal(
            new[]
            {
                UpsMeasurement.InputVoltage,
                UpsMeasurement.InputFaultVoltage,
                UpsMeasurement.OutputVoltage,
                UpsMeasurement.LoadPercent,
                UpsMeasurement.FrequencyHz,
                UpsMeasurement.BatteryVoltage,
                UpsMeasurement.TemperatureC,
            },
            capabilities.Measurements.Order());
        Assert.DoesNotContain(UpsMeasurement.BatteryChargePercent, capabilities.Measurements);
        Assert.DoesNotContain(UpsMeasurement.RuntimeRemaining, capabilities.Measurements);
        Assert.Equal(
            new[]
            {
                UpsCommandKind.BatteryTestQuick,
                UpsCommandKind.BatteryTestTimed,
                UpsCommandKind.BatteryTestDeep,
                UpsCommandKind.CancelTest,
                UpsCommandKind.ToggleBeeper,
                UpsCommandKind.OutputOff,
                UpsCommandKind.CancelOutputOff,
            },
            capabilities.Commands.Select(static command => command.Kind).Order());
        Assert.Equal(14, capabilities.OutputOffDelays.Count);
        Assert.Equal(new DelayOption("30s", TimeSpan.FromSeconds(30)), capabilities.OutputOffDelays[0]);
        Assert.Equal(new DelayOption("3m", TimeSpan.FromMinutes(3)), capabilities.OutputOffDelays.Single(static option => option.Id == "3m"));
        Assert.Equal(new DelayOption("9m", TimeSpan.FromMinutes(9)), capabilities.OutputOffDelays[^1]);
        Assert.False(capabilities.CanCancelOutputOff);
    }

    [Fact]
    public void Factory_metadata_declares_pacing_and_documentation()
    {
        var factory = new Mec0003DriverFactory();

        Assert.Equal("mec0003", factory.DriverId);
        Assert.Equal("MEC0003 (Mega(USB))", factory.Info.DisplayName);
        Assert.Equal("megatec-q1-usb-string-descriptor", factory.Info.ProtocolFamily);
        Assert.Equal(TimeSpan.FromMilliseconds(500), factory.Info.Pacing.MinInterval);
        Assert.Equal(1, factory.Info.Pacing.MaxInFlight);
        Assert.Equal(new Uri("https://github.com/gersur/mecmon/blob/master/docs/protocol.md", UriKind.Absolute), factory.Info.DocumentationUri);
    }

    [Fact]
    public void Factory_matches_only_the_mec0003_hid_identity()
    {
        var factory = new Mec0003DriverFactory();

        Assert.True(factory.Matches(TestProtocol.Mec0003Device));
        Assert.False(factory.Matches(TestProtocol.Mec0003Device with { VendorId = 0x0002 }));
        Assert.False(factory.Matches(TestProtocol.Mec0003Device with { ProductId = 0x0001 }));
        Assert.False(factory.Matches(TestProtocol.Mec0003Device with { Product = "other" }));
        Assert.False(factory.Matches(TestProtocol.Mec0003Device with { TransportKind = TransportKind.Serial }));
        Assert.Throws<ArgumentNullException>(() => factory.Matches(null!));
    }

    [Fact]
    public async Task ProbeAsync_matches_product_and_parseable_q1()
    {
        var factory = new Mec0003DriverFactory();
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.ProductIndex, TestProtocol.Product)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Nominal);

        var result = await factory.ProbeAsync(transport, CancellationToken.None);

        Assert.True(result.Matched);
        Assert.Null(result.Reason);
        Assert.Equal(
            new[]
            {
                (TestProtocol.ProductIndex, TestProtocol.DescriptorLength),
                (TestProtocol.StatusIndex, TestProtocol.DescriptorLength),
            },
            transport.Requests);
    }

    [Fact]
    public async Task ProbeAsync_rejects_wrong_product()
    {
        var factory = new Mec0003DriverFactory();
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.ProductIndex, "OTHER");

        var result = await factory.ProbeAsync(transport, CancellationToken.None);

        Assert.False(result.Matched);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task ProbeAsync_rejects_invalid_or_all_zero_q1()
    {
        var factory = new Mec0003DriverFactory();
        var invalid = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.ProductIndex, TestProtocol.Product)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Quirk);
        var allZero = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.ProductIndex, TestProtocol.Product)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1AllZero);

        var invalidResult = await factory.ProbeAsync(invalid, CancellationToken.None);
        var allZeroResult = await factory.ProbeAsync(allZero, CancellationToken.None);

        Assert.False(invalidResult.Matched);
        Assert.False(allZeroResult.Matched);
    }

    [Fact]
    public async Task ProbeAsync_rejects_non_hid_transport()
    {
        var factory = new Mec0003DriverFactory();
        await using var transport = new SerialOnlyTransport(TestProtocol.Mec0003Device with { TransportKind = TransportKind.Serial });

        var result = await factory.ProbeAsync(transport, CancellationToken.None);

        Assert.False(result.Matched);
    }

    [Fact]
    public async Task ProbeAsync_propagates_cancellation()
    {
        var factory = new Mec0003DriverFactory();
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await factory.ProbeAsync(transport, cts.Token));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Create_requires_an_hid_transport()
    {
        var factory = new Mec0003DriverFactory();
        await using var serial = new SerialOnlyTransport(TestProtocol.Mec0003Device);

        Assert.Throws<ArgumentNullException>(() => factory.Create(null!, serial, DriverOptions.Default));
        Assert.Throws<ArgumentNullException>(() => factory.Create(TestProtocol.Mec0003Device, null!, DriverOptions.Default));
        Assert.Throws<ArgumentNullException>(() => factory.Create(TestProtocol.Mec0003Device, serial, null!));
        Assert.Throws<NotSupportedException>(() => factory.Create(TestProtocol.Mec0003Device, serial, DriverOptions.Default));
    }

    [Fact]
    public async Task DisposeAsync_disposes_transport_once_and_blocks_further_use()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device)
            .With(TestProtocol.FirmwareIndex, TestProtocol.FirmwareV38)
            .With(TestProtocol.StatusIndex, TestProtocol.Q1Nominal);
        var driver = CreateDriver(transport);

        await driver.DisposeAsync();
        await driver.DisposeAsync();

        Assert.Equal(1, transport.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await driver.ReadStatusAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await driver.ExecuteAsync(UpsCommand.BatteryTestQuick, CancellationToken.None));
    }

    [Fact]
    public async Task Snapshot_numbers_are_finite()
    {
        var transport = new FakeHidTransport(TestProtocol.Mec0003Device, (index, _) => index switch
        {
            TestProtocol.FirmwareIndex => TestProtocol.Descriptor(TestProtocol.FirmwareV38),
            TestProtocol.StatusIndex => TestProtocol.Descriptor(TestProtocol.Q1ShutdownActive),
            _ => throw new InvalidOperationException(TestProtocol.FormatUnexpectedIndex(index)),
        });
        await using var driver = CreateDriver(transport);

        var snapshot = await driver.ReadStatusAsync(CancellationToken.None);

        AssertFinite(snapshot.InputVoltage);
        AssertFinite(snapshot.InputFaultVoltage);
        AssertFinite(snapshot.OutputVoltage);
        AssertFinite(snapshot.FrequencyHz);
        AssertFinite(snapshot.BatteryVoltage);
        AssertFinite(snapshot.TemperatureC);
        Assert.NotNull(snapshot.LoadPercent);
        Assert.Contains("FSD", snapshot.StatusTokens);
        Assert.DoesNotContain("TRIM", snapshot.StatusTokens);
        Assert.DoesNotContain("BOOST", snapshot.StatusTokens);
    }

    private static UpsCommand CommandFor(UpsCommandKind kind)
    {
        return kind switch
        {
            UpsCommandKind.BatteryTestQuick => UpsCommand.BatteryTestQuick,
            UpsCommandKind.BatteryTestDeep => UpsCommand.BatteryTestDeep,
            UpsCommandKind.CancelTest => UpsCommand.CancelTest,
            UpsCommandKind.ToggleBeeper => UpsCommand.ToggleBeeper,
            UpsCommandKind.CancelOutputOff => UpsCommand.CancelOutputOff,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported test command kind."),
        };
    }

    private static IUpsDriver CreateDriver(FakeHidTransport transport)
    {
        var factory = new Mec0003DriverFactory();
        return factory.Create(TestProtocol.Mec0003Device, transport, DriverOptions.Default);
    }

    private static void AssertFinite(double? value)
    {
        Assert.NotNull(value);
        Assert.True(double.IsFinite(value.Value));
    }
}
