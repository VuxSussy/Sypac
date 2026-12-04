using System.Text;
using System.Text.RegularExpressions;
using Loopline;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;
using Match = Loopline.Match;

internal sealed class MatchVision : IDisposable
{
    public const int Width = 800, Height = 600;
    static readonly string Directory = Path.Combine(AppContext.BaseDirectory, "Detection");
    static readonly SKRectI WaveCrop = new(140, 60, 360, 125);
    static readonly SKRectI UpgradeCrop = new(155, 180, 295, 245);
    static readonly SKRectI ResultCrop = new(115, 135, 685, 430);
    static readonly SKRectI ReplayCrop = new(300, 95, 680, 150);
    static readonly SKRectI VoteCrop = new(290, 25, 520, 150);
    static readonly Regex WaveLabel = new(@"\bwave\s*[:#]?\s*([1-9][0-9]{0,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex UpgradeLabel = new(@"\bupgrade\s*[:\[(]?\s*([0-9]{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    readonly Dictionary<string, SKBitmap> templates = new(StringComparer.Ordinal);
    InferenceSession? model;
    string[]? alphabet;

    public int Wave(SKBitmap frame)
    {
        // The timer and boss health label often share the wider Capys search region.
        foreach (var crop in new[] { new SKRectI(140, 57, 270, 85), new SKRectI(140, 69, 275, 97),
                 new SKRectI(140, 81, 300, 109), new SKRectI(140, 93, 335, 124), WaveCrop })
        {
            var wave = Number(WaveLabel, Read(frame, crop));
            if (wave > 0) return wave;
        }
        return -1;
    }

    public int Upgrade(SKBitmap frame, CancellationToken token)
    {
        if (Find(frame, "upgrade-max-button", new(185, 340, 315, 395), token) is not null)
            return int.MaxValue;
        for (var level = 0; level <= 4; level++)
            if (Find(frame, $"upgrade-{level}", UpgradeCrop, token) is not null)
                return level;
        var label = Read(frame, UpgradeCrop);
        if (label.Contains("upgrade", StringComparison.OrdinalIgnoreCase) &&
            label.Contains("max", StringComparison.OrdinalIgnoreCase))
            return int.MaxValue;
        return Number(UpgradeLabel, label);
    }

    public string? Outcome(SKBitmap frame, CancellationToken token)
    {
        if (Find(frame, "defeat", ResultCrop, token) is not null) return "defeat";
        return Find(frame, "victory-title", ResultCrop, token) is not null ? "victory" : null;
    }

    public Match? Replay(SKBitmap frame, string outcome, CancellationToken token) =>
        Find(frame, outcome == "defeat" ? "retry" : "replay", ReplayCrop, token) ??
        Find(frame, "replay", ReplayCrop, token);

    public Match? Vote(SKBitmap frame, CancellationToken token)
    {
        if (Find(frame, "vote-start", VoteCrop, token) is not null)
            return new(353, 104);
        var text = Read(frame, new(302, 37, 505, 78));
        return Regex.IsMatch(text, @"\bvote\s*start\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? new(353, 104) : null;
    }

    public (bool? Enabled, Match? Point) AutoAbility(SKBitmap frame, CancellationToken token)
    {
        var region = new SKRectI(300, 130, 795, 480);
        var on = Find(frame, "auto-on", region, token);
        var off = Find(frame, "auto-off", region, token);
        if ((on is null) == (off is null)) return (null, null);
        return (on is not null, on ?? off);
    }

    public (Match Button, string Selected, Dictionary<string, Match> Options) Priority(SKBitmap frame, bool readMenu)
    {
        var originalLayout = ClosePanel(frame)?.X == 329;
        var button = originalLayout ? new Match(54, 372) : new Match(45, 390);
        var rows = originalLayout ? new[] { 258, 280, 302, 325, 347, 372 } : new[] { 255, 274, 293, 312, 331, 350, 369, 390 };
        var selected = ReadPriority(button.Y);
        var options = new Dictionary<string, Match>();
        if (readMenu)
            foreach (var y in rows)
            {
                var label = ReadPriority(y);
                if (label.Length > 0) options.TryAdd(label, new(button.X, y));
            }
        return (button, selected, options);

        string ReadPriority(int y)
        {
            var text = Regex.Replace(Read(frame, new(15, y - 9, originalLayout ? 92 : 80, y + 10)), "[^a-z]", "", RegexOptions.IgnoreCase);
            return text.ToLowerInvariant() switch
            {
                "strong" or "strongest" => "strongest", "close" or "closest" => "closest",
                "furthest" or "farthest" => "farthest",
                "first" or "last" or "weakest" or "soaring" or "flying" => text.ToLowerInvariant(),
                _ => ""
            };
        }
    }

    public Match? ClosePanel(SKBitmap frame)
    {
        foreach (var point in new[] { new Match(329, 188), new Match(268, 225) })
        {
            var center = frame.GetPixel(point.X, point.Y);
            if (center.Red >= 170 && center.Green >= 170 && center.Blue >= 170 &&
                IsRed(frame.GetPixel(point.X - 12, point.Y)) && IsRed(frame.GetPixel(point.X, point.Y - 12)))
                return point;
        }
        return null;
    }

    static bool IsRed(SKColor color) => color.Red >= 160 && color.Green <= 100 && color.Blue <= 110;

    Match? Find(SKBitmap frame, string name, SKRectI region, CancellationToken token)
    {
        if (!templates.TryGetValue(name, out var template))
        {
            template = SKBitmap.Decode(Path.Combine(Directory, name + ".png"))
                ?? throw new InvalidDataException($"Missing detector {name}.");
            templates.Add(name, template);
        }
        using var cropped = new SKBitmap();
        if (!frame.ExtractSubset(cropped, region)) return null;
        var point = Vision.Find(cropped, template, 25, token);
        return point is null ? null : new(region.Left + point.X + template.Width / 2,
            region.Top + point.Y + template.Height / 2);
    }

    string Read(SKBitmap frame, SKRectI region)
    {
        if (model is null)
        {
            using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
            model = new InferenceSession(Path.Combine(Directory, "ch_PP-OCRv3_rec_infer.onnx"), options);
            alphabet = ["", .. File.ReadAllLines(Path.Combine(Directory, "ppocr_keys_v1.txt")), " "];
        }
        var input = model.InputMetadata.Single();
        var height = input.Value.Dimensions[2] > 0 ? input.Value.Dimensions[2] : 48;
        var textWidth = Math.Max(1, (int)Math.Ceiling(region.Width * (double)height / region.Height));
        var width = input.Value.Dimensions[3] > 0 ? input.Value.Dimensions[3] : Math.Max(48, textWidth);
        using var cropped = new SKBitmap();
        if (!frame.ExtractSubset(cropped, region)) return "";
        using var resized = cropped.Resize(new SKImageInfo(Math.Min(textWidth, width), height), SKFilterQuality.Medium);
        if (resized is null) return "";
        var pixels = resized.Pixels;
        var plane = width * height;
        var data = new float[3 * plane];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < resized.Width; x++)
        {
            var color = pixels[y * resized.Width + x];
            var index = y * width + x;
            data[index] = color.Blue / 127.5f - 1;
            data[index + plane] = color.Green / 127.5f - 1;
            data[index + 2 * plane] = color.Red / 127.5f - 1;
        }
        using var tensor = OrtValue.CreateTensorValueFromMemory(data, [1, 3, height, width]);
        using var run = new RunOptions();
        using var results = model.Run(run, [input.Key], [tensor], model.OutputNames);
        var shape = results[0].GetTensorTypeAndShape();
        var steps = (int)shape.Shape[1];
        var classes = (int)shape.Shape[2];
        var scores = results[0].GetTensorDataAsSpan<float>();
        var output = new StringBuilder();
        var previous = 0;
        for (var step = 0; step < steps; step++)
        {
            var row = scores.Slice(step * classes, classes);
            var best = 0;
            for (var i = 1; i < row.Length; i++)
                if (row[i] > row[best]) best = i;
            if (best != previous && best > 0 && best < alphabet!.Length)
                output.Append(alphabet[best]);
            previous = best;
        }
        return output.ToString();
    }

    static int Number(Regex label, string text) => int.TryParse(label.Match(text).Groups[1].Value, out var number) ? number : -1;

    public void Dispose()
    {
        model?.Dispose();
        foreach (var template in templates.Values) template.Dispose();
    }
}
