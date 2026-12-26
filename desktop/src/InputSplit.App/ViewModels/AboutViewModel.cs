using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class AboutViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private BackendState _backend;

    public AboutViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        _backend = host.Helper.State;
        OpenDataFolderCommand = new RelayCommand(() => _host.OpenFolder(_host.AppDataDirectory));
        OpenLogsFolderCommand = new RelayCommand(() => _host.OpenFolder(_host.LogsDirectory));
        OpenProjectCommand = new RelayCommand(() => _host.OpenUrl(ProductInfo.RepositoryUrl));
        OpenSourceCommand = new RelayCommand(() => _host.OpenUrl(ProductInfo.RepositoryUrl));
        ReportProblemCommand = new RelayCommand(ReportProblem);
        DocumentationCommand = new RelayCommand(() => _host.OpenUrl(ProductInfo.DocsUrl));
        LicenseCommand = new RelayCommand(() => _host.OpenUrl(ProductInfo.LicenseUrl));
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());
        ExportDiagnosticsCommand = new RelayCommand(ExportDiagnostics);
        host.Helper.StateChanged += state => _dispatcher.BeginInvoke(() =>
        {
            _backend = state;
            RaiseInfo();
        });
        RefreshInfo();
    }

    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand OpenProjectCommand { get; }
    public RelayCommand OpenSourceCommand { get; }
    public RelayCommand ReportProblemCommand { get; }
    public RelayCommand DocumentationCommand { get; }
    public RelayCommand LicenseCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }
    public RelayCommand ExportDiagnosticsCommand { get; }

    public event Action? OpenDiagnosticsRequested;

    public string Version => _host.Version;
    public string VersionBadge => $"Version {_host.Version}";
    public string RuntimeText => $".NET {Environment.Version} · {RuntimeInformation.ProcessArchitecture} · WPF";
    public string HelperPath => _host.HelperPath ?? "Not found";
    public string DataPath => _host.AppDataDirectory;
    public string LogPath => Path.Combine(_host.LogsDirectory, NativePaths.LogFileName);
    public string HelperVersion => _backend.HelperVersion ?? "Not running";
    public string WindowsBuild => _backend.WindowsBuild is int build ? $"Windows build {build}" : "Unknown";
    public string ElevationText => _backend.Status != BackendStatus.Ready ? "Unknown" : _backend.IsElevated ? "Elevated" : "Standard user";
    public string HookText => _backend.Status != BackendStatus.Ready
        ? "Unknown"
        : _backend.HookDllFound ? "Hook DLL found" : "Hook DLL missing";
    public string EmergencyHotkey => string.IsNullOrEmpty(_backend.EmergencyHotkey) ? ProductInfo.EmergencyHotkey : _backend.EmergencyHotkey;
    public string BackendSummary => _backend.Status switch
    {
        BackendStatus.Ready => "Ready",
        BackendStatus.Starting => "Starting",
        BackendStatus.Restarting => "Restarting",
        BackendStatus.Crashed => "Crashed",
        _ => "Unavailable",
    };

    private void ExportDiagnostics()
    {
        var path = _host.ExportDiagnostics();
        if (path is not null) _host.Toast("Diagnostics saved", path, "success");
    }

    private void ReportProblem()
    {
        var fileName = _host.ShowReportProblemDialog();
        if (fileName is not null)
            _host.Toast("Report saved", $"Attach {fileName} to the issue on the page that just opened.", "success");
    }

    private void RaiseInfo()
    {
        OnPropertyChanged(nameof(HelperVersion));
        OnPropertyChanged(nameof(WindowsBuild));
        OnPropertyChanged(nameof(ElevationText));
        OnPropertyChanged(nameof(HookText));
        OnPropertyChanged(nameof(EmergencyHotkey));
        OnPropertyChanged(nameof(BackendSummary));
    }

    private void RefreshInfo() => RaiseInfo();
}
