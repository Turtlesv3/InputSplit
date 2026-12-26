using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class LogRow
{
    public string Time { get; init; } = "";
    public string Level { get; init; } = "";
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";
    public string Tone { get; init; } = "neutral";
    public string Line => $"{Time}  {Level.ToUpperInvariant(),-5}  [{Source}]  {Message}";
}

public sealed class LogsViewModel : ObservableObject
{
    private const int MaxRows = 1000;
    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private string _filter = "all";

    public LogsViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        CopyCommand = new RelayCommand(Copy);
        Rebuild();
        host.Log.EntryAdded += entry => _dispatcher.BeginInvoke(() => Add(entry));
    }

    public ObservableCollection<LogRow> Rows { get; } = [];
    public RelayCommand CopyCommand { get; }
    public bool IsEmpty => Rows.Count == 0;

    public bool IsAll
    {
        get => _filter == "all";
        set { if (value) SetFilter("all"); }
    }

    public bool IsInfo
    {
        get => _filter == "info";
        set { if (value) SetFilter("info"); }
    }

    public bool IsWarn
    {
        get => _filter == "warn";
        set { if (value) SetFilter("warn"); }
    }

    public bool IsError
    {
        get => _filter == "error";
        set { if (value) SetFilter("error"); }
    }

    private void SetFilter(string filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        Rebuild();
        OnPropertyChanged(nameof(IsAll));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(IsWarn));
        OnPropertyChanged(nameof(IsError));
    }

    private void Rebuild()
    {
        Rows.Clear();
        foreach (var entry in _host.Log.All())
        {
            if (Matches(entry)) Rows.Add(ToRow(entry));
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void Add(LogEntry entry)
    {
        if (!Matches(entry)) return;
        Rows.Add(ToRow(entry));
        while (Rows.Count > MaxRows) Rows.RemoveAt(0);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool Matches(LogEntry entry) => _filter switch
    {
        "info" => entry.Level == "info",
        "warn" => entry.Level == "warn",
        "error" => entry.Level == "error",
        _ => true,
    };

    private static LogRow ToRow(LogEntry entry) => new()
    {
        Time = entry.Time.ToLocalTime().ToString("HH:mm:ss"),
        Level = entry.Level,
        Source = entry.Source,
        Message = entry.Message,
        Tone = entry.Level switch
        {
            "error" => "danger",
            "warn" => "warning",
            "debug" => "neutral",
            _ => "info",
        },
    };

    private void Copy()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, Rows.Select(r => r.Line)));
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Clipboard unavailable: {ex.Message}");
        }
    }
}
