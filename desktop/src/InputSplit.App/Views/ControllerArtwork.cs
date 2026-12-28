// Vector drawings of the controllers InputSplit recognizes, drawn in a 480 x 300 space.
// Original artwork (no vendor assets): outlines are symmetric Bezier paths built from their
// left half, with the controls placed where they sit on the real controller. The palette
// comes from the active theme so the drawing follows light and dark mode.
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using InputSplit.Core;

namespace InputSplit.App.Views;

public sealed class ControllerArtwork : FrameworkElement
{
    private const double ViewW = 480;
    private const double ViewH = 300;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private const int PadUp = 0x0001;
    private const int PadDown = 0x0002;
    private const int PadLeft = 0x0004;
    private const int PadRight = 0x0008;
    private const int PadStart = 0x0010;
    private const int PadBack = 0x0020;
    private const int PadLeftThumb = 0x0040;
    private const int PadRightThumb = 0x0080;
    private const int PadLeftShoulder = 0x0100;
    private const int PadRightShoulder = 0x0200;
    private const int PadA = 0x1000;
    private const int PadB = 0x2000;
    private const int PadX = 0x4000;
    private const int PadY = 0x8000;
    private static readonly int[] DpadMasks = [PadUp, PadRight, PadDown, PadLeft];

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(GamepadModel), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(GamepadModel.Generic, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ButtonsProperty = DependencyProperty.Register(
        nameof(Buttons), typeof(int), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LeftStickXProperty = DoubleProperty(nameof(LeftStickX));
    public static readonly DependencyProperty LeftStickYProperty = DoubleProperty(nameof(LeftStickY));
    public static readonly DependencyProperty RightStickXProperty = DoubleProperty(nameof(RightStickX));
    public static readonly DependencyProperty RightStickYProperty = DoubleProperty(nameof(RightStickY));
    public static readonly DependencyProperty LeftTriggerProperty = IntProperty(nameof(LeftTrigger));
    public static readonly DependencyProperty RightTriggerProperty = IntProperty(nameof(RightTrigger));
    public static readonly DependencyProperty GuideProperty = BoolProperty(nameof(Guide));
    public static readonly DependencyProperty HasTouchpadProperty = BoolProperty(nameof(HasTouchpad));
    public static readonly DependencyProperty TouchpadClickProperty = BoolProperty(nameof(TouchpadClick));
    public static readonly DependencyProperty Touch0ActiveProperty = BoolProperty(nameof(Touch0Active));
    public static readonly DependencyProperty Touch1ActiveProperty = BoolProperty(nameof(Touch1Active));
    public static readonly DependencyProperty Touch0XProperty = DoubleProperty(nameof(Touch0X));
    public static readonly DependencyProperty Touch0YProperty = DoubleProperty(nameof(Touch0Y));
    public static readonly DependencyProperty Touch1XProperty = DoubleProperty(nameof(Touch1X));
    public static readonly DependencyProperty Touch1YProperty = DoubleProperty(nameof(Touch1Y));

    public static readonly DependencyProperty BodyBrushProperty = BrushProperty(nameof(BodyBrush));
    public static readonly DependencyProperty EdgeBrushProperty = BrushProperty(nameof(EdgeBrush));
    public static readonly DependencyProperty ShineBrushProperty = BrushProperty(nameof(ShineBrush));
    public static readonly DependencyProperty TriggerBrushProperty = BrushProperty(nameof(TriggerBrush));
    public static readonly DependencyProperty ButtonBrushProperty = BrushProperty(nameof(ButtonBrush));
    public static readonly DependencyProperty WellBrushProperty = BrushProperty(nameof(WellBrush));
    public static readonly DependencyProperty CapBrushProperty = BrushProperty(nameof(CapBrush));
    public static readonly DependencyProperty CapDishBrushProperty = BrushProperty(nameof(CapDishBrush));
    public static readonly DependencyProperty InkBrushProperty = BrushProperty(nameof(InkBrush));
    public static readonly DependencyProperty InkSoftBrushProperty = BrushProperty(nameof(InkSoftBrush));
    public static readonly DependencyProperty TouchBrushProperty = BrushProperty(nameof(TouchBrush));
    public static readonly DependencyProperty AccentBrushProperty = BrushProperty(nameof(AccentBrush));
    public static readonly DependencyProperty PressedBrushProperty = BrushProperty(nameof(PressedBrush));
    public static readonly DependencyProperty PressedInkBrushProperty = BrushProperty(nameof(PressedInkBrush));

    private static readonly Brush XboxGreen = FrozenBrush(0x56, 0xB3, 0x4A);
    private static readonly Brush XboxRed = FrozenBrush(0xE5, 0x48, 0x4D);
    private static readonly Brush XboxBlue = FrozenBrush(0x3B, 0x82, 0xF6);
    private static readonly Brush XboxYellow = FrozenBrush(0xF2, 0xB6, 0x4C);
    private static readonly Brush PsTriangle = FrozenBrush(0x3E, 0xCF, 0xB4);
    private static readonly Brush PsCircle = FrozenBrush(0xF2, 0x6B, 0x6B);
    private static readonly Brush PsCross = FrozenBrush(0x7A, 0xA6, 0xFF);
    private static readonly Brush PsSquare = FrozenBrush(0xE7, 0x8B, 0xD0);
    private static readonly Brush SilverOrb = CreateSilverOrb();
    private static readonly Typeface GlyphFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Dictionary<(string Text, int Size, int Dip), Geometry> GlyphCache = [];
    private static readonly Dictionary<string, Geometry> ShapeCache = [];
    private static readonly Dictionary<(Brush Brush, int Thickness), Pen> PenCache = [];

    public ControllerArtwork()
    {
        SetResourceReference(BodyBrushProperty, "ControllerBodyBrush");
        SetResourceReference(EdgeBrushProperty, "ControllerEdgeBrush");
        SetResourceReference(ShineBrushProperty, "ControllerShineBrush");
        SetResourceReference(TriggerBrushProperty, "ControllerTriggerBrush");
        SetResourceReference(ButtonBrushProperty, "ControllerButtonBrush");
        SetResourceReference(WellBrushProperty, "ControllerWellBrush");
        SetResourceReference(CapBrushProperty, "ControllerCapBrush");
        SetResourceReference(CapDishBrushProperty, "ControllerCapDishBrush");
        SetResourceReference(InkBrushProperty, "ControllerInkBrush");
        SetResourceReference(InkSoftBrushProperty, "ControllerInkSoftBrush");
        SetResourceReference(TouchBrushProperty, "ControllerTouchBrush");
        SetResourceReference(AccentBrushProperty, "AccentBrush");
        SetResourceReference(PressedBrushProperty, "AccentBrush");
        SetResourceReference(PressedInkBrushProperty, "OnAccentBrush");
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
    }

    public GamepadModel Model
    {
        get => (GamepadModel)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public int Buttons { get => (int)GetValue(ButtonsProperty); set => SetValue(ButtonsProperty, value); }
    public double LeftStickX { get => (double)GetValue(LeftStickXProperty); set => SetValue(LeftStickXProperty, value); }
    public double LeftStickY { get => (double)GetValue(LeftStickYProperty); set => SetValue(LeftStickYProperty, value); }
    public double RightStickX { get => (double)GetValue(RightStickXProperty); set => SetValue(RightStickXProperty, value); }
    public double RightStickY { get => (double)GetValue(RightStickYProperty); set => SetValue(RightStickYProperty, value); }
    public int LeftTrigger { get => (int)GetValue(LeftTriggerProperty); set => SetValue(LeftTriggerProperty, value); }
    public int RightTrigger { get => (int)GetValue(RightTriggerProperty); set => SetValue(RightTriggerProperty, value); }
    public bool Guide { get => (bool)GetValue(GuideProperty); set => SetValue(GuideProperty, value); }
    public bool HasTouchpad { get => (bool)GetValue(HasTouchpadProperty); set => SetValue(HasTouchpadProperty, value); }
    public bool TouchpadClick { get => (bool)GetValue(TouchpadClickProperty); set => SetValue(TouchpadClickProperty, value); }
    public bool Touch0Active { get => (bool)GetValue(Touch0ActiveProperty); set => SetValue(Touch0ActiveProperty, value); }
    public bool Touch1Active { get => (bool)GetValue(Touch1ActiveProperty); set => SetValue(Touch1ActiveProperty, value); }
    public double Touch0X { get => (double)GetValue(Touch0XProperty); set => SetValue(Touch0XProperty, value); }
    public double Touch0Y { get => (double)GetValue(Touch0YProperty); set => SetValue(Touch0YProperty, value); }
    public double Touch1X { get => (double)GetValue(Touch1XProperty); set => SetValue(Touch1XProperty, value); }
    public double Touch1Y { get => (double)GetValue(Touch1YProperty); set => SetValue(Touch1YProperty, value); }

    public Brush? BodyBrush { get => (Brush?)GetValue(BodyBrushProperty); set => SetValue(BodyBrushProperty, value); }
    public Brush? EdgeBrush { get => (Brush?)GetValue(EdgeBrushProperty); set => SetValue(EdgeBrushProperty, value); }
    public Brush? ShineBrush { get => (Brush?)GetValue(ShineBrushProperty); set => SetValue(ShineBrushProperty, value); }
    public Brush? TriggerBrush { get => (Brush?)GetValue(TriggerBrushProperty); set => SetValue(TriggerBrushProperty, value); }
    public Brush? ButtonBrush { get => (Brush?)GetValue(ButtonBrushProperty); set => SetValue(ButtonBrushProperty, value); }
    public Brush? WellBrush { get => (Brush?)GetValue(WellBrushProperty); set => SetValue(WellBrushProperty, value); }
    public Brush? CapBrush { get => (Brush?)GetValue(CapBrushProperty); set => SetValue(CapBrushProperty, value); }
    public Brush? CapDishBrush { get => (Brush?)GetValue(CapDishBrushProperty); set => SetValue(CapDishBrushProperty, value); }
    public Brush? InkBrush { get => (Brush?)GetValue(InkBrushProperty); set => SetValue(InkBrushProperty, value); }
    public Brush? InkSoftBrush { get => (Brush?)GetValue(InkSoftBrushProperty); set => SetValue(InkSoftBrushProperty, value); }
    public Brush? TouchBrush { get => (Brush?)GetValue(TouchBrushProperty); set => SetValue(TouchBrushProperty, value); }
    public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public Brush? PressedBrush { get => (Brush?)GetValue(PressedBrushProperty); set => SetValue(PressedBrushProperty, value); }
    public Brush? PressedInkBrush { get => (Brush?)GetValue(PressedInkBrushProperty); set => SetValue(PressedInkBrushProperty, value); }

    private static DependencyProperty BrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static DependencyProperty DoubleProperty(string name) => DependencyProperty.Register(
        name, typeof(double), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static DependencyProperty IntProperty(string name) => DependencyProperty.Register(
        name, typeof(int), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static DependencyProperty BoolProperty(string name) => DependencyProperty.Register(
        name, typeof(bool), typeof(ControllerArtwork),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        var layout = LayoutFor(Model);
        var body = BodyBrush ?? Brushes.DimGray;
        var edge = EdgeBrush ?? Brushes.Gray;
        var shine = ShineBrush ?? Brushes.Transparent;
        var trigger = TriggerBrush ?? Brushes.DimGray;
        var button = ButtonBrush ?? Brushes.DimGray;
        var well = WellBrush ?? Brushes.Black;
        var cap = CapBrush ?? Brushes.Gray;
        var capDish = CapDishBrush ?? Brushes.DarkGray;
        var ink = InkBrush ?? Brushes.LightGray;
        var inkSoft = InkSoftBrush ?? Brushes.Gray;
        var touch = TouchBrush ?? Brushes.DimGray;
        var accent = AccentBrush ?? Brushes.MediumPurple;
        var pressed = PressedBrush ?? accent;
        var pressedInk = PressedInkBrush ?? Brushes.White;
        var buttons = Buttons;
        var guide = Guide;
        var leftTrigger = Math.Clamp(LeftTrigger, 0, 255);
        var rightTrigger = Math.Clamp(RightTrigger, 0, 255);
        var leftX = Unit(LeftStickX);
        var leftY = Unit(LeftStickY);
        var rightX = Unit(RightStickX);
        var rightY = Unit(RightStickY);

        dc.PushTransform(new ScaleTransform(ActualWidth / ViewW, ActualHeight / ViewH));
        DrawShoulders(dc, layout, trigger, button, edge, pressed, leftTrigger, rightTrigger, buttons);
        DrawBody(dc, layout, body, edge, shine);
        if (layout.Touchpad is not null)
        {
            dc.DrawGeometry(touch, Pen(edge, 1.2), layout.Touchpad);
            DrawTouchpadState(dc, layout.Touchpad, pressed, pressedInk);
        }
        DrawLightStrips(dc, layout.LightStrips, accent);
        if (layout.Grille is Point grille) DrawGrille(dc, grille, well);
        DrawDpad(dc, layout, well, button, edge, inkSoft, pressed, pressedInk, buttons);
        DrawSticks(dc, layout, well, cap, capDish, edge, pressed, leftX, leftY, rightX, rightY, buttons);
        DrawFace(dc, layout, button, edge, ink, pressed, pressedInk, buttons);
        DrawCenter(dc, layout, button, edge, ink, inkSoft, pressed, pressedInk, buttons, guide);
        dc.Pop();
    }

    // ----- drawing ---------------------------------------------------------------------

    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;

    private static void DrawShoulders(DrawingContext dc, Layout layout, Brush trigger, Brush button, Brush edge,
        Brush pressed, int leftTrigger, int rightTrigger, int buttons)
    {
        var pen = Pen(edge, 1.2);
        dc.DrawGeometry(trigger, pen, layout.TriggerL);
        dc.DrawGeometry(trigger, pen, layout.TriggerR);
        DrawTriggerPressure(dc, layout.TriggerL, leftTrigger, pen, pressed);
        DrawTriggerPressure(dc, layout.TriggerR, rightTrigger, pen, pressed);
        dc.DrawGeometry((buttons & PadLeftShoulder) != 0 ? pressed : button, pen, layout.BumperL);
        dc.DrawGeometry((buttons & PadRightShoulder) != 0 ? pressed : button, pen, layout.BumperR);
    }

    private static void DrawTriggerPressure(DrawingContext dc, Geometry shape, int value, Pen outline, Brush pressed)
    {
        if (value <= 0) return;
        dc.PushOpacity(0.25 + 0.75 * value / 255.0);
        dc.DrawGeometry(pressed, null, shape);
        dc.Pop();
        dc.DrawGeometry(null, outline, shape);
    }

    private void DrawTouchpadState(DrawingContext dc, Geometry shape, Brush pressed, Brush pressedInk)
    {
        if (!HasTouchpad) return;
        if (TouchpadClick)
        {
            dc.PushOpacity(0.42);
            dc.DrawGeometry(pressed, null, shape);
            dc.Pop();
            dc.DrawGeometry(null, Pen(pressed, 2.0), shape);
        }
        var bounds = shape.Bounds;
        if (Touch0Active) DrawTouchPoint(dc, bounds, Touch0X, Touch0Y, pressed, pressedInk);
        if (Touch1Active) DrawTouchPoint(dc, bounds, Touch1X, Touch1Y, pressed, pressedInk);
    }

    private static void DrawTouchPoint(DrawingContext dc, Rect bounds, double u, double v, Brush pressed, Brush pressedInk)
    {
        var x = bounds.Left + Unit01(u) * bounds.Width;
        var y = bounds.Top + Unit01(v) * bounds.Height;
        var center = new Point(x, y);
        dc.DrawEllipse(pressedInk, null, center, 5.6, 5.6);
        dc.DrawEllipse(pressed, null, center, 4.0, 4.0);
    }

    private static double Unit01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static void DrawBody(DrawingContext dc, Layout layout, Brush body, Brush edge, Brush shine)
    {
        dc.DrawGeometry(body, Pen(edge, 1.4), layout.Body);
        dc.PushClip(layout.Body);
        dc.PushTransform(new TranslateTransform(0, 2));
        dc.DrawGeometry(null, Pen(shine, 3), layout.Body);
        dc.Pop();
        dc.Pop();
    }

    private static void DrawLightStrips(DrawingContext dc, Geometry[] strips, Brush accent)
    {
        if (strips.Length == 0) return;
        dc.PushOpacity(0.2);
        foreach (var strip in strips) dc.DrawGeometry(null, Pen(accent, 6), strip);
        dc.Pop();
        dc.PushOpacity(0.78);
        foreach (var strip in strips) dc.DrawGeometry(null, Pen(accent, 2.5), strip);
        dc.Pop();
    }

    private static void DrawGrille(DrawingContext dc, Point grille, Brush well)
    {
        for (var row = 0; row < 3; row++)
        {
            var cols = 8 - row;
            for (var col = 0; col < cols; col++)
            {
                var x = grille.X + (col - (9 - row) / 2.0) * 5;
                var y = grille.Y + (row - 2) * 4.5;
                dc.DrawEllipse(well, null, new Point(x, y), 1.2, 1.2);
            }
        }
    }

    private static void DrawDpad(DrawingContext dc, Layout layout, Brush well, Brush button, Brush edge, Brush inkSoft,
        Brush pressed, Brush pressedInk, int buttons)
    {
        var half = layout.DpadSize / 2;
        var arm = layout.DpadSize * (layout.DpadStyle == DpadStyle.Cross ? 0.17 : 0.19);
        dc.PushTransform(new TranslateTransform(layout.DpadAt.X, layout.DpadAt.Y));
        var sizeKey = layout.DpadSize.ToString("0.##", Inv);
        if (layout.DpadStyle == DpadStyle.Cross)
        {
            dc.DrawEllipse(well, Pen(edge, 1), new Point(0, 0), half + 6, half + 6);
            var cross = CachedGeo($"cross:{sizeKey}",
                () => $"M{F(-arm)} {F(-half)} H{F(arm)} V{F(-arm)} H{F(half)} V{F(arm)} H{F(arm)} V{F(half)} H{F(-arm)} V{F(arm)} H{F(-half)} V{F(-arm)} H{F(-arm)} Z");
            dc.DrawGeometry(button, Pen(edge, 1.2), cross);
            var crossArrow = CachedGeo($"crossArrow:{sizeKey}",
                () => $"M0 {F(-half + 5)} l{F(arm * 0.42)} {F(arm * 0.5)} h{F(-arm * 0.84)} Z");
            dc.PushClip(cross);
            for (var i = 0; i < 4; i++)
            {
                if ((buttons & DpadMasks[i]) == 0) continue;
                dc.PushTransform(new RotateTransform(i * 90));
                dc.DrawGeometry(pressed, null, new RectangleGeometry(new Rect(-arm - 0.5, -half - 0.5, arm * 2 + 1, half + 0.5)));
                dc.Pop();
            }
            dc.Pop();
            for (var i = 0; i < 4; i++)
            {
                dc.PushTransform(new RotateTransform(i * 90));
                dc.DrawGeometry((buttons & DpadMasks[i]) != 0 ? pressedInk : inkSoft, null, crossArrow);
                dc.Pop();
            }
            dc.Pop();
            return;
        }

        var wedge = CachedGeo($"wedge:{sizeKey}",
            () => $"M{F(-arm - 1)} {F(-half + 4)} Q{F(-arm - 1)} {F(-half)} {F(-arm + 3)} {F(-half)} H{F(arm - 3)} Q{F(arm + 1)} {F(-half)} {F(arm + 1)} {F(-half + 4)} V{F(-arm * 0.95)} L0 {F(-arm * 0.25)} L{F(-arm - 1)} {F(-arm * 0.95)} Z");
        var arrow = CachedGeo($"arrow:{sizeKey}",
            () => $"M0 {F(-half + 5)} l{F(arm * 0.42)} {F(arm * 0.5)} h{F(-arm * 0.84)} Z");
        for (var i = 0; i < 4; i++)
        {
            var isPressed = (buttons & DpadMasks[i]) != 0;
            dc.PushTransform(new RotateTransform(i * 90));
            dc.DrawGeometry(isPressed ? pressed : button, Pen(edge, 1.2), wedge);
            dc.DrawGeometry(isPressed ? pressedInk : inkSoft, null, arrow);
            dc.Pop();
        }
        dc.Pop();
    }

    private static void DrawSticks(DrawingContext dc, Layout layout, Brush well, Brush cap, Brush capDish, Brush edge,
        Brush pressed, double leftX, double leftY, double rightX, double rightY, int buttons)
    {
        DrawStick(dc, layout.StickLeft, layout.StickRadius, well, cap, capDish, edge, pressed,
            leftX, leftY, (buttons & PadLeftThumb) != 0);
        DrawStick(dc, layout.StickRight, layout.StickRadius, well, cap, capDish, edge, pressed,
            rightX, rightY, (buttons & PadRightThumb) != 0);
    }

    private static void DrawStick(DrawingContext dc, Point pos, double r, Brush well, Brush cap, Brush capDish, Brush edge,
        Brush pressed, double x, double y, bool clicked)
    {
        dc.DrawEllipse(well, Pen(edge, 1.2), pos, r, r);
        var center = new Point(pos.X + x * r * 0.30, pos.Y - y * r * 0.30);
        dc.DrawEllipse(clicked ? pressed : cap, Pen(edge, 1.2), center, r * 0.7, r * 0.7);
        dc.DrawEllipse(capDish, Pen(edge, 0.8), center, r * 0.47, r * 0.47);
    }

    private void DrawFace(DrawingContext dc, Layout layout, Brush button, Brush edge, Brush ink,
        Brush pressed, Brush pressedInk, int buttons)
    {
        var pen = Pen(edge, 1.2);
        double[] dx = [0, 1, 0, -1];
        double[] dy = [-1, 0, 1, 0];
        int[] masks = [PadY, PadB, PadA, PadX];
        for (var i = 0; i < 4; i++)
        {
            var center = new Point(layout.FaceAt.X + dx[i] * layout.FaceGap, layout.FaceAt.Y + dy[i] * layout.FaceGap);
            var r = layout.FaceRadius;
            var isPressed = (buttons & masks[i]) != 0;
            dc.DrawEllipse(isPressed ? pressed : button, pen, center, r, r);
            switch (layout.FaceStyle)
            {
                case FaceStyle.Xbox:
                {
                    (string Glyph, Brush Tone)[] faceButtons = [("Y", XboxYellow), ("B", XboxRed), ("A", XboxGreen), ("X", XboxBlue)];
                    DrawLetter(dc, faceButtons[i].Glyph, center, r * 1.15, isPressed ? pressedInk : faceButtons[i].Tone);
                    break;
                }
                case FaceStyle.PlayStation:
                {
                    (string Glyph, Brush Tone)[] faceButtons = [("triangle", PsTriangle), ("circle", PsCircle), ("cross", PsCross), ("square", PsSquare)];
                    DrawPlayStationSymbol(dc, faceButtons[i].Glyph, center, r, isPressed ? pressedInk : faceButtons[i].Tone);
                    break;
                }
                case FaceStyle.Nintendo:
                {
                    string[] glyphs = ["X", "A", "B", "Y"];
                    DrawLetter(dc, glyphs[i], center, r * 1.12, isPressed ? pressedInk : ink);
                    break;
                }
                default:
                {
                    string[] glyphs = ["Y", "B", "A", "X"];
                    DrawLetter(dc, glyphs[i], center, r * 1.12, isPressed ? pressedInk : ink);
                    break;
                }
            }
        }
    }

    private static void DrawPlayStationSymbol(DrawingContext dc, string glyph, Point center, double r, Brush tone)
    {
        var s = r * 0.46;
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        var pen = Pen(tone, 1.8);
        switch (glyph)
        {
            case "triangle":
                dc.DrawGeometry(null, pen, Geo($"M0 {F(-s)} L{F(s * 0.95)} {F(s * 0.68)} L{F(-s * 0.95)} {F(s * 0.68)} Z"));
                break;
            case "circle":
                dc.DrawEllipse(null, pen, new Point(0, 0), r * 0.42, r * 0.42);
                break;
            case "cross":
                dc.DrawGeometry(null, pen, Geo($"M{F(-s * 0.8)} {F(-s * 0.8)} L{F(s * 0.8)} {F(s * 0.8)} M{F(s * 0.8)} {F(-s * 0.8)} L{F(-s * 0.8)} {F(s * 0.8)}"));
                break;
            case "square":
                dc.DrawGeometry(null, pen, Geo($"M{F(-s * 0.78)} {F(-s * 0.78)} h{F(s * 1.56)} v{F(s * 1.56)} h{F(-s * 1.56)} Z"));
                break;
        }
        dc.Pop();
    }

    private void DrawLetter(DrawingContext dc, string text, Point center, double size, Brush brush)
    {
        var geometry = GlyphGeometry(text, size, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (geometry is null) return;
        var bounds = geometry.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
        dc.PushTransform(new TranslateTransform(center.X - (bounds.Left + bounds.Width / 2), center.Y - (bounds.Top + bounds.Height / 2)));
        dc.DrawGeometry(brush, null, geometry);
        dc.Pop();
    }

    private static Geometry? GlyphGeometry(string text, double size, double pixelsPerDip)
    {
        var key = (text, (int)Math.Round(size * 100), (int)Math.Round(pixelsPerDip * 100));
        lock (GlyphCache)
        {
            if (GlyphCache.TryGetValue(key, out var cached)) return cached;
        }
        var formatted = new FormattedText(
            text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, GlyphFace, key.Item2 / 100.0, Brushes.White, pixelsPerDip);
        var geometry = formatted.BuildGeometry(new Point(0, 0));
        if (geometry.CanFreeze) geometry.Freeze();
        lock (GlyphCache)
        {
            if (GlyphCache.Count > 512) GlyphCache.Clear();
            GlyphCache[key] = geometry;
        }
        return geometry;
    }

    private void DrawCenter(DrawingContext dc, Layout layout, Brush button, Brush edge, Brush ink, Brush inkSoft,
        Brush pressed, Brush pressedInk, int buttons, bool guide)
    {
        var back = (buttons & PadBack) != 0;
        var start = (buttons & PadStart) != 0;
        foreach (var b in layout.Center)
        {
            var center = new Point(b.X, b.Y);
            var isGuide = b.Icon is CenterIcon.Guide or CenterIcon.Home;
            var isBack = b.Icon is CenterIcon.View or CenterIcon.Create or CenterIcon.Minus ||
                         (b.Icon == CenterIcon.None && b.X < ViewW / 2);
            var isStart = b.Icon is CenterIcon.Menu or CenterIcon.Options or CenterIcon.Plus ||
                          (b.Icon == CenterIcon.None && b.X > ViewW / 2);
            var active = (isGuide && guide) || (isBack && back) || (isStart && start);

            if (b.Icon == CenterIcon.Guide && layout.GuideSilver)
            {
                dc.DrawEllipse(active ? pressed : SilverOrb, Pen(edge, 1.4), center, b.W / 2, b.H / 2);
                DrawLetter(dc, "X", center, b.H * 0.5, active ? pressedInk : XboxGreen);
                continue;
            }

            if (b.Icon == CenterIcon.Guide && GamepadModels.IsXbox(Model))
            {
                dc.DrawEllipse(active ? pressed : button, Pen(edge, 1.1), center, b.W / 2, b.H / 2);
                DrawLetter(dc, "X", center, b.H * 0.55, active ? pressedInk : ink);
                continue;
            }

            var rx = b.Icon == CenterIcon.Capture ? 3 : Math.Min(b.W, b.H) / 2;
            var rect = new RectangleGeometry(new Rect(b.X - b.W / 2, b.Y - b.H / 2, b.W, b.H), rx, rx);
            dc.DrawGeometry(active ? pressed : button, Pen(edge, 1.1), rect);
            if (b.Icon == CenterIcon.None || b.Icon is CenterIcon.Create or CenterIcon.Options or CenterIcon.Mute) continue;

            dc.PushTransform(new TranslateTransform(b.X, b.Y));
            var iconInk = active ? pressedInk : inkSoft;
            var iconPen = Pen(iconInk, 1.1);
            switch (b.Icon)
            {
                case CenterIcon.View:
                    dc.DrawGeometry(null, iconPen, new RectangleGeometry(new Rect(-3.6, -3, 5, 4), 0.8, 0.8));
                    dc.DrawGeometry(null, iconPen, new RectangleGeometry(new Rect(-1.4, -1, 5, 4), 0.8, 0.8));
                    break;
                case CenterIcon.Menu:
                    dc.DrawLine(iconPen, new Point(-3, -2.4), new Point(3, -2.4));
                    dc.DrawLine(iconPen, new Point(-3, 0), new Point(3, 0));
                    dc.DrawLine(iconPen, new Point(-3, 2.4), new Point(3, 2.4));
                    break;
                case CenterIcon.Share:
                    dc.DrawGeometry(null, iconPen, Geo("M0 2 V-1.8 M-1.6 -0.4 L0 -1.9 L1.6 -0.4"));
                    break;
                case CenterIcon.Home:
                    dc.DrawGeometry(null, iconPen, Geo("M-3.4 0 L0 -3 L3.4 0 M-2.3 -0.8 V3 H2.3 V-0.8"));
                    break;
                case CenterIcon.Capture:
                    dc.DrawEllipse(null, iconPen, new Point(0, 0), 2.6, 2.6);
                    break;
                case CenterIcon.Minus:
                    dc.DrawLine(Pen(iconInk, 1.6), new Point(-3, 0), new Point(3, 0));
                    break;
                case CenterIcon.Plus:
                    var plus = Pen(iconInk, 1.6);
                    dc.DrawLine(plus, new Point(-3, 0), new Point(3, 0));
                    dc.DrawLine(plus, new Point(0, -3), new Point(0, 3));
                    break;
                case CenterIcon.Guide:
                    dc.DrawEllipse(null, Pen(iconInk, 1.5), new Point(0, 0), b.W * 0.26, b.W * 0.26);
                    break;
            }
            dc.Pop();
        }
    }

    // ----- palette / geometry helpers --------------------------------------------------

    private static Brush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateSilverOrb()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.42, 0.35),
            GradientOrigin = new Point(0.42, 0.35),
            RadiusX = 0.7,
            RadiusY = 0.7,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF2, 0xF3, 0xF6), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x9B, 0xA0, 0xAA), 0.65));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x5C, 0x61, 0x6B), 1));
        brush.Freeze();
        return brush;
    }

    private static Pen Pen(Brush brush, double thickness)
    {
        var key = (brush, (int)Math.Round(thickness * 100));
        lock (PenCache)
        {
            if (PenCache.TryGetValue(key, out var cached)) return cached;
        }
        var pen = new Pen(brush, key.Item2 / 100.0)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        if (pen.CanFreeze) pen.Freeze();
        lock (PenCache)
        {
            if (PenCache.Count > 256) PenCache.Clear();
            PenCache[key] = pen;
        }
        return pen;
    }

    private static Geometry CachedGeo(string key, Func<string> build)
    {
        lock (ShapeCache)
        {
            if (ShapeCache.TryGetValue(key, out var cached)) return cached;
        }
        var geometry = Geo(build());
        lock (ShapeCache) ShapeCache[key] = geometry;
        return geometry;
    }

    private static Geometry Geo(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static string F(double n) => n.ToString("0.0#", Inv);

    /// <summary>A closed outline from its left half: top centre down the left side to bottom centre, mirrored back.</summary>
    private static string Symmetric(double sx, double sy, double[][] segments)
    {
        var parts = new List<string> { $"M{F(sx)} {F(sy)}" };
        var count = segments.Length;
        for (var i = 0; i < count; i++)
            parts.Add($"C{F(segments[i][0])} {F(segments[i][1])} {F(segments[i][2])} {F(segments[i][3])} {F(segments[i][4])} {F(segments[i][5])}");
        for (var i = count - 1; i >= 0; i--)
        {
            var prevX = i == 0 ? sx : segments[i - 1][4];
            var prevY = i == 0 ? sy : segments[i - 1][5];
            parts.Add($"C{F(ViewW - segments[i][2])} {F(segments[i][3])} {F(ViewW - segments[i][0])} {F(segments[i][1])} {F(ViewW - prevX)} {F(prevY)}");
        }
        return string.Join(" ", parts) + " Z";
    }

    /// <summary>A left-side shape and its mirror image on the right.</summary>
    private static (string Left, string Right) Pair(double sx, double sy, double[][] segments)
    {
        string Build(bool mirror)
        {
            double X(double v) => mirror ? ViewW - v : v;
            var parts = new List<string> { $"M{F(X(sx))} {F(sy)}" };
            for (var i = 0; i < segments.Length; i++)
                parts.Add($"C{F(X(segments[i][0]))} {F(segments[i][1])} {F(X(segments[i][2]))} {F(segments[i][3])} {F(X(segments[i][4]))} {F(segments[i][5])}");
            return string.Join(" ", parts) + " Z";
        }
        return (Build(false), Build(true));
    }

    /// <summary>Rounded rectangle whose top and bottom edges may differ in width (a trapezoid).</summary>
    private static string RoundedTrapezoid(double cx, double top, double bottom, double wTop, double wBottom, double r)
    {
        Point[] corners =
        [
            new(cx - wTop / 2, top), new(cx + wTop / 2, top),
            new(cx + wBottom / 2, bottom), new(cx - wBottom / 2, bottom),
        ];
        var sb = new StringBuilder();
        for (var i = 0; i < 4; i++)
        {
            var corner = corners[i];
            var prev = corners[(i + 3) % 4];
            var next = corners[(i + 1) % 4];
            var a = Toward(corner, prev, r);
            var b = Toward(corner, next, r);
            sb.Append(i == 0 ? $"M{F(a.X)} {F(a.Y)} " : $"L{F(a.X)} {F(a.Y)} ");
            sb.Append($"Q{F(corner.X)} {F(corner.Y)} {F(b.X)} {F(b.Y)} ");
        }
        return sb.Append('Z').ToString();
    }

    private static Point Toward(Point a, Point b, double d)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        return len <= 0 ? a : new Point(a.X + dx / len * d, a.Y + dy / len * d);
    }

    // ----- layouts ---------------------------------------------------------------------

    private enum FaceStyle { Xbox, PlayStation, Nintendo, Plain }
    private enum DpadStyle { Cross, Split }
    private enum CenterIcon { None, View, Menu, Share, Create, Options, Minus, Plus, Home, Capture, Guide, Mute }

    private readonly record struct CenterButton(double X, double Y, double W, double H, CenterIcon Icon);

    private sealed class Layout
    {
        public Geometry Body = null!;
        public Geometry TriggerL = null!, TriggerR = null!, BumperL = null!, BumperR = null!;
        public Geometry? Touchpad;
        public Geometry[] LightStrips = [];
        public Point? Grille;
        public Point StickLeft, StickRight;
        public double StickRadius = 24;
        public Point DpadAt;
        public double DpadSize = 42;
        public DpadStyle DpadStyle = DpadStyle.Cross;
        public Point FaceAt;
        public double FaceGap = 23;
        public double FaceRadius = 12.5;
        public FaceStyle FaceStyle = FaceStyle.Xbox;
        public CenterButton[] Center = [];
        public bool GuideSilver;
    }

    private static readonly Layout XboxOneLayout = MakeXbox(series: false);
    private static readonly Layout XboxSeriesLayout = MakeXbox(series: true);
    private static readonly Layout Xbox360Layout = MakeXbox360();
    private static readonly Layout DualSenseLayout = MakeDualSense();
    private static readonly Layout DualShock4Layout = MakeDualShock4();
    private static readonly Layout DualShock3Layout = MakeDualShock3();
    private static readonly Layout SwitchProLayout = MakeSwitchPro();
    private static readonly Layout GenericLayout = MakeGeneric();

    private static Layout LayoutFor(GamepadModel model) => model switch
    {
        GamepadModel.XboxSeries => XboxSeriesLayout,
        GamepadModel.XboxOne => XboxOneLayout,
        GamepadModel.Xbox360 => Xbox360Layout,
        GamepadModel.DualSense => DualSenseLayout,
        GamepadModel.DualShock4 => DualShock4Layout,
        GamepadModel.DualShock3 => DualShock3Layout,
        GamepadModel.SwitchPro => SwitchProLayout,
        _ => GenericLayout,
    };

    private static Geometry G(string data) => Geo(data);

    private static Layout MakeXbox(bool series)
    {
        var body = G(Symmetric(240, 64,
        [
            [198, 62, 154, 52, 124, 56],
            [94, 60, 70, 72, 58, 98],
            [44, 130, 32, 184, 36, 224],
            [40, 258, 60, 276, 86, 274],
            [108, 272, 122, 256, 136, 238],
            [152, 216, 172, 208, 240, 208],
        ]));
        var (bumperL, bumperR) = Pair(62, 84,
        [
            [72, 59, 96, 45, 128, 42],
            [148, 40, 166, 41, 178, 45],
            [186, 53, 184, 61, 176, 61],
            [156, 58, 132, 58, 114, 62],
            [92, 67, 78, 76, 70, 92],
        ]);
        var (triggerL, triggerR) = Pair(92, 52,
        [
            [98, 39, 116, 27, 138, 27],
            [154, 27, 164, 33, 166, 45],
            [167, 44, 166, 48, 164, 50],
            [140, 46, 114, 47, 92, 52],
        ]);
        var center = new List<CenterButton>
        {
            new(204, 116, 15, 15, CenterIcon.View),
            new(276, 116, 15, 15, CenterIcon.Menu),
            new(240, 86, 26, 26, CenterIcon.Guide),
        };
        if (series) center.Add(new(240, 132, 15, 9, CenterIcon.Share));
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            StickLeft = new Point(128, 116), StickRight = new Point(294, 168), StickRadius = 25,
            DpadAt = new Point(186, 168), DpadSize = 42,
            FaceAt = new Point(352, 116), FaceGap = 23, FaceRadius = 12.5, FaceStyle = FaceStyle.Xbox,
            Center = [.. center],
        };
    }

    private static Layout MakeXbox360()
    {
        var body = G(Symmetric(240, 64,
        [
            [202, 62, 160, 50, 128, 52],
            [94, 54, 68, 68, 56, 96],
            [40, 128, 24, 180, 26, 222],
            [28, 260, 52, 286, 84, 286],
            [110, 286, 124, 264, 138, 242],
            [152, 218, 176, 208, 240, 208],
        ]));
        var (bumperL, bumperR) = Pair(60, 84,
        [
            [70, 59, 94, 45, 126, 42],
            [146, 40, 164, 41, 176, 45],
            [184, 53, 182, 61, 174, 61],
            [154, 58, 130, 58, 112, 62],
            [90, 67, 76, 76, 68, 92],
        ]);
        var (triggerL, triggerR) = Pair(90, 52,
        [
            [96, 39, 114, 27, 136, 27],
            [152, 27, 162, 33, 164, 45],
            [165, 44, 164, 48, 162, 50],
            [138, 46, 112, 47, 90, 52],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            StickLeft = new Point(126, 114), StickRight = new Point(300, 166), StickRadius = 25,
            DpadAt = new Point(184, 166), DpadSize = 42,
            FaceAt = new Point(354, 114), FaceGap = 23, FaceRadius = 12.5, FaceStyle = FaceStyle.Xbox,
            Center =
            [
                new(204, 112, 15, 14, CenterIcon.View),
                new(276, 112, 15, 14, CenterIcon.Menu),
                new(240, 82, 32, 32, CenterIcon.Guide),
            ],
            GuideSilver = true,
        };
    }

    private static Layout MakeDualSense()
    {
        var body = G(Symmetric(240, 60,
        [
            [208, 60, 166, 54, 136, 56],
            [102, 58, 76, 68, 64, 92],
            [50, 120, 34, 172, 30, 224],
            [26, 264, 46, 290, 76, 288],
            [104, 286, 118, 266, 130, 246],
            [146, 220, 166, 208, 240, 208],
        ]));
        var (bumperL, bumperR) = Pair(66, 82,
        [
            [76, 59, 100, 47, 132, 45],
            [150, 44, 162, 45, 168, 48],
            [174, 56, 172, 63, 164, 63],
            [146, 61, 128, 61, 112, 64],
            [92, 69, 80, 76, 74, 90],
        ]);
        var (triggerL, triggerR) = Pair(94, 54,
        [
            [100, 37, 118, 23, 140, 24],
            [156, 25, 164, 35, 164, 49],
            [164, 48, 162, 52, 158, 52],
            [136, 49, 114, 50, 94, 54],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            Touchpad = G(RoundedTrapezoid(240, 58, 128, 128, 112, 12)),
            LightStrips = [G("M169 66 L177 122"), G("M311 66 L303 122")],
            StickLeft = new Point(180, 172), StickRight = new Point(300, 172), StickRadius = 24,
            DpadAt = new Point(110, 116), DpadSize = 54, DpadStyle = DpadStyle.Split,
            FaceAt = new Point(368, 116), FaceGap = 23, FaceRadius = 12.5, FaceStyle = FaceStyle.PlayStation,
            Center =
            [
                new(158, 72, 7, 16, CenterIcon.Create),
                new(322, 72, 7, 16, CenterIcon.Options),
                new(240, 164, 20, 20, CenterIcon.Guide),
                new(240, 186, 18, 6, CenterIcon.Mute),
            ],
        };
    }

    private static Layout MakeDualShock4()
    {
        var body = G(Symmetric(240, 62,
        [
            [206, 62, 170, 58, 142, 58],
            [110, 58, 82, 62, 68, 84],
            [54, 108, 40, 160, 34, 214],
            [30, 252, 44, 278, 70, 280],
            [94, 282, 108, 262, 120, 240],
            [138, 210, 160, 202, 240, 202],
        ]));
        var (bumperL, bumperR) = Pair(70, 78,
        [
            [80, 59, 102, 49, 134, 47],
            [150, 46, 160, 47, 166, 50],
            [172, 58, 170, 65, 162, 65],
            [146, 63, 128, 63, 114, 66],
            [96, 70, 84, 76, 78, 88],
        ]);
        var (triggerL, triggerR) = Pair(96, 56,
        [
            [100, 41, 116, 29, 138, 29],
            [154, 29, 162, 37, 162, 44],
            [162, 50, 160, 54, 156, 54],
            [136, 51, 116, 52, 96, 56],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            Touchpad = G(RoundedTrapezoid(240, 60, 122, 116, 116, 9)),
            Grille = new Point(240, 142),
            StickLeft = new Point(184, 166), StickRight = new Point(296, 166), StickRadius = 24,
            DpadAt = new Point(110, 114), DpadSize = 54, DpadStyle = DpadStyle.Split,
            FaceAt = new Point(368, 114), FaceGap = 23, FaceRadius = 12.5, FaceStyle = FaceStyle.PlayStation,
            Center =
            [
                new(162, 76, 7, 15, CenterIcon.None),
                new(318, 76, 7, 15, CenterIcon.None),
                new(240, 164, 19, 19, CenterIcon.Guide),
            ],
        };
    }

    private static Layout MakeDualShock3()
    {
        var body = G(Symmetric(240, 62,
        [
            [206, 62, 170, 58, 142, 58],
            [110, 58, 82, 62, 68, 84],
            [54, 108, 40, 160, 34, 214],
            [30, 252, 44, 278, 70, 280],
            [94, 282, 108, 262, 120, 240],
            [138, 210, 160, 202, 240, 202],
        ]));
        var (bumperL, bumperR) = Pair(70, 78,
        [
            [80, 59, 102, 49, 134, 47],
            [150, 46, 160, 47, 166, 50],
            [172, 58, 170, 65, 162, 65],
            [146, 63, 128, 63, 114, 66],
            [96, 70, 84, 76, 78, 88],
        ]);
        var (triggerL, triggerR) = Pair(96, 56,
        [
            [100, 41, 116, 29, 138, 29],
            [154, 29, 162, 37, 162, 44],
            [162, 50, 160, 54, 156, 54],
            [136, 51, 116, 52, 96, 56],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            StickLeft = new Point(184, 168), StickRight = new Point(296, 168), StickRadius = 24,
            DpadAt = new Point(110, 116), DpadSize = 54, DpadStyle = DpadStyle.Split,
            FaceAt = new Point(368, 116), FaceGap = 23, FaceRadius = 12.5, FaceStyle = FaceStyle.PlayStation,
            Center =
            [
                new(162, 82, 7, 15, CenterIcon.None),
                new(318, 82, 7, 15, CenterIcon.None),
                new(240, 164, 19, 19, CenterIcon.Guide),
            ],
        };
    }

    private static Layout MakeSwitchPro()
    {
        var body = G(Symmetric(240, 66,
        [
            [200, 66, 160, 58, 130, 60],
            [98, 62, 74, 74, 62, 100],
            [48, 130, 40, 176, 44, 214],
            [48, 250, 66, 268, 90, 266],
            [112, 264, 126, 248, 140, 232],
            [158, 212, 178, 208, 240, 208],
        ]));
        var (bumperL, bumperR) = Pair(66, 88,
        [
            [76, 65, 100, 51, 132, 49],
            [152, 47, 168, 49, 178, 53],
            [184, 61, 182, 68, 174, 68],
            [156, 65, 134, 64, 116, 68],
            [96, 72, 82, 80, 74, 96],
        ]);
        var (triggerL, triggerR) = Pair(96, 58,
        [
            [100, 45, 118, 33, 140, 33],
            [156, 33, 166, 39, 168, 44],
            [169, 50, 168, 54, 166, 56],
            [142, 52, 118, 53, 96, 58],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            StickLeft = new Point(132, 120), StickRight = new Point(292, 166), StickRadius = 24,
            DpadAt = new Point(188, 166), DpadSize = 40,
            FaceAt = new Point(348, 120), FaceGap = 22, FaceRadius = 12, FaceStyle = FaceStyle.Nintendo,
            Center =
            [
                new(200, 92, 12, 12, CenterIcon.Minus),
                new(280, 92, 12, 12, CenterIcon.Plus),
                new(262, 122, 16, 16, CenterIcon.Home),
                new(218, 122, 13, 13, CenterIcon.Capture),
            ],
        };
    }

    private static Layout MakeGeneric()
    {
        var body = G(Symmetric(240, 66,
        [
            [196, 66, 152, 60, 122, 62],
            [90, 64, 68, 78, 58, 104],
            [46, 136, 38, 184, 44, 220],
            [50, 254, 70, 270, 94, 266],
            [116, 262, 128, 246, 142, 228],
            [160, 210, 182, 206, 240, 206],
        ]));
        var (bumperL, bumperR) = Pair(64, 90,
        [
            [74, 65, 98, 51, 130, 49],
            [150, 47, 166, 49, 176, 53],
            [182, 61, 180, 68, 172, 68],
            [154, 65, 132, 64, 114, 68],
            [94, 72, 80, 80, 72, 98],
        ]);
        var (triggerL, triggerR) = Pair(94, 58,
        [
            [98, 45, 116, 33, 138, 33],
            [154, 33, 164, 39, 166, 44],
            [167, 50, 166, 54, 164, 56],
            [140, 52, 116, 53, 94, 58],
        ]);
        return new Layout
        {
            Body = body,
            BumperL = G(bumperL), BumperR = G(bumperR),
            TriggerL = G(triggerL), TriggerR = G(triggerR),
            StickLeft = new Point(130, 120), StickRight = new Point(294, 166), StickRadius = 24,
            DpadAt = new Point(186, 166), DpadSize = 40,
            FaceAt = new Point(350, 120), FaceGap = 22, FaceRadius = 12, FaceStyle = FaceStyle.Plain,
            Center =
            [
                new(210, 112, 18, 8, CenterIcon.None),
                new(270, 112, 18, 8, CenterIcon.None),
                new(240, 88, 20, 20, CenterIcon.Guide),
            ],
        };
    }
}
