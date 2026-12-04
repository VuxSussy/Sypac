using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Loopline;
using SkiaSharp;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
if (args is ["--check", ..])
    return SelfCheck.Run(args.Skip(1).ToArray());
if (args is ["--inspect-frame", var imagePath])
{
    using var frame = SKBitmap.Decode(imagePath) ?? throw new InvalidDataException("Could not read the test frame.");
    using var scaled = frame.Resize(new SKImageInfo(MatchVision.Width, MatchVision.Height), SKFilterQuality.Medium)
        ?? throw new InvalidDataException("Could not normalize the test frame.");
    using var vision = new MatchVision();
    var outcome = vision.Outcome(scaled, CancellationToken.None);
    var upgrade = vision.Upgrade(scaled, CancellationToken.None);
    Console.WriteLine(JsonSerializer.Serialize(new { wave = vision.Wave(scaled), outcome,
        upgrade, priority = upgrade >= 0 ? vision.Priority(scaled, true).Options.Keys : null,
        autoAbility = vision.AutoAbility(scaled, CancellationToken.None).Enabled,
        vote = vision.Vote(scaled, CancellationToken.None),
        replay = outcome is null ? null : vision.Replay(scaled, outcome, CancellationToken.None) }, json));
    return 0;
}

var gate = new object();
using var stop = new CancellationTokenSource();
var paused = 0;
var keyboardPaused = false;

void Emit(string type, object? value = null)
{
    lock (gate)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { type, value }, json));
        Console.Out.Flush();
    }
}

try
{
    var line = await Console.In.ReadLineAsync() ?? throw new InvalidDataException("Missing command.");
    if (line.Length > Macro.MaxBytes) throw new InvalidDataException("Recording exceeds 16 MB.");
    var request = JsonSerializer.Deserialize<Request>(line, json) ?? throw new InvalidDataException("Invalid command.");
    if (OperatingSystem.IsMacOS())
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
    if (OperatingSystem.IsWindows())
        Target.EnablePhysicalCoordinates();
    var native = Native.Create();
    if (request.Command == "screen")
    {
        Emit("result", native.Screen);
        return 0;
    }

    _ = Task.Run(async () =>
    {
        try
        {
            while (await Console.In.ReadLineAsync(stop.Token) is { } command)
            {
                if (command == "pause")
                    TogglePause();
                if (command == "stop")
                    break;
            }
            await stop.CancelAsync();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    });

    if (request.Command == "pick")
    {
        native.RequireInput(playback: false);
        var choice = new TaskCompletionSource<Area>(TaskCreationOptions.RunContinuationsAsynchronously);
        (int X, int Y)? first = null;
        await WithInput(step =>
        {
            if (step is not { Action: "mouseUp", Button: "left", X: int x, Y: int y } || !native.Screen.Contains(x, y))
                return;
            if (first is not { } point)
            {
                first = (x, y);
                Emit("status", "Select the opposite corner of the target region.");
                return;
            }
            choice.TrySetResult(new(Math.Min(x, point.X), Math.Min(y, point.Y),
                Math.Abs(x - point.X) + 1, Math.Abs(y - point.Y) + 1));
        }, async () =>
        {
            Emit("status", "Select the first corner of the target region. Esc cancels.");
            var region = await choice.Task.WaitAsync(stop.Token);
            Native.CheckArea(region, native.Screen);
            Emit("result", region);
        });
        return 0;
    }

    Native.CheckArea(request.Area, native.Screen);
    if (request.Command == "capture")
    {
        native.RequireScreen();
        await SelectTarget("Capture");
        using var image = await native.Capture(request.Area, stop.Token);
        using var scaled = image.Width > 1600
            ? image.Resize(new SKImageInfo(1600, Math.Max(1, image.Height * 1600 / image.Width)), SKFilterQuality.Low)
            : null;
        using var bitmap = SKImage.FromBitmap(scaled ?? image);
        using var picture = bitmap.Encode(SKEncodedImageFormat.Jpeg, 83);
        Emit("result", Convert.ToBase64String(picture.ToArray()));
        return 0;
    }

    if (request.Command is not ("play" or "record"))
        throw new InvalidDataException("Unknown macro command.");
    var record = request.Command == "record";
    native.RequireInput(playback: !record);
    if (request.Actions is not null && (request.FollowMatch || request.Actions.Any(action => action.Wave > 0 || action.ConfiguresUnit)))
        native.RequireScreen();
    var steps = new List<Step>();
    var held = new HashSet<string>();
    var clock = new Stopwatch();
    var recorderLock = new object();
    nint target = 0;
    var lastMove = -30;
    var progress = -1;
    await WithInput(Receive, async () =>
    {
        var chosen = await SelectTarget(record ? "Recording" : "Playback");
        lock (recorderLock)
        {
            target = chosen;
            clock.Start();
        }
        if (record)
        {
            Emit("status", "Recording Roblox. Press Esc to finish.");
            try
            {
                while (native.Foreground() == chosen && clock.ElapsedMilliseconds < Macro.MaxDuration)
                {
                    lock (recorderLock)
                    {
                        if (steps.Count >= Macro.MaxSteps)
                            break;
                    }
                    await Task.Delay(35, stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            lock (recorderLock)
            {
                target = 0;
                clock.Stop();
                if (steps.Count == 0) throw new InvalidOperationException("No actions recorded.");
                Emit("result", new Macro(1, request.Area.Width, request.Area.Height,
                    Math.Min((int)clock.ElapsedMilliseconds, Macro.MaxDuration), steps));
            }
            return;
        }

        Emit("status", "Playing in Roblox. F2 pauses, Esc stops.");
        var repeats = Math.Clamp(request.Repeats, 1, 20);
        var speed = Math.Clamp(request.Speed, 0.25, 4);
        PlaybackState CurrentState() => native.Foreground() != chosen ? PlaybackState.LostFocus
            : Volatile.Read(ref paused) == 1 ? PlaybackState.Paused : PlaybackState.Ready;
        if (request.Actions is { } actions)
        {
            // Apply the same key and pointer validation as standalone recordings before any input.
            actions = actions.Select(action => action.Input is null ? action : action with { Input = ReadMacro(JsonSerializer.Serialize(action.Input, json)) }).ToArray();
            using var vision = new MatchVision();
            var match = new MatchRun(native, request.Area, vision, CurrentState, Emit, stop.Token);
            await match.Run(actions, repeats, speed, request.FollowMatch);
        }
        else
        {
            var playback = ReadMacro(request.Recording?.GetRawText() ?? throw new InvalidDataException("Select a recording or profile."));
            await Playback.Run(playback, request.Area, repeats, speed, CurrentState, native.Send, fraction =>
            {
                var percent = (int)(fraction * 100);
                if (percent == progress) return;
                progress = percent;
                Emit("progress", percent);
            }, stop.Token);
        }
        Emit("result", "Playback complete.");
    });
    return 0;

    void Receive(Step step)
    {
        if (!record)
        {
            if (step.Key == "F2")
            {
                var down = step.Action == "keyDown";
                if (down && !keyboardPaused) TogglePause();
                keyboardPaused = down;
            }
            return;
        }

        lock (recorderLock)
        {
            if (target == 0 || stop.IsCancellationRequested || native.Foreground() != target ||
                clock.ElapsedMilliseconds > Macro.MaxDuration || steps.Count >= Macro.MaxSteps)
                return;
            var at = (int)clock.ElapsedMilliseconds;
            var id = step.Key ?? step.Button;
            if (step.X is int x && step.Y is int y)
            {
                var area = request.Area;
                if (!area.Contains(x, y) && (step.Action != "mouseUp" || id is null || !held.Contains(id)))
                    return;
                step = step with { X = Math.Clamp(x - area.X, 0, area.Width - 1),
                    Y = Math.Clamp(y - area.Y, 0, area.Height - 1) };
            }
            if (step.Action == "mouseMove")
            {
                if (at - lastMove < 25) return;
                lastMove = at;
            }
            if (id is not null)
            {
                if (step.Action is ("keyDown" or "mouseDown") && !held.Add(id)) return;
                if (step.Action is ("keyUp" or "mouseUp") && !held.Remove(id)) return;
            }
            steps.Add(step with { At = at });
        }
    }

    async Task<nint> SelectTarget(string action)
    {
        // Bind input to the Roblox window the user chooses after the countdown.
        for (var seconds = 3; seconds >= 1; seconds--)
        {
            Emit("status", $"{action} in {seconds}. Switch to Roblox.");
            await Task.Delay(1000, stop.Token);
        }
        var active = native.Foreground();
        if (active == 0 || !Target.IsRoblox(active))
            throw new InvalidOperationException("Bring Roblox Player to the front during the countdown.");
        return active;
    }

    async Task WithInput(Action<Step> receive, Func<Task> body)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Factory.StartNew(() =>
        {
            try
            {
                native.Listen(step =>
                {
                    if (step.Key == "Escape")
                    {
                        if (step.Action == "keyDown") stop.Cancel();
                        return;
                    }
                    receive(step);
                }, () => ready.TrySetResult(), stop.Token);
            }
            catch (Exception error)
            {
                ready.TrySetException(error);
                stop.Cancel();
                throw;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await ready.Task;
            await body();
        }
        finally
        {
            await stop.CancelAsync();
            await worker;
        }
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Emit("result", "Stopped.");
    return 0;
}
catch (Exception error)
{
    Emit("error", error.Message);
    return 1;
}

void TogglePause()
{
    var before = Volatile.Read(ref paused);
    while (Interlocked.CompareExchange(ref paused, 1 - before, before) != before)
        before = Volatile.Read(ref paused);
    Emit("status", before == 0 ? "Paused. Press F2 to resume." : "Playback resumed.");
}

static Macro ReadMacro(string source)
{
    using var raw = new MemoryStream(Encoding.UTF8.GetBytes(source));
    return Macro.Read(raw);
}

sealed record Request(string Command, Area Area, JsonElement? Recording, int Repeats = 1, double Speed = 1,
    MatchAction[]? Actions = null, bool FollowMatch = false);

static class Target
{
    public static void EnablePhysicalCoordinates() => SetProcessDpiAwarenessContext(-4);

    public static bool IsRoblox(nint foreground)
    {
        uint pid;
        if (OperatingSystem.IsWindows())
            GetWindowThreadProcessId(foreground, out pid);
        else
            pid = (uint)foreground;

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("RobloxPlayer", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint context);
}
