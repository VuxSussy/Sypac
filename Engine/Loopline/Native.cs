using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Loopline;

internal abstract class Native
{
    public static Native Create() => OperatingSystem.IsMacOS() ? new MacNative() : new WindowsNative();

    public abstract Area Screen { get; }
    public abstract nint Foreground();
    public abstract void Listen(Action<Step> receive, Action ready, CancellationToken token);
    public abstract void Send(Step step);
    public abstract Task<SKBitmap> Capture(Area area, CancellationToken token);

    public virtual void RequireInput(bool playback) { }
    public virtual void RequireScreen() { }

    public static void CheckArea(Area area, Area screen)
    {
        if (!area.IsValid || !screen.Contains(area.X, area.Y) ||
            !screen.Contains(area.X + area.Width - 1, area.Y + area.Height - 1))
            throw new InvalidOperationException("Vùng phải nằm trong màn hình chính. Hãy chọn lại hai góc.");
    }
}

internal sealed class WindowsNative : Native
{
    const string User = "user32.dll", Gdi = "gdi32.dll";
    public override Area Screen => new(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
    public override nint Foreground() => GetForegroundWindow();

    public override void Listen(Action<Step> receive, Action ready, CancellationToken token)
    {
        var instance = GetModuleHandleW(null);
        HookCallback keys = (code, message, data) =>
        {
            if (code == 0)
            {
                var key = Marshal.PtrToStructure<KeyboardHook>(data);
                var scan = (int)(key.Scan | ((key.Flags & 1) << 8));
                if ((key.Flags & 16) == 0 && Keys.ScanToName.TryGetValue(scan, out var name))
                    receive(new(0, (key.Flags & 128) == 0 ? "keyDown" : "keyUp", name));
            }
            return CallNextHookEx(0, code, message, data);
        };
        HookCallback mouse = (code, message, data) =>
        {
            if (code == 0)
            {
                var pointer = Marshal.PtrToStructure<MouseHook>(data);
                if ((pointer.Flags & 1) == 0)
                {
                    var (action, button) = message switch
                    {
                        0x200 => ("mouseMove", null),
                        0x201 => ("mouseDown", "left"),
                        0x202 => ("mouseUp", "left"),
                        0x204 => ("mouseDown", "right"),
                        0x205 => ("mouseUp", "right"),
                        0x207 => ("mouseDown", "middle"),
                        0x208 => ("mouseUp", "middle"),
                        0x20a => ("wheel", null),
                        _ => ("", null)
                    };
                    var delta = action == "wheel" ? (short)(pointer.Data >> 16) / 120 : 0;
                    if (action != "" && (action != "wheel" || delta != 0))
                        receive(new(0, action, X: pointer.X, Y: pointer.Y, Button: button, Delta: Math.Clamp(delta, -20, 20)));
                }
            }
            return CallNextHookEx(0, code, message, data);
        };

        var keyboardHook = SetWindowsHookExW(13, keys, instance, 0);
        if (keyboardHook == 0)
            throw new Win32Exception();
        nint mouseHook = 0;
        try
        {
            mouseHook = SetWindowsHookExW(14, mouse, instance, 0);
            if (mouseHook == 0)
                throw new Win32Exception();
            ready();
            while (!token.IsCancellationRequested)
            {
                while (!token.IsCancellationRequested && PeekMessageW(out var message, 0, 0, 0, 1))
                {
                    TranslateMessage(ref message);
                    DispatchMessageW(ref message);
                }
                MsgWaitForMultipleObjects(0, 0, false, 25, 0x04ff);
            }
        }
        finally
        {
            if (mouseHook != 0)
                UnhookWindowsHookEx(mouseHook);
            UnhookWindowsHookEx(keyboardHook);
            GC.KeepAlive(keys);
            GC.KeepAlive(mouse);
        }
    }

    public override void Send(Step step)
    {
        if (step.Key is { } key)
        {
            var scan = Keys.ByName[key].Scan;
            var flags = 8u | ((scan & 256) != 0 ? 1u : 0u) | (step.Action == "keyUp" ? 2u : 0u);
            SendOne(new Input { Type = 1, Data = new InputData { Key = new() { Scan = (ushort)(scan & 255), Flags = flags } } });
            return;
        }

        if (!SetCursorPos(step.X!.Value, step.Y!.Value))
            throw new Win32Exception();
        uint mouseFlags = (step.Action, step.Button) switch
        {
            ("mouseDown", "left") => 0x02, ("mouseUp", "left") => 0x04,
            ("mouseDown", "right") => 0x08, ("mouseUp", "right") => 0x10,
            ("mouseDown", "middle") => 0x20, ("mouseUp", "middle") => 0x40,
            ("wheel", _) => 0x800, _ => 0
        };
        if (mouseFlags != 0)
            SendOne(new Input { Data = new InputData { Mouse = new() { Flags = mouseFlags, Data = unchecked((uint)(step.Delta * 120)) } } });
    }

    static void SendOne(Input input)
    {
        if (SendInput(1, ref input, Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException("Windows chặn thao tác. Mở ứng dụng đích ở cùng mức quyền với Loopline.");
    }

    public override Task<SKBitmap> Capture(Area area, CancellationToken token) => Task.Run(() =>
    {
        CheckArea(area, Screen);
        var screen = GetDC(0);
        if (screen == 0)
            throw new Win32Exception();
        nint dc = 0, nativeBitmap = 0;
        var result = new SKBitmap(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        try
        {
            dc = CreateCompatibleDC(screen);
            nativeBitmap = CreateCompatibleBitmap(screen, area.Width, area.Height);
            if (dc == 0 || nativeBitmap == 0)
                throw new Win32Exception();
            var original = SelectObject(dc, nativeBitmap);
            if (original == 0 || original == -1)
                throw new Win32Exception();
            var copied = BitBlt(dc, 0, 0, area.Width, area.Height, screen, area.X, area.Y, 0x40cc0020);
            SelectObject(dc, original);
            var header = new BitmapHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = area.Width,
                Height = -area.Height, Planes = 1, BitCount = 32
            };
            if (!copied || GetDIBits(dc, nativeBitmap, 0, (uint)area.Height, result.GetPixels(), ref header, 0) != area.Height)
                throw new Win32Exception();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
        finally
        {
            if (nativeBitmap != 0) DeleteObject(nativeBitmap);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }, token);

    [StructLayout(LayoutKind.Sequential)] struct KeyboardHook { public uint VirtualKey, Scan, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseHook { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Hwnd; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] struct InputData
    {
        [FieldOffset(0)] public KeyInput Key;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    delegate nint HookCallback(int code, nuint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport(User, SetLastError = true)] static extern nint SetWindowsHookExW(int type, HookCallback callback, nint module, uint thread);
    [DllImport(User)] static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport(User)] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport(User)] static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint flags);
    [DllImport(User)] static extern bool TranslateMessage(ref Message message);
    [DllImport(User)] static extern nint DispatchMessageW(ref Message message);
    [DllImport(User)] static extern uint MsgWaitForMultipleObjects(uint count, nint handles, bool waitForAll, uint milliseconds, uint mask);
    [DllImport(User)] static extern nint GetForegroundWindow();
    [DllImport(User)] static extern int GetSystemMetrics(int index);
    [DllImport(User, SetLastError = true)] static extern bool SetCursorPos(int x, int y);
    [DllImport(User, SetLastError = true)] static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport(User)] static extern nint GetDC(nint window);
    [DllImport(User)] static extern int ReleaseDC(nint window, nint dc);
    [DllImport(Gdi)] static extern nint CreateCompatibleDC(nint dc);
    [DllImport(Gdi)] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport(Gdi)] static extern nint SelectObject(nint dc, nint value);
    [DllImport(Gdi)] static extern bool DeleteObject(nint value);
    [DllImport(Gdi)] static extern bool DeleteDC(nint dc);
    [DllImport(Gdi)] static extern bool BitBlt(nint dest, int x, int y, int w, int h, nint source, int sx, int sy, uint rasterOp);
    [DllImport(Gdi)] static extern int GetDIBits(nint dc, nint bitmap, uint start, uint count, nint data, ref BitmapHeader info, uint usage);
}

internal sealed class MacNative : Native
{
    const string Quartz = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string ObjC = "/usr/lib/libobjc.A.dylib";
    static readonly nint DefaultMode = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(Foundation), "kCFRunLoopDefaultMode"));
    static readonly nint Workspace = objc_getClass("NSWorkspace");
    static readonly nint Shared = sel_registerName("sharedWorkspace");
    static readonly nint Frontmost = sel_registerName("frontmostApplication");
    static readonly nint Pid = sel_registerName("processIdentifier");
    const long Injected = 0x4c4f4f504c494e45;
    readonly HashSet<string> postedModifiers = [];
    string? dragging;

    public override Area Screen
    {
        get
        {
            var bounds = CGDisplayBounds(CGMainDisplayID());
            return new((int)bounds.Origin.X, (int)bounds.Origin.Y, (int)bounds.Size.X, (int)bounds.Size.Y);
        }
    }

    public override nint Foreground()
    {
        var pool = objc_autoreleasePoolPush();
        try { return (int)objc_msgSend(objc_msgSend(objc_msgSend(Workspace, Shared), Frontmost), Pid); }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override void RequireInput(bool playback)
    {
        if (!CGPreflightListenEventAccess() && !CGRequestListenEventAccess())
            throw new InvalidOperationException("Bật quyền Giám sát đầu vào (Input Monitoring) cho Loopline trong Cài đặt hệ thống, rồi mở lại ứng dụng.");
        if (playback && !CGPreflightPostEventAccess() && !CGRequestPostEventAccess())
            throw new InvalidOperationException("Bật quyền Trợ năng (Accessibility) cho Loopline trong Cài đặt hệ thống, rồi mở lại ứng dụng.");
    }

    public override void RequireScreen()
    {
        if (!CGPreflightScreenCaptureAccess() && !CGRequestScreenCaptureAccess())
            throw new InvalidOperationException("Bật quyền Ghi màn hình (Screen Recording) cho Loopline trong Cài đặt hệ thống, rồi mở lại ứng dụng.");
    }

    public override void Listen(Action<Step> receive, Action ready, CancellationToken token)
    {
        ulong mask = 0;
        foreach (var type in new[] { 1, 2, 3, 4, 5, 6, 7, 10, 11, 12, 22, 25, 26, 27 })
            mask |= 1UL << type;
        nint tap = 0;
        EventCallback callback = (_, type, data, _) =>
        {
            if (token.IsCancellationRequested)
                return data;
            if (type >= uint.MaxValue - 1)
            {
                CGEventTapEnable(tap, true);
                return data;
            }
            if (CGEventGetIntegerValueField(data, 42) == Injected)
                return data;
            if (type is 10 or 11 or 12)
            {
                var code = (int)CGEventGetIntegerValueField(data, 9);
                if (Keys.MacToName.TryGetValue(code, out var key))
                {
                    var down = type == 10 || (type == 12 && (CGEventGetFlags(data) & ModifierDeviceFlag(key)) != 0);
                    receive(new(0, down ? "keyDown" : "keyUp", key));
                }
                return data;
            }

            var (action, button) = type switch
            {
                1 => ("mouseDown", "left"), 2 => ("mouseUp", "left"),
                3 => ("mouseDown", "right"), 4 => ("mouseUp", "right"),
                25 => ("mouseDown", "middle"), 26 => ("mouseUp", "middle"),
                22 => ("wheel", null), _ => ("mouseMove", null)
            };
            var location = CGEventGetLocation(data);
            var delta = type == 22 ? (int)Math.Clamp(CGEventGetIntegerValueField(data, 11), -20, 20) : 0;
            if ((type is not (25 or 26) || CGEventGetIntegerValueField(data, 3) == 2) && (type != 22 || delta != 0))
                receive(new(0, action, X: (int)Math.Floor(location.X), Y: (int)Math.Floor(location.Y), Button: button, Delta: delta));
            return data;
        };
        tap = CGEventTapCreate(1, 0, 1, mask, callback, 0);
        if (tap == 0)
            throw new InvalidOperationException("Không mở được bộ ghi phím và chuột. Kiểm tra quyền Giám sát đầu vào của Loopline.");
        nint source = 0;
        try
        {
            source = CFMachPortCreateRunLoopSource(0, tap, 0);
            if (source == 0) throw new InvalidOperationException("Không khởi động được bộ ghi thao tác.");
            CFRunLoopAddSource(CFRunLoopGetCurrent(), source, DefaultMode);
            CGEventTapEnable(tap, true);
            ready();
            while (!token.IsCancellationRequested)
                CFRunLoopRunInMode(DefaultMode, 0.05, false);
        }
        finally
        {
            CFMachPortInvalidate(tap);
            if (source != 0) CFRelease(source);
            CFRelease(tap);
            GC.KeepAlive(callback);
        }
    }

    public override void Send(Step step)
    {
        nint next;
        if (step.Key is { } key)
        {
            var down = step.Action == "keyDown";
            if (ModifierDeviceFlag(key) != 0)
            {
                if (down) postedModifiers.Add(key);
                else postedModifiers.Remove(key);
            }
            next = CGEventCreateKeyboardEvent(0, (ushort)Keys.ByName[key].Mac, down);
        }
        else if (step.Action == "wheel")
        {
            CGWarpMouseCursorPosition(new(step.X!.Value, step.Y!.Value));
            CGAssociateMouseAndMouseCursorPosition(1);
            next = CGEventCreateScrollWheelEvent(0, 1, 1, step.Delta);
        }
        else
        {
            if (step.Action == "mouseDown") dragging = step.Button;
            var button = step.Button ?? dragging;
            uint buttonNumber = button switch { "right" => 1, "middle" => 2, _ => 0 };
            uint type = (step.Action, button) switch
            {
                ("mouseDown", "left") => 1, ("mouseUp", "left") => 2,
                ("mouseDown", "right") => 3, ("mouseUp", "right") => 4,
                ("mouseDown", "middle") => 25, ("mouseUp", "middle") => 26,
                ("mouseMove", "left") => 6, ("mouseMove", "right") => 7,
                ("mouseMove", "middle") => 27, _ => 5
            };
            if (step.Action == "mouseUp" && dragging == step.Button) dragging = null;
            next = CGEventCreateMouseEvent(0, type, new(step.X!.Value, step.Y!.Value), buttonNumber);
        }

        if (next == 0)
            throw new InvalidOperationException("Không gửi được thao tác tới macOS.");
        try
        {
            ulong flags = 0;
            foreach (var modifier in postedModifiers)
            {
                flags |= ModifierDeviceFlag(modifier);
                flags |= modifier[..^ (modifier.EndsWith("Left", StringComparison.Ordinal) ? 4 : 5)] switch
                {
                    "Shift" => 0x20000ul, "Control" => 0x40000ul, "Alt" => 0x80000ul, "Meta" => 0x100000ul, _ => 0ul
                };
            }
            CGEventSetFlags(next, flags);
            CGEventSetIntegerValueField(next, 42, Injected);
            CGEventPost(0, next);
        }
        finally { CFRelease(next); }
    }

    static ulong ModifierDeviceFlag(string key) => key switch
    {
        "ShiftLeft" => 0x02, "ShiftRight" => 0x04, "ControlLeft" => 0x01, "ControlRight" => 0x2000,
        "AltLeft" => 0x20, "AltRight" => 0x40, "MetaLeft" => 0x08, "MetaRight" => 0x10, _ => 0
    };

    public override async Task<SKBitmap> Capture(Area area, CancellationToken token)
    {
        CheckArea(area, Screen);
        var path = Path.Combine(Path.GetTempPath(), $"loopline-{Guid.NewGuid():N}.png");
        using var process = new Process { StartInfo = new ProcessStartInfo("/usr/sbin/screencapture") { UseShellExecute = false, RedirectStandardError = true } };
        foreach (var arg in new[] { "-x", "-t", "png", FormattableString.Invariant($"-R{area.X},{area.Y},{area.Width},{area.Height}"), path })
            process.StartInfo.ArgumentList.Add(arg);
        try
        {
            token.ThrowIfCancellationRequested();
            process.Start();
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync();
                throw;
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Không chụp được màn hình. {await errors}");
            return SKBitmap.Decode(path) ?? throw new InvalidDataException("Ảnh chụp màn hình trống.");
        }
        finally { File.Delete(path); }
    }

    [StructLayout(LayoutKind.Sequential)] readonly record struct Point(double X, double Y);
    [StructLayout(LayoutKind.Sequential)] readonly record struct Rectangle(Point Origin, Point Size);
    delegate nint EventCallback(nint proxy, uint type, nint data, nint user);
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightListenEventAccess();
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestListenEventAccess();
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightPostEventAccess();
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestPostEventAccess();
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightScreenCaptureAccess();
    [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestScreenCaptureAccess();
    [DllImport(Quartz)] static extern uint CGMainDisplayID();
    [DllImport(Quartz)] static extern Rectangle CGDisplayBounds(uint display);
    [DllImport(Quartz)] static extern nint CGEventTapCreate(uint tap, uint place, uint options, ulong mask, EventCallback callback, nint user);
    [DllImport(Quartz)] static extern void CGEventTapEnable(nint tap, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Quartz)] static extern long CGEventGetIntegerValueField(nint evt, uint field);
    [DllImport(Quartz)] static extern void CGEventSetIntegerValueField(nint evt, uint field, long value);
    [DllImport(Quartz)] static extern ulong CGEventGetFlags(nint evt);
    [DllImport(Quartz)] static extern void CGEventSetFlags(nint evt, ulong flags);
    [DllImport(Quartz)] static extern Point CGEventGetLocation(nint evt);
    [DllImport(Quartz)] static extern nint CGEventCreateKeyboardEvent(nint source, ushort code, [MarshalAs(UnmanagedType.I1)] bool down);
    [DllImport(Quartz)] static extern nint CGEventCreateMouseEvent(nint source, uint type, Point position, uint button);
    [DllImport(Quartz)] static extern nint CGEventCreateScrollWheelEvent(nint source, uint units, uint count, int delta);
    [DllImport(Quartz)] static extern int CGWarpMouseCursorPosition(Point point);
    [DllImport(Quartz)] static extern int CGAssociateMouseAndMouseCursorPosition(int enabled);
    [DllImport(Quartz)] static extern void CGEventPost(uint tap, nint evt);
    [DllImport(Foundation)] static extern nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);
    [DllImport(Foundation)] static extern void CFMachPortInvalidate(nint port);
    [DllImport(Foundation)] static extern nint CFRunLoopGetCurrent();
    [DllImport(Foundation)] static extern void CFRunLoopAddSource(nint loop, nint source, nint mode);
    [DllImport(Foundation)] static extern int CFRunLoopRunInMode(nint mode, double seconds, [MarshalAs(UnmanagedType.I1)] bool returnAfterSourceHandled);
    [DllImport(Foundation)] static extern void CFRelease(nint result);
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC)] static extern nint objc_msgSend(nint target, nint selector);
    [DllImport(ObjC)] static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] static extern void objc_autoreleasePoolPop(nint pool);
}
