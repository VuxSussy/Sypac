using SkiaSharp;

namespace Loopline;

internal static class SelfCheck
{
    public static int Run(string[] files)
    {
        try
        {
            Check(files).GetAwaiter().GetResult();
            Console.WriteLine($"OK: JSON, key mapping, scaling, playback, pause/resume, cancellation, matching, {files.Length} imported recordings.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    static async Task Check(string[] files)
    {
        foreach (var path in files)
        {
            using var file = File.OpenRead(path);
            var imported = Macro.Read(file);
            using var copy = new MemoryStream();
            imported.Write(copy);
            copy.Position = 0;
            Require(Macro.Read(copy).Events.SequenceEqual(imported.Events), "Import/export round trip");
        }

        var macro = new Macro(1, 800, 600, 30,
            [new(0, "keyDown", "sc01f"), new(5, "mouseDown", X: 400, Y: 300, Button: "left"),
             new(10, "mouseMove", X: 600, Y: 400), new(25, "keyUp", "S")]);
        using var json = new MemoryStream();
        macro.Write(json);
        json.Position = 0;
        macro = Macro.Read(json);
        Require(macro.Events[0].Key == "S", "Scan code mapping");
        var sent = new List<Step>();
        var progress = 0.0;
        await Playback.Run(macro, new Area(10, 20, 400, 300), 2, 4, () => PlaybackState.Ready, sent.Add, p => progress = p, default);
        Require(sent.Count == 10 && sent[1] is { X: 210, Y: 170 } &&
                sent[4] is { Action: "mouseUp", X: 310, Y: 220 } && progress == 1, "Scaled replay and held button release");

        sent.Clear();
        using var stop = new CancellationTokenSource();
        try
        {
            await Playback.Run(macro, new Area(0, 0, 800, 600), 1, 1, () => PlaybackState.Ready, step =>
            {
                sent.Add(step);
                if (step.Action == "keyDown") stop.Cancel();
            }, _ => { }, stop.Token);
            throw new InvalidOperationException("Cancellation was ignored");
        }
        catch (OperationCanceledException)
        {
            Require(sent.Select(step => step.Action).SequenceEqual(["keyDown", "keyUp"]), "Cancel releases keys");
        }

        sent.Clear();
        var pauseFrames = 0;
        var onlyKey = new Macro(1, 800, 600, 35, [new(0, "keyDown", "A"), new(30, "keyUp", "A")]);
        await Playback.Run(onlyKey, new(0, 0, 800, 600), 1, 1,
            () => sent.Count > 0 && pauseFrames++ < 2 ? PlaybackState.Paused : PlaybackState.Ready,
            sent.Add, _ => { }, default);
        Require(sent.Select(step => step.Action).SequenceEqual(["keyDown", "keyUp", "keyDown", "keyUp"]),
            "Pause and resume releases then restores held key");

        using var pattern = new SKBitmap(9, 8);
        using var frame = new SKBitmap(26, 20);
        frame.Erase(SKColors.Pink);
        for (var y = 0; y < pattern.Height; y++)
        for (var x = 0; x < pattern.Width; x++)
        {
            var color = new SKColor((byte)(20 + 11 * x), (byte)(7 + 13 * y), (byte)(x * y));
            pattern.SetPixel(x, y, color);
            frame.SetPixel(7 + x, 9 + y, color);
        }
        Require(Vision.Find(frame, pattern, 0, default) == new Match(7, 9), "Image match position");
        Require(Vision.Locate(frame, pattern, new(100, 100, 13, 10), 0, default) == new Match(3, 4), "Image match Retina coordinates");
        frame.Erase(SKColors.White);
        Require(Vision.Find(frame, pattern, 0, default) is null, "Image match negative");
    }

    static void Require(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
    }
}
