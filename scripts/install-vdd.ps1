<#
.SYNOPSIS
    一键在 F 盘安装或卸载开源 Virtual Display Driver (MikeTheTech VDD)，并预置鸿蒙平板常用分辨率与刷新率。
.DESCRIPTION
    1. 所有下载包、驱动文件与 vdd_settings.xml 均保存在 F:\VirtualDisplayDriver（不占用 C 盘目录）。
    2. 写入注册表 HKLM:\SOFTWARE\MikeTheTech\VirtualDisplayDriver\VDDPATH 指向 F 盘目录。
    3. 内置 Win32 SetupAPI 自动创建 ROOT\MttVDD 虚拟设备节点并安装驱动（无需额外下载 nefconw）。
#>
param(
    [switch]$Uninstall,
    [string]$InstallDir = "F:\VirtualDisplayDriver",
    [string]$LocalZipPath = ""
)

$ErrorActionPreference = "Stop"

# 检查管理员权限
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator
)
if (-not $isAdmin) {
    Write-Host "[提示] 正在请求管理员权限..." -ForegroundColor Yellow
    $argList = "-NoExit -ExecutionPolicy Bypass -File `"$PSCommandPath`" -InstallDir `"$InstallDir`""
    if ($Uninstall) { $argList += " -Uninstall" }
    if ($LocalZipPath) { $argList += " -LocalZipPath `"$LocalZipPath`"" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit 0
}

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  HarmonyDisplay · Virtual Display Driver (VDD) 工具" -ForegroundColor Cyan
Write-Host "  安装与配置目录：$InstallDir" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan

if ($Uninstall) {
    Write-Host "[1/2] 正在卸载 Virtual Display Driver 设备..." -ForegroundColor Yellow
    $devices = Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object {
        $_.FriendlyName -match 'Virtual Display Driver|MttVDD' -or $_.InstanceId -match 'MTTVDD'
    }
    foreach ($dev in $devices) {
        Write-Host "  移除设备: $($dev.FriendlyName) ($($dev.InstanceId))"
        & pnputil.exe /remove-device "$($dev.InstanceId)"
    }
    Write-Host "[2/2] 卸载流程已完成。" -ForegroundColor Green
    exit 0
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

# 1. 写入注册表 VDDPATH，通知 MttVDD.dll 从 F 盘读取 vdd_settings.xml
$regPath = "HKLM:\SOFTWARE\MikeTheTech\VirtualDisplayDriver"
New-Item -Path $regPath -Force | Out-Null
Set-ItemProperty -Path $regPath -Name "VDDPATH" -Value $InstallDir -Type String
Write-Host "[1/5] 已配置驱动路径注册表：VDDPATH = $InstallDir" -ForegroundColor Green

# 2. 写入鸿蒙平板分辨率预设 vdd_settings.xml
$settingsXml = @"
<?xml version="1.0" encoding="utf-8"?>
<vdd_settings>
  <monitors>
    <count>1</count>
  </monitors>
  <gpu>
    <friendlyname>default</friendlyname>
  </gpu>
  <global>
    <g_refresh_rate>60</g_refresh_rate>
    <g_refresh_rate>90</g_refresh_rate>
    <g_refresh_rate>120</g_refresh_rate>
  </global>
  <resolutions>
    <resolution><width>1920</width><height>1200</height><refresh_rate>60</refresh_rate></resolution>
    <resolution><width>1920</width><height>1200</height><refresh_rate>120</refresh_rate></resolution>
    <resolution><width>2560</width><height>1600</height><refresh_rate>60</refresh_rate></resolution>
    <resolution><width>2560</width><height>1600</height><refresh_rate>120</refresh_rate></resolution>
    <resolution><width>2800</width><height>1840</height><refresh_rate>60</refresh_rate></resolution>
    <resolution><width>2880</width><height>1920</height><refresh_rate>60</refresh_rate></resolution>
    <resolution><width>1920</width><height>1080</height><refresh_rate>60</refresh_rate></resolution>
    <resolution><width>1920</width><height>1080</height><refresh_rate>120</refresh_rate></resolution>
  </resolutions>
  <options>
    <CustomEdid>false</CustomEdid>
    <PreventSpoof>false</PreventSpoof>
    <EdidCeaOverride>false</EdidCeaOverride>
    <HardwareCursor>true</HardwareCursor>
    <SDR10bit>false</SDR10bit>
    <HDRPlus>false</HDRPlus>
    <logging>false</logging>
    <debuglogging>false</debuglogging>
  </options>
</vdd_settings>
"@

$settingsPath = Join-Path $InstallDir "vdd_settings.xml"
Set-Content -Path $settingsPath -Value $settingsXml -Encoding UTF8
Write-Host "[2/5] 已写入鸿蒙平板分辨率预设：$settingsPath" -ForegroundColor Green

# 3. 检查本地 F 盘是否已有 MttVDD.inf，若没有则下载到 F 盘目录并解压
$infFile = Get-ChildItem -Path $InstallDir -Recurse -Filter "MttVDD.inf" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $infFile) {
    $zipFile = $LocalZipPath
    if (-not $zipFile -or -not (Test-Path $zipFile)) {
        Write-Host "[3/5] 正在查询 GitHub 最新版 Virtual-Display-Driver 发行版..." -ForegroundColor Yellow
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            $release = Invoke-RestMethod -Uri "https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/latest" -Headers @{ "User-Agent" = "HarmonyDisplay" }
            $asset = $release.assets | Where-Object { $_.name -match 'x64.*\.zip$' -or $_.name -match 'VDD.*\.zip$' } | Select-Object -First 1
            if (-not $asset) {
                throw "未在最新 Release 中找到 x64 zip 驱动包。"
            }

            $zipFile = Join-Path $InstallDir $asset.name
            Write-Host "  正在下载至 F 盘：$($asset.name) -> $zipFile"
            Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipFile
        }
        catch {
            Write-Host "[错误] 自动下载失败：$($_.Exception.Message)" -ForegroundColor Red
            Write-Host "请手动下载后放入 $InstallDir 目录：" -ForegroundColor Yellow
            Write-Host "  https://github.com/VirtualDrivers/Virtual-Display-Driver/releases" -ForegroundColor White
            exit 1
        }
    }

    Write-Host "  正在解压驱动文件至 $InstallDir ..." -ForegroundColor Yellow
    Expand-Archive -Path $zipFile -DestinationPath $InstallDir -Force
    $infFile = Get-ChildItem -Path $InstallDir -Recurse -Filter "MttVDD.inf" | Select-Object -First 1
}
else {
    Write-Host "[3/5] 检测到 F 盘已有驱动文件，直接使用：$($infFile.FullName)" -ForegroundColor Green
}

if (-not $infFile) {
    Write-Host "[错误] 未在 $InstallDir 中找到 MttVDD.inf。" -ForegroundColor Red
    exit 1
}

# 4. 将驱动添加到 Windows 驱动存储
Write-Host "[4/5] 正在注册驱动包：$($infFile.FullName)" -ForegroundColor Yellow
& pnputil.exe /add-driver "$($infFile.FullName)" /install

# 5. 若尚未存在 Virtual Display Driver 设备节点，则通过 Win32 SetupAPI 创建 ROOT\MttVDD 并绑定驱动
$existing = Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object {
    $_.FriendlyName -match 'Virtual Display Driver|MttVDD' -or $_.InstanceId -match 'MTTVDD'
}

if (-not $existing) {
    Write-Host "[5/5] 正在创建 ROOT\MttVDD 虚拟显示器设备节点并加载驱动..." -ForegroundColor Yellow
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class VddDeviceInstaller
{
    private const uint SPDRP_HARDWAREID = 0x00000001;
    private const uint DIF_REGISTERDEVICE = 0x00000019;
    private const uint DICD_GENERATE_ID = 0x00000001;
    private const uint INSTALLFLAG_FORCE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfoW(
        IntPtr deviceInfoSet,
        string deviceName,
        ref Guid classGuid,
        string deviceDescription,
        IntPtr hwndParent,
        uint creationFlags,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        byte[] propertyBuffer,
        uint propertyBufferSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(
        uint installFunction,
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(
        IntPtr hwndParent,
        string hardwareId,
        string fullInfPath,
        uint installFlags,
        out bool rebootRequired);

    public static void InstallRootDevice(string hardwareId, string infPath)
    {
        var displayClassGuid = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        var devInfoSet = SetupDiCreateDeviceInfoList(ref displayClassGuid, IntPtr.Zero);
        if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
        {
            throw new Exception("SetupDiCreateDeviceInfoList 失败: " + Marshal.GetLastWin32Error());
        }

        try
        {
            var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            if (!SetupDiCreateDeviceInfoW(devInfoSet, "Display", ref displayClassGuid, "Virtual Display Driver", IntPtr.Zero, DICD_GENERATE_ID, ref devInfoData))
            {
                throw new Exception("SetupDiCreateDeviceInfoW 失败: " + Marshal.GetLastWin32Error());
            }

            // REG_MULTI_SZ 以双空字符结尾
            var hwBytes = System.Text.Encoding.Unicode.GetBytes(hardwareId + "\0\0");
            if (!SetupDiSetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, SPDRP_HARDWAREID, hwBytes, (uint)hwBytes.Length))
            {
                throw new Exception("SetupDiSetDeviceRegistryPropertyW 失败: " + Marshal.GetLastWin32Error());
            }

            if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, devInfoSet, ref devInfoData))
            {
                throw new Exception("SetupDiCallClassInstaller 失败: " + Marshal.GetLastWin32Error());
            }

            bool rebootRequired;
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, infPath, INSTALLFLAG_FORCE, out rebootRequired))
            {
                throw new Exception("UpdateDriverForPlugAndPlayDevicesW 失败: " + Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }
}
"@

    [VddDeviceInstaller]::InstallRootDevice("Root\MttVDD", $infFile.FullName)
    Write-Host "  已成功创建并加载 Virtual Display Driver 虚拟显示器！" -ForegroundColor Green
}
else {
    Write-Host "[5/5] 已检测到现有 Virtual Display Driver 设备，正在重启设备以应用 F 盘配置..." -ForegroundColor Yellow
    foreach ($dev in $existing) {
        & pnputil.exe /restart-device "$($dev.InstanceId)"
    }
}

Write-Host ""
Write-Host "全部完成！请返回 HarmonyDisplay 窗口点击“刷新列表”与“设为扩展屏”。" -ForegroundColor Green
