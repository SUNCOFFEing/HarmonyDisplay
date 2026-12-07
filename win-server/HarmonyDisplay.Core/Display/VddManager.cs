using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace HarmonyDisplay.Core.Display;

/// <summary>
/// 系统中检测到的虚拟显示器驱动（VDD）设备信息。
/// </summary>
public sealed record VirtualDisplayDriverInfo(
    string FriendlyName,
    string InstanceId,
    string Status,
    bool IsMttVdd)
{
    public bool IsEnabled => string.Equals(Status, "OK", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 开源 Virtual Display Driver (MikeTheTech VDD / 通用虚拟屏驱动) 集成管理模块。
/// 负责探测虚拟屏驱动状态、启用/禁用虚拟屏设备、读写 vdd_settings.xml 分辨率预设及启动一键安装脚本。
/// </summary>
public static class VddManager
{
    public const string DefaultVddFolder = @"F:\VirtualDisplayDriver";
    public const string DefaultVddConfigPath = @"F:\VirtualDisplayDriver\vdd_settings.xml";

    /// <summary>
    /// 优先从注册表读取 VDDPATH，否则使用 F:\VirtualDisplayDriver。
    /// </summary>
    public static string GetEffectiveVddFolder()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver");
            var value = key?.GetValue("VDDPATH") as string;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }
        catch
        {
            // 忽略无权限或未创建
        }

        return DefaultVddFolder;
    }

    /// <summary>
    /// 检测系统中已安装的虚拟显示器驱动（优先识别 MikeTheTech VDD，也兼容其他常见虚拟屏驱动）。
    /// </summary>
    public static async Task<IReadOnlyList<VirtualDisplayDriverInfo>> DetectVirtualDisplayDriversAsync(CancellationToken ct = default)
    {
        const string script =
            "Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | " +
            "Where-Object { $_.FriendlyName -match 'Virtual|VDD|Idd|Parsec|GameViewer|Spacedesk|Luminon|Sudo' -or $_.InstanceId -match 'MTTVDD|IDDSAMPLE|ROOT\\\\DISPLAY' } | " +
            "ForEach-Object { \"$($_.Status)|$($_.FriendlyName)|$($_.InstanceId)\" }";

        var (_, stdout, _) = await RunPowerShellAsync(script, elevated: false, ct).ConfigureAwait(false);
        var list = new List<VirtualDisplayDriverInfo>();

        foreach (var line in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            if (parts.Length < 3)
            {
                continue;
            }

            var status = parts[0].Trim();
            var name = parts[1].Trim();
            var instanceId = parts[2].Trim();
            var isMtt = name.Contains("Virtual Display Driver", StringComparison.OrdinalIgnoreCase) ||
                        instanceId.Contains("MTTVDD", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("MttVDD", StringComparison.OrdinalIgnoreCase);

            list.Add(new VirtualDisplayDriverInfo(name, instanceId, status, isMtt));
        }

        return list.OrderByDescending(d => d.IsMttVdd).ToList();
    }

    /// <summary>
    /// 启用或禁用指定虚拟显示器 PnP 设备（需要管理员权限，自动触发 UAC 提示）。
    /// </summary>
    public static async Task<(bool Success, string Message)> SetVirtualDisplayEnabledAsync(
        string instanceId,
        bool enable,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return (false, "未找到有效的虚拟显示器设备实例 ID。");
        }

        var action = enable ? "/enable-device" : "/disable-device";
        var (exitCode, _, stderr) = await RunElevatedExecutableAsync("pnputil.exe", $"{action} \"{instanceId}\"", ct)
            .ConfigureAwait(false);

        if (exitCode == 0)
        {
            return (true, enable ? "已启用虚拟副屏设备，请稍候 1~2 秒刷新显示器列表。" : "已禁用虚拟副屏设备。");
        }

        return (false, $"切换虚拟副屏状态失败（退出码 {exitCode}）：{stderr}");
    }

    /// <summary>
    /// 写入 MikeTheTech VDD 的 vdd_settings.xml 配置文件，预置常见鸿蒙平板分辨率与高刷模式。
    /// </summary>
    public static (bool Success, string Message) WriteHarmonyTabletVddSettings(
        int primaryWidth = 1920,
        int primaryHeight = 1200,
        int primaryRefreshHz = 60,
        string? configPath = null)
    {
        var targetPath = configPath ?? Path.Combine(GetEffectiveVddFolder(), "vdd_settings.xml");
        try
        {
            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var resolutions = new List<(int W, int H, int R)>
            {
                (primaryWidth, primaryHeight, primaryRefreshHz),
                // 横屏预设
                (1920, 1200, 60),
                (1920, 1200, 120),
                (2560, 1600, 60),
                (2560, 1600, 120),
                (2800, 1840, 60),
                (2880, 1920, 60),
                (1920, 1080, 60),
                // 竖屏原生预设（方便平板竖放时直接满屏点对点显示）
                (1840, 2800, 60),
                (1200, 1920, 60),
                (1200, 1920, 120),
                (1600, 2560, 60),
                (1920, 2880, 60)
            }.Distinct().ToList();

            var doc = new XDocument(
                new XDeclaration("1.0", "utf-8", "yes"),
                new XElement("vdd_settings",
                    new XElement("monitors",
                        new XElement("count", 1)),
                    new XElement("gpu",
                        new XElement("friendlyname", "default")),
                    new XElement("global",
                        new XElement("g_refresh_rate", primaryRefreshHz),
                        new XElement("g_refresh_rate", 60),
                        new XElement("g_refresh_rate", 90),
                        new XElement("g_refresh_rate", 120)),
                    new XElement("resolutions",
                        resolutions.Select(r =>
                            new XElement("resolution",
                                new XElement("width", r.W),
                                new XElement("height", r.H),
                                new XElement("refresh_rate", r.R)))),
                    new XElement("options",
                        new XElement("CustomEdid", "false"),
                        new XElement("PreventSpoof", "false"),
                        new XElement("EdidCeaOverride", "false"),
                        new XElement("HardwareCursor", "true"),
                        new XElement("SDR10bit", "false"),
                        new XElement("HDRPlus", "false"),
                        new XElement("logging", "false"),
                        new XElement("debuglogging", "false"))));

            doc.Save(targetPath);
            return (true, $"已写入 VDD 分辨率配置文件：{targetPath}（含 {resolutions.Count} 组鸿蒙平板分辨率预设）。");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"写入 {targetPath} 需要管理员权限，请以管理员身份运行本程序或运行 scripts\\install-vdd.ps1。");
        }
        catch (Exception ex)
        {
            return (false, $"写入 VDD 配置失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 定位并提权运行一键安装 Virtual Display Driver 脚本。
    /// </summary>
    public static string? FindInstallScriptPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "scripts", "install-vdd.ps1"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "scripts", "install-vdd.ps1")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "scripts", "install-vdd.ps1"))
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static (bool Success, string Message) LaunchVddInstallerScript()
    {
        var scriptPath = FindInstallScriptPath();
        if (string.IsNullOrEmpty(scriptPath))
        {
            return (false, "未找到 scripts\\install-vdd.ps1 安装脚本。");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoExit -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute = true,
                Verb = "runas"
            });

            return (true, "已以管理员身份启动 Virtual Display Driver 安装向导，请在新窗口中查看进度。");
        }
        catch (Exception ex)
        {
            return (false, $"启动安装脚本失败（可能取消了 UAC 授权）：{ex.Message}");
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunPowerShellAsync(
        string command,
        bool elevated,
        CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = elevated,
                Verb = elevated ? "runas" : string.Empty,
                RedirectStandardOutput = !elevated,
                RedirectStandardError = !elevated,
                CreateNoWindow = !elevated
            }
        };

        process.Start();
        if (elevated)
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return (process.ExitCode, string.Empty, string.Empty);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunElevatedExecutableAsync(
        string fileName,
        string arguments,
        CancellationToken ct)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                }
            };

            process.Start();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return (process.ExitCode, string.Empty, string.Empty);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }
}
