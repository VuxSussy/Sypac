using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Loopline;

internal readonly record struct Area(int X, int Y, int Width, int Height)
{
    public bool IsValid => Width is >= 8 and <= 8192 && Height is >= 8 and <= 8192 &&
                           (long)Width * Height <= 16_000_000 &&
                           X is >= -100_000 and <= 100_000 && Y is >= -100_000 and <= 100_000;

    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

internal sealed record Step(int At, string Action, string? Key = null, int? X = null, int? Y = null,
                            string? Button = null, int Delta = 0);

internal sealed record Macro(int Version, int Width, int Height, int Duration, List<Step> Events)
{
    public const int MaxDuration = 15 * 60 * 1000;
    public const int MaxSteps = 60_000;
    public const int MaxBytes = 16 * 1024 * 1024;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    };

    public static Macro Read(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                                            bufferSize: 8192, leaveOpen: true);
        var content = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = reader.Read(buffer)) > 0)
        {
            content.Append(buffer, 0, count);
            if (content.Length > MaxBytes)
                throw new InvalidDataException("Recording vượt quá giới hạn 16 MB.");
        }
        var macro = JsonSerializer.Deserialize<Macro>(content.ToString(), Json);
        if (macro is not { Version: 1, Events.Count: > 0 and <= MaxSteps } ||
            !new Area(0, 0, macro.Width, macro.Height).IsValid ||
            macro.Duration is < 0 or > MaxDuration)
            throw new InvalidDataException("Recording cần phiên bản 1, có kích thước hợp lệ và dài tối đa 15 phút.");

        var previous = 0;
        var events = new List<Step>(macro.Events.Count);
        foreach (var step in macro.Events)
        {
            if (step is null || step.At < previous || step.At > macro.Duration)
                throw new InvalidDataException("Mốc thời gian trong recording không hợp lệ.");
            previous = step.At;
            var normalized = step.Action switch
            {
                "keyDown" or "keyUp" => NormalizeKey(step),
                "mouseMove" or "mouseDown" or "mouseUp" or "wheel" => NormalizePointer(step, macro),
                _ => throw new InvalidDataException($"Loại thao tác chưa hỗ trợ: {step.Action}.")
            };
            events.Add(normalized);
        }
        return macro with { Events = events };
    }

    static Step NormalizeKey(Step step)
    {
        if (step.Key is { Length: >= 3 } key && key.StartsWith("sc", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(key.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scan) &&
            Keys.ScanToName.TryGetValue(scan, out var name) && name != "Escape")
            return new(step.At, step.Action, name);

        if (step.Key is { } portable && Keys.ByName.ContainsKey(portable) && portable != "Escape")
            return new(step.At, step.Action, portable);

        throw new InvalidDataException($"Phím {step.Key} chưa hỗ trợ hoặc được dành để dừng macro.");
    }

    static Step NormalizePointer(Step step, Macro macro)
    {
        if (step.X is not int x || step.Y is not int y || x < 0 || y < 0 || x >= macro.Width || y >= macro.Height ||
            (step.Action is "mouseDown" or "mouseUp" && step.Button is not ("left" or "right" or "middle")) ||
            (step.Action == "wheel" && (step.Delta is 0 or < -20 or > 20)))
            throw new InvalidDataException("Recording có thao tác chuột nằm ngoài vùng hoặc giá trị không hợp lệ.");
        return new(step.At, step.Action, X: x, Y: y, Button: step.Button, Delta: step.Delta);
    }

    public void Write(Stream stream) => JsonSerializer.Serialize(stream, this, Json);

    public Step AtScreenPosition(Step step, Area area)
    {
        if (step.X is not int x || step.Y is not int y)
            return step;

        return step with
        {
            X = area.X + Math.Min(area.Width - 1, (int)((long)x * area.Width / Width)),
            Y = area.Y + Math.Min(area.Height - 1, (int)((long)y * area.Height / Height))
        };
    }
}

internal static class Keys
{
    // PC set 1 (bit 8 represents the E0 prefix) and macOS virtual key positions.
    static readonly (string Name, int Scan, int Mac)[] Table =
    [
        ("Escape", 0x01, 53), ("F1", 0x3b, 122), ("F2", 0x3c, 120), ("F3", 0x3d, 99),
        ("F4", 0x3e, 118), ("F5", 0x3f, 96), ("F6", 0x40, 97), ("F7", 0x41, 98),
        ("F8", 0x42, 100), ("F9", 0x43, 101), ("F10", 0x44, 109), ("F11", 0x57, 103), ("F12", 0x58, 111),
        ("1", 0x02, 18), ("2", 0x03, 19), ("3", 0x04, 20), ("4", 0x05, 21), ("5", 0x06, 23),
        ("6", 0x07, 22), ("7", 0x08, 26), ("8", 0x09, 28), ("9", 0x0a, 25), ("0", 0x0b, 29),
        ("Minus", 0x0c, 27), ("Equal", 0x0d, 24), ("Backspace", 0x0e, 51), ("Tab", 0x0f, 48),
        ("Q", 0x10, 12), ("W", 0x11, 13), ("E", 0x12, 14), ("R", 0x13, 15), ("T", 0x14, 17),
        ("Y", 0x15, 16), ("U", 0x16, 32), ("I", 0x17, 34), ("O", 0x18, 31), ("P", 0x19, 35),
        ("BracketLeft", 0x1a, 33), ("BracketRight", 0x1b, 30), ("Enter", 0x1c, 36), ("ControlLeft", 0x1d, 59),
        ("A", 0x1e, 0), ("S", 0x1f, 1), ("D", 0x20, 2), ("F", 0x21, 3), ("G", 0x22, 5), ("H", 0x23, 4),
        ("J", 0x24, 38), ("K", 0x25, 40), ("L", 0x26, 37), ("Semicolon", 0x27, 41), ("Quote", 0x28, 39),
        ("Backquote", 0x29, 50), ("ShiftLeft", 0x2a, 56), ("Backslash", 0x2b, 42), ("Z", 0x2c, 6),
        ("X", 0x2d, 7), ("C", 0x2e, 8), ("V", 0x2f, 9), ("B", 0x30, 11), ("N", 0x31, 45), ("M", 0x32, 46),
        ("Comma", 0x33, 43), ("Period", 0x34, 47), ("Slash", 0x35, 44), ("ShiftRight", 0x36, 60),
        ("AltLeft", 0x38, 58), ("Space", 0x39, 49), ("ControlRight", 0x11d, 62), ("AltRight", 0x138, 61),
        ("Home", 0x147, 115), ("Up", 0x148, 126), ("PageUp", 0x149, 116), ("Left", 0x14b, 123),
        ("Right", 0x14d, 124), ("End", 0x14f, 119), ("Down", 0x150, 125), ("PageDown", 0x151, 121),
        ("Delete", 0x153, 117), ("MetaLeft", 0x15b, 55), ("MetaRight", 0x15c, 54)
    ];

    public static readonly IReadOnlyDictionary<int, string> ScanToName = Table.ToDictionary(key => key.Scan, key => key.Name);
    public static readonly IReadOnlyDictionary<int, string> MacToName = Table.ToDictionary(key => key.Mac, key => key.Name);
    public static readonly IReadOnlyDictionary<string, (int Scan, int Mac)> ByName =
        Table.ToDictionary(key => key.Name, key => (key.Scan, key.Mac));
}

internal enum PlaybackState { Ready, Paused, LostFocus }

internal static class Playback
{
    public static async Task Run(Macro macro, Area area, int repeats, double speed, Func<PlaybackState> state,
                                 Action<Step> send, Action<double> progress, CancellationToken token)
    {
        for (var replay = 0; replay < repeats; replay++)
        {
            var held = new Dictionary<string, Step>(StringComparer.Ordinal);
            var clock = Stopwatch.StartNew();
            var sending = true;
            try
            {
                foreach (var step in macro.Events)
                {
                    await WaitUntil(step.At / speed);
                    var next = macro.AtScreenPosition(step, area);
                    var id = next.Key ?? next.Button;
                    if (id is not null && next.Action is ("keyDown" or "mouseDown"))
                        held[id] = next with { Action = next.Key is null ? "mouseUp" : "keyUp" };

                    if (next.Action == "mouseMove")
                    {
                        foreach (var button in held.Keys.Where(key => held[key].Button is not null).ToArray())
                            held[button] = held[button] with { X = next.X, Y = next.Y };
                    }
                    send(next);
                    if (id is not null && next.Action is ("keyUp" or "mouseUp"))
                        held.Remove(id);
                }
                await WaitUntil(macro.Duration / speed);
            }
            finally
            {
                if (sending) ReleaseHeld();
            }

            void ReleaseHeld()
            {
                foreach (var release in held.Values.Reverse())
                {
                    try { send(release); }
                    catch { /* Continue releasing other held inputs. */ }
                }
            }

            async Task WaitUntil(double milliseconds)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var current = state();
                    if (current == PlaybackState.LostFocus)
                        throw new InvalidOperationException("Đã dừng vì ứng dụng đích mất tiêu điểm.");
                    if (current == PlaybackState.Paused)
                    {
                        if (sending)
                        {
                            clock.Stop();
                            ReleaseHeld();
                            sending = false;
                        }
                        await Task.Delay(25, token);
                        continue;
                    }
                    if (!sending)
                    {
                        sending = true;
                        foreach (var release in held.Values)
                            send(release with { Action = release.Key is null ? "mouseDown" : "keyDown" });
                        clock.Start();
                    }
                    var remaining = milliseconds - clock.Elapsed.TotalMilliseconds;
                    if (remaining <= 0)
                        return;
                    progress((replay + Math.Min(1, clock.Elapsed.TotalMilliseconds * speed /
                                                 Math.Max(1, macro.Duration))) / repeats);
                    await Task.Delay(Math.Clamp((int)Math.Ceiling(remaining), 1, 50), token);
                }
            }
        }
        progress(1);
    }
}
