using SkiaSharp;

namespace Loopline;

internal sealed record Match(int X, int Y);

internal static class Vision
{
    public static SKBitmap Read(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is < 8 or > 2048 || codec.Info.Height is < 8 or > 2048)
            throw new InvalidDataException("Chọn mẫu PNG hoặc JPEG có mỗi cạnh từ 8 đến 2.048 pixel.");
        return SKBitmap.Decode(codec) ?? throw new InvalidDataException("Không đọc được ảnh mẫu.");
    }

    public static Match? Find(SKBitmap frame, SKBitmap pattern, int tolerance, CancellationToken token)
    {
        if (pattern.Width > frame.Width || pattern.Height > frame.Height)
            return null;

        var sample = pattern.Pixels;
        var candidates = new List<(int X, int Y, SKColor Color)>();
        var spacing = Math.Max(1, Math.Min(pattern.Width, pattern.Height) / 18);
        for (var y = 0; y < pattern.Height; y += spacing)
        for (var x = 0; x < pattern.Width; x += spacing)
        {
            var color = sample[y * pattern.Width + x];
            if (color.Alpha >= 240)
                candidates.Add((x, y, color));
        }

        if (candidates.Count < 8)
            throw new InvalidDataException("Ảnh mẫu cần ít nhất tám điểm ảnh đục.");

        var probes = Enumerable.Range(0, Math.Min(candidates.Count, 12))
            .Select(i => candidates[i * (candidates.Count - 1) / (Math.Min(candidates.Count, 12) - 1)])
            .ToArray();
        var pixels = frame.Pixels;
        var lastX = frame.Width - pattern.Width;
        var lastY = frame.Height - pattern.Height;
        var limit = tolerance * 3;
        for (var y = 0; y <= lastY; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x <= lastX; x++)
            {
                var offset = y * frame.Width + x;
                var found = true;
                foreach (var (dx, dy, color) in probes)
                {
                    if (Difference(color, pixels[offset + dy * frame.Width + dx]) <= limit)
                        continue;
                    found = false;
                    break;
                }
                if (!found)
                    continue;

                var mismatches = 0;
                foreach (var (dx, dy, color) in candidates)
                {
                    if (Difference(color, pixels[offset + dy * frame.Width + dx]) > limit &&
                        ++mismatches > candidates.Count / 20)
                        break;
                }
                if (mismatches <= candidates.Count / 20)
                    return new(x, y);
            }
        }
        return null;
    }

    public static Match? Locate(SKBitmap frame, SKBitmap pattern, Area area, int tolerance, CancellationToken token)
    {
        var direct = Find(frame, pattern, tolerance, token);
        if (direct is not null)
            return new((int)((long)direct.X * area.Width / frame.Width), (int)((long)direct.Y * area.Height / frame.Height));

        if (frame.Width == area.Width && frame.Height == area.Height)
            return null;

        using var logical = frame.Resize(new SKImageInfo(area.Width, area.Height), SKFilterQuality.Low);
        return logical is null ? null : Find(logical, pattern, tolerance, token);
    }

    static int Difference(SKColor a, SKColor b) =>
        Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
}
