using System.Reflection;

namespace Flux.Services;

/// <summary>
/// 数据目录与文件路径管理。支持便携模式：exe 目录下存在 .config\PORTABLE 时数据存于 exe 目录。
/// </summary>
public static class Paths
{
    public static string AppDataDir { get; private set; } = "";
    public static string CoreDir { get; private set; } = "";
    public static string LogsDir { get; private set; } = "";
    public static string ProfilesDir { get; private set; } = "";
    /// <summary>配置迁移与增强文件备份目录。</summary>
    public static string DataBackupDir { get; private set; } = "";

    public static string ExeDir { get; private set; } = "";
    /// <summary>随应用分发的内核路径（安装目录内，MSIX 下只读）。</summary>
    public static string CoreSourcePath => Path.Combine(CoreDir, "mihomo.exe");
    /// <summary>
    /// 普通用户模式的内核更新器
    /// </summary>
    public static Flux.Core.Update.MihomoUpdater CoreUpdater { get; private set; } = null!;

    /// <summary>
    /// 特权模式始终使用受保护的内核
    /// </summary>
    public static bool CanUseUserCore => !AppServices.Config.Settings.EnableTunMode && !TrayService.IsElevated();

    /// <summary>
    /// 配置校验和启动使用同一个内核
    /// </summary>
    public static string CoreExePath => CanUseUserCore ? CoreUpdater.ActivePath ?? CoreSourcePath : CoreSourcePath;

    /// <summary>旧版复制到数据目录的内核路径，仅用于升级时清理残留进程。</summary>
    public static string LegacyCoreExePath => Path.Combine(AppDataDir, "FluxCore.exe");
    public static string ClashConfigFile => Path.Combine(AppDataDir, "config.yaml");
    public static string AppSettingsFile => Path.Combine(AppDataDir, "settings.yaml");
    public static string ProfilesConfigFile => Path.Combine(AppDataDir, "profiles.yaml");
    public static string RuntimeConfigFile => Path.Combine(AppDataDir, "runtime.yaml");
    public static string CheckConfigFile => Path.Combine(AppDataDir, "check.yaml");
    public static string ProxyStateFile => Path.Combine(AppDataDir, "system-proxy-state.json");
    /// <summary>PAC 自动配置脚本文件路径。</summary>
    public static string PacFile => Path.Combine(AppDataDir, "proxy.pac");
    /// <summary>PAC 文件的 file:// URL（WinINET AUTOCONFIG_URL 使用）。</summary>
    public static string PacFileUrl => new Uri(PacFile).AbsoluteUri;
    public static string AppLogFile => Path.Combine(LogsDir, "app.log");
    public static string CoreLogFile => Path.Combine(LogsDir, "core.log");

    public static void Initialize()
    {
        global::Flux.Program.Trace("paths enter");
        ExeDir = AppContext.BaseDirectory;
        CoreDir = Path.Combine(ExeDir, "core");

        var portableMarker = Path.Combine(ExeDir, ".config", "PORTABLE");
        if (File.Exists(portableMarker))
        {
            AppDataDir = Path.Combine(ExeDir, ".config", "flux");
        }
        else
        {
            AppDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "flux");
        }

        CoreUpdater = new(AppDataDir, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        LogsDir = Path.Combine(AppDataDir, "logs");
        ProfilesDir = Path.Combine(AppDataDir, "profiles");
        DataBackupDir = Path.Combine(AppDataDir, "backup");

        global::Flux.Program.Trace("paths dirs computed");
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(ProfilesDir);
        global::Flux.Program.Trace("paths dirs created");
    }

    /// <summary>
    /// 确认当前选择的内核存在
    /// </summary>
    public static void EnsureCoreExecutable()
    {
        if (!File.Exists(CoreExePath))
            throw new FileNotFoundException(Flux.Services.L10n.T("Paths_CoreMissing"), CoreExePath);

    }
}
