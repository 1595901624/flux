using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Flux.Core.Config;

namespace Flux.Core.Update;

/// <summary>
/// 获取 Mihomo 官方稳定版，管理普通用户模式下的内核切换
/// </summary>
public sealed class MihomoUpdater
{
    /// <summary>
    /// 按应用架构隔离缓存，避免多个发行包共用不兼容的内核
    /// </summary>
    private readonly string _directory;

    /// <summary>
    /// 官方 Windows 发行包的架构后缀
    /// </summary>
    private readonly string _platform;

    /// <summary>
    /// Windows 可执行文件的目标架构
    /// </summary>
    private readonly Machine _machine;

    /// <summary>
    /// 当前启用的缓存位置，空值表示使用内置内核
    /// </summary>
    private string Marker => Path.Combine(_directory, "active");

    /// <summary>
    /// 创建与当前应用架构匹配的更新器
    /// </summary>
    public MihomoUpdater(string dataDirectory, Architecture architecture)
    {
        (_platform, _machine) = architecture switch
        {
            Architecture.X64 => ("amd64-v1", Machine.Amd64),
            Architecture.X86 => ("386", Machine.I386),
            Architecture.Arm64 => ("arm64", Machine.Arm64),
            _ => throw new PlatformNotSupportedException(),
        };
        _directory = Path.Combine(dataDirectory, "core-cache", _platform);
    }

    /// <summary>
    /// 仅识别本应用维护的两个固定位置，缓存缺失时回退到随包版本
    /// </summary>
    public string? ActivePath
    {
        get
        {
            if (!File.Exists(Marker)) return null;
            var slot = File.ReadAllText(Marker);
            if (slot is not ("a" or "b")) return null;
            var path = Path.Combine(_directory, slot, "mihomo.exe");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>
    /// 按完整文件名选择正式版，避免误选其他指令集或 Go 兼容构建
    /// </summary>
    public (string Version, UpdateAsset Asset) SelectRelease(string json)
    {
        var release = JsonSerializer.Deserialize(json, UpdateJsonContext.Default.UpdateManifest);
        if (release is null || !Version.TryParse(release.TagName?.TrimStart('v'), out _))
            throw new InvalidDataException("Mihomo tag_name");
        var name = $"mihomo-windows-{_platform}-{release.TagName}.zip";
        var asset = release.Assets?.FirstOrDefault(item => item.Name == name);
        if (asset is null || string.IsNullOrEmpty(asset.BrowserDownloadUrl))
            throw new InvalidDataException(name);
        return (release.TagName, asset);
    }

    /// <summary>
    /// 对在线下载的原始 ZIP 校验 GitHub 发布清单中的摘要
    /// </summary>
    public static void VerifyDownload(byte[] zip, string? digest)
    {
        var actual = "sha256:" + Convert.ToHexString(SHA256.HashData(zip));
        if (!actual.Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Mihomo ZIP SHA-256");
    }

    /// <summary>
    /// 只读取一个 Mihomo 可执行文件，检查 PE 架构和 Go 模块标识
    /// </summary>
    public void Extract(Stream zip, string destination)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var files = archive.Entries.Where(entry =>
            entry.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (files.Length != 1 || !files[0].Name.StartsWith("mihomo", StringComparison.OrdinalIgnoreCase)
            || files[0].Length is <= 0 or > 160 * 1024 * 1024)
            throw new InvalidDataException($"mihomo-windows-{_platform}.exe");

        // 忽略压缩包中的路径，始终写入应用指定的文件
        var image = new byte[files[0].Length];
        using (var source = files[0].Open())
            source.ReadExactly(image);
        using var pe = new PEReader(new MemoryStream(image));
        if (pe.PEHeaders.CoffHeader.Machine != _machine || pe.PEHeaders.IsDll ||
            image.AsSpan().IndexOf("path\tgithub.com/metacubex/mihomo\n"u8) < 0)
            throw new InvalidDataException($"Mihomo Windows {_platform}");
        File.WriteAllBytes(destination, image);
    }

    /// <summary>
    /// 先解压到未使用的位置，切换失败时恢复原选择并重新启动原内核
    /// </summary>
    public async Task SwitchAsync(Stream? zip, Func<Task> restart)
    {
        var previous = ActivePath;
        var slot = zip is null ? "" : previous == Path.Combine(_directory, "a", "mihomo.exe") ? "b" : "a";
        var candidate = Path.Combine(_directory, slot, "mihomo.exe");
        if (zip is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            await Task.Run(() => Extract(zip, candidate));
        }

        // 仅替换选择标记，正在工作的内核文件仍可用于回滚
        await ValidatedFileUpdate.ApplyAsync(Marker, path => File.WriteAllText(path, slot),
            _ => Task.CompletedTask, restart, restart);
        if (previous is not null)
            File.Delete(previous);
    }
}
