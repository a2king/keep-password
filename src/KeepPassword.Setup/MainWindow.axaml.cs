using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KeepPassword.Core.Browser;
using KeepPassword.Core.Install;
using KeepPassword.Core.Paths;
using KeepPassword.Core.Update;

namespace KeepPassword.Setup;

public partial class MainWindow : Window
{
    private readonly object _progressLock = new();
    private readonly ConcurrentQueue<string> _pendingLogs = new();
    private readonly StringBuilder _logText = new();
    private string? _installRoot;
    private string? _launchAfterClose;
    private bool _installSucceeded;
    private bool _closingProcesses;
    private DispatcherTimer? _flushTimer;
    private double _percent;
    private string _stage = "准备中";
    private string _finishTitle = "安装完成";
    private string _finishText = "";
    private string? _finishError;
    private string? _finishSummary;
    private string _finishButtonText = "完成";

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"安装向导  ·  v{InstallConstants.Version}";
        ShowPage();
        var existing = FindExistingInstall();
        if (existing is null)
        {
            PathBox.Text = InstallConstants.DefaultInstallDirectory();
            return;
        }

        PathBox.Text = existing.Directory;
        StartMenuBox.IsChecked = existing.HasStartMenuShortcut;
        DesktopBox.IsChecked = existing.HasDesktopShortcut;
        // 升级 / 重装时沿用用户现在的选择；旧版靠默认值自动登记的用户，这里会显示为已勾选，不会被悄悄关掉。
        AutostartBox.IsChecked = AutostartRegistration.ResolveEnabled(CacheDirectory.TryGetLaunchAtStartup(CacheDirectory.SettingsFile()));
        var version = existing.Version is null ? "" : " v" + existing.Version;
        var reinstall = existing.Version == InstallConstants.Version;
        WelcomeTitle.Text = reinstall ? "重新安装" : "更新 Keep Password";
        WelcomeText.Text = reinstall
            ? $"已安装{version}。重新安装将保留你的保险库和缓存。"
            : $"从{version} 更新至 v{InstallConstants.Version}，保留你的保险库和缓存。";
        InstallButton.Content = reinstall ? "重新安装" : "立即更新";
    }

    private static ExistingInstall? FindExistingInstall()
    {
        try
        {
            return InstallOperations.FindExistingInstall();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        if (_closingProcesses)
        {
            return;
        }

        Close();
    }

    private void OnFinish(object? sender, RoutedEventArgs e) => Close();

    // 安装结束（成功 / 失败 / 取消）：进度条停在当前值，日志留在页面上，等用户点“下一步”再进入完成页。
    private void ShowInstallStepDone(string status)
    {
        StopFlush();
        ProgressHeading.Text = _installSucceeded ? "程序文件已安装" : _finishTitle;
        ProgressText.Text = status;
        if (_installSucceeded)
        {
            ProgressBar.Value = 100;
            PercentText.Text = "100%";
        }

        ProgressNextButton.Content = "下一步";
        ProgressNextButton.IsVisible = true;
        ProgressNextButton.IsEnabled = true;
    }

    private void OnProgressNext(object? sender, RoutedEventArgs e) => ShowFinish();

    private void ShowFinish()
    {
        FinishTitle.Text = _finishTitle;
        FinishText.Text = _finishText;
        FinishError.Text = _finishError ?? "";
        FinishError.IsVisible = !string.IsNullOrEmpty(_finishError);
        FinishSummary.Text = _finishSummary ?? "";
        FinishSummary.IsVisible = !string.IsNullOrEmpty(_finishSummary);
        ExtensionPanel.IsVisible = _installSucceeded;
        FinishButton.Content = _finishButtonText;
        ShowPage(finish: true);
        SuccessIcon.IsVisible = _installSucceeded;
    }

    private void OnInstallEdgeExtension(object? sender, RoutedEventArgs e) => OpenExtensionStore(edge: true);
    private void OnInstallChromeExtension(object? sender, RoutedEventArgs e) => OpenExtensionStore(edge: false);

    private void OpenExtensionStore(bool edge)
    {
        FinishError.IsVisible = !BrowserExtensionLinks.TryOpen(edge);
        if (!FinishError.IsVisible) return;
        var browser = edge ? "Microsoft Edge" : "Google Chrome";
        FinishError.Text = $"无法打开 {browser}，请确认已安装该浏览器。";
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择安装目录",
            AllowMultiple = false
        });
        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            PathBox.Text = Path.Combine(path, "KeepPassword");
        }
    }

    private async void OnStartInstall(object? sender, RoutedEventArgs e)
    {
        WelcomeError.IsVisible = false;
        var target = (PathBox.Text ?? "").Trim();
        if (target.Length == 0)
        {
            WelcomeError.Text = "请填写安装目录。";
            WelcomeError.IsVisible = true;
            return;
        }

        _installRoot = target;
        var options = new InstallOptions
        {
            CreateStartMenuShortcut = StartMenuBox.IsChecked == true,
            CreateDesktopShortcut = DesktopBox.IsChecked == true,
            LaunchAfterInstall = LaunchBox.IsChecked == true,
            LaunchAtStartup = AutostartBox.IsChecked == true
        };

        if (!await EnsureNoRunningAppAsync(target))
        {
            return;
        }

        InstallButton.IsEnabled = false;
        ShowPage(progress: true);
        ProgressHeading.Text = "正在安装…";
        ProgressNextButton.IsVisible = false;
        ProgressNextButton.IsEnabled = false;
        _logText.Clear();
        LogText.Text = "";
        lock (_progressLock)
        {
            _percent = 0;
            _stage = "准备中";
        }

        var progress = new InstallReporter(this);
        _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => FlushProgress());
        _flushTimer.Start();

        string? extract = null;
        InstallSummary? summary = null;
        try
        {
            extract = await Task.Run(() =>
            {
                progress.Report(new InstallProgress(0, "正在校验安装包…", "读取并校验安装包完整性"));
                using var payload = OpenVerifiedPayload(progress);
                progress.Report(new InstallProgress(InstallOperations.ExtractStart, "正在解压安装文件…", "安装包校验通过"));
                var folder = Path.Combine(Path.GetTempPath(), "keep-password-setup-" + Guid.NewGuid().ToString("n"));
                Directory.CreateDirectory(folder);
                InstallOperations.ExtractZip(payload, folder, progress);
                return folder;
            });

            const int maxLockRetries = 3;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var installTarget = target;
                    var installExtract = extract;
                    summary = await Task.Run(() =>
                        InstallOperations.InstallFromDirectory(installExtract, installTarget, options, progress));
                    break;
                }
                catch (Exception ex) when (InstallOperations.IsFileInUseException(ex) && attempt < maxLockRetries)
                {
                    double percent;
                    lock (_progressLock)
                    {
                        percent = _percent;
                    }

                    FlushProgress();
                    progress.Report(new InstallProgress(percent, "检测到程序仍在运行…", "安装目录中的文件正被占用"));
                    FlushProgress();
                    if (!await EnsureNoRunningAppAsync(target, forcePrompt: true))
                    {
                        throw new OperationCanceledException("用户取消：未关闭正在运行的 Keep Password。", ex);
                    }

                    lock (_progressLock)
                    {
                        percent = _percent;
                    }

                    progress.Report(new InstallProgress(percent, "正在重新写入程序文件…", "已退出占用进程，继续安装"));
                }
            }

            StopFlush();
            _installSucceeded = true;
            var exe = Path.Combine(target, InstallConstants.AppExecutableName());
            _launchAfterClose = options.LaunchAfterInstall && File.Exists(exe) ? exe : null;
            _finishTitle = "安装完成";
            _finishText = "Keep Password 已安装到：" + target +
                          (_launchAfterClose is not null ? "\n点击“完成”后将自动启动 Keep Password。" : "\n可从安装目录运行 Keep Password。");
            _finishError = null;
            _finishSummary = DescribeSummary(summary);
            _finishButtonText = "完成";
            ShowInstallStepDone("点击“下一步”查看安装结果。");
        }
        catch (OperationCanceledException ex)
        {
            StopFlush();
            _installSucceeded = false;
            _launchAfterClose = null;
            _finishTitle = "安装已取消";
            _finishText = "安装已取消。请退出 Keep Password 后重新运行安装程序。";
            _finishError = ex.Message;
            _finishSummary = null;
            _finishButtonText = "关闭";
            ShowInstallStepDone("安装已取消。");
        }
        catch (Exception ex)
        {
            StopFlush();
            _installSucceeded = false;
            _launchAfterClose = null;
            _finishTitle = "安装失败";
            _finishText = "安装未能完成。请关闭占用程序后重试，或更换安装目录。";
            _finishError = ex.Message;
            _finishSummary = null;
            _finishButtonText = "关闭";
            ShowInstallStepDone("安装失败，请查看下方日志。");
        }
        finally
        {
            if (extract is not null)
            {
                try
                {
                    Directory.Delete(extract, recursive: true);
                }
                catch (Exception)
                {
                }
            }

            InstallButton.IsEnabled = true;
        }
    }

    // 用一句话说明这次安装实际动了什么：重装同一版本时应当是"注册表无改动"。
    private static string? DescribeSummary(InstallSummary? summary)
    {
        if (summary is null || !OperatingSystem.IsWindows())
        {
            return null;
        }

        return summary.RegistryWrites == 0
            ? "系统设置已是最新，无需更改。"
            : $"已更新 {summary.RegistryWrites} 项系统设置，{summary.RegistryUnchanged} 项原本就是最新。";
    }

    /// <summary>
    /// 若安装目录内仍有 Keep Password 在运行：弹窗询问。确认则结束进程；取消则返回 false。
    /// </summary>
    private async Task<bool> EnsureNoRunningAppAsync(string installRoot, bool forcePrompt = false)
    {
        var running = InstallOperations.FindRunningProductProcesses(installRoot);
        if (running.Count == 0)
        {
            if (!forcePrompt)
            {
                return true;
            }

            return await ConfirmAsync(
                "文件被占用",
                "安装目录中的文件正被其它程序占用，但未识别到正在运行的 Keep Password。\n\n仍要重试安装吗？",
                "重试",
                "取消");
        }

        try
        {
            var names = string.Join("、", running.Select(p =>
            {
                try
                {
                    return p.ProcessName + " (PID " + p.Id + ")";
                }
                catch (Exception)
                {
                    return "Keep Password";
                }
            }).Distinct());

            return await ConfirmCloseRunningAsync(
                "退出 Keep Password 后继续安装？",
                "以下进程正在占用安装文件，请先保存未完成的修改。\n\n"
                + names
                + "\n\n选择“退出并继续”将关闭以上进程并继续安装。",
                running);
        }
        catch (Exception)
        {
            DisposeProcesses(running);
            throw;
        }
    }

    private static void DisposeProcesses(IEnumerable<Process> processes)
    {
        foreach (var process in processes)
        {
            try
            {
                process.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }

    private async Task<bool> ConfirmCloseRunningAsync(string title, string message, IReadOnlyList<Process> running)
    {
        var window = CreateConfirmWindow(title);
        var accepted = false;
        var busy = false;

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.Parse("#4A5568")),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var status = new TextBlock
        {
            Text = "",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse("#0B4F9C")),
            Margin = new Thickness(0, 0, 0, 16),
            IsVisible = false
        };
        var cancel = new Button { Content = "取消", MinWidth = 88, Padding = new Thickness(14, 8) };
        cancel.Classes.Add("ghost");
        var ok = new Button
        {
            Content = "退出并继续",
            MinWidth = 112,
            Padding = new Thickness(14, 8)
        };
        ok.Classes.Add("accent");

        void SetBusy(bool value)
        {
            busy = value;
            _closingProcesses = value;
            ok.IsEnabled = !value;
            cancel.IsEnabled = !value;
            InstallButton.IsEnabled = !value;
            status.IsVisible = value;
            status.Text = value ? "正在退出占用进程，请稍候…" : "";
        }

        cancel.Click += (_, _) =>
        {
            if (!busy)
            {
                window.Close();
            }
        };
        ok.Click += async (_, _) =>
        {
            if (busy)
            {
                return;
            }

            SetBusy(true);
            _pendingLogs.Enqueue($"正在退出占用进程（{running.Count} 个）…");
            try
            {
                await Task.Run(() => InstallOperations.CloseRunningProductProcesses(running));
                await Task.Delay(400);
                accepted = true;
                // 必须先解除 busy，否则 Closing 会因 busy 取消关闭，弹窗永久卡住。
                SetBusy(false);
                window.Close();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                status.IsVisible = true;
                status.Foreground = new SolidColorBrush(Color.Parse("#D14343"));
                status.Text = "退出失败：" + ex.Message;
                DisposeProcesses(running);
            }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancel, ok }
        };
        window.Content = CreateConfirmCard(titleBlock, new StackPanel { Children = { text, status } }, buttons);
        window.Closing += (_, e) =>
        {
            // 退出进行中禁止关掉弹窗；成功结束后 accepted=true 且已解除 busy，允许关闭。
            if (busy && !accepted)
            {
                e.Cancel = true;
            }
        };
        window.KeyDown += (_, e) =>
        {
            if (busy)
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };

        await ShowConfirmationAsync(window);
        _closingProcesses = false;
        if (!ProgressPage.IsVisible)
        {
            InstallButton.IsEnabled = true;
        }

        if (!accepted)
        {
            DisposeProcesses(running);
        }

        return accepted;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string okText, string cancelText)
    {
        var window = CreateConfirmWindow(title);
        var accepted = false;
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.Parse("#4A5568")),
            Margin = new Thickness(0, 0, 0, 20)
        };
        var cancel = new Button { Content = cancelText, MinWidth = 88, Padding = new Thickness(14, 8) };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) => window.Close();
        var ok = new Button { Content = okText, MinWidth = 88, Padding = new Thickness(14, 8) };
        ok.Classes.Add("accent");
        ok.Click += (_, _) =>
        {
            accepted = true;
            window.Close();
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancel, ok }
        };
        window.Content = CreateConfirmCard(titleBlock, text, buttons);
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                accepted = true;
                window.Close();
            }
        };

        await ShowConfirmationAsync(window);
        return accepted;
    }

    private async Task ShowConfirmationAsync(Window window)
    {
        DialogShade.IsVisible = true;
        Wizard.Effect = new BlurEffect { Radius = 2.5 };
        try { await window.ShowDialog(this); }
        finally
        {
            Wizard.Effect = null;
            DialogShade.IsVisible = false;
        }
    }

    private Window CreateConfirmWindow(string title) =>
        new()
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SystemDecorations = SystemDecorations.None,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Background = Brushes.Transparent
        };

    private static Border CreateConfirmCard(Control title, Control body, Control buttons) =>
        new()
        {
            Margin = new Thickness(18),
            Padding = new Thickness(24),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#F2F5FA")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(24),
            BoxShadow = BoxShadows.Parse("0 5 15 0 #26203858"),
            Child = new StackPanel
            {
                Children =
                {
                    title,
                    new ScrollViewer
                    {
                        MaxHeight = 250,
                        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                        Content = body
                    },
                    buttons
                }
            }
        };

    private void ShowPage(bool progress = false, bool finish = false)
    {
        WelcomePage.IsVisible = !progress && !finish;
        ProgressPage.IsVisible = progress;
        FinishPage.IsVisible = finish;
        StepTitle.Text = finish ? "3 / 3    安装结果" : progress ? "2 / 3    安装进度" : "1 / 3    安装选项";
        var active = new SolidColorBrush(Color.Parse("#2461EE"));
        var inactive = new SolidColorBrush(Color.Parse("#D7DEEA"));
        ProgressMark.Background = progress || finish ? active : inactive;
        FinishMark.Background = finish ? active : inactive;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_installSucceeded)
        {
            ScheduleCleanupUpdateCache();
        }

        if (_launchAfterClose is not { } exe)
        {
            return;
        }

        _launchAfterClose = null;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
        }
    }

    private void ScheduleCleanupUpdateCache()
    {
        string? processPath = null;
        try
        {
            processPath = Environment.ProcessPath;
        }
        catch (Exception)
        {
        }

        if (processPath is not null && UpdatePaths.IsUnderUpdateCache(processPath))
        {
            InstallOperations.ScheduleDeleteFile(processPath);
            var sha = processPath + ".sha256";
            if (File.Exists(sha))
            {
                InstallOperations.ScheduleDeleteFile(sha);
            }

            return;
        }

        var install = _installRoot ?? InstallOperations.FindExistingInstall()?.Directory;
        if (install is not null)
        {
            UpdatePaths.CleanupCache(install);
        }
    }

    private void StopFlush()
    {
        _flushTimer?.Stop();
        _flushTimer = null;
        FlushProgress();
    }

    private void FlushProgress()
    {
        double percent;
        string stage;
        lock (_progressLock)
        {
            percent = _percent;
            stage = _stage;
        }

        ProgressBar.Value = percent;
        PercentText.Text = (int)percent + "%";
        ProgressText.Text = stage;

        var appended = false;
        while (_pendingLogs.TryDequeue(out var line))
        {
            if (_logText.Length > 0)
            {
                _logText.Append('\n');
            }

            _logText.Append(line);
            appended = true;
        }

        if (appended)
        {
            LogText.Text = _logText.ToString();
            LogScroller.ScrollToEnd();
        }
    }

    private sealed class InstallReporter(MainWindow owner) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value)
        {
            lock (owner._progressLock)
            {
                owner._percent = Math.Max(owner._percent, value.Percent);
                owner._stage = value.Message;
            }

            if (!string.IsNullOrEmpty(value.Log))
            {
                owner._pendingLogs.Enqueue(value.Log);
            }
        }
    }

    private static Stream OpenVerifiedPayload(IProgress<InstallProgress> progress)
    {
        var payload = OpenPayload();
        var expected = ReadExpectedHash();
        if (string.IsNullOrWhiteSpace(expected))
        {
            payload.Dispose();
            throw new InvalidDataException("安装包缺少完整性校验值。");
        }

        var length = payload.CanSeek ? payload.Length : 0;
        var buffer = new MemoryStream(length > 0 ? (int)length : 0);
        var chunk = new byte[1024 * 1024];
        int read;
        while ((read = payload.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (length > 0)
            {
                progress.Report(new InstallProgress(3.0 * buffer.Length / length, "正在校验安装包…"));
            }
        }

        payload.Dispose();
        buffer.Position = 0;
        progress.Report(new InstallProgress(3, "正在校验安装包…", $"读取安装包 {buffer.Length / 1024.0 / 1024.0:0.0} MB，计算 SHA-256"));
        PayloadIntegrity.Verify(buffer, expected);
        buffer.Position = 0;
        return buffer;
    }

    private static Stream OpenPayload()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var stream = assembly.GetManifestResourceStream("KeepPassword.Setup.payload.zip");
        if (stream is not null)
        {
            return stream;
        }

        var beside = Path.Combine(AppContext.BaseDirectory, "payload.zip");
        if (File.Exists(beside))
        {
            return File.OpenRead(beside);
        }

        throw new FileNotFoundException("安装包缺少 payload.zip。请使用官方发布的安装程序。");
    }

    private static string? ReadExpectedHash()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var resource = assembly.GetManifestResourceStream("KeepPassword.Setup.payload.sha256");
        if (resource is not null)
        {
            using var reader = new StreamReader(resource);
            return reader.ReadToEnd();
        }

        var beside = Path.Combine(AppContext.BaseDirectory, "payload.sha256");
        return File.Exists(beside) ? File.ReadAllText(beside) : null;
    }
}
