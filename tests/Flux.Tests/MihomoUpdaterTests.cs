using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Flux.Core.Update;
using Xunit;

namespace Flux.Tests;

/// <summary>
/// 验证官方选包、离线导入和内核切换，不启动任何代理进程
/// </summary>
public sealed class MihomoUpdaterTests
{
    /// <summary>
    /// 同时存在多种 Go 和 CPU 构建时只接受目标文件名
    /// </summary>
    [Theory]
    [InlineData(Architecture.X64, "amd64-v1")]
    [InlineData(Architecture.X86, "386")]
    [InlineData(Architecture.Arm64, "arm64")]
    public void SelectsExactOfficialBuild(Architecture arch, string suffix)
    {
        var updater = new MihomoUpdater(".", arch);
        var release = updater.SelectRelease("""
            {"tag_name":"v1.19.35","assets":[
              {"name":"mihomo-windows-amd64-v3-v1.19.35.zip","browser_download_url":"v3"},
              {"name":"mihomo-windows-386-go120-v1.19.35.zip","browser_download_url":"old"},
              {"name":"mihomo-windows-amd64-v1-v1.19.35.zip","browser_download_url":"x64"},
              {"name":"mihomo-windows-386-v1.19.35.zip","browser_download_url":"x86"},
              {"name":"mihomo-windows-arm64-v1.19.35.zip","browser_download_url":"arm"}
            ]}
            """);
        Assert.Equal($"mihomo-windows-{suffix}-v1.19.35.zip", release.Asset.Name);
    }

    /// <summary>
    /// 在线包必须有匹配的 SHA-256 摘要
    /// </summary>
    [Fact]
    public void RequiresMatchingDigest()
    {
        byte[] bytes = [1, 2, 3];
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        MihomoUpdater.VerifyDownload(bytes, digest);
        Assert.Throws<InvalidDataException>(() => MihomoUpdater.VerifyDownload(bytes, null));
        Assert.Throws<InvalidDataException>(() => MihomoUpdater.VerifyDownload([3, 2, 1], digest));
    }

    /// <summary>
    /// 通过仓库内置文件模拟导入、架构不匹配、启动失败回滚和恢复内置版本
    /// </summary>
    [Fact]
    public async Task SwitchRollsBackAndRestoresBundledCore()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "Assets", "core")))
            root = root.Parent ?? throw new DirectoryNotFoundException("Assets/core");

        var temp = Directory.CreateTempSubdirectory("flux-update-");
        try
        {
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
                archive.CreateEntryFromFile(Path.Combine(root.FullName, "Assets", "core", "win-x86", "mihomo.exe"),
                    "mihomo-windows-386.exe", CompressionLevel.NoCompression);

            zip.Position = 0;
            var arm = new MihomoUpdater(temp.FullName, Architecture.Arm64);
            await Assert.ThrowsAsync<InvalidDataException>(() => arm.SwitchAsync(zip, () => Task.CompletedTask));
            Assert.Null(arm.ActivePath);

            var updater = new MihomoUpdater(temp.FullName, Architecture.X86);
            zip.Position = 0;
            await updater.SwitchAsync(zip, () => Task.CompletedTask);
            var first = updater.ActivePath;
            Assert.True(File.Exists(first));

            zip.Position = 0;
            var attempts = new List<string?>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.SwitchAsync(zip, () =>
            {
                attempts.Add(updater.ActivePath);
                if (attempts.Count == 1) throw new InvalidOperationException("startup failed");
                return Task.CompletedTask;
            }));
            Assert.Equal(2, attempts.Count);
            Assert.NotEqual(first, attempts[0]);
            Assert.Equal(first, attempts[1]);
            Assert.Equal(first, new MihomoUpdater(temp.FullName, Architecture.X86).ActivePath);

            await updater.SwitchAsync(null, () => Task.CompletedTask);
            Assert.Null(updater.ActivePath);
            Assert.False(File.Exists(first));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
