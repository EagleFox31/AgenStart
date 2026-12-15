using Avalonia.Controls;
using Avalonia.Interactivity;
using AgenStart.Desktop.ViewModels;
using AgenStart.Desktop.ViewModels.Steps;

namespace AgenStart.Desktop.Views;

public sealed partial class InstallationView : UserControl
{
    public InstallationView()
    {
        InitializeComponent();
    }

    public event EventHandler? CancelRequested;
    public event EventHandler? ViewReportRequested;
    public event EventHandler<InstallationRowViewModel>? RetryRequested;

    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) =>
        CancelRequested?.Invoke(this, EventArgs.Empty);

    private void ViewReportButton_OnClick(object? sender, RoutedEventArgs e) =>
        ViewReportRequested?.Invoke(this, EventArgs.Empty);

    // Pause and resume act on the running session directly: no navigation or dialog is involved.
    private void PauseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstallationRowViewModel row } && DataContext is InstallationViewModel viewModel)
        {
            viewModel.PauseDownload(row);
        }
    }

    private void ResumeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstallationRowViewModel row } && DataContext is InstallationViewModel viewModel)
        {
            viewModel.ResumeDownload(row);
        }
    }

    private void PauseAllButton_OnClick(object? sender, RoutedEventArgs e) =>
        (DataContext as InstallationViewModel)?.PauseAllDownloads();

    private void ResumeAllButton_OnClick(object? sender, RoutedEventArgs e) =>
        (DataContext as InstallationViewModel)?.ResumeAllDownloads();

    private void RetryButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstallationRowViewModel row })
        {
            RetryRequested?.Invoke(this, row);
        }
    }
}
