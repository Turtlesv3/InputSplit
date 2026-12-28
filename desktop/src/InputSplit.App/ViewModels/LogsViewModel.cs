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
    public string LevelLabel => Level.ToUpperInvariant();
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
        CopyCommand = new RelayCommand(Copy, () => Rows.Count > 0);
        ShowAllCommand = new RelayCommand(() => SetFilter("all"));
        Rebuild();
        host.Log.EntryAdded += entry => _dispatcher.BeginInvoke(() => Add(entry));
    }

    public ObservableCollection<LogRow> Rows { get; } = [];
    public RelayCommand CopyCommand { get; }
    public RelayCommand ShowAllCommand { get; }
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

    public bool IsFiltered => _filter != "all";

    public string EmptyTitle => _filter switch
    {
        "info" => "No info entries yet",
        "warn" => "No warnings yet",
        "error" => "No errors yet",
        _ => "No log entries yet",
    };

    public string EmptyBody => _filter switch
    {
        "info" => "InputSplit, the helper and the hook have not logged any information-level events.",
        "warn" => "Nothing has needed a warning so far. Good news.",
        "error" => "Nothing has failed so far. Good news.",
        _ => "Events from InputSplit, the helper and the hook appear here as they happen.",
    };

    private void SetFilter(string filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        OnPropertyChanged(nameof(IsAll));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(IsWarn));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(IsFiltered));
        Rebuild();
    }

    private void Rebuild()
    {
        Rows.Clear();
        foreach (var entry in _host.Log.All())
        {
            if (Matches(entry)) Rows.Add(ToRow(entry));
        }
        RaiseListState();
    }

    private void Add(LogEntry entry)
    {
        if (!Matches(entry)) return;
        Rows.Add(ToRow(entry));
        while (Rows.Count > MaxRows) Rows.RemoveAt(0);
        RaiseListState();
    }

    private void RaiseListState()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyBody));
        CopyCommand.RaiseCanExecuteChanged();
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
            var count = Rows.Count;
            _host.Toast("Logs copied", count == 1 ? "1 visible line copied to the clipboard." : $"{count} visible lines copied to the clipboard.", "success");
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Clipboard unavailable: {ex.Message}");
            _host.Toast("Could not copy logs", "The clipboard is busy. Try again.", "warning");
        }
    }
}
