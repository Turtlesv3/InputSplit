using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.Services;

/// <summary>One profile shown in the tray's Play submenu.</summary>
public sealed record TrayProfile(string Id, string Name);

/// <summary>System tray icon, menu and notifications: InputSplit keeps running here while a game is isolated.</summary>
public sealed class TrayService : IDisposable
{
    private const int MaxProfiles = 6;

    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _headerItem;
    private readonly WinForms.ToolStripMenuItem _statusItem;
    private readonly WinForms.ToolStripMenuItem _playItem;
    private readonly WinForms.ToolStripMenuItem _stopItem;
    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _activeIcon;
    private readonly Drawing.Bitmap? _headerImage;
    private readonly Drawing.Bitmap _idleDot;
    private readonly Drawing.Bitmap _liveDot;
    private readonly Drawing.Font _headerFont;
    private readonly Action _open;
    private readonly Action<string> _playProfile;
    private readonly Func<IReadOnlyList<TrayProfile>> _profiles;
    private readonly Action? _toastClosed;
    private readonly List<IntPtr> _hicons = [];

    private TrayToastWindow? _toast;
    private bool _live;
    private bool _canPlay = true;
    private string? _game;

    public TrayService(
        Action open,
        Action openSettings,
        Action stopIsolation,
        Action exit,
        Action<string> playProfile,
        Func<IReadOnlyList<TrayProfile>> profiles,
        Action? toastClosed = null)
    {
        _open = open;
        _playProfile = playProfile;
        _profiles = profiles;
        _toastClosed = toastClosed;
        _idleIcon = LoadPngIcon("tray.png") ?? LoadFileIcon("icon.ico") ?? Drawing.SystemIcons.Application;
        _activeIcon = LoadPngIcon("tray-active.png") ?? LoadFileIcon("icon.ico") ?? Drawing.SystemIcons.Application;
        _headerImage = LoadMenuImage("icon.png");
        _idleDot = CreateDot(TrayPalette.TextFaint);
        _liveDot = CreateDot(TrayPalette.Accent);
        _headerFont = new Drawing.Font(WinForms.Control.DefaultFont ?? new Drawing.Font("Segoe UI", 9f), Drawing.FontStyle.Bold);
        var renderer = new TrayMenuRenderer();

        _headerItem = new WinForms.ToolStripMenuItem("InputSplit")
        {
            Enabled = false,
            Image = _headerImage,
            Font = _headerFont,
            Padding = new WinForms.Padding(0, 4, 0, 4),
        };
        _statusItem = new WinForms.ToolStripMenuItem("Not isolating")
        {
            Enabled = false,
            Image = _idleDot,
            Padding = new WinForms.Padding(0, 2, 0, 2),
        };
        var openItem = new WinForms.ToolStripMenuItem("Open InputSplit", null, (_, _) => _open());
        _playItem = new WinForms.ToolStripMenuItem("Play");
        _playItem.DropDown = new WinForms.ToolStripDropDownMenu
        {
            Renderer = renderer,
            BackColor = TrayPalette.Background,
            ForeColor = TrayPalette.Text,
            ShowImageMargin = false,
            Padding = new WinForms.Padding(0, 4, 0, 4),
        };
        TrayMenuCorners.Apply((WinForms.ToolStripDropDown)_playItem.DropDown);
        _stopItem = new WinForms.ToolStripMenuItem("Stop isolation", null, (_, _) => stopIsolation()) { Enabled = false };
        var settingsItem = new WinForms.ToolStripMenuItem("Settings", null, (_, _) => openSettings());
        var exitItem = new WinForms.ToolStripMenuItem("Exit InputSplit", null, (_, _) => exit());

        _menu = new WinForms.ContextMenuStrip
        {
            Renderer = renderer,
            BackColor = TrayPalette.Background,
            ForeColor = TrayPalette.Text,
            Padding = new WinForms.Padding(0, 4, 0, 4),
        };
        TrayMenuCorners.Apply(_menu);
        _menu.Items.Add(_headerItem);
        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(openItem);
        _menu.Items.Add(_playItem);
        _menu.Items.Add(_stopItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) =>
        {
            _stopItem.Enabled = _live;
            _playItem.Enabled = _canPlay;
            RebuildPlayMenu();
        };

        _icon = new WinForms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = "InputSplit",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left) _open();
        };
        _icon.DoubleClick += (_, _) => _open();
    }

    public void Update(bool live, string? game, bool canPlay = true)
    {
        _live = live;
        _game = game;
        _canPlay = canPlay;
        _icon.Icon = live ? _activeIcon : _idleIcon;
        var tooltip = live && !string.IsNullOrEmpty(game) ? $"InputSplit - isolating {game}" : "InputSplit";
        _icon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _statusItem.Text = live
            ? (string.IsNullOrEmpty(game) ? "Isolating a game" : $"Isolating {game}") : "Not isolating";
        _statusItem.Image = live ? _liveDot : _idleDot;
        _stopItem.Enabled = live;
        _playItem.Enabled = canPlay;
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        void Show()
        {
            try
            {
                CloseToast();
                TrayToastWindow? toast = null;
                toast = new TrayToastWindow(() =>
                {
                    if (ReferenceEquals(_toast, toast)) _toast = null;
                    _toastClosed?.Invoke();
                });
                _toast = toast;
                toast.ShowToast(title, text, warning, _open);
            }
            catch (Exception)
            {
            }
        }
        if (dispatcher.CheckAccess()) Show();
        else dispatcher.BeginInvoke((Action)Show);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        CloseToast();
        _headerFont.Dispose();
        _headerImage?.Dispose();
        _idleDot.Dispose();
        _liveDot.Dispose();
        if (!ReferenceEquals(_idleIcon, _activeIcon))
        {
            _idleIcon.Dispose();
            _activeIcon.Dispose();
        }
        foreach (var handle in _hicons) DestroyIcon(handle);
        _hicons.Clear();
    }

    private void CloseToast()
    {
        var toast = _toast;
        _toast = null;
        if (toast is null) return;
        try
        {
            var dispatcher = toast.Dispatcher;
            if (dispatcher.CheckAccess()) toast.Close();
            else dispatcher.Invoke(toast.Close);
        }
        catch (Exception)
        {
        }
    }

    private void RebuildPlayMenu()
    {
        var old = _playItem.DropDownItems.Cast<WinForms.ToolStripItem>().ToList();
        _playItem.DropDownItems.Clear();
        foreach (var item in old) item.Dispose();

        IReadOnlyList<TrayProfile> profiles;
        try
        {
            profiles = _profiles();
        }
        catch (Exception)
        {
            profiles = [];
        }
        if (profiles.Count == 0)
        {
            _playItem.DropDownItems.Add(new WinForms.ToolStripMenuItem("No profiles yet") { Enabled = false });
            return;
        }
        foreach (var profile in profiles.Take(MaxProfiles))
        {
            var id = profile.Id;
            var name = string.IsNullOrWhiteSpace(profile.Name) ? "Unnamed profile" : profile.Name;
            var item = new WinForms.ToolStripMenuItem(name.Replace("&", "&&"), null, (_, _) => _playProfile(id));
            _playItem.DropDownItems.Add(item);
        }
    }

    private Drawing.Icon? LoadPngIcon(string name)
    {
        try
        {
            using var stream = OpenAsset(name);
            if (stream is null) return null;
            using var bitmap = new Drawing.Bitmap(stream);
            var size = WinForms.SystemInformation.SmallIconSize;
            using var resized = new Drawing.Bitmap(bitmap, new Drawing.Size(size.Width, size.Height));
            var handle = resized.GetHicon();
            _hicons.Add(handle);
            return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Drawing.Icon? LoadFileIcon(string name)
    {
        try
        {
            using var stream = OpenAsset(name);
            if (stream is null) return null;
            using var loaded = new Drawing.Icon(stream);
            return (Drawing.Icon)loaded.Clone();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Drawing.Bitmap? LoadMenuImage(string name)
    {
        try
        {
            using var stream = OpenAsset(name);
            if (stream is null) return null;
            using var source = new Drawing.Bitmap(stream);
            var size = WinForms.SystemInformation.SmallIconSize;
            return new Drawing.Bitmap(source, new Drawing.Size(size.Width, size.Height));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Drawing.Bitmap CreateDot(Drawing.Color color)
    {
        var bitmap = new Drawing.Bitmap(16, 16);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.Clear(Drawing.Color.Transparent);
        using var brush = new Drawing.SolidBrush(color);
        graphics.FillEllipse(brush, 5, 5, 6, 6);
        return bitmap;
    }

    // Packaged builds carry the icons as WPF resources; a repo checkout can also supply them
    // from resources\icons through NativePaths.
    private static Stream? OpenAsset(string name)
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri($"pack://application:,,,/InputSplit;component/Assets/{name}", UriKind.Absolute));
            if (resource?.Stream is not null) return resource.Stream;
        }
        catch (Exception)
        {
        }
        var path = NativePaths.FindIcon(name);
        return path is not null && File.Exists(path) ? File.OpenRead(path) : null;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
