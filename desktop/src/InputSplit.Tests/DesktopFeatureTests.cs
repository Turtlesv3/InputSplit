using System.Text.Json;
using System.Text.Json.Nodes;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class DesktopFeatureTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("GamepadModels ids, names and translator resolution", GamepadModelsCases);
        runner.Add("ControllerVisualState normalizes live pad state", ControllerVisualStateCases);
        runner.Add("WindowPlacement clamps off-screen and undersized bounds", WindowPlacementCases);
        runner.AddAsync("SettingsStore persists windowBounds", WindowBoundsStoreCase);
    }

    private static ControllerInfo Pad(int slot, int? vendor, int? product, string kind = "gamepad", bool connected = true) => new()
    {
        Slot = slot,
        Connected = connected,
        Kind = kind,
        VendorId = vendor,
        ProductId = product,
        Wireless = false,
    };

    private static void GamepadModelsCases(TestContext t)
    {
        t.Eq(GamepadModels.FromIds(0x045e, 0x0b12), GamepadModel.XboxSeries, "Series X|S id");
        t.Eq(GamepadModels.FromIds(0x045e, 0x02ea), GamepadModel.XboxOne, "Xbox One S id");
        t.Eq(GamepadModels.FromIds(0x045e, 0x028e), GamepadModel.Xbox360, "Xbox 360 wired id");
        t.Eq(GamepadModels.FromIds(0x045e, 0x028f), GamepadModel.Xbox360, "Xbox 360 wireless id");
        t.Eq(GamepadModels.FromIds(0x054c, 0x0ce6), GamepadModel.DualSense, "DualSense id");
        t.Eq(GamepadModels.FromIds(0x054c, 0x0df2), GamepadModel.DualSense, "DualSense Edge id");
        t.Eq(GamepadModels.FromIds(0x054c, 0x09cc), GamepadModel.DualShock4, "DualShock 4 id");
        t.Eq(GamepadModels.FromIds(0x054c, 0x05c4), GamepadModel.DualShock4, "DualShock 4 v1 id");
        t.Eq(GamepadModels.FromIds(0x054c, 0x0268), GamepadModel.DualShock3, "DualShock 3 id");
        t.Eq(GamepadModels.FromIds(0x057e, 0x2009), GamepadModel.SwitchPro, "Switch Pro id");
        t.Eq(GamepadModels.FromIds(0x046d, 0xc21d), null, "unknown vendor is null");
        t.Eq(GamepadModels.FromIds(null, null), null, "missing ids are null");
        t.Eq(GamepadModels.FromName("DualSense Wireless Controller"), GamepadModel.DualSense, "name detects DualSense");
        t.Eq(GamepadModels.FromName("Xbox 360 Controller"), GamepadModel.Xbox360, "name detects Xbox 360");
        t.Eq(GamepadModels.FromName("Switch Pro Controller"), GamepadModel.SwitchPro, "name detects Switch Pro");
        t.Eq(GamepadModels.DisplayName(GamepadModel.DualShock4), "DualShock 4 (PS4)", "DS4 display name");
        t.Eq(GamepadModels.DisplayName(GamepadModel.XboxSeries), "Xbox Series X|S controller", "Series display name");

        // Ids XInput reports directly, including a non-Xbox pad that falls back to generic.
        var direct = GamepadModels.Resolve(new ControllerList
        {
            Controllers = [Pad(0, 0x045e, 0x0b12), Pad(1, 0x046d, 0xc21d)],
        });
        t.Eq(direct[0].Model, GamepadModel.XboxSeries, "direct Xbox Series");
        t.Eq(direct[1].Model, GamepadModel.Generic, "unknown pad is generic");

        // Translator slots (Steam / DS4Windows) take the physical HID pads behind them in order.
        var translated = GamepadModels.Resolve(new ControllerList
        {
            Controllers = [Pad(0, 0x28de, 0x11ff), Pad(1, 0x045e, 0x0b12), Pad(2, 0x045e, 0x028e)],
            HidGamepads =
            [
                new HidGamepad { VendorId = 0x054c, ProductId = 0x0ce6 },
                new HidGamepad { VendorId = 0x057e, ProductId = 0x2009 },
            ],
        });
        t.Eq(translated[0].Model, GamepadModel.DualSense, "virtual Valve slot matches DualSense");
        t.Eq(translated[0].Doubled, true, "virtual Valve slot is doubled");
        t.Eq(translated[1].Model, GamepadModel.XboxSeries, "real Series slot keeps its id");
        t.Eq(translated[1].Doubled, false, "real Series slot is not doubled");
        t.Eq(translated[2].Model, GamepadModel.SwitchPro, "360 translator slot matches Switch Pro");
        t.Eq(translated[2].Doubled, true, "360 translator slot is doubled");

        // A lone 360 id stays an Xbox 360; a lone Steam pad stays generic; missing ids are generic.
        var lone = GamepadModels.Resolve(new ControllerList
        {
            Controllers = [Pad(0, 0x045e, 0x028e), Pad(1, 0x28de, 0x11ff), Pad(2, null, null)],
        });
        t.Eq(lone[0].Model, GamepadModel.Xbox360, "lone 360 id");
        t.Eq(lone[1].Model, GamepadModel.Generic, "lone Steam pad is generic");
        t.Eq(lone[2].Model, GamepadModel.Generic, "missing ids are generic");

        // Empty slots and non-gamepad devices keep no model.
        var mixed = GamepadModels.Resolve(new ControllerList
        {
            Controllers = [Pad(0, 0x046d, 0xc24f, kind: "wheel"), Pad(1, null, null, connected: false)],
            HidGamepads = [new HidGamepad { VendorId = 0x054c, ProductId = 0x09cc }],
        });
        t.Eq(mixed[0].Model, null, "wheel has no gamepad model");
        t.Eq(mixed[1].Model, null, "empty slot has no model");

        // An old helper's bridge entry fills an otherwise empty slot and keeps it out of HID matching.
        var bridged = GamepadModels.Resolve(new ControllerList
        {
            Controllers = [Pad(0, 0x28de, 0x11ff), Pad(1, null, null, connected: false)],
            HidGamepads = [new HidGamepad { VendorId = 0x054c, ProductId = 0x0ce6 }],
            Bridged = [new BridgedPad { Slot = 1, VendorId = 0x054c, ProductId = 0x0ce6 }],
        });
        t.Eq(bridged[1].Connected, true, "bridged slot filled from bridge entry");
        t.Eq(bridged[1].Model, GamepadModel.DualSense, "bridged slot shows DualSense");
        t.Eq(bridged[1].Bridged, true, "bridged slot flagged bridged");
        t.Eq(bridged[0].Model, GamepadModel.Generic, "Valve slot gets nothing when the only HID pad is bridged");
        t.Eq(bridged[0].Doubled, false, "Valve slot not doubled when HID pad is bridged");

        // Current helper merges bridge metadata into the slot; bridged slots skip HID matching.
        var merged = GamepadModels.Resolve(new ControllerList
        {
            Controllers =
            [
                new ControllerInfo
                {
                    Slot = 0, Connected = true, Kind = "gamepad", VendorId = 0x045e, ProductId = 0x02ea,
                    Bridged = true, Virtual = true, Name = "Agent pad", OwnerPid = 4321,
                },
                new ControllerInfo
                {
                    Slot = 1, Connected = true, Kind = "gamepad", VendorId = 0x054c, ProductId = 0x0ce6,
                    Bridged = true, Virtual = false,
                },
                Pad(2, 0x045e, 0x028e),
            ],
            HidGamepads = [new HidGamepad { VendorId = 0x054c, ProductId = 0x09cc }],
            Bridged =
            [
                new BridgedPad { Slot = 0, VendorId = 0x045e, ProductId = 0x02ea, Virtual = true, Connected = true, Name = "Agent pad", OwnerPid = 4321 },
                new BridgedPad { Slot = 1, VendorId = 0x054c, ProductId = 0x0ce6, Virtual = false, Connected = true },
            ],
        });
        t.Eq(merged[0].Model, GamepadModel.XboxOne, "merged virtual pad uses its ids");
        t.Eq(merged[0].Virtual, true, "merged virtual pad keeps virtual flag");
        t.Eq(merged[0].Name, "Agent pad", "merged virtual pad keeps name");
        t.Eq(merged[0].Doubled, false, "merged virtual pad not HID-matched");
        t.Eq(merged[1].Model, GamepadModel.DualSense, "merged bridged DualSense uses physical ids");
        t.Eq(merged[1].Doubled, false, "merged bridged pad not HID-matched");
        t.Eq(merged[2].Model, GamepadModel.DualShock4, "translator slot takes remaining DS4");
        t.Eq(merged[2].Doubled, true, "translator slot marked doubled");
    }

    private static void ControllerVisualStateCases(TestContext t)
    {
        var empty = ControllerVisualState.From(null);
        t.Eq(empty.Buttons, 0, "null state has no buttons");
        t.Eq(empty.LeftStickX, 0.0, "null state centers left stick x");
        t.Eq(empty.LeftStickY, 0.0, "null state centers left stick y");
        t.Eq(empty.LeftTrigger, 0, "null state has no left trigger");
        t.Eq(empty.HasTouchpad, false, "null state has no touchpad");
        t.Eq(empty.Guide, false, "null state has no guide");

        var sparse = ControllerVisualState.From(new ControllerState
        {
            Slot = 0,
            Connected = true,
            Buttons = null,
            LeftTrigger = null,
            ThumbLX = null,
            ThumbLY = null,
        });
        t.Eq(sparse.Buttons, 0, "missing fields default to zero");
        t.Eq(sparse.LeftTrigger, 0, "missing trigger defaults to zero");
        t.Eq(sparse.HasTouchpad, false, "missing touchpad reports absent");
        t.Eq(sparse.Touch0Active, false, "missing touchpad has no active contact");

        var live = ControllerVisualState.From(new ControllerState
        {
            Slot = 1,
            Connected = true,
            Buttons = 0x1000 | 0x0200,
            Guide = true,
            LeftTrigger = 999,
            RightTrigger = -4,
            ThumbLX = -32768,
            ThumbLY = 32767,
            ThumbRX = 16384,
            ThumbRY = 0,
            Touchpad = new TouchpadState
            {
                Click = true,
                Width = 1920,
                Height = 1080,
                Contacts =
                [
                    new TouchContact { Id = 2, Active = true, X = 960, Y = 540 },
                    new TouchContact { Id = 5, Active = false, X = -100, Y = 2160 },
                ],
            },
        });
        t.Eq(live.Buttons, 0x1200, "button mask passes through");
        t.Eq(live.Guide, true, "guide flag passes through");
        t.Eq(live.LeftTrigger, 255, "left trigger clamps high");
        t.Eq(live.RightTrigger, 0, "right trigger clamps low");
        t.Eq(live.LeftStickX, -1.0, "left stick X clamps to -1");
        t.Eq(live.LeftStickY, 1.0, "left stick Y clamps to 1");
        t.Eq(Math.Round(live.RightStickX, 3), 0.5, "right stick X normalizes to 0.5");
        t.Eq(live.RightStickY, 0.0, "right stick Y zero stays centered");
        t.Eq(live.HasTouchpad, true, "touchpad present");
        t.Eq(live.TouchpadClick, true, "touchpad click passes through");
        t.Eq(live.Touch0Active, true, "first contact active");
        t.Eq(live.Touch0X, 0.5, "first contact X normalizes to 0.5");
        t.Eq(live.Touch0Y, 0.5, "first contact Y normalizes to 0.5");
        t.Eq(live.Touch1Active, false, "second contact inactive");
        t.Eq(live.Touch1X, 0.0, "negative contact X clamps to 0");
        t.Eq(live.Touch1Y, 1.0, "oversized contact Y clamps to 1");

        var noContacts = ControllerVisualState.From(new ControllerState
        {
            Slot = 0,
            Connected = true,
            Touchpad = new TouchpadState { Click = false, Width = 0, Height = 0, Contacts = [] },
        });
        t.Eq(noContacts.HasTouchpad, true, "empty touchpad still reports present");
        t.Eq(noContacts.Touch0Active, false, "empty touchpad has no first contact");
        t.Eq(noContacts.Touch0X, 0.0, "empty touchpad coordinate defaults to 0");
        t.Eq(noContacts.TouchpadClick, false, "empty touchpad is not clicked");
    }

    private static WindowPlacementArea Area(
        double vLeft = 0, double vTop = 0, double vWidth = 2560, double vHeight = 1440,
        double wLeft = 0, double wTop = 0, double wWidth = 2560, double wHeight = 1400) =>
        new(vLeft, vTop, vWidth, vHeight, wLeft, wTop, wWidth, wHeight);

    private static void WindowPlacementCases(TestContext t)
    {
        var first = WindowPlacement.Clamp(null, Area());
        t.Eq(first.Width, 1200.0, "default width");
        t.Eq(first.Height, 790.0, "default height");
        t.Eq(first.Left, 680.0, "default centered left");
        t.Eq(first.Top, 305.0, "default centered top on work area");
        t.Eq(first.Maximized, false, "default not maximized");

        var saved = WindowPlacement.Clamp(
            new WindowBounds { Left = 100, Top = 80, Width = 1280, Height = 800, Maximized = true }, Area());
        t.Eq(saved.Left, 100.0, "saved left kept");
        t.Eq(saved.Top, 80.0, "saved top kept");
        t.Eq(saved.Width, 1280.0, "saved width kept");
        t.Eq(saved.Height, 800.0, "saved height kept");
        t.Eq(saved.Maximized, true, "maximized state kept");

        var secondary = WindowPlacement.Clamp(
            new WindowBounds { Left = -1500, Top = 40, Width = 1200, Height = 790 },
            Area(vLeft: -1920, vWidth: 4480));
        t.Eq(secondary.Left, -1500.0, "left-side secondary monitor kept");
        t.Eq(secondary.Top, 40.0, "secondary monitor top kept");

        var offscreen = WindowPlacement.Clamp(
            new WindowBounds { Left = 4000, Top = 200, Width = 1000, Height = 700, Maximized = true }, Area());
        t.Eq(offscreen.Left, 780.0, "offscreen position re-centered horizontally");
        t.Eq(offscreen.Top, 350.0, "offscreen position re-centered vertically");
        t.Eq(offscreen.Width, 1000.0, "offscreen keeps saved size");
        t.Eq(offscreen.Maximized, true, "offscreen keeps maximized flag");

        var partial = WindowPlacement.Clamp(
            new WindowBounds { Left = 2300, Top = 100, Width = 1200, Height = 790 }, Area());
        t.Eq(partial.Left, 1360.0, "partially visible window shifted back on screen");
        t.Eq(partial.Top, 100.0, "visible vertical position kept");

        var tiny = WindowPlacement.Clamp(
            new WindowBounds { Left = 50, Top = 50, Width = 200, Height = 100 }, Area());
        t.Eq(tiny.Width, 760.0, "undersized width clamped to minimum");
        t.Eq(tiny.Height, 540.0, "undersized height clamped to minimum");
        t.Eq(tiny.Left, 50.0, "clamped size stays where it was");

        var huge = WindowPlacement.Clamp(
            new WindowBounds { Left = 100, Top = 100, Width = 4000, Height = 3000 }, Area());
        t.Eq(huge.Width, 2560.0, "oversized width clamped to desktop");
        t.Eq(huge.Height, 1440.0, "oversized height clamped to desktop");
        t.Eq(huge.Left, 0.0, "oversized window pulled to left edge");
        t.Eq(huge.Top, 0.0, "oversized window pulled to top edge");

        var nan = WindowPlacement.Clamp(
            new WindowBounds { Left = double.NaN, Top = 20, Width = 1100, Height = 700 }, Area());
        t.Eq(nan.Left, 730.0, "non-finite left re-centers");
        t.Eq(nan.Top, 350.0, "non-finite position re-centers top");

        var taskbar = WindowPlacement.Clamp(
            null, Area(wLeft: 60, wTop: 0, wWidth: 2500, wHeight: 1400));
        t.Eq(taskbar.Left, 710.0, "centered inside offset work area");
        t.Eq(taskbar.Top, 305.0, "centered vertically on work area");
    }

    private static async Task WindowBoundsStoreCase(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "settings.json");
        await File.WriteAllTextAsync(path, """
        {
          "theme": "dark",
          "windowBounds": { "left": 120.5, "top": -40, "width": 1100, "height": 700, "maximized": true }
        }
        """);
        var store = new SettingsStore(path);
        var loaded = store.Load();
        t.Check(loaded.WindowBounds is not null, "windowBounds loaded");
        t.Eq(loaded.WindowBounds!.Left, 120.5, "windowBounds left loaded");
        t.Eq(loaded.WindowBounds.Top, -40.0, "windowBounds top loaded");
        t.Eq(loaded.WindowBounds.Width, 1100.0, "windowBounds width loaded");
        t.Eq(loaded.WindowBounds.Height, 700.0, "windowBounds height loaded");
        t.Eq(loaded.WindowBounds.Maximized, true, "windowBounds maximized loaded");

        loaded.WindowBounds = new WindowBounds { Left = 44, Top = 66, Width = 1320, Height = 840, Maximized = false };
        await store.SaveAsync();
        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path)))
        {
            var bounds = doc.RootElement.GetProperty("windowBounds");
            t.Eq(bounds.GetProperty("left").GetDouble(), 44.0, "windowBounds left written");
            t.Eq(bounds.GetProperty("top").GetDouble(), 66.0, "windowBounds top written");
            t.Eq(bounds.GetProperty("width").GetDouble(), 1320.0, "windowBounds width written");
            t.Eq(bounds.GetProperty("height").GetDouble(), 840.0, "windowBounds height written");
            t.Eq(bounds.GetProperty("maximized").GetBoolean(), false, "windowBounds maximized written");
        }
        var reread = new SettingsStore(path).Load();
        t.Eq(reread.WindowBounds?.Width, 1320.0, "windowBounds width round-trips");
        t.Eq(reread.WindowBounds?.Maximized, false, "windowBounds maximized round-trips");

        await File.WriteAllTextAsync(path, """{ "windowBounds": { "left": 1, "top": 2, "width": 0, "height": 500 } }""");
        t.Eq(new SettingsStore(path).Load().WindowBounds, null, "zero-size windowBounds ignored");
        await File.WriteAllTextAsync(path, """{ "windowBounds": { "left": 1, "width": 500, "height": 500 } }""");
        t.Eq(new SettingsStore(path).Load().WindowBounds, null, "incomplete windowBounds ignored");
    }
}
