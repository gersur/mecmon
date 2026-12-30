using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Mecmon.Ui;

public partial class MainView : UserControl
{
    private MainViewModel? _viewModel;

    public MainView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
        {
            if (Bounds.Width > 0)
            {
                _viewModel.ApplyResponsiveWidth(Bounds.Width);
            }

            _viewModel.Start();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        (DataContext as MainViewModel)?.ApplyResponsiveWidth(e.NewSize.Width);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        var viewModel = _viewModel;
        _viewModel = null;
        if (viewModel is not null)
        {
            _ = viewModel.StopAsync();
        }
    }

    private async void OnExportLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null)
        {
            viewModel.SetLogMessage("Export is not supported in this environment.");
            return;
        }

        var format = viewModel.SelectedLogExportFormat;
        string extension;
        string mimeType;
        string? text = null;
        byte[]? binary = null;
        switch (format)
        {
            case "JSON":
                extension = "json";
                mimeType = "application/json";
                text = viewModel.BuildLogJson();
                break;
            case "Excel (.xlsx)":
                extension = "xlsx";
                mimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                binary = viewModel.BuildLogXlsx();
                break;
            default:
                extension = "csv";
                mimeType = "text/csv";
                text = viewModel.BuildLogCsv();
                break;
        }

        try
        {
            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export logs",
                SuggestedFileName = FormattableString.Invariant(
                    $"mecmon-logs-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}"),
                DefaultExtension = extension,
                FileTypeChoices =
                [
                    new FilePickerFileType(format)
                    {
                        Patterns = [FormattableString.Invariant($"*.{extension}")],
                        MimeTypes = [mimeType],
                    },
                ],
            });
            if (file is null)
            {
                return;
            }

            await using var stream = await file.OpenWriteAsync();
            if (binary is not null)
            {
                await stream.WriteAsync(binary);
            }
            else
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                await writer.WriteAsync(text);
            }

            viewModel.SetLogMessage(FormattableString.Invariant(
                $"Exported {viewModel.Events.Count} log rows to {file.Name}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            viewModel.SetLogMessage(FormattableString.Invariant($"Export failed: {ex.Message}"));
        }
    }

    private void OnLogSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || sender is not ListBox list)
        {
            return;
        }

        var selected = list.SelectedItems?.OfType<UiEventItem>().ToArray() ?? [];
        if (selected.Length == 0)
        {
            viewModel.SetSelectedLogDetails(null);
            return;
        }

        if (selected.Length > 1)
        {
            viewModel.SetSelectedLogDetails(FormattableString.Invariant($"{selected.Length} rows selected."));
            return;
        }

        var item = selected[0];
        viewModel.SetSelectedLogDetails(
            FormattableString.Invariant(
                $"Time: {item.TimeText}\nSeverity: {item.Severity}\nModule: {item.Module}\nDescription: {item.Description}"));
    }

    private async void OnCopyLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var rows = LogList.SelectedItems?.OfType<UiEventItem>().ToArray() ?? [];
        if (rows.Length == 0)
        {
            viewModel.SetLogMessage("Select one or more rows to copy.");
            return;
        }

        var text = string.Join(
            "\n",
            rows.Select(static item => FormattableString.Invariant(
                $"{item.TimeText}\t{item.Severity}\t{item.Module}\t{item.Description}")));
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            viewModel.SetLogMessage("Clipboard is not available.");
            return;
        }

        await clipboard.SetTextAsync(text);
        viewModel.SetLogMessage(FormattableString.Invariant($"Copied {rows.Length} log row(s)."));
    }
}
