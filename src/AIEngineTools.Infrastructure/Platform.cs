using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIEngineTools.Application;
using AIEngineTools.Contracts;

namespace AIEngineTools.Infrastructure;

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var resolved = Resolve(fileName) ?? throw new Win32Exception(2, $"program not found: {fileName}");
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (OperatingSystem.IsWindows() && (resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(resolved);
        }
        else
        {
            psi.FileName = resolved;
        }
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        foreach (var (k, v) in environment ?? new Dictionary<string, string>())
        {
            psi.Environment[k] = v;
        }
        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            ct.ThrowIfCancellationRequested();
            return new ProcessResult(-1, await SafeAsync(stdout).ConfigureAwait(false), await SafeAsync(stderr).ConfigureAwait(false), true);
        }
        return new ProcessResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), false);
    }

    private static async Task<string> SafeAsync(Task<string> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "";
        }
    }

    public static string? Resolve(string fileName)
    {
        if (Path.IsPathRooted(fileName) || fileName.Contains('/', StringComparison.Ordinal) || fileName.Contains('\\', StringComparison.Ordinal))
        {
            return File.Exists(fileName) ? fileName : null;
        }
        var extensions = OperatingSystem.IsWindows()
            ? (Path.HasExtension(fileName) ? [""] : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries))
            : new[] { "" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName + ext);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }
}

[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore(string directory) : ISecretStore
{
    private static readonly byte[] Entropy = "AIEngineTools.v1"u8.ToArray();

    private string PathFor(string name) => Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..24] + ".bin");

    public void Save(string name, string secret)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(PathFor(name), ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));
    }

    public string? Load(string name) => File.Exists(PathFor(name))
        ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathFor(name)), Entropy, DataProtectionScope.CurrentUser))
        : null;

    public bool Exists(string name) => File.Exists(PathFor(name));

    public void Delete(string name) => File.Delete(PathFor(name));
}

public sealed partial class SystemMonitor(IProcessRunner runner) : ISystemMonitor
{
    private static readonly string[] Related = ["AIEngineTools", "AIEngineTools.Worker", "aet", "claude", "node", "ollama", "dotnet", "Buddy"];

    public async Task<SystemSnapshot> SnapshotAsync(CancellationToken ct)
    {
        double? cpu = null;
        long? total = null, free = null;
        if (OperatingSystem.IsWindows())
        {
            cpu = await CpuPercentAsync(ct).ConfigureAwait(false);
            var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                total = (long)(mem.TotalPhys / 1024 / 1024);
                free = (long)(mem.AvailPhys / 1024 / 1024);
            }
        }
        double? gpu = null;
        long? vramUsed = null, vramTotal = null;
        try
        {
            var r = await runner.RunAsync("nvidia-smi", ["--query-gpu=utilization.gpu,memory.used,memory.total", "--format=csv,noheader,nounits"], Environment.CurrentDirectory, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            var parts = r.Ok ? r.StdOut.Split('\n')[0].Split(',', StringSplitOptions.TrimEntries) : [];
            if (parts.Length == 3)
            {
                gpu = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                vramUsed = long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                vramTotal = long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        catch (Win32Exception)
        {
        }
        long? disk = null;
        try
        {
            disk = new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!).AvailableFreeSpace / 1024 / 1024 / 1024;
        }
        catch (IOException)
        {
        }
        var processes = Process.GetProcesses()
            .Where(p => Related.Any(r => p.ProcessName.Equals(r, StringComparison.OrdinalIgnoreCase)))
            .Select(p =>
            {
                try
                {
                    return new ProcessUsage(p.ProcessName, p.Id, p.WorkingSet64 / 1024 / 1024);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                finally
                {
                    p.Dispose();
                }
            })
            .OfType<ProcessUsage>()
            .OrderByDescending(p => p.WorkingSetMb)
            .ToList();
        return new SystemSnapshot(cpu, total, free, gpu, vramUsed, vramTotal, disk, processes);
    }

    private static async Task<double?> CpuPercentAsync(CancellationToken ct)
    {
        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1))
        {
            return null;
        }
        await Task.Delay(250, ct).ConfigureAwait(false);
        if (!GetSystemTimes(out var idle2, out var kernel2, out var user2))
        {
            return null;
        }
        var idle = Ticks(idle2) - Ticks(idle1);
        var busy = Ticks(kernel2) - Ticks(kernel1) + Ticks(user2) - Ticks(user1);
        return busy <= 0 ? null : Math.Clamp(100.0 * (busy - idle) / busy, 0, 100);
    }

    private static long Ticks(FileTime t) => ((long)t.High << 32) | t.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

// Windows toast through the PowerShell WinRT bridge: no extra package, runs as the current user.
public sealed class WindowsNotifier(bool enabled) : INotifier
{
    public const string AppId = "AIEngineTools.App";
    private const string AppIdKey = @"Software\Classes\AppUserModelId\" + AppId;

    // Windows drops toasts from an AppUserModelID it does not know; unpackaged apps register one per user under HKCU.
    public static void EnsureRegistered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AppIdKey);
        if (key.GetValue("DisplayName") is not "AI Engine Tools")
        {
            key.SetValue("DisplayName", "AI Engine Tools");
        }
    }

    public static (string Status, string Detail) Diagnose()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ("N/A", "not on Windows");
        }
        using var push = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications");
        if (push?.GetValue("ToastEnabled") is int global && global == 0)
        {
            return ("WARN", "Windows notifications are off for the user (Settings → System → Notifications); notices appear only in Activity");
        }
        using var app = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\{AppId}");
        if (app?.GetValue("Enabled") is int own && own == 0)
        {
            return ("WARN", "AI Engine Tools notifications are off in Windows");
        }
        using var registered = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AppIdKey);
        return registered is null ? ("WARN", "app not yet registered for notifications (registers on the first notice)") : ("OK", "Windows notifications are on");
    }

    public void Notify(string title, string message, string level = "info")
    {
        if (!enabled || !OperatingSystem.IsWindows())
        {
            return;
        }
        EnsureRegistered();
        static string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var xml = $"<toast><visual><binding template='ToastGeneric'><text>{X(title)}</text><text>{X(message)}</text></binding></visual></toast>";
        var script = "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null;" +
            "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null;" +
            "$x = New-Object Windows.Data.Xml.Dom.XmlDocument; $x.LoadXml($env:AIET_TOAST);" +
            "$n = [Windows.UI.Notifications.ToastNotification]::new($x);" +
            "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('" + AppId + "').Show($n)";
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script })
        {
            psi.ArgumentList.Add(a);
        }
        psi.Environment["AIET_TOAST"] = xml;
        try
        {
            using var _ = Process.Start(psi);
        }
        catch (Win32Exception)
        {
        }
        _ = level;
    }
}

[SupportedOSPlatform("windows")]
public static class StartWithWindows
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsEnabled(string name)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(name) is string;
    }

    public static void Set(string name, string? command)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        if (command is null)
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(name, command);
        }
    }
}

// A hub with its own AIET_HOME (QA sandbox, tests) gets its own pipe and mutex names, so it never talks to or blocks the
// owner's real worker; the default hub keeps the plain names.
public static class HubInstance
{
    public static string Suffix =>
        Environment.GetEnvironmentVariable("AIET_HOME") is { Length: > 0 } home
            ? "." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(home).TrimEnd('\\', '/').ToLowerInvariant())))[..12]
            : "";
}

// Pipe restricted to the current Windows user; one JSON line per request.
public static class WorkerPipe
{
    public static string Name => "AIEngineTools.Worker." + Environment.UserName + HubInstance.Suffix;

    public static bool Exists => OperatingSystem.IsWindows() && File.Exists(@"\\.\pipe\" + Name);

    public static async Task<IpcResponse?> SendAsync(IpcRequest request, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var options = OperatingSystem.IsWindows() ? PipeOptions.Asynchronous : PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
            await using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut, options);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            await client.ConnectAsync(cts.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows() && !OwnedByCurrentUser(client))
            {
                return null;
            }
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, Json.Options).ReplaceLineEndings(" ")).ConfigureAwait(false);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return line is null ? null : JsonSerializer.Deserialize<IpcResponse>(line, Json.Options);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // CurrentUserOnly compares the pipe owner only with the client token's default owner (BUILTIN\Administrators when
    // elevated), while the server owns the pipe by the user SID; the client accepts either.
    [SupportedOSPlatform("windows")]
    private static bool OwnedByCurrentUser(NamedPipeClientStream client)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var owner = client.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) as System.Security.Principal.SecurityIdentifier;
        return IsTrustedOwner(owner, identity.User, identity.Owner);
    }

    public static bool IsTrustedOwner(System.Security.Principal.SecurityIdentifier? pipeOwner, System.Security.Principal.SecurityIdentifier? user, System.Security.Principal.SecurityIdentifier? tokenOwner) =>
        pipeOwner is not null && (pipeOwner == user || pipeOwner == tokenOwner);

    // An elevated process gets BUILTIN\Administrators as the default owner, and clients using CurrentUserOnly then refuse the
    // pipe; owning it explicitly by the user SID keeps elevated and non-elevated app, worker and CLI able to talk.
    private static NamedPipeServerStream CreateServer()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new NamedPipeServerStream(Name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        }
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("current user has no SID");
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    public static async Task ServeAsync(Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var server = CreateServer();
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                break;
            }
            _ = HandleAsync(server, handler, ct);
        }
    }

    private static async Task HandleAsync(NamedPipeServerStream server, Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler, CancellationToken ct)
    {
        await using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                IpcResponse response;
                try
                {
                    var request = line is null ? null : JsonSerializer.Deserialize<IpcRequest>(line, Json.Options);
                    response = request is null ? new IpcResponse(false, "empty request") : await handler(request, ct).ConfigureAwait(false);
                }
                catch (JsonException e)
                {
                    response = new IpcResponse(false, "invalid JSON: " + e.Message);
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, Json.Options).ReplaceLineEndings(" ")).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }
}

public static class HubFactory
{
    public static async Task<HubApp> CreateAsync(HubPaths? paths = null, INotifier? notifier = null, CancellationToken ct = default)
    {
        paths ??= HubPaths.Discover();
        var store = new SqliteHubStore(paths.Database);
        await store.InitializeAsync(ct).ConfigureAwait(false);
        var runner = new ProcessRunner();
        ISecretStore secrets = OperatingSystem.IsWindows() ? new DpapiSecretStore(Path.Combine(paths.DataDir, "secrets")) : throw new PlatformNotSupportedException("DPAPI requer Windows");
        var settings = HubSettings.Load(paths);
        return new HubApp(paths, store, runner, new SystemMonitor(runner), secrets, notifier ?? new WindowsNotifier(settings.Notifications));
    }
}
