using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Swash.App;

/// <summary>
/// One Swash process owns the window. A later launch sends its PDF paths across a
/// same-user pipe and exits. The mutex is stored statically so it is not collected.
/// The pipe thread posts to the UI thread; it must not wait on it.
/// </summary>
static class SingleInstance
{
    private const string PipeName = "Swash.Open";
    private static readonly object Gate = new();
    private static readonly List<string> Pending = [];

    private static Mutex? _mutex;
    private static NamedPipeServerStream? _server;
    private static MainWindow? _window;
    private static volatile bool _running;

    public static bool ClaimOrForward(string[] args)
    {
        if (TryOwnMutex())
        {
            StartListener();
            return true;
        }

        if (Forward(args))
            return false;

        if (TryOwnMutex())
        {
            StartListener();
            return true;
        }

        return true;
    }

    public static void Attach(MainWindow window)
    {
        window.Closed += (_, _) =>
        {
            lock (Gate)
            {
                if (ReferenceEquals(_window, window))
                    _window = null;
            }
        };

        string[] pending;
        lock (Gate)
        {
            _window = window;
            pending = Pending.ToArray();
            Pending.Clear();
        }

        if (pending.Length > 0)
            Deliver(window, pending);
    }

    public static void Release()
    {
        _running = false;
        NamedPipeServerStream? server;
        Mutex? mutex;
        lock (Gate)
        {
            server = _server;
            _server = null;
            mutex = _mutex;
            _mutex = null;
            _window = null;
        }

        try
        {
            server?.Dispose();
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        if (mutex == null)
            return;

        try
        {
            mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }

        mutex.Dispose();
    }

    private static void StartListener()
    {
        _running = true;
        var thread = new Thread(Listen)
        {
            IsBackground = true,
            Name = PipeName,
        };
        thread.Start();
    }

    private static void Listen()
    {
        while (_running)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var options = PipeOptions.Asynchronous;
                if (OperatingSystem.IsWindows())
                    options |= PipeOptions.CurrentUserOnly;

                pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    options);
                lock (Gate)
                    _server = pipe;

                pipe.WaitForConnection();
                var paths = ReadPaths(pipe);
                MainWindow? window;
                lock (Gate)
                {
                    window = _window;
                    if (window == null)
                        Pending.AddRange(paths);
                }

                if (window != null)
                {
                    var batch = paths;
                    Dispatcher.UIThread.Post(() => Deliver(window, batch));
                }

                WriteAck(pipe);
            }
            catch (Exception) when (!_running)
            {
                break;
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            finally
            {
                lock (Gate)
                {
                    if (ReferenceEquals(_server, pipe))
                        _server = null;
                }

                try
                {
                    pipe?.Dispose();
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private static void Deliver(MainWindow window, IReadOnlyList<string> paths)
    {
        Raise(window);
        foreach (var path in paths)
            window.OpenFromOutside(path);
    }

    private static void Raise(Window window)
    {
        var minimized = window.WindowState == WindowState.Minimized;
        if (minimized)
            window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        if (OperatingSystem.IsWindows())
            RaiseOnWindows(window, minimized);
    }

    private static bool Forward(string[] args)
    {
        if (OperatingSystem.IsWindows())
            AllowAnyForeground();

        var paths = PdfArguments(args);
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
                pipe.Connect(300);
                using (var writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true))
                {
                    writer.WriteLine(paths.Count);
                    foreach (var path in paths)
                        writer.WriteLine(path);
                    writer.Flush();
                }

                string? ack;
                using (var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true))
                    ack = reader.ReadLine();

                if (!string.Equals(ack, "ok", StringComparison.Ordinal))
                {
                    Thread.Sleep(50);
                    continue;
                }

                // Stay alive briefly so the open window can take the foreground.
                Thread.Sleep(400);
                return true;
            }
            catch (TimeoutException)
            {
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }

        return false;
    }

    private static List<string> PdfArguments(string[] args)
    {
        var paths = new List<string>();
        foreach (var argument in args)
        {
            if (argument.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                paths.Add(argument);
        }

        return paths;
    }

    private static IReadOnlyList<string> ReadPaths(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        if (!int.TryParse(reader.ReadLine(), out var count) || count <= 0)
            return [];

        count = Math.Min(count, 40);
        var paths = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var line = reader.ReadLine();
            if (line == null)
                break;
            if (line.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                paths.Add(line);
        }

        return paths;
    }

    private static void WriteAck(Stream stream)
    {
        stream.Write("ok\n"u8);
        stream.Flush();
    }

    private static bool TryOwnMutex()
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, MutexName());
            var owned = false;
            try
            {
                owned = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            if (!owned)
                return false;

            _mutex = mutex;
            mutex = null;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    private static string MutexName() =>
        OperatingSystem.IsWindows() ? @"Local\Swash.SingleInstance" : "Swash.SingleInstance";

    [SupportedOSPlatform("windows")]
    private static void AllowAnyForeground() => Native.AllowSetForegroundWindow(-1);

    [SupportedOSPlatform("windows")]
    private static void RaiseOnWindows(Window window, bool minimized)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero)
            return;

        if (minimized)
            Native.ShowWindow(handle, Native.SwRestore);
        if (!Native.SetForegroundWindow(handle))
        {
            window.Topmost = true;
            window.Topmost = false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static class Native
    {
        internal const int SwRestore = 9;

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool SetForegroundWindow(IntPtr handle);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern bool ShowWindow(IntPtr handle, int command);
    }
}
