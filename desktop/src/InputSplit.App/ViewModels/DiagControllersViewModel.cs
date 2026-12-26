using System.Collections.ObjectModel;
using InputSplit.App.Infrastructure;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

/// <summary>One connected gamepad card in the diagnostics drawer.</summary>
public sealed class DiagControllerItem
{
    public int Slot { get; init; }
    public int SlotNumber => Slot + 1;
    public string SlotLabel => $"SLOT {SlotNumber}";
    public GamepadModel Model { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string TransportLabel { get; init; } = "";
    public bool HasTransport { get; init; }
    public IReadOnlyList<string> Badges { get; init; } = [];
    public string AutomationName => $"Slot {SlotNumber}: {Title}";

    public static DiagControllerItem From(ResolvedController controller)
    {
        var model = controller.Model ?? GamepadModel.Generic;
        var modelName = GamepadModels.DisplayName(model);
        var name = controller.Name?.Trim() ?? "";
        var genericName = name.Length > 0 && model == GamepadModel.Generic;
        var title = genericName ? name : modelName;

        var subtitleParts = new List<string>();
        if (title != modelName) subtitleParts.Add(modelName);
        if (name.Length > 0 && !string.Equals(name, title, StringComparison.OrdinalIgnoreCase))
            subtitleParts.Add(name);
        subtitleParts.Add("Connected gamepad");
        var subtitle = string.Join(" · ", subtitleParts);

        var role = controller.Virtual == true
            ? "Virtual pad"
            : controller.Bridged == true
                ? "Bridged"
                : controller.Doubled
                    ? "Translated"
                    : "XInput";
        var badges = new List<string> { role };

        if (controller.Touchpad == true) badges.Add("Touchpad");
        if (controller.OwnerPid is int pid) badges.Add($"Owner PID {pid}");

        if (controller.Battery is { } battery)
        {
            if (battery.Type == "wired")
            {
                badges.Add("USB power");
            }
            else if (battery.Type is "alkaline" or "nimh" &&
                     !string.IsNullOrWhiteSpace(battery.Level) &&
                     battery.Level != "unknown")
            {
                var level = char.ToUpperInvariant(battery.Level[0]) + battery.Level[1..];
                badges.Add($"Battery {level}");
            }
        }

        var wireless = controller.Wireless;
        var transport = wireless switch
        {
            true => "WIRELESS",
            false => "USB",
            _ => "",
        };

        return new DiagControllerItem
        {
            Slot = controller.Slot,
            Model = model,
            Title = title,
            Subtitle = subtitle,
            TransportLabel = transport,
            HasTransport = transport.Length > 0,
            Badges = badges,
        };
    }
}

/// <summary>Connected controllers drawn in the diagnostics drawer.</summary>
public sealed class DiagControllersViewModel : ObservableObject
{
    private bool _helperReady = true;

    public ObservableCollection<DiagControllerItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;
    public bool HasControllers => Items.Count > 0;
    public string SummaryText => Items.Count == 0 ? "None" : Items.Count == 1 ? "1 connected" : $"{Items.Count} connected";
    public string EmptyTitle => "No controllers connected";
    public string EmptyBody => _helperReady
        ? "Connect an Xbox, PlayStation, Switch or other gamepad — its design shows up here while it is connected."
        : "The native helper is not ready, so controller details are unavailable right now.";

    public void Update(IReadOnlyList<ResolvedController> resolved)
    {
        Items.Clear();
        foreach (var controller in resolved
                     .Where(c => c.Connected && c.Model is not null)
                     .OrderBy(c => c.Slot))
        {
            Items.Add(DiagControllerItem.From(controller));
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasControllers));
        OnPropertyChanged(nameof(SummaryText));
    }

    public void SetHelperStatus(bool ready)
    {
        if (_helperReady == ready) return;
        _helperReady = ready;
        OnPropertyChanged(nameof(EmptyBody));
        if (!ready) Update([]);
    }
}
