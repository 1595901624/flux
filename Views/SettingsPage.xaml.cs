using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Flux.Services;
using Flux.Utils;
using Flux.Core.Config;
using Flux.Core.Update;
using Flux.Core.Localization;

namespace Flux.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading = true;
    private bool _applyingAdvancedSettings;
    private bool _changingLanguage;

    internal double ScrollOffset => SettingsScroll.VerticalOffset;

    internal void RestoreScrollOffset(double offset)
    {
        void Restore(object sender, RoutedEventArgs args)
        {
            Loaded -= Restore;
            SettingsScroll.UpdateLayout();
            SettingsScroll.ChangeView(null, offset, null, disableAnimation: true);
        }
        Loaded += Restore;
    }

    public string AppVersion => L10n.F("Settings_AppDescription", GetAppVersion());

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            AppServices.Core.CoreStarted += OnCoreStarted;
            await LoadFromConfigAsync();
            await RefreshCoreVersionAsync();
        };
        Unloaded += (_, _) => AppServices.Core.CoreStarted -= OnCoreStarted;
    }

    private static string GetAppVersion()
    {
        // MSIX 安装包的版本由 Package.appxmanifest 提供；CI 发布时会更新它。
        // 未打包的开发/便携版没有包身份，因此回退到 csproj 写入的程序集版本。
        try
        {
            var packageVersion = Windows.ApplicationModel.Package.Current.Id.Version;
            return packageVersion.Revision == 0
                ? $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}"
                : $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}.{packageVersion.Revision}";
        }
        catch (InvalidOperationException)
        {
            // 未打包运行时没有 Package.Current。
        }

        var assemblyVersion = typeof(SettingsPage).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;

        return assemblyVersion?.Split('+')[0]
            ?? typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)
            ?? L10n.T("Settings_Unknown");
    }

    private async Task LoadFromConfigAsync()
    {
        _loading = true;
        // 初始化赋值会触发 Toggled/SelectionChanged，整个过程必须禁止写配置和重载内核。
        try
        {
            var settings = AppServices.Config.Settings;

            try
            {
                AutoLaunchSwitch.IsOn = await AutoStartService.IsEnabledAsync();
            }
            catch (Exception ex)
            {
                AutoLaunchSwitch.IsOn = false;
                LogService.App(L10n.F("Settings_AutoStartReadFailed", ex.Message), "warn");
            }
            SilentStartSwitch.IsOn = settings.EnableSilentStart;
            SysProxySwitch.IsOn = settings.EnableSystemProxy;
            PacSwitch.IsOn = settings.EnablePacMode;
            HotkeyWindowBox.Text = settings.Hotkeys.GetValueOrDefault("show_hide_window", "");
            HotkeySysproxyBox.Text = settings.Hotkeys.GetValueOrDefault("toggle_system_proxy", "");
            HotkeyTunBox.Text = settings.Hotkeys.GetValueOrDefault("toggle_tun", "");
            HotkeyReactivateBox.Text = settings.Hotkeys.GetValueOrDefault("reactivate_profile", "");
            LightweightSwitch.IsOn = settings.EnableLightweightMode;
            var savedLang = LanguagePreference.FollowsSystem(settings.Language)
                ? "system" : LanguagePreference.ResolveOverride(settings.Language, null);
            foreach (var item in LanguageBox.Items.OfType<ComboBoxItem>())
                if ((string)item.Tag == savedLang) { LanguageBox.SelectedItem = item; break; }
            if (LanguageBox.SelectedItem is null) LanguageBox.SelectedIndex = 0;
            LightweightMinutesBox.Text = settings.AutoLightweightMinutes.ToString();

            // TUN / DNS / 外部控制器 初始值（来自基础配置）
            var tunStack = Flux.Core.Config.YamlOps.GetScalar(AppServices.Config.ClashBase, "tun", "stack");
            SelectTag(TunStackBox, string.IsNullOrEmpty(tunStack) ? "gvisor" : tunStack);
            TunDnsHijackBox.Text = SettingsConfigEditor.ReadDnsHijack(AppServices.Config.ClashBase);
            var dnsMode = Flux.Core.Config.YamlOps.GetScalar(AppServices.Config.ClashBase, "dns", "enhanced-mode");
            SelectTag(DnsModeBox, string.IsNullOrEmpty(dnsMode) ? "fake-ip" : dnsMode);
            DnsFakeIpRangeBox.Text = Flux.Core.Config.YamlOps.GetScalar(AppServices.Config.ClashBase, "dns", "fake-ip-range") ?? "";
            var (controllerInfo, secretInfo) = AppServices.Config.GetControllerInfo();
            ControllerBox.Text = controllerInfo;
            ControllerSecretBox.Password = secretInfo;
            ProxyGuardSwitch.IsOn = settings.EnableProxyGuard;
            BypassBox.Text = settings.SystemProxyBypass;
            LoadProxyPorts();
            AllowLanSwitch.IsOn = AppServices.Config.GetBool("allow-lan", false);
            Ipv6Switch.IsOn = AppServices.Config.GetBool("ipv6", true);
            TunSwitch.IsOn = settings.EnableTunMode;
            AutoCloseConnSwitch.IsOn = settings.AutoCloseConnection;
            EnableLogSwitch.IsOn = settings.EnableLog;

            SelectByTag(LogLevelBox, settings.LogLevel);
            SelectByTag(ThemeBox, settings.ThemeMode);
        }
        finally
        {
            _loading = false;
        }
    }

    private static void SelectByTag(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if ((string?)item.Tag == tag)
            {
                box.SelectedItem = item;
                return;
            }
        }
    }

    private static string? SelectedTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private bool SaveSettings(Action<Flux.Models.AppSettings> patch)
    {
        if (_loading) return false;
        var settings = AppServices.Config.Settings;
        patch(settings);
        AppServices.Config.SaveSettings();
        return true;
    }

    // ---------- 系统设置 ----------

    private async void AutoLaunch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            await AutoStartService.SetEnabledAsync(AutoLaunchSwitch.IsOn, AppServices.Config.Settings.EnableSilentStart);
        }
        catch (Exception ex)
        {
            LogService.App(L10n.F("Settings_AutoStartFailed", ex.Message), "warn");
            _loading = true;
            try { AutoLaunchSwitch.IsOn = await AutoStartService.IsEnabledAsync(); }
            finally { _loading = false; }
        }
    }

    private async void SilentStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (!SaveSettings(v => v.EnableSilentStart = SilentStartSwitch.IsOn)) return;
        try
        {
            await AutoStartService.SetEnabledAsync(AutoLaunchSwitch.IsOn, SilentStartSwitch.IsOn);
        }
        catch (Exception ex)
        {
            LogService.App(L10n.F("Settings_AutoStartUpdateFailed", ex.Message), "warn");
        }
    }

    private async void SysProxy_Toggled(object sender, RoutedEventArgs e)
    {
        var settings = AppServices.Config.Settings;
        var previous = settings.EnableSystemProxy;
        if (!SaveSettings(v => v.EnableSystemProxy = SysProxySwitch.IsOn)) return;
        try { await Task.Run(() => AppServices.SysProxy.Apply(settings)); }
        catch (Exception ex)
        {
            settings.EnableSystemProxy = previous;
            AppServices.Config.SaveSettings();
            _loading = true;
            SysProxySwitch.IsOn = previous;
            _loading = false;
            LogService.App(L10n.F("Settings_SysProxyFailed", ex.Message), "error");
        }
    }

    private async void Pac_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var settings = AppServices.Config.Settings;
        var previous = settings.EnablePacMode;
        if (!SaveSettings(v => v.EnablePacMode = PacSwitch.IsOn)) return;
        if (!settings.EnableSystemProxy) return; // PAC 仅在系统代理开启时生效，切换开关下次开启时应用
        try { await Task.Run(() => AppServices.SysProxy.Apply(settings)); }
        catch (Exception ex)
        {
            settings.EnablePacMode = previous;
            AppServices.Config.SaveSettings();
            _loading = true;
            PacSwitch.IsOn = previous;
            _loading = false;
            LogService.App(L10n.F("Settings_PacFailed", ex.Message), "error");
        }
    }

    private async void ProxyGuard_Toggled(object sender, RoutedEventArgs e)
    {
        if (!SaveSettings(v => v.EnableProxyGuard = ProxyGuardSwitch.IsOn)) return;
        var settings = AppServices.Config.Settings;
        try { await Task.Run(() => AppServices.SysProxy.Apply(settings)); }
        catch (Exception ex) { LogService.App(L10n.F("Settings_GuardFailed", ex.Message), "error"); }
    }

    private async void Bypass_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!SaveSettings(v => v.SystemProxyBypass = BypassBox.Text)) return;
        var settings = AppServices.Config.Settings;
        try { await Task.Run(() => AppServices.SysProxy.Apply(settings)); }
        catch (Exception ex) { LogService.App(L10n.F("Settings_BypassFailed", ex.Message), "error"); }
    }

    // ---------- Clash 设置 ----------

    /// <summary>
    /// 从持久化配置加载端口和独立监听开关
    /// </summary>
    private void LoadProxyPorts()
    {
        var config = AppServices.Config;
        var loading = _loading;
        _loading = true;
        MixedPortBox.Value = config.MixedPort;
        HttpPortBox.Value = config.HttpPort;
        SocksPortBox.Value = config.SocksPort;
        HttpPortSwitch.IsOn = config.Settings.EnableHttpPort;
        SocksPortSwitch.IsOn = config.Settings.EnableSocksPort;
        _loading = loading;
    }

    /// <summary>
    /// 保存端口号，只有正在监听的端口需要重载内核
    /// </summary>
    private async void ProxyPort_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading) return;
        var config = AppServices.Config;
        var settings = config.Settings;
        var (key, previous, enabled) = sender == MixedPortBox
            ? ("mixed-port", config.MixedPort, true)
            : sender == HttpPortBox
                ? ("port", config.HttpPort, settings.EnableHttpPort)
                : ("socks-port", config.SocksPort, settings.EnableSocksPort);
        if (args.NewValue is not (>= 1024 and <= 65535) || args.NewValue != Math.Truncate(args.NewValue))
        {
            LoadProxyPorts();
            return;
        }
        var port = (int)args.NewValue;
        if (port == previous || (enabled && !await CheckProxyPortAsync(port))) return;

        config.PatchClashBase(key, port);
        if (!enabled) return;
        if (!await AppServices.Core.ApplyConfigAsync())
        {
            config.PatchClashBase(key, previous);
            LoadProxyPorts();
            await ShowApplyFailureAsync();
            return;
        }

        // Windows 系统代理只使用混合端口
        if (sender == MixedPortBox)
            await Task.Run(() => AppServices.SysProxy.Apply(settings));
    }

    /// <summary>
    /// 单独启停 HTTP 或 SOCKS5 监听，关闭时保留端口号
    /// </summary>
    private async void ProxyPort_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var config = AppServices.Config;
        var toggle = (ToggleSwitch)sender;
        var http = toggle == HttpPortSwitch;
        var enabled = toggle.IsOn;
        var previous = http ? config.Settings.EnableHttpPort : config.Settings.EnableSocksPort;
        if (enabled == previous) return;
        if (enabled && !await CheckProxyPortAsync(http ? config.HttpPort : config.SocksPort)) return;

        if (http) config.Settings.EnableHttpPort = enabled;
        else config.Settings.EnableSocksPort = enabled;
        config.SaveSettings();
        if (await AppServices.Core.ApplyConfigAsync()) return;

        if (http) config.Settings.EnableHttpPort = previous;
        else config.Settings.EnableSocksPort = previous;
        config.SaveSettings();
        LoadProxyPorts();
        await ShowApplyFailureAsync();
    }

    /// <summary>
    /// 检测即将监听的端口，遇到冲突时恢复原设置并提示用户
    /// </summary>
    private async Task<bool> CheckProxyPortAsync(int port)
    {
        if (Flux.Core.Utils.PortUtils.IsPortFree(port)) return true;
        LoadProxyPorts();
        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L10n.T("Msg_PortOccupiedTitle"),
            Content = L10n.F("Msg_PortOccupiedBody", port),
            CloseButtonText = L10n.T("Common_OK"),
        };
        await dialog.ShowAsync();
        return false;
    }

    private async void AllowLan_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var previous = AppServices.Config.GetBool("allow-lan", false);
        AppServices.Config.PatchClashBase("allow-lan", AllowLanSwitch.IsOn);
        if (!await AppServices.Core.ApplyConfigAsync())
        {
            AppServices.Config.PatchClashBase("allow-lan", previous);
            _loading = true; AllowLanSwitch.IsOn = previous; _loading = false;
            await ShowApplyFailureAsync();
        }
    }

    private async void Ipv6_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var previous = AppServices.Config.GetBool("ipv6", true);
        AppServices.Config.PatchClashBase("ipv6", Ipv6Switch.IsOn);
        if (!await AppServices.Core.ApplyConfigAsync())
        {
            AppServices.Config.PatchClashBase("ipv6", previous);
            _loading = true; Ipv6Switch.IsOn = previous; _loading = false;
            await ShowApplyFailureAsync();
        }
    }

    private async void LogLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var level = SelectedTag(LogLevelBox);
        if (level is null) return;
        var previous = AppServices.Config.GetScalar("log-level", "info");
        var previousSettings = AppServices.Config.Settings.LogLevel;
        SaveSettings(v => v.LogLevel = level);
        AppServices.Config.PatchClashBase("log-level", level);
        if (!await AppServices.Core.ApplyConfigAsync())
        {
            SaveSettings(v => v.LogLevel = previousSettings);
            AppServices.Config.PatchClashBase("log-level", previous);
            _loading = true; SelectByTag(LogLevelBox, previousSettings); _loading = false;
            await ShowApplyFailureAsync();
        }
        else AppServices.Streams.Restart();
    }

    private async void Tun_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var requestedTun = TunSwitch.IsOn;
        var canEnableTun = !requestedTun || TrayService.IsElevated() ||
            await AppServices.Privilege.IsServiceReadyAsync();
        // 异步查询期间用户可能已再次切换开关，旧查询不得覆盖新选择。
        if (_loading || TunSwitch.IsOn != requestedTun) return;
        if (!canEnableTun)
        {
            _loading = true;
            TunSwitch.IsOn = false;
            _loading = false;
            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.T("Msg_TunPrivilegeTitle"),
                Content = L10n.T("Msg_TunPrivilegeBody"),
                PrimaryButtonText = L10n.T("Msg_InstallService"),
                CloseButtonText = L10n.T("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await InstallServiceAsync();
            return;
        }
        var previous = AppServices.Config.Settings.EnableTunMode;
        SaveSettings(v => v.EnableTunMode = TunSwitch.IsOn);
        if (!await AppServices.Core.ApplyConfigAsync())
        {
            SaveSettings(v => v.EnableTunMode = previous);
            _loading = true; TunSwitch.IsOn = previous; _loading = false;
            await ShowApplyFailureAsync();
        }
    }

    /// <summary>通过 UAC 安装 Flux 服务（普通用户即可 TUN 的前提）。</summary>
    private async Task InstallServiceAsync()
    {
        var result = await AppServices.Privilege.InstallServiceAsync();
        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = result.Success ? L10n.T("Msg_ServiceInstalledTitle") : L10n.T("Msg_ServiceFailedTitle"),
            Content = result.Success
                ? L10n.T("Msg_ServiceInstalledBody")
                : result.Error?.ToString() ?? L10n.T("Priv_UnknownError"),
            CloseButtonText = L10n.T("Common_OK"),
        };
        await dialog.ShowAsync();
    }

    private async void SaveHotkeys_Click(object sender, RoutedEventArgs e)
    {
        var hotkeys = new Dictionary<string, string>
        {
            ["show_hide_window"] = HotkeyWindowBox.Text.Trim(),
            ["toggle_system_proxy"] = HotkeySysproxyBox.Text.Trim(),
            ["toggle_tun"] = HotkeyTunBox.Text.Trim(),
            ["reactivate_profile"] = HotkeyReactivateBox.Text.Trim(),
        };

        var result = AppServices.Hotkey.ApplyHotkeys(hotkeys);
        var conflicts = result.Value ?? [];
        if (conflicts.Count > 0)
        {
            // 冲突：拒绝保存并显示冲突组合
            await ShowInfoAsync(L10n.T("Msg_HotkeyRejected"), string.Join(Environment.NewLine, conflicts));
            return;
        }

        AppServices.Config.Settings.Hotkeys = hotkeys;
        AppServices.Config.SaveSettings();
        await ShowInfoAsync(L10n.T("Msg_HotkeySaved"), L10n.T("Msg_HotkeySavedBody"));
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _changingLanguage) return;
        if (LanguageBox.SelectedItem is not ComboBoxItem { Tag: string lang }) return;
        var previousLanguage = AppServices.Config.Settings.Language;
        if (previousLanguage == lang) return;
        _changingLanguage = true;
        // 等下拉框完成 SelectionChanged 和收起操作后再替换内容树。
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            try
            {
                ApplicationLanguage.Apply(lang);
                SaveSettings(v => v.Language = lang);
                App.ReloadContentForLanguage();
                AppServices.Tray.RebuildMenu();
            }
            catch (Exception ex)
            {
                ApplicationLanguage.Apply(previousLanguage);
                SaveSettings(v => v.Language = previousLanguage);
                _loading = true;
                try { SelectByTag(LanguageBox, LanguagePreference.FollowsSystem(previousLanguage)
                    ? "system" : LanguagePreference.ResolveOverride(previousLanguage, null)); }
                finally { _loading = false; }
                LogService.App(ex.ToString(), "error");
                await ShowInfoAsync(L10n.T("Msg_ApplyFailedTitle"), ex.Message);
            }
            finally { _changingLanguage = false; }
        })) _changingLanguage = false;
    }

    private void Lightweight_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!SaveSettings(v => v.EnableLightweightMode = LightweightSwitch.IsOn)) return;
        ApplyLightweightMinutes();
    }

    private void ApplyLightweightMinutes()
    {
        if (_loading) return;
        if (!int.TryParse(LightweightMinutesBox.Text, out var minutes) || minutes < 0 ||
            TimeSpan.FromMinutes(minutes).TotalMilliseconds > uint.MaxValue - 1d)
        {
            LightweightMinutesBox.Text = AppServices.Config.Settings.AutoLightweightMinutes.ToString();
            return;
        }
        SaveSettings(v => v.AutoLightweightMinutes = minutes);
    }

    private void LightweightMinutes_LostFocus(object sender, RoutedEventArgs e) => ApplyLightweightMinutes();

    private void LightweightMinutes_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        ApplyLightweightMinutes();
        e.Handled = true;
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if ((string)item.Tag == tag) { box.SelectedItem = item; return; }
    }

    private async void ApplyTunAdvanced_Click(object sender, RoutedEventArgs e)
    {
        var stack = TunStackBox.SelectedItem is ComboBoxItem si ? (string)si.Tag : "gvisor";
        var hijack = TunDnsHijackBox.Text.Trim();
        if (hijack.Length == 0) hijack = "any:53";
        await ApplyAdvancedSettingsAsync("tun", tun => SettingsConfigEditor.EditTun(tun, stack, hijack),
            "Msg_TunAdvancedBody");
    }

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        var mode = DnsModeBox.SelectedItem is ComboBoxItem mi ? (string)mi.Tag : "fake-ip";
        var fakeRange = DnsFakeIpRangeBox.Text.Trim();
        await ApplyAdvancedSettingsAsync("dns", dns => SettingsConfigEditor.EditDns(dns, mode, fakeRange),
            "Msg_DnsAppliedBody");
    }

    private async Task ApplyAdvancedSettingsAsync(string section,
        Action<YamlDotNet.RepresentationModel.YamlMappingNode> edit, string successMessage)
    {
        if (_applyingAdvancedSettings) return;
        _applyingAdvancedSettings = true;
        try
        {
            var config = AppServices.Config;
            var applied = await SettingsConfigEditor.ApplySectionAsync(config.ClashBase, section, edit,
                () => { config.SaveClashBase(); config.InvalidateRuntime(); },
                AppServices.Core.ApplyConfigAsync);
            if (applied)
                await ShowInfoAsync(L10n.T("Msg_Applied"), L10n.T(successMessage));
            else
            {
                await LoadFromConfigAsync();
                await ShowApplyFailureAsync();
            }
        }
        catch (Exception ex)
        {
            await LoadFromConfigAsync();
            await ShowInfoAsync(L10n.T("Msg_ApplyFailedTitle"), ex.Message);
        }
        finally { _applyingAdvancedSettings = false; }
    }

    private async void ApplyController_Click(object sender, RoutedEventArgs e)
    {
        var address = ControllerBox.Text.Trim();
        var secret = ControllerSecretBox.Password;
        if (address.Length == 0)
        {
            await ShowInfoAsync(L10n.T("Msg_WebDavInvalidTitle"), L10n.T("Msg_WebDavInvalidBody"));
            return;
        }

        var (previousAddress, previousSecret) = AppServices.Config.GetControllerInfo();
        try
        {
            // 先验证客户端地址，再保存；失败时回到旧端点探测旧内核。
            AppServices.Api.Configure(address, secret);
            AppServices.Streams.Configure(address, secret);
            AppServices.Config.PatchClashBase("external-controller", address);
            AppServices.Config.PatchClashBase("secret", secret);
            await AppServices.Core.RestartAsync();
            var (newAddress, newSecret) = AppServices.Config.GetControllerInfo();
            AppServices.Api.Configure(newAddress, newSecret);
            AppServices.Streams.Configure(newAddress, newSecret);
            await ShowInfoAsync(L10n.T("Msg_Applied"), L10n.T("Msg_ControllerAppliedBody"));
        }
        catch (Exception ex)
        {
            // 回滚
            AppServices.Config.PatchClashBase("external-controller", previousAddress);
            AppServices.Config.PatchClashBase("secret", previousSecret);
            try
            {
                AppServices.Api.Configure(previousAddress, previousSecret);
                AppServices.Streams.Configure(previousAddress, previousSecret);
                await AppServices.Core.RestartAsync();
            }
            catch { }
            await ShowInfoAsync(L10n.T("Msg_ApplyFailedTitle"), ex.Message + L10n.T("Msg_RolledBack"));
        }
    }

    private async void OpenLoopback_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UwpLoopbackDialog(XamlRoot);
        await dialog.ShowAsync();
    }

    private async void InstallService_Click(object sender, RoutedEventArgs e)
        => await InstallServiceAsync();

    private async void CopyEnvPowerShell_Click(object sender, RoutedEventArgs e)
        => await CopyEnvAsync("powershell");

    private async void CopyEnvCmd_Click(object sender, RoutedEventArgs e)
        => await CopyEnvAsync("cmd");

    /// <summary>复制用于 CMD 或 PowerShell 当前会话的代理环境变量命令。</summary>
    private async Task CopyEnvAsync(string format)
    {
        ProxyEnvironmentService.Copy(format == "powershell");

        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L10n.T("Msg_Copied"),
            Content = L10n.F("Msg_CopiedBody", format == "powershell" ? "PowerShell" : "CMD"),
            CloseButtonText = L10n.T("Common_OK"),
        };
        await dialog.ShowAsync();
    }

    private void AutoCloseConn_Toggled(object sender, RoutedEventArgs e)
    {
        SaveSettings(v => v.AutoCloseConnection = AutoCloseConnSwitch.IsOn);
    }

    private void EnableLog_Toggled(object sender, RoutedEventArgs e)
    {
        SaveSettings(v => v.EnableLog = EnableLogSwitch.IsOn);
    }

    // ---------- 应用 ----------

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var mode = SelectedTag(ThemeBox);
        if (mode is null) return;
        SaveSettings(v => v.ThemeMode = mode);
        App.ApplyTheme(mode);
    }

    private async void RestartCore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await AppServices.Core.RestartAsync();
        }
        catch (Exception ex)
        {
            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.T("Msg_CoreRestartFailedTitle"),
                Content = ex.Message,
                CloseButtonText = L10n.T("Common_OK"),
            };
            await dialog.ShowAsync();
        }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", Paths.AppDataDir); } catch { }
    }

    // ---------- 备份与恢复 ----------

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = await AppServices.Backup.CreateAsync();
            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.T("Msg_BackupDone"),
                Content = L10n.F("Msg_BackupDoneBody", name),
                CloseButtonText = L10n.T("Common_OK"),
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_BackupFailed"), ex.Message);
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        List<(string Name, long Size, DateTime Created)> backups;
        try { backups = (await AppServices.Backup.ListAsync()).ToList(); }
        catch (Exception ex) { await ShowInfoAsync(L10n.T("Msg_ListFailed"), ex.Message); return; }

        if (backups.Count == 0)
        {
            await ShowInfoAsync(L10n.T("Msg_NoBackups"), L10n.T("Msg_NoBackupsBody"));
            return;
        }

        var listBox = new ListView { Height = 260, SelectionMode = ListViewSelectionMode.Single };
        foreach (var (name, size, created) in backups.OrderByDescending(b => b.Created))
        {
            listBox.Items.Add(new TextBlock
            {
                Text = $"{name}　({Format.Bytes(size)}, {created:yyyy-MM-dd HH:mm})",
                FontSize = 12,
            });
        }
        listBox.SelectedIndex = 0;

        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L10n.T("Msg_RestoreBackup"),
            Content = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = L10n.T("Msg_RestorePick"), TextWrapping = TextWrapping.Wrap },
                listBox,
            } },
            PrimaryButtonText = L10n.T("Msg_WebDavRestoreButton"),
            CloseButtonText = L10n.T("Common_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || listBox.SelectedIndex < 0) return;

        var selectedName = backups.OrderByDescending(b => b.Created).ToList()[listBox.SelectedIndex].Name;
        try
        {
            await RestoreWithSafetyAsync(selectedName);
            await ShowInfoAsync(L10n.T("Msg_RestoreDone"), L10n.F("Msg_RestoreDoneBody", selectedName));
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_RestoreFailed"), ex.Message);
        }
    }

    private static async Task RestoreWithSafetyAsync(string backupName)
    {
        var wasRunning = AppServices.Core.IsRunning;
        var safetyBackup = await AppServices.Backup.CreateAsync("automatic pre-restore rollback");
        await AppServices.Core.StopAsync();
        try
        {
            await AppServices.Backup.RestoreAsync(backupName);
            AppServices.ReloadConfiguration();
            if (wasRunning) await AppServices.Core.StartAsync();
        }
        catch (Exception restoreError)
        {
            try
            {
                await AppServices.Backup.RestoreAsync(safetyBackup);
                AppServices.ReloadConfiguration();
                if (wasRunning) await AppServices.Core.StartAsync();
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(L10n.T("Msg_RestoreRollbackFailed"), restoreError, rollbackError);
            }
            throw;
        }
    }

    // ---------- WebDAV 备份 ----------

    private Flux.Core.Backup.WebDavClient? CreateWebDavClient()
    {
        var settings = AppServices.Config.Settings;
        if (string.IsNullOrWhiteSpace(settings.WebDavUrl)) return null;
        return new Flux.Core.Backup.WebDavClient(
            settings.WebDavUrl,
            settings.WebDavUsername,
            Flux.Core.Utils.DataProtector.Unprotect(settings.WebDavPasswordEncrypted));
    }

    private async void WebDavConfig_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppServices.Config.Settings;
        var urlBox = new TextBox { FlowDirection = FlowDirection.LeftToRight, PlaceholderText = "https://dav.example.com/dav/", Text = settings.WebDavUrl, MinWidth = 360 };
        var userBox = new TextBox { FlowDirection = FlowDirection.LeftToRight, PlaceholderText = L10n.T("Msg_WebDavUsername"), Text = settings.WebDavUsername, MinWidth = 360 };
        var passBox = new PasswordBox { FlowDirection = FlowDirection.LeftToRight, PlaceholderText = L10n.T("Msg_WebDavPassword"), MinWidth = 360 };
        var dirBox = new TextBox { FlowDirection = FlowDirection.LeftToRight, PlaceholderText = "flux-backups", Text = settings.WebDavDir, MinWidth = 360 };

        var form = new StackPanel { Spacing = 10, MinWidth = 380 };
        form.Children.Add(urlBox);
        form.Children.Add(userBox);
        form.Children.Add(passBox);
        form.Children.Add(dirBox);

        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L10n.T("Msg_WebDavTitle"),
            Content = form,
            PrimaryButtonText = L10n.T("Common_Save"),
            CloseButtonText = L10n.T("Common_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        if (!Uri.TryCreate(urlBox.Text.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || (uri.Scheme == "http" && !uri.IsLoopback))
        {
            await ShowInfoAsync(L10n.T("Msg_WebDavInvalidTitle"), L10n.T("Msg_WebDavInvalidBody"));
            return;
        }

        settings.WebDavUrl = urlBox.Text.Trim();
        settings.WebDavUsername = userBox.Text.Trim();
        settings.WebDavDir = string.IsNullOrWhiteSpace(dirBox.Text) ? "flux-backups" : dirBox.Text.Trim();
        settings.UpdateWebDavPassword(passBox.Password);
        AppServices.Config.SaveSettings();
        await ShowInfoAsync(L10n.T("Msg_WebDavSaved"), L10n.T("Msg_WebDavSavedBody"));
    }

    private async void WebDavUpload_Click(object sender, RoutedEventArgs e)
    {
        using var client = CreateWebDavClient();
        if (client is null)
        {
            await ShowInfoAsync(L10n.T("Msg_NotConfigured"), L10n.T("Msg_NotConfiguredBody"));
            return;
        }
        try
        {
            var name = await AppServices.Backup.CreateAsync("webdav upload");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(Paths.DataBackupDir, name));
            var dir = AppServices.Config.Settings.WebDavDir;
            await client.UploadAsync(dir, name, bytes);
            await ShowInfoAsync(L10n.T("Msg_UploadDone"), L10n.F("Msg_UploadDoneBody", name));
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_UploadFailed"), ex.Message);
        }
    }

    private async void WebDavRestore_Click(object sender, RoutedEventArgs e)
    {
        using var client = CreateWebDavClient();
        if (client is null)
        {
            await ShowInfoAsync(L10n.T("Msg_NotConfigured"), L10n.T("Msg_NotConfiguredBody"));
            return;
        }
        try
        {
            var dir = AppServices.Config.Settings.WebDavDir;
            var remote = await client.ListAsync(dir);
            if (remote.Count == 0)
            {
                await ShowInfoAsync(L10n.T("Msg_WebDavNoBackups"), L10n.T("Msg_WebDavNoBackupsBody"));
                return;
            }

            var listBox = new ListView { Height = 240, SelectionMode = ListViewSelectionMode.Single };
            foreach (var (name, size, modified) in remote.OrderByDescending(r => r.Modified))
                listBox.Items.Add(new TextBlock { Text = name + "　(" + Format.Bytes(size) + ")", FontSize = 12 });
            listBox.SelectedIndex = 0;

            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.T("Msg_WebDavRestoreTitle"),
                Content = listBox,
                PrimaryButtonText = L10n.T("Msg_DownloadRestore"),
                CloseButtonText = L10n.T("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || listBox.SelectedIndex < 0) return;

            var selected = remote.OrderByDescending(r => r.Modified).ToList()[listBox.SelectedIndex].Name;
            var bytes = await client.DownloadAsync(dir, selected);
            var tempPath = Path.Combine(Path.GetTempPath(), "flux-webdav-" + Guid.NewGuid().ToString("N") + ".zip");
            string imported;
            try
            {
                await File.WriteAllBytesAsync(tempPath, bytes);
                imported = await AppServices.Backup.ImportAsync(tempPath);
            }
            finally
            {
                try { File.Delete(tempPath); } catch { }
            }
            await RestoreWithSafetyAsync(imported);
            await ShowInfoAsync(L10n.T("Msg_RestoreDone"), L10n.F("Msg_RestoreDoneBody", selected));
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_RestoreFailed"), ex.Message);
        }
    }

    // ---------- 诊断与更新 ----------

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var service = new DiagnosticsService(Paths.AppDataDir, (level, msg) => LogService.App(msg, level));
            var path = await service.ExportAsync();
            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.T("Diag_Exported"),
                Content = path + " " + L10n.T("Msg_DiagLocalOnly"),
                CloseButtonText = L10n.T("Common_OK"),
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_ExportFailed"), ex.Message);
        }
    }

    /// <summary>
    /// 托盘切换 TUN 也会重启内核，刷新当前页面的版本与可用操作
    /// </summary>
    private void OnCoreStarted()
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (CoreOnline.IsEnabled) await RefreshCoreVersionAsync();
        });
    }

    /// <summary>
    /// 显示实际运行的版本和当前模式支持的操作
    /// </summary>
    private async Task RefreshCoreVersionAsync()
    {
        var version = await AppServices.Api.GetVersionAsync() ?? L10n.T("VM_NotRunning");
        CoreVersion.Text = L10n.F("Diag_CoreVersion", version);
        var available = Paths.CanUseUserCore;
        CoreActions.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        CoreRestore.IsEnabled = available && Paths.CoreUpdater.ActivePath is not null;
        CoreModeHint.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 检查官方更新、导入离线包或恢复内置版本，确认后再重启内核
    /// </summary>
    private async void ManageCore_Click(object sender, RoutedEventArgs e)
    {
        CoreOnline.IsEnabled = CoreImport.IsEnabled = CoreRestore.IsEnabled = false;
        CoreProgress.IsIndeterminate = true;
        CoreProgress.Visibility = Visibility.Visible;
        try
        {
            var updater = Paths.CoreUpdater;
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Flux-Mihomo-Update");
            UpdateAsset? asset = null;
            string? localPath = null;
            var detail = L10n.T("Core_Bundled");
            if (ReferenceEquals(sender, CoreOnline))
            {
                var current = await AppServices.Api.GetVersionAsync();
                var json = await client.GetStringAsync("https://api.github.com/repos/MetaCubeX/mihomo/releases/latest");
                var release = updater.SelectRelease(json);
                if (current is not null && UpdateManifestParser.CompareVersions(
                    UpdateManifestParser.NormalizeVersion(release.Version),
                    UpdateManifestParser.NormalizeVersion(current)) <= 0)
                {
                    await ShowInfoAsync("Mihomo", L10n.F("Msg_UpToDate", current));
                    return;
                }
                asset = release.Asset;
                detail = L10n.F("Msg_NewVersion", release.Version) + "\n" + asset.Name;
            }
            else if (ReferenceEquals(sender, CoreImport))
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker,
                    WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
                picker.FileTypeFilter.Add(".zip");
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                localPath = file.Path;
                detail = file.Name + "\n" + L10n.T("Core_TrustZip");
            }

            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Mihomo",
                Content = detail + "\n\n" + L10n.T("Core_RestartHint"),
                PrimaryButtonText = L10n.T("Common_OK"),
                CloseButtonText = L10n.T("Common_Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            // 离线导入不依赖 GitHub，在线包必须先匹配发布清单摘要
            byte[]? bytes = null;
            if (asset is not null)
            {
                bytes = await client.GetByteArrayAsync(asset.BrowserDownloadUrl);
                MihomoUpdater.VerifyDownload(bytes, asset.Digest);
            }
            using Stream? zip = bytes is not null ? new MemoryStream(bytes)
                : localPath is not null ? File.OpenRead(localPath) : null;
            if (!Paths.CanUseUserCore)
            {
                await ShowInfoAsync("Mihomo", L10n.T("Core_Mode"));
                return;
            }
            await updater.SwitchAsync(zip, AppServices.Core.RestartAsync);
            await RefreshCoreVersionAsync();
            await ShowInfoAsync(L10n.T("Msg_Applied"), CoreVersion.Text);
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_ApplyFailedTitle"), ex.Message);
        }
        finally
        {
            CoreProgress.Visibility = Visibility.Collapsed;
            CoreProgress.IsIndeterminate = false;
            CoreOnline.IsEnabled = CoreImport.IsEnabled = true;
            CoreRestore.IsEnabled = Paths.CoreUpdater.ActivePath is not null;
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var client = new System.Net.Http.HttpClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Flux-Update-Check");
            client.Timeout = TimeSpan.FromSeconds(15);
            var json = await client.GetStringAsync("https://api.github.com/repos/1595901624/flux/releases/latest");
            var current = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            var result = Flux.Core.Update.UpdateManifestParser.ParseLatest(
                json, current, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString());

            if (result is null || !result.HasUpdate)
            {
                await ShowInfoAsync(L10n.T("Msg_UpdateCheckTitle"), L10n.F("Msg_UpToDate", current));
                return;
            }

            var notes = result.ReleaseNotes ?? "";
            if (notes.Length > 600) notes = notes[..600] + "…";
            var dialog = new LocalizedContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L10n.F("Msg_NewVersion", result.LatestVersion),
                Content = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, MaxHeight = 240 },
                    new TextBlock { Text = L10n.T("Msg_UpdateHintShort"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                } },
                PrimaryButtonText = L10n.T("Msg_OpenReleasePage"),
                CloseButtonText = L10n.T("Common_Close"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && result.ReleaseUrl is not null)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = result.ReleaseUrl,
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            await ShowInfoAsync(L10n.T("Msg_UpdateCheckFailed"), ex.Message);
        }
    }

    private void OpenBackupDir_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", Paths.DataBackupDir); } catch { }
    }

    private async Task ShowInfoAsync(string title, string message)
    {
        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = L10n.T("Common_OK"),
        };
        await dialog.ShowAsync();
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", Paths.LogsDir); } catch { }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/1595901624/flux",
                UseShellExecute = true,
            });
        }
        catch { }
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Tray.ExitApp();
    }

    private async Task ShowApplyFailureAsync()
    {
        var dialog = new LocalizedContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L10n.T("Msg_ApplyRejectedTitle"),
            Content = L10n.T("Msg_ApplyRejectedBody"),
            CloseButtonText = L10n.T("Common_OK"),
        };
        await dialog.ShowAsync();
    }
}
