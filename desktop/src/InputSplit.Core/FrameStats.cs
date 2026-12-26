// Frame counter maths and the overlay readout text.
//
// Ported from the Electron build (src/shared/frame-stats.ts and overlayContent() in
// src/main/services/overlay-service.ts). The hook DLL only counts; every rate and average
// is computed here from two consecutive status samples.
using System.Globalization;

namespace InputSplit.Core;

public sealed record FrameReadout(
    string State,
    double? Fps,
    double? FrameMs,
    double? WorstFrameMs,
    double? LatencyMs,
    double? WorstLatencyMs);

/// <summary>One row of the overlay. Tone: "good", "warn", "bad" (compared to the refresh rate) or null.</summary>
public sealed record OverlayLine(string Label, string Value, string? Tone);

public sealed record OverlayContent(IReadOnlyList<OverlayLine> Lines, string Note);

public static class FrameStatsMath
{
    public static FrameReadout Measuring { get; } = new("measuring", null, null, null, null, null);
    private static readonly FrameReadout NoRenderer = new("noRenderer", null, null, null, null, null);

    /// <summary>Turns two consecutive samples into what the FPS overlay shows.</summary>
    public static FrameReadout Readout(FrameStats? previous, FrameStats next)
    {
        if (next.Apis.Count == 0) return NoRenderer;
        if (previous is null ||
            !previous.Enabled ||
            next.TimeUs <= previous.TimeUs ||
            next.Frames < previous.Frames ||
            next.InputLatencySamples < previous.InputLatencySamples)
        {
            return Measuring;
        }

        var elapsedUs = next.TimeUs - previous.TimeUs;
        var frames = next.Frames - previous.Frames;
        var samples = next.InputLatencySamples - previous.InputLatencySamples;
        var latencyUs = next.InputLatencySumUs - previous.InputLatencySumUs;
        return new FrameReadout(
            "ok",
            frames * 1_000_000.0 / elapsedUs,
            frames > 0 ? elapsedUs / (double)frames / 1000.0 : null,
            frames > 0 && next.WorstFrameUs > 0 ? next.WorstFrameUs / 1000.0 : null,
            samples > 0 ? latencyUs / (double)samples / 1000.0 : null,
            samples > 0 && next.WorstInputLatencyUs > 0 ? next.WorstInputLatencyUs / 1000.0 : null);
    }
}

/// <summary>Builds the overlay rows in English, matching the Electron build's `en` strings.</summary>
public static class OverlayContentBuilder
{
    public const string FpsLabel = "FPS";
    public const string FrameLabel = "Frame";
    public const string LatencyLabel = "Input → frame";
    public const string ScreenLabel = "Screen";
    public const string MeasuringText = "Measuring…";
    public const string NoRendererText = "Not available in this game";
    public const string PressButtonText = "Press a button";
    public const string NoteText = "PC only: controller, cable and TV delay not included";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Keeps the last measured latency while nothing is pressed.</summary>
    public static OverlayContent Build(
        FrameReadout readout,
        double? latencyMs,
        double? worstLatencyMs,
        double? refreshHz)
    {
        var lines = new List<OverlayLine>(4);
        if (readout.State == "noRenderer")
        {
            lines.Add(new OverlayLine(FpsLabel, NoRendererText, null));
        }
        else if (readout.State == "measuring" || readout.Fps is null)
        {
            lines.Add(new OverlayLine(FpsLabel, MeasuringText, null));
        }
        else
        {
            var fps = readout.Fps.Value;
            var fpsText = fps < 10 ? fps.ToString("0.0", Inv) : RoundJs(fps).ToString(Inv);
            lines.Add(new OverlayLine(FpsLabel, fpsText, FpsTone(fps, refreshHz)));
            lines.Add(new OverlayLine(
                FrameLabel,
                readout.FrameMs is null ? "—" : WithWorst(readout.FrameMs.Value, readout.WorstFrameMs),
                null));
        }

        if (readout.State != "noRenderer")
        {
            lines.Add(new OverlayLine(
                LatencyLabel,
                latencyMs is null ? PressButtonText : WithWorst(latencyMs.Value, worstLatencyMs),
                null));
        }

        if (refreshHz is > 0)
            lines.Add(new OverlayLine(ScreenLabel, $"{RoundJs(refreshHz.Value).ToString(Inv)} Hz", null));
        return new OverlayContent(lines, NoteText);
    }

    private static string WithWorst(double value, double? worst)
    {
        var main = $"{FormatMs(value)} ms";
        return worst is double w && w > value ? $"{main} · worst {FormatMs(w)}" : main;
    }

    private static string FormatMs(double ms) =>
        (ms < 20 ? ms.ToString("0.0", Inv) : RoundJs(ms).ToString(Inv));

    private static string? FpsTone(double fps, double? refreshHz)
    {
        if (refreshHz is not double hz || hz <= 0) return null;
        if (fps < hz * 0.5) return "bad";
        if (fps < hz * 0.9) return "warn";
        return "good";
    }

    // JavaScript Math.round: halves go up, not to even.
    private static double RoundJs(double value) => Math.Floor(value + 0.5);
}
