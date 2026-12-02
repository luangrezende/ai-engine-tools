using System.Diagnostics;
using System.IO.Pipes;
using AIEngineTools.Contracts;
using AIEngineTools.Infrastructure;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AIEngineTools.Desktop.Services;

// Drawn at start, so the repository keeps no binary icon: the engine mark in the accent on a dark tile.
internal static class AppIcon
{
    public static WindowIcon Create()
    {
        const int size = 64;
        var geometry = (Geometry)Avalonia.Application.Current!.FindResource("EngineIcon")!;
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#161616")), null, new RoundedRect(new Rect(0, 0, size, size), 12));
            var pen = new Pen(new SolidColorBrush(Color.Parse("#A3E635")), 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            using (ctx.PushTransform(Matrix.CreateScale(3.4, 3.4) * Matrix.CreateTranslation(4.8, 4.8)))
            {
                ctx.DrawGeometry(null, pen, geometry);
            }
        }
        var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return new WindowIcon(stream);
    }
}

internal static class WorkerControl
{
    private static string ShowPipe => "AIEngineTools.Desktop." + Environment.UserName + AIEngineTools.Infrastructure.HubInstance.Suffix;

    public static async Task<bool> IsRunningAsync(CancellationToken ct) =>
        (await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Ping), TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))?.Ok == true;

    public static string? WorkerExecutable()
    {
        var dir = AppContext.BaseDirectory;
        var local = Path.Combine(dir, "AIEngineTools.Worker.exe");
        if (File.Exists(local))
        {
            return local;
        }
        var sibling = Path.GetFullPath(Path.Combine(dir, "..", "..", "..", "..", "AIEngineTools.Worker", "bin", "Debug", "net10.0-windows", "AIEngineTools.Worker.exe"));
        return File.Exists(sibling) ? sibling : null;
    }

    // The worker runs as a normal process of the current user, so Claude Code keeps its own login and limits.
    public static async Task<string> EnsureRunningAsync(CancellationToken ct)
    {
        if (await IsRunningAsync(ct).ConfigureAwait(false))
        {
            return Loc.T("running");
        }
        var exe = WorkerExecutable();
        if (exe is null)
        {
            return Loc.T("worker executable not found");
        }
        using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! }))
        {
        }
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            if (await IsRunningAsync(ct).ConfigureAwait(false))
            {
                return Loc.T("running");
            }
        }
        return Loc.T("started, no answer yet");
    }

    public static void SignalExistingWindow()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ShowPipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(1000);
            client.WriteByte(1);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
        }
    }

    public static async Task ListenForShowAsync(Action show, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(ShowPipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                show();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
            }
        }
    }
}

internal static class Shell
{
    public static void OpenFolder(string path) => Start("explorer.exe", [path]);

    public static void OpenFile(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public static void OpenInEditor(string path)
    {
        if (ProcessRunner.Resolve("code") is { } code)
        {
            Start(code, [path]);
        }
        else
        {
            OpenFolder(path);
        }
    }

    // Opens an interactive Claude Code session in a new terminal; the owner talks to it, this app never answers prompts.
    public static void OpenClaude(string directory, string? prompt = null)
    {
        var args = new List<string> { "/c", "start", "\"AI Engine Tools\"", "cmd", "/k", "claude" };
        if (prompt is not null)
        {
            args.Add("\"" + prompt.Replace("\"", "'", StringComparison.Ordinal) + "\"");
        }
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
        psi.Arguments = string.Join(' ', args);
        Process.Start(psi)?.Dispose();
    }

    private static void Start(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        Process.Start(psi)?.Dispose();
    }
}
