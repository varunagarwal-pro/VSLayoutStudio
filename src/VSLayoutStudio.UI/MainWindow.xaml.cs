using System.Windows;
using Microsoft.Win32;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Operations;
using VSLayoutStudio.UI.ViewModels;

namespace VSLayoutStudio.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        App.ApplyTheme(_viewModel.ThemeMode);
        Closed += (_, _) => _viewModel.Dispose();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void NavDashboard_Click(object sender, RoutedEventArgs e) => _viewModel.SelectedNavIndex = 0;
    private void NavCatalog_Click(object sender, RoutedEventArgs e) => _viewModel.SelectedNavIndex = 1;
    private void NavCleanup_Click(object sender, RoutedEventArgs e) => _viewModel.SelectedNavIndex = 2;
    private void NavConsole_Click(object sender, RoutedEventArgs e) => _viewModel.SelectedNavIndex = 3;

    private void BrowseLayout_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Visual Studio Offline Layout Folder (< 80 characters)",
            InitialDirectory = System.IO.Directory.Exists(_viewModel.LayoutPath) ? _viewModel.LayoutPath : @"C:\"
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.LayoutPath = dialog.FolderName;
        }
    }

    private async void ImportBat_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import Legacy Download.bat or VS_Components.txt",
                Filter = "Batch & Component Lists (*.bat;*.cmd;*.txt)|*.bat;*.cmd;*.txt|All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) == true)
            {
                await _viewModel.ImportLegacyScriptAsync(dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Import Script", ex);
        }
    }

    private async void ImportVsConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import Visual Studio Configuration (.vsconfig)",
                Filter = "VS Config (*.vsconfig)|*.vsconfig|JSON Files (*.json)|*.json|All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) == true)
            {
                await _viewModel.ImportVsConfigAsync(dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Import .vsconfig", ex);
        }
    }

    private async void ExportVsConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export Validated .vsconfig",
                FileName = "layout.vsconfig",
                Filter = "VS Config (*.vsconfig)|*.vsconfig"
            };

            if (dialog.ShowDialog(this) == true)
            {
                await _viewModel.ExportVsConfigAsync(dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Export .vsconfig", ex);
        }
    }

    private async void ExportSupportBundle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save Diagnostics Support Bundle",
                FileName = $"VSLayoutStudio-Support-{DateTime.Now:yyyyMMdd-HHmm}.zip",
                Filter = "ZIP Archive (*.zip)|*.zip"
            };

            if (dialog.ShowDialog(this) == true)
            {
                await _viewModel.ExportSupportBundleAsync(dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Export Support Bundle", ex);
        }
    }

    private async void RestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { DataContext: ConfigSnapshotEntry snapshot })
            {
                var confirm = MessageBox.Show(
                    this,
                    $"Restore configuration snapshot '{snapshot.SnapshotId}' ({snapshot.CapturedFiles.Length} files) into '{_viewModel.LayoutPath}'?",
                    "Confirm Rollback",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirm == MessageBoxResult.Yes)
                {
                    await _viewModel.RestoreSnapshotAsync(snapshot);
                }
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Restore Snapshot", ex);
        }
    }

    private void HandleUiActionError(string actionName, Exception ex)
    {
        var logPath = CrashLogger.WriteCrashLog($"MainWindow.{actionName}", ex);
        MessageBox.Show(
            this,
            $"{actionName} failed: {ex.Message}\n\nDetails saved to:\n{logPath}",
            "VSLayout Studio — Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
