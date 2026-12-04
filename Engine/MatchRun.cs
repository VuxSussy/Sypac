using System.Diagnostics;
using Loopline;
using SkiaSharp;

internal sealed record MatchAction(string Name, Macro? Input, int Wave, int Upgrade, int X, int Y,
    int WaitBefore, int WaitAfter, bool BeforeStart, bool FirstRun, string Priority = "first", bool AutoAbility = false)
{
    public bool ConfiguresUnit => Upgrade > 0 || Priority != "first" || AutoAbility;
}

internal sealed class MatchRun(Native native, Area area, MatchVision vision, Func<PlaybackState> state,
    Action<string, object?> emit, CancellationToken token)
{
    static readonly Area Reference = new(0, 0, MatchVision.Width, MatchVision.Height);

    public async Task Run(MatchAction[] actions, int repeats, double speed, bool followMatch)
    {
        for (var run = 0; run < repeats; run++)
        {
            string? outcome = null;
            var queue = actions.Where(action => run == 0 || !action.FirstRun).ToArray();
            if (followMatch)
            {
                using var first = await ReadFrame();
                if (vision.Outcome(first, token) is not null)
                    throw new InvalidOperationException("Open the next match before starting Sypac.");
                var vote = vision.Vote(first, token);
                if (vote is not null)
                {
                    using var second = await ReadFrame();
                    if (vision.Vote(second, token) == vote)
                    {
                        foreach (var action in queue.Where(action => action.BeforeStart))
                            await Perform(action, speed);
                        using var ready = await ReadFrame();
                        if (vision.Vote(ready, token) == vote)
                            await Click(vote);
                        var started = await Watch("Waiting for the match to start", 120_000, frame =>
                            vision.Outcome(frame, token) ?? (vision.Wave(frame) >= 1 ? "started" : null));
                        if (started != "started") outcome = started;
                    }
                }
                else if (queue.Any(action => action.BeforeStart))
                    emit("status", "Match already open. Before Start actions were skipped.");
            }
            foreach (var action in queue.Where(action => !action.BeforeStart))
            {
                if (outcome is not null) break;
                outcome = await Perform(action, speed);
            }
            if (followMatch)
            {
                outcome ??= await Watch("Waiting for match results", 3_600_000, frame => vision.Outcome(frame, token));
                emit("matchResult", outcome);
                if (run + 1 < repeats)
                {
                    Match? replay = null;
                    await Watch("Finding Replay or Retry", 20_000, frame =>
                    {
                        if (vision.Outcome(frame, token) != outcome) return null;
                        var point = vision.Replay(frame, outcome, token);
                        if (point is null) return null;
                        replay = point;
                        return $"{point.X},{point.Y}";
                    });
                    await Click(replay!);
                    await Watch("Waiting for the next match", 120_000, frame =>
                        vision.Outcome(frame, token) is null && (vision.Vote(frame, token) is not null || vision.Wave(frame) >= 1) ? "ready" : null);
                }
            }
            emit("progress", (run + 1) * 100 / repeats);
        }
    }

    async Task<string?> Perform(MatchAction action, double speed)
    {
        emit("status", action.Name);
        if (action.Wave > 0)
        {
            var wave = await Watch($"{action.Name} · waiting for wave {action.Wave}", 3_600_000, frame =>
            {
                var result = vision.Outcome(frame, token);
                if (result is not null) return result;
                var detected = vision.Wave(frame);
                return detected >= action.Wave ? detected.ToString() : null;
            });
            if (wave is "victory" or "defeat") return wave;
            emit("status", $"Wave {wave} confirmed");
        }
        if (action.WaitBefore > 0) await Delay(action.WaitBefore / speed);
        if (action.ConfiguresUnit)
        {
            using var frame = await ReadFrame();
            var oldPanel = vision.ClosePanel(frame);
            if (oldPanel is not null && vision.Upgrade(frame, token) >= 0)
                await Click(oldPanel);
        }
        if (action.Input is not null)
            await Playback.Run(action.Input, area, 1, speed, state, native.Send, _ => { }, token);
        if (action.ConfiguresUnit)
        {
            var result = await Upgrade(action);
            if (result is not null) return result;
            if (action.AutoAbility) await EnableAutoAbility(action.Name);
            if (action.Priority != "first") await SetPriority(action);
            using var frame = await ReadFrame();
            var close = vision.ClosePanel(frame);
            if (close is not null) await Click(close);
        }
        if (action.WaitAfter > 0) await Delay(action.WaitAfter / speed);
        return null;
    }

    async Task<string?> Upgrade(MatchAction action)
    {
        var point = new Match(action.X, action.Y);
        var clock = Stopwatch.StartNew();
        var previous = -1;
        var seen = 0;
        var missing = 0;
        var reopen = 0;
        var outcome = "";
        var outcomeFrames = 0;
        while (clock.ElapsedMilliseconds < 600_000)
        {
            using var capture = await ReadFrame(clock);
            var frame = capture;
            var result = vision.Outcome(frame, token);
            outcomeFrames = result is null ? 0 : result == outcome ? outcomeFrames + 1 : 1;
            outcome = result ?? "";
            if (outcomeFrames >= 2) return outcome;
            if (result is not null) continue;
            var level = vision.Upgrade(frame, token);
            seen = level < 0 ? 0 : level == previous ? seen + 1 : 1;
            previous = level;
            if (seen >= 2)
            {
                if (level >= action.Upgrade)
                {
                    if (action.Upgrade > 0)
                        emit("status", $"{action.Name} · upgrade {(level == int.MaxValue ? "MAX" : level)} confirmed");
                    return null;
                }
                emit("status", $"{action.Name} · upgrading from {level}");
                await Send([new(0, "keyDown", "R"), new(80, "keyUp", "R")], 500);
                seen = 0;
            }
            if (level < 0 && ++missing >= 3)
            {
                if (++reopen > 3) throw new InvalidOperationException($"{action.Name}: could not confirm the unit panel at the selected coordinates.");
                await Click(point);
                missing = 0;
            }
            if (level >= 0) missing = 0;
            await Delay(220, clock);
        }
        throw new InvalidOperationException($"{action.Name}: upgrade timed out.");
    }

    async Task EnableAutoAbility(string name)
    {
        Match? toggle = null;
        var current = await Watch($"{name} · looking for Auto Ability", 15_000, frame =>
        {
            var control = vision.AutoAbility(frame, token);
            if (control.Enabled == true) return "on";
            if (control.Enabled != false) return null;
            toggle = control.Point;
            return $"off:{toggle!.X},{toggle.Y}";
        });
        if (current != "on")
        {
            await Click(toggle!);
            await Watch($"{name} · confirming Auto Ability", 10_000, frame =>
                vision.AutoAbility(frame, token).Enabled == true ? "on" : null);
        }
    }

    async Task SetPriority(MatchAction action)
    {
        using var frame = await ReadFrame();
        var current = vision.Priority(frame, false);
        if (current.Selected == action.Priority) return;
        if (current.Selected.Length == 0)
            throw new InvalidOperationException($"{action.Name}: could not verify the targeting priority control.");
        await Click(current.Button);
        Match? option = null;
        await Watch($"{action.Name} · finding priority {action.Priority}", 10_000, image =>
        {
            var menu = vision.Priority(image, true).Options;
            if (menu.Count < 3 || !menu.TryGetValue(action.Priority, out var point)) return null;
            option = point;
            return $"{point.X},{point.Y}";
        });
        await Click(option!);
        await Watch($"{action.Name} · confirming priority {action.Priority}", 10_000, image =>
        {
            var panel = vision.Priority(image, true);
            return panel.Options.Count < 3 && panel.Selected == action.Priority ? "confirmed" : null;
        });
    }

    async Task<string> Watch(string message, int timeout, Func<SKBitmap, string?> read)
    {
        emit("status", message);
        var clock = Stopwatch.StartNew();
        string? previous = null;
        while (clock.ElapsedMilliseconds < timeout)
        {
            using var capture = await ReadFrame(clock);
            var observed = read(capture);
            if (observed is not null && observed == previous) return observed;
            previous = observed;
            await Delay(240, clock);
        }
        throw new InvalidOperationException($"{message} timed out.");
    }

    async Task<SKBitmap> ReadFrame(Stopwatch? clock = null)
    {
        while (true)
        {
            await Ready(clock);
            using var raw = await native.Capture(area, token);
            if (state() != PlaybackState.Ready) continue;
            return raw.Resize(new SKImageInfo(Reference.Width, Reference.Height), SKFilterQuality.Medium)
                ?? throw new InvalidOperationException("Could not normalize the Roblox capture.");
        }
    }

    Task Click(Match point) => Send([
        new(0, "mouseDown", X: point.X, Y: point.Y, Button: "left"),
        new(60, "mouseUp", X: point.X, Y: point.Y, Button: "left")], 180);

    Task Send(List<Step> steps, int milliseconds) => Playback.Run(new(1, Reference.Width, Reference.Height, milliseconds, steps),
        area, 1, 1, state, native.Send, _ => { }, token);

    async Task Delay(double milliseconds, Stopwatch? clock = null)
    {
        while (milliseconds > 0)
        {
            await Ready(clock);
            var chunk = Math.Min(milliseconds, 50);
            await Task.Delay(TimeSpan.FromMilliseconds(chunk), token);
            milliseconds -= chunk;
        }
    }

    async Task Ready(Stopwatch? clock)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            switch (state())
            {
                case PlaybackState.LostFocus:
                    throw new InvalidOperationException("Playback stopped because Roblox lost focus.");
                case PlaybackState.Ready:
                    clock?.Start();
                    return;
                default:
                    clock?.Stop();
                    await Task.Delay(25, token);
                    break;
            }
        }
    }

}
