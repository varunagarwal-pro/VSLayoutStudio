using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Operations;
using VSLayoutStudio.UI.ViewModels;

namespace VSLayoutStudio.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private ScrollViewer? _logScrollViewer;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        App.ApplyTheme(_viewModel.ThemeMode);
        ProxyPasswordBox.Password = _viewModel.ProxyPassword;

        _viewModel.ConsoleLogs.CollectionChanged += ConsoleLogs_CollectionChanged;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
        };
        Loaded += async (_, _) => await _viewModel.InspectLocalLayoutAsync();
        Closed += (_, _) =>
        {
            _viewModel.ConsoleLogs.CollectionChanged -= ConsoleLogs_CollectionChanged;
            _viewModel.SaveSettingsOnClose();
            _viewModel.Dispose();
        };
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ProxyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb)
        {
            _viewModel.ProxyPassword = pb.Password;
        }
    }

    private void CopyCommandPreview_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_viewModel.CommandPreviewText))
        {
            Clipboard.SetText(_viewModel.CommandPreviewText);
            _viewModel.NotifyStatus("Command line copied to clipboard.");
        }
    }

    private async void PurgeOrphans_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var count = _viewModel.GetSelectedOrphanCount();
            if (count == 0)
            {
                _viewModel.NotifyStatus("No orphan folders selected for deletion.");
                return;
            }

            var confirm = MessageBox.Show(
                this,
                $"Permanently delete {count} selected orphan folder(s) from '{_viewModel.LayoutPath}'?\n\nThis cannot be undone.",
                "Confirm Orphan Purge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm == MessageBoxResult.Yes)
            {
                await _viewModel.DeleteSelectedOrphansAsync();
            }
        }
        catch (Exception ex)
        {
            HandleUiActionError("Purge Orphans", ex);
        }
    }

    private void OpenRepoLink_Click(object sender, RoutedEventArgs e)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "https://github.com/varunagarwal-pro/VSLayoutStudio",
            UseShellExecute = true
        });
    }

    private void ConsoleLogs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || ActivityLogListBox is null)
        {
            return;
        }

        _logScrollViewer ??= FindScrollViewer(ActivityLogListBox);
        if (_logScrollViewer is null)
        {
            return;
        }

        // Smart auto-scroll: only stick to bottom when the user is already near the bottom.
        var atBottom = _logScrollViewer.VerticalOffset >= _logScrollViewer.ScrollableHeight - 24;
        if (atBottom)
        {
            _logScrollViewer.ScrollToEnd();
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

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

    // Properly constrains maximized borderless WindowChrome windows to the active monitor's
    // taskbar work area so the bottom status bar and sidebar footer are never clipped.
    private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmGetMinMaxInfo = 0x0024;
        const int MonitorDefaultToNearest = 0x00000002;

        if (msg == WmGetMinMaxInfo)
        {
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var work = monitorInfo.rcWork;
                    var full = monitorInfo.rcMonitor;
                    mmi.ptMaxPosition.x = Math.Abs(work.left - full.left);
                    mmi.ptMaxPosition.y = Math.Abs(work.top - full.top);
                    mmi.ptMaxSize.x = Math.Abs(work.right - work.left);
                    mmi.ptMaxSize.y = Math.Abs(work.bottom - work.top);
                }
            }

            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }

        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative { public int left; public int top; public int right; public int bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointNative ptReserved;
        public PointNative ptMaxSize;
        public PointNative ptMaxPosition;
        public PointNative ptMinTrackSize;
        public PointNative ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectNative rcMonitor;
        public RectNative rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
}
