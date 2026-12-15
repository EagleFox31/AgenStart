using System;
using System.IO;
using AgenStart.Desktop.ViewModels.Steps;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace AgenStart.Desktop.Views;

public sealed partial class UninstallView : UserControl
{
    public UninstallView()
    {
        InitializeComponent();
    }

    private static UninstallProgramRowViewModel? RowOf(object? sender) =>
        (sender as Control)?.DataContext as UninstallProgramRowViewModel;

    private void OnPreparePlanClick(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row || DataContext is not UninstallViewModel vm)
        {
            return;
        }

        vm.SelectedProgram = row;
        if (vm.PreparePlanCommand.CanExecute(null))
        {
            vm.PreparePlanCommand.Execute(null);
        }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender)?.Program.InstallLocation is { } path
            && Directory.Exists(path)
            && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(new Uri(Path.GetFullPath(path)));
        }
    }

    private async void OnCopyNameClick(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(row.DisplayName);
        }
    }

    private async void OnSearchOnlineClick(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            var query = Uri.EscapeDataString($"{row.DisplayName} {row.Program.Publisher}".Trim());
            await launcher.LaunchUriAsync(new Uri($"https://duckduckgo.com/?q={query}"));
        }
    }
}
