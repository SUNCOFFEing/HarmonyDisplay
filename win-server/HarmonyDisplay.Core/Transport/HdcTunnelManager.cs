using System.Diagnostics;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.Core.Transport;

/// <summary>
/// 通过 USB 连接的鸿蒙设备状态。
/// </summary>
public sealed record HdcDeviceInfo(
    string Serial,
    bool TunnelActive,
    string StatusText);

/// <summary>
/// 鸿蒙 hdc 工具探测与自动反向端口转发（hdc rport）管理器。
/// 插线后自动为每台设备建立 tcp:19850 -> tcp:19850 反向隧道，让平板直接连 127.0.0.1:19850。
/// </summary>
public sealed class HdcTunnelManager : IDisposable
{
    private readonly Action<string>? _log;
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private string? _customHdcPath;
    private int _tcpPort = ProtocolConstants.DefaultTcpPort;
    private readonly HashSet<string> _tunneledTargets = new(StringComparer.OrdinalIgnoreCase);

    public string? ResolvedHdcPath { get; private set; }
    public IReadOnlyList<HdcDeviceInfo> Devices { get; private set; } = Array.Empty<HdcDeviceInfo>();

    public event Action<IReadOnlyList<HdcDeviceInfo>, string?>? StateChanged;

    public HdcTunnelManager(Action<string>? log = null)
    {
        _log = log;
        ResolvedHdcPath = FindHdcExecutable(null);
    }

    public void SetCustomHdcPath(string? path)
    {
        lock (_sync)
        {
            _customHdcPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            ResolvedHdcPath = FindHdcExecutable(_customHdcPath);
            _tunneledTargets.Clear();
        }

        StateChanged?.Invoke(Devices, ResolvedHdcPath);
    }

    public void Start(int tcpPort)
    {
        lock (_sync)
        {
            _tcpPort = tcpPort;
            if (_cts != null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_sync)
        {
            cts = _cts;
            task = _pollTask;
            _cts = null;
            _pollTask = null;
            _tunneledTargets.Clear();
        }

        if (cts != null)
        {
            try
            {
                cts.Cancel();
                task?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // 忽略
            }
            finally
            {
                cts.Dispose();
            }
        }
    }

    /// <summary>
    /// 立即刷新设备并强制重建反向隧道。
    /// </summary>
    public async Task RefreshNowAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            _tunneledTargets.Clear();
            ResolvedHdcPath = FindHdcExecutable(_customHdcPath);
        }

        await PollOnceAsync(ct).ConfigureAwait(false);
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log?.Invoke($"[HDC] 轮询异常：{ex.Message}");
            }

            try
            {
                await Task.Delay(2500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        var hdcPath = FindHdcExecutable(_customHdcPath);
        ResolvedHdcPath = hdcPath;

        if (string.IsNullOrEmpty(hdcPath))
        {
            if (Devices.Count > 0)
            {
                Devices = Array.Empty<HdcDeviceInfo>();
            }
            StateChanged?.Invoke(Devices, null);
            return;
        }

        var (exitCode, stdout, _) = await RunProcessAsync(hdcPath, "list targets", ct).ConfigureAwait(false);
        if (exitCode != 0)
        {
            Devices = Array.Empty<HdcDeviceInfo>();
            StateChanged?.Invoke(Devices, hdcPath);
            return;
        }

        var currentTargets = stdout
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !string.Equals(line, "[Empty]", StringComparison.OrdinalIgnoreCase) &&
                           !line.StartsWith("Fail", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_sync)
        {
            _tunneledTargets.RemoveWhere(t => !currentTargets.Contains(t, StringComparer.OrdinalIgnoreCase));
        }

        var resultDevices = new List<HdcDeviceInfo>(currentTargets.Count);
        foreach (var target in currentTargets)
        {
            bool alreadyTunneled;
            lock (_sync)
            {
                alreadyTunneled = _tunneledTargets.Contains(target);
            }

            if (!alreadyTunneled)
            {
                var args = $"-t \"{target}\" rport tcp:{_tcpPort} tcp:{_tcpPort}";
                var (rCode, rOut, rErr) = await RunProcessAsync(hdcPath, args, ct).ConfigureAwait(false);
                var ok = rCode == 0 && !rOut.Contains("Fail", StringComparison.OrdinalIgnoreCase);

                if (ok)
                {
                    lock (_sync)
                    {
                        _tunneledTargets.Add(target);
                    }
                    _log?.Invoke($"[HDC] 已为设备 {target} 建立 USB 反向隧道（rport tcp:{_tcpPort} -> tcp:{_tcpPort}）。");
                    resultDevices.Add(new HdcDeviceInfo(target, true, $"USB 隧道就绪（127.0.0.1:{_tcpPort}）"));
                }
                else
                {
                    var reason = string.IsNullOrWhiteSpace(rErr) ? rOut.Trim() : rErr.Trim();
                    _log?.Invoke($"[HDC] 设备 {target} 隧道建立失败：{reason}");
                    resultDevices.Add(new HdcDeviceInfo(target, false, $"隧道失败：{reason}"));
                }
            }
            else
            {
                resultDevices.Add(new HdcDeviceInfo(target, true, $"USB 隧道就绪（127.0.0.1:{_tcpPort}）"));
            }
        }

        Devices = resultDevices;
        StateChanged?.Invoke(Devices, hdcPath);
    }

    public static string? FindHdcExecutable(string? customPath)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
        {
            return customPath;
        }

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "tools", "hdc.exe"),
            Path.Combine(baseDir, "hdc.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "tools", "hdc.exe")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenHarmony", "Sdk", "toolchains", "hdc.exe"),
            @"C:\Program Files\Huawei\DevEco Studio\sdk\default\openharmony\toolchains\hdc.exe"
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), "hdc.exe");
                if (File.Exists(full))
                {
                    return full;
                }
            }
            catch
            {
                // 忽略非法路径
            }
        }

        return null;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        string arguments,
        CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    public void Dispose() => Stop();
}
