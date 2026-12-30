using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Mecmon.Ui;

public sealed class HistoryChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<UiHistorySample>?> SamplesProperty =
        AvaloniaProperty.Register<HistoryChart, IReadOnlyList<UiHistorySample>?>(nameof(Samples));

    public static readonly StyledProperty<UiHistoryMetric> MetricProperty =
        AvaloniaProperty.Register<HistoryChart, UiHistoryMetric>(nameof(Metric), UiHistoryMetric.Voltage);

    private static readonly IBrush FallbackGridBrush = new SolidColorBrush(Color.Parse("#64748B"));
    private static readonly IBrush FallbackBorderBrush = new SolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly IBrush FallbackInputBrush = new SolidColorBrush(Color.Parse("#0EA5E9"));
    private static readonly IBrush FallbackOutputBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush FallbackTooltipBackground = new SolidColorBrush(Color.Parse("#1F2937"));
    private static readonly IBrush FallbackTooltipText = new SolidColorBrush(Color.Parse("#F9FAFB"));
    private int _hoverIndex = -1;
    private Point _pointerPosition;

    static HistoryChart()
    {
        AffectsRender<HistoryChart>(SamplesProperty, MetricProperty);
    }

    public IReadOnlyList<UiHistorySample>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public UiHistoryMetric Metric
    {
        get => GetValue(MetricProperty);
        set => SetValue(MetricProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var gridBrush = FindBrush("ChartGridBrush", FallbackGridBrush);
        var borderBrush = FindBrush("ChartBorderBrush", FallbackBorderBrush);
        var textBrush = FindBrush("TextSecondary", FallbackBorderBrush);
        var cardBrush = FindBrush("CardBackground", FallbackTooltipBackground);
        var tooltipTextBrush = FindBrush("TextPrimary", FallbackTooltipText);
        var inputBrush = FindBrush("ChartInputBrush", FallbackInputBrush);
        var outputBrush = FindBrush("ChartOutputBrush", FallbackOutputBrush);

        var plot = GetPlotRect(width, height);
        context.DrawRectangle(null, new Pen(borderBrush, 1), plot);

        var samples = Samples;
        if (samples is null || samples.Count < 2)
        {
            DrawCenteredText(context, plot, "No history data yet", textBrush);
            return;
        }

        var start = samples[0].Timestamp;
        var end = samples[^1].Timestamp;
        var span = (end - start).TotalSeconds;
        if (span <= 0)
        {
            DrawCenteredText(context, plot, "No history data yet", textBrush);
            return;
        }

        var metric = Metric;
        var series = BuildSeries(metric, inputBrush, outputBrush);
        if (!TryGetRange(samples, metric, series, out var minValue, out var maxValue, out var tickStep))
        {
            DrawCenteredText(context, plot, "No data for this metric yet", textBrush);
            return;
        }

        var gridPen = new Pen(gridBrush, 1, DashStyle.Dash);
        var unit = MetricUnit(metric);
        for (var value = minValue; value <= maxValue + (tickStep / 2); value += tickStep)
        {
            var y = plot.Bottom - (((value - minValue) / (maxValue - minValue)) * plot.Height);
            context.DrawLine(gridPen, new Point(plot.X, y), new Point(plot.Right, y));
            var label = CreateText(FormatAxisValue(value, tickStep, unit), 11, textBrush);
            context.DrawText(label, new Point(plot.X - label.Width - 6, y - label.Height / 2));
        }

        var middle = start.AddSeconds(span / 2);
        DrawXLabel(context, plot, start, 0, 0, textBrush);
        DrawXLabel(context, plot, middle, 0.5, 0, textBrush);
        DrawXLabel(context, plot, end, 1, 1, textBrush);
        var midX = plot.X + (plot.Width / 2);
        context.DrawLine(gridPen, new Point(midX, plot.Y), new Point(midX, plot.Bottom));

        for (var i = 0; i < series.Length; i++)
        {
            DrawSeries(context, samples, series[i], start, span, plot, minValue, maxValue);
        }

        if (_hoverIndex >= 0 && _hoverIndex < samples.Count)
        {
            var hovered = samples[_hoverIndex];
            var fraction = (hovered.Timestamp - start).TotalSeconds / span;
            var x = plot.X + (fraction * plot.Width);
            context.DrawLine(new Pen(borderBrush, 1, DashStyle.Dash), new Point(x, plot.Y), new Point(x, plot.Bottom));
            for (var i = 0; i < series.Length; i++)
            {
                if (series[i].Selector(hovered) is not { } value)
                {
                    continue;
                }

                var y = plot.Bottom - (((Math.Clamp(value, minValue, maxValue) - minValue) / (maxValue - minValue)) * plot.Height);
                context.DrawEllipse(series[i].Pen.Brush, null, new Point(x, y), 4, 4);
            }

            DrawTooltip(context, plot, samples[_hoverIndex], cardBrush, borderBrush, tooltipTextBrush);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var samples = Samples;
        if (samples is null || samples.Count < 2)
        {
            ClearHover();
            return;
        }

        var start = samples[0].Timestamp;
        var span = (samples[^1].Timestamp - start).TotalSeconds;
        if (span <= 0)
        {
            ClearHover();
            return;
        }

        var plot = GetPlotRect(Bounds.Width, Bounds.Height);
        var position = e.GetPosition(this);
        if (position.X < plot.X - 8 || position.X > plot.Right + 8 ||
            position.Y < plot.Y - 8 || position.Y > plot.Bottom + 8)
        {
            ClearHover();
            return;
        }

        var fraction = Math.Clamp((position.X - plot.X) / plot.Width, 0, 1);
        var target = fraction * span;
        var nearest = 0;
        var nearestDistance = double.MaxValue;
        for (var i = 0; i < samples.Count; i++)
        {
            var distance = Math.Abs((samples[i].Timestamp - start).TotalSeconds - target);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = i;
            }
        }

        _hoverIndex = nearest;
        _pointerPosition = position;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearHover();
    }

    private void ClearHover()
    {
        if (_hoverIndex == -1)
        {
            return;
        }

        _hoverIndex = -1;
        InvalidateVisual();
    }

    private void DrawTooltip(
        DrawingContext context,
        Rect plot,
        UiHistorySample sample,
        IBrush background,
        IBrush border,
        IBrush textBrush)
    {
        var lines = new List<string>(7)
        {
            sample.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            FormattableString.Invariant($"Input: {FormatValue(sample.InputVoltage)} V"),
            FormattableString.Invariant($"Output: {FormatValue(sample.OutputVoltage)} V"),
            FormattableString.Invariant($"Input abnormal: {FormatValue(sample.InputFaultVoltage)} V"),
            FormattableString.Invariant($"Load: {sample.LoadPercent?.ToString(CultureInfo.InvariantCulture) ?? "—"} %"),
            FormattableString.Invariant($"Battery: {FormatValue(sample.BatteryVoltage)} V"),
            FormattableString.Invariant($"Temp: {FormatValue(sample.TemperatureC)} °C  ·  Freq: {FormatValue(sample.FrequencyHz)} Hz"),
        };

        var texts = new FormattedText[lines.Count];
        var width = 0.0;
        var height = 0.0;
        for (var i = 0; i < lines.Count; i++)
        {
            texts[i] = CreateText(lines[i], 11, textBrush);
            width = Math.Max(width, texts[i].Width);
            height += texts[i].Height + 2;
        }

        const double padding = 8;
        var boxWidth = width + (padding * 2);
        var boxHeight = height + (padding * 2) - 2;
        var x = _pointerPosition.X + 14;
        var y = _pointerPosition.Y + 14;
        if (x + boxWidth > plot.Right)
        {
            x = _pointerPosition.X - boxWidth - 14;
        }

        if (y + boxHeight > plot.Bottom)
        {
            y = _pointerPosition.Y - boxHeight - 14;
        }

        x = Math.Clamp(x, 4, Math.Max(4, Bounds.Width - boxWidth - 4));
        y = Math.Clamp(y, 4, Math.Max(4, Bounds.Height - boxHeight - 4));
        var box = new Rect(x, y, boxWidth, boxHeight);
        context.DrawRectangle(background, new Pen(border, 1), box, 6, 6);
        var lineY = y + padding;
        for (var i = 0; i < texts.Length; i++)
        {
            context.DrawText(texts[i], new Point(x + padding, lineY));
            lineY += texts[i].Height + 2;
        }
    }

    private static Series[] BuildSeries(UiHistoryMetric metric, IBrush inputBrush, IBrush outputBrush)
    {
        return metric switch
        {
            UiHistoryMetric.Voltage =>
            [
                new Series(static sample => sample.InputVoltage, new Pen(inputBrush, 2)),
                new Series(static sample => sample.OutputVoltage, new Pen(outputBrush, 2)),
            ],
            UiHistoryMetric.InputFaultVoltage =>
                [new Series(static sample => sample.InputFaultVoltage, new Pen(inputBrush, 2))],
            UiHistoryMetric.LoadPercent =>
                [new Series(static sample => sample.LoadPercent, new Pen(inputBrush, 2))],
            UiHistoryMetric.FrequencyHz =>
                [new Series(static sample => sample.FrequencyHz, new Pen(inputBrush, 2))],
            UiHistoryMetric.BatteryVoltage =>
                [new Series(static sample => sample.BatteryVoltage, new Pen(inputBrush, 2))],
            UiHistoryMetric.TemperatureC =>
                [new Series(static sample => sample.TemperatureC, new Pen(inputBrush, 2))],
            _ => [new Series(static sample => sample.InputVoltage, new Pen(inputBrush, 2))],
        };
    }

    private static bool TryGetRange(
        IReadOnlyList<UiHistorySample> samples,
        UiHistoryMetric metric,
        Series[] series,
        out double minValue,
        out double maxValue,
        out double tickStep)
    {
        var dataMin = double.MaxValue;
        var dataMax = double.MinValue;
        for (var i = 0; i < samples.Count; i++)
        {
            for (var s = 0; s < series.Length; s++)
            {
                if (series[s].Selector(samples[i]) is not { } value || double.IsNaN(value) || double.IsInfinity(value))
                {
                    continue;
                }

                dataMin = Math.Min(dataMin, value);
                dataMax = Math.Max(dataMax, value);
            }
        }

        if (dataMax < dataMin)
        {
            minValue = 0;
            maxValue = 100;
            tickStep = 25;
            return false;
        }

        if (metric is UiHistoryMetric.Voltage or UiHistoryMetric.InputFaultVoltage)
        {
            minValue = 0;
            var top = Math.Max(100, dataMax);
            tickStep = NiceStep(top / 4);
            if (tickStep <= 0)
            {
                tickStep = 50;
            }

            maxValue = Math.Ceiling(top / tickStep) * tickStep;
            return true;
        }

        if (metric == UiHistoryMetric.LoadPercent)
        {
            minValue = 0;
            maxValue = 100;
            tickStep = 25;
            return true;
        }

        var pad = metric == UiHistoryMetric.TemperatureC ? 2 : 1;
        var min = dataMin - pad;
        var max = dataMax + pad;
        var minSpan = metric == UiHistoryMetric.TemperatureC ? 4 : 2;
        if (max - min < minSpan)
        {
            var center = (min + max) / 2;
            min = center - (minSpan / 2);
            max = center + (minSpan / 2);
        }

        tickStep = NiceStep((max - min) / 4);
        if (tickStep <= 0)
        {
            tickStep = 1;
        }

        minValue = Math.Floor(min / tickStep) * tickStep;
        maxValue = Math.Ceiling(max / tickStep) * tickStep;
        return true;
    }

    private static double NiceStep(double rough)
    {
        if (rough <= 0 || double.IsNaN(rough) || double.IsInfinity(rough))
        {
            return 1;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var normalized = rough / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    private static string MetricUnit(UiHistoryMetric metric) => metric switch
    {
        UiHistoryMetric.Voltage => "V",
        UiHistoryMetric.InputFaultVoltage => "V",
        UiHistoryMetric.LoadPercent => "%",
        UiHistoryMetric.FrequencyHz => "Hz",
        UiHistoryMetric.BatteryVoltage => "V",
        UiHistoryMetric.TemperatureC => "°C",
        _ => string.Empty,
    };

    private static string FormatAxisValue(double value, double step, string unit)
    {
        var format = step >= 1 ? "0" : step >= 0.1 ? "0.0" : "0.00";
        return FormattableString.Invariant($"{value.ToString(format, CultureInfo.InvariantCulture)} {unit}");
    }

    private static string FormatValue(double? value)
    {
        return value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "—";
    }

    private static Rect GetPlotRect(double width, double height)
    {
        return new Rect(66, 12, Math.Max(1, width - 78), Math.Max(1, height - 40));
    }

    private IBrush FindBrush(string key, IBrush fallback)
    {
        return this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;
    }

    private static FormattedText CreateText(string text, double size, IBrush brush)
    {
        return new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            size,
            brush);
    }

    private static void DrawCenteredText(DrawingContext context, Rect plot, string message, IBrush brush)
    {
        var text = CreateText(message, 13, brush);
        context.DrawText(
            text,
            new Point(plot.X + ((plot.Width - text.Width) / 2), plot.Y + ((plot.Height - text.Height) / 2)));
    }

    private static void DrawXLabel(
        DrawingContext context,
        Rect plot,
        DateTimeOffset timestamp,
        double fraction,
        double alignment,
        IBrush brush)
    {
        var text = CreateText(timestamp.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), 11, brush);
        var x = plot.X + (plot.Width * fraction) - (text.Width * alignment);
        context.DrawText(text, new Point(x, plot.Bottom + 5));
    }

    private static void DrawSeries(
        DrawingContext context,
        IReadOnlyList<UiHistorySample> samples,
        Series series,
        DateTimeOffset start,
        double spanSeconds,
        Rect plot,
        double minValue,
        double maxValue)
    {
        var geometry = new StreamGeometry();
        var hasFigure = false;
        var figureOpen = false;
        using (var stream = geometry.Open())
        {
            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                if (series.Selector(sample) is not { } value)
                {
                    if (figureOpen)
                    {
                        stream.EndFigure(false);
                        figureOpen = false;
                    }

                    continue;
                }

                var x = plot.X + (((sample.Timestamp - start).TotalSeconds / spanSeconds) * plot.Width);
                var clamped = Math.Clamp(value, minValue, maxValue);
                var y = plot.Bottom - (((clamped - minValue) / (maxValue - minValue)) * plot.Height);
                var point = new Point(x, y);
                if (!figureOpen)
                {
                    stream.BeginFigure(point, false);
                    hasFigure = true;
                    figureOpen = true;
                }
                else
                {
                    stream.LineTo(point);
                }
            }

            if (figureOpen)
            {
                stream.EndFigure(false);
            }
        }

        if (hasFigure)
        {
            context.DrawGeometry(null, series.Pen, geometry);
        }
    }

    private sealed record Series(Func<UiHistorySample, double?> Selector, Pen Pen);
}
