using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KeepPassword.App.Services;
using KeepPassword.Core.Paths;
using KeepPassword.Core.Sync;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Views;

internal sealed record ObjectBackupRestoreResult(VaultSession Session, string? RollbackPath = null);

internal sealed class ObjectBackupWindow : Window
{
    private static readonly string[] Providers = ["AWS S3", "阿里云 OSS", "腾讯云 COS", "自定义 S3"];
    private readonly ComboBox _provider = new() { ItemsSource = Providers, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _endpoint = new();
    private readonly TextBox _region = new();
    private readonly TextBox _bucket = new();
    private readonly TextBox _prefix = new() { Watermark = "可留空" };
    private readonly TextBox _access = new();
    private readonly TextBox _secret = Secret();
    private readonly TextBox _token = Secret();
    private readonly CheckBox _pathStyle = new() { Content = "使用路径式寻址" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly StackPanel _connectionForm = new() { Spacing = 8 };
    private readonly StackPanel _options = new() { Spacing = 8 };
    private readonly WrapPanel _footerButtons = new();
    private readonly List<Button> _operationButtons = [];
    private readonly CancellationTokenSource _cancel = new();
    private bool _busy;
    private bool _committing;

    private ObjectBackupWindow(string title, ObjectStorageConnection? connection)
    {
        Title = title;
        Width = 540;
        Height = 720;
        MinWidth = 400;
        MinHeight = 460;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _provider.SelectedIndex = (int)(connection?.Provider ?? ObjectStorageProvider.S3);
        _endpoint.Text = connection?.Endpoint;
        _region.Text = connection?.Region;
        _bucket.Text = connection?.Bucket;
        _prefix.Text = connection?.Prefix;
        _access.Text = connection?.AccessKey;
        _secret.Text = connection?.SecretKey;
        _token.Text = connection?.SessionToken;
        _pathStyle.IsChecked = connection?.PathStyle == true;
        _provider.SelectionChanged += (_, _) => UpdateProvider();
        UpdateProvider();

        _connectionForm.Children.Add(Field("服务商", _provider));
        _connectionForm.Children.Add(Field("Endpoint", _endpoint));
        _connectionForm.Children.Add(Field("Region", _region));
        _connectionForm.Children.Add(Field("Bucket", _bucket));
        _connectionForm.Children.Add(Field("存储前缀", _prefix));
        _connectionForm.Children.Add(Field("Access Key / Secret ID", _access));
        _connectionForm.Children.Add(Field("Secret Key", _secret));
        _connectionForm.Children.Add(Field("会话令牌（临时凭据选填）", _token));
        _connectionForm.Children.Add(_pathStyle);

        var header = new TextBlock { Text = title, Classes = { "h2" } };
        var grid = new Grid { Margin = new Thickness(22, 20), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(header);
        var form = new StackPanel
        {
            Margin = new Thickness(0, 0, 18, 10),
            Spacing = 12,
            Children = { _connectionForm, _options }
        };
        var scroll = new ScrollViewer
        {
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false,
            Content = form
        };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        _status.IsVisible = false;
        _status.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
                _status.IsVisible = !string.IsNullOrEmpty(_status.Text);
        };
        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0),
            Child = new StackPanel { Spacing = 8, Children = { _status, _footerButtons } }
        };
        footer.Bind(Border.BorderBrushProperty, footer.GetResourceObservable("Kp.Border"));
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);
        Content = grid;
        Closing += (_, e) => e.Cancel |= _committing;
        Closed += (_, _) =>
        {
            _cancel.Cancel();
            _cancel.Dispose();
            _access.Clear();
            _secret.Clear();
            _token.Clear();
        };
    }

    public static Task ConfigureAsync(Window owner, VaultSession session, ObjectBackupCoordinator coordinator)
    {
        var profile = coordinator.Profile;
        var window = new ObjectBackupWindow("配置对象存储备份", profile?.Connection);
        window.BuildBackupForm(session, coordinator, profile);
        return window.ShowDialog(owner);
    }

    public static Task<ObjectBackupRestoreResult?> RestoreAsync(Window owner, VaultStore store, string? path,
        ObjectStorageConnection? connection = null, Action<bool>? pauseWatcher = null, VaultSession? existing = null)
    {
        var window = new ObjectBackupWindow("从对象存储恢复", connection);
        window.BuildRestoreForm(store, path, pauseWatcher, existing);
        return window.ShowDialog<ObjectBackupRestoreResult?>(owner);
    }

    private void BuildBackupForm(VaultSession session, ObjectBackupCoordinator coordinator, ObjectBackupProfile? profile)
    {
        var data = new CheckBox { Content = "加密数据文件", IsChecked = true, IsEnabled = false };
        var includeKey = new CheckBox { Content = "同时备份密钥文件", IsChecked = profile?.Key is not null };
        var automatic = new CheckBox { Content = "保存后自动备份", IsChecked = profile?.Automatic == true };
        var passphrase = Secret();
        var confirm = Secret();
        var passphraseForm = new StackPanel { Spacing = 8 };
        passphraseForm.Children.Add(new TextBlock
        {
            Text = "备份口令用于在另一台设备解密备份中的密钥。请妥善保存口令。",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" }
        });
        passphraseForm.Children.Add(Field("备份口令（至少 12 个字符）", passphrase));
        passphraseForm.Children.Add(Field("确认备份口令", confirm));
        passphrase.Watermark = profile?.Key is not null && profile.Key.KeyId == session.EncryptionKeyId
            ? "留空沿用当前的备份口令"
            : "设置独立的备份口令";
        passphraseForm.IsVisible = includeKey.IsChecked == true;
        includeKey.IsCheckedChanged += (_, _) => passphraseForm.IsVisible = includeKey.IsChecked == true;
        Closed += (_, _) => { passphrase.Clear(); confirm.Clear(); };

        var test = Action("测试读取", async ct =>
        {
            await new ObjectStorageClient(ReadConnection()).ListAsync(ct, testOnly: true);
            _status.Text = "连接成功，可以列出此位置的备份。保存后可点「立即备份」验证写入。";
        });
        var save = Action("保存配置", async ct =>
        {
            var connection = ReadConnection();
            BackupKeyEnvelope? key = null;
            if (includeKey.IsChecked == true)
            {
                if (string.IsNullOrEmpty(passphrase.Text) && string.IsNullOrEmpty(confirm.Text) &&
                    profile?.Key is { } previous && previous.KeyId == session.EncryptionKeyId)
                {
                    key = previous;
                }
                else
                {
                    if (passphrase.Text != confirm.Text)
                        throw new ArgumentException("两次输入的备份口令不一致。");
                    var secret = passphrase.Text ?? "";
                    key = await Task.Run(() => ObjectBackup.ProtectKey(session, secret), ct);
                }
            }
            ct.ThrowIfCancellationRequested();
            var saved = new ObjectBackupProfile(connection, key, automatic.IsChecked == true);
            if (profile is not null && profile.Connection == connection && profile.Key == key)
                saved = profile with { Automatic = saved.Automatic };
            coordinator.Save(saved);
            Close();
        }, "accent");

        foreach (var control in new Control[] { data, includeKey, passphraseForm, automatic })
            _options.Children.Add(control);
        if (OperatingSystem.IsMacOS())
        {
            var modeHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
            void UpdateMode()
            {
                modeHint.IsVisible = _provider.SelectedIndex == (int)ObjectStorageProvider.Oss;
                modeHint.Text = (includeKey.IsChecked == true
                    ? "数据和密钥保存在同一个备份中。恢复时只需该版本的备份口令，无需 .kpkey。"
                    : "当前仅备份数据。要使用口令恢复，请勾选「同时备份密钥文件」并创建新备份。")
                    + "\nOSS 元数据会记录平台、密钥编号和条目数。首次自动备份会跳过空库。";
            }
            _provider.SelectionChanged += (_, _) =>
            {
                if (profile is null && _provider.SelectedIndex == (int)ObjectStorageProvider.Oss)
                    includeKey.IsChecked = true;
                UpdateMode();
            };
            includeKey.IsCheckedChanged += (_, _) => UpdateMode();
            UpdateMode();
            _options.Children.Insert(_options.Children.IndexOf(automatic), modeHint);
        }
        AddFooterButtons(test, save, CancelButton());
    }

    private void BuildRestoreForm(VaultStore store, string? path, Action<bool>? pauseWatcher, VaultSession? existing)
    {
        var versions = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var passphrase = Secret();
        var keyFileLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        var useFile = new CheckBox { Content = "改用匹配的 .kpkey 密钥文件恢复", IsVisible = false };
        string? keyFilePath = null;
        string? selectedKeyId = null;
        BackupSummary? summary = null;
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        void UpdateHint()
        {
            hint.IsVisible = versions.SelectedItem is not null;
            hint.Text = summary is null ? "来源、密钥编号和条目数未知。旧备份仍可下载验证。" :
                summary + (summary.Count == 0 ? " · 空库，请确认版本" : "");
            if (versions.SelectedItem is ObjectBackupVersion { HasKey: true } && useFile.IsChecked != true)
                hint.Text += "\n输入创建该版本时设置的独立备份口令，无需密钥文件。";
            if (summary is not null && selectedKeyId is not null && selectedKeyId != summary.KeyId)
                hint.Text += $"\n所选密钥 {selectedKeyId} 与版本标注不符，请核对版本。最终以文件验证为准。";
        }
        var keyFile = new Button { Content = "选择密钥文件…", Classes = { "soft" } };
        keyFile.Click += async (_, _) =>
        {
            try
            {
                var selected = await SafeStoragePickers.PickOpenFileAsync(this, "选择加密密钥文件", [EncryptionKeyDialog.KeyFileType], pauseWatcher);
                if (selected is not null)
                {
                    if (OperatingSystem.IsMacOS())
                    {
                        keyFilePath = null;
                        selectedKeyId = null;
                        keyFileLabel.Text = "";
                        UpdateHint();
                        selectedKeyId = VaultKeyFile.IdOf(VaultKeyFile.Read(selected));
                    }
                    keyFilePath = selected;
                    keyFileLabel.Text = System.IO.Path.GetFileName(selected);
                    if (OperatingSystem.IsMacOS())
                    {
                        keyFileLabel.Text += $" · {selectedKeyId}";
                        UpdateHint();
                    }
                }
            }
            catch (Exception ex) when (ObjectBackupCoordinator.IsExpected(ex))
            {
                _status.Text = ObjectBackupCoordinator.DescribeError(ex);
            }
        };
        var passphraseField = Field("备份口令", passphrase);
        var keyFileField = new StackPanel { Spacing = 4, Children = { keyFile, keyFileLabel } };
        useFile.IsCheckedChanged += (_, _) =>
        {
            passphrase.Clear();
            keyFilePath = selectedKeyId = null;
            keyFileLabel.Text = "";
            passphraseField.IsVisible = useFile.IsChecked != true;
            keyFileField.IsVisible = !passphraseField.IsVisible;
            UpdateHint();
        };
        if (OperatingSystem.IsMacOS()) passphraseField.IsVisible = keyFileField.IsVisible = false;
        var shortKey = Secret();
        var confirm = Secret();
        AsciiInput.SetIsEnabled(shortKey, true);
        AsciiInput.SetIsEnabled(confirm, true);
        Closed += (_, _) => { passphrase.Clear(); shortKey.Clear(); confirm.Clear(); keyFilePath = null; };
        var versionForm = new StackPanel { IsVisible = false, Spacing = 8 };
        var newShortKeyForm = new StackPanel
        {
            Spacing = 8,
            Children = { Field("本机短密钥", shortKey), Field("确认本机短密钥", confirm) }
        };
        var replace = new CheckBox { Content = "覆盖当前保险库", IsVisible = existing is not null };
        ObjectStorageConnection? listedConnection = null;
        var load = Action("列出备份版本", async ct =>
        {
            versionForm.IsVisible = false;
            listedConnection = null;
            versions.ItemsSource = null;
            var connection = ReadConnection();
            var client = new ObjectStorageClient(connection);
            var items = (await client.ListAsync(ct)).ToArray();
            var macOss = OperatingSystem.IsMacOS() && connection.Provider == ObjectStorageProvider.Oss;
            if (macOss)
            {
                // Bound metadata requests even for buckets with thousands of snapshots.
                await Task.WhenAll(Enumerable.Range(0, Math.Min(12, items.Length)).Select(async i =>
                    items[i] = await client.DescribeAsync(items[i], ct)));
            }
            ct.ThrowIfCancellationRequested();
            listedConnection = connection;
            versions.ItemsSource = items;
            if (items.Length == 0)
            {
                _status.Text = "此位置还没有可恢复的备份。";
                return;
            }
            if (OperatingSystem.IsMacOS()) versions.PlaceholderText = macOss ? "请选择要恢复的备份版本" : null;
            versions.SelectedIndex = macOss ? -1 : 0;
            hint.IsVisible = false;
            versionForm.IsVisible = true;
            _status.Text = $"找到 {items.Length} 个备份版本。";
            Dispatcher.UIThread.Post(() => versions.BringIntoView(), DispatcherPriority.Loaded);
        });
        versions.SelectionChanged += async (_, _) =>
        {
            useFile.IsChecked = false;
            useFile.IsVisible = OperatingSystem.IsMacOS() && listedConnection?.Provider == ObjectStorageProvider.Oss &&
                versions.SelectedItem is ObjectBackupVersion { HasKey: true };
            passphrase.Clear();
            keyFilePath = null;
            keyFileLabel.Text = "";
            passphraseField.IsVisible = versions.SelectedItem is ObjectBackupVersion { HasKey: true };
            keyFileField.IsVisible = versions.SelectedItem is ObjectBackupVersion { HasKey: false };
            selectedKeyId = null;
            if (!OperatingSystem.IsMacOS() || listedConnection?.Provider != ObjectStorageProvider.Oss ||
                versions.SelectedItem is not ObjectBackupVersion chosen) return;
            summary = chosen.Summary;
            UpdateHint();
            if (versions.SelectedIndex >= 12 && summary is null)
            {
                try
                {
                    var info = await new ObjectStorageClient(listedConnection).DescribeAsync(chosen, _cancel.Token);
                    if (!ReferenceEquals(versions.SelectedItem, chosen)) return;
                    summary = info.Summary;
                    UpdateHint();
                }
                catch (OperationCanceledException) { }
            }
        };
        var restore = Action(existing is null ? "恢复并解锁" : "恢复到其他目录…", async ct =>
        {
            if (OperatingSystem.IsMacOS() && versions.SelectedItem is null)
                throw new ArgumentException("请先选择要恢复的备份版本。");
            if (versions.SelectedItem is not ObjectBackupVersion version || listedConnection != ReadConnection())
                throw new ArgumentException("请重新列出并选择备份版本。");
            var replacing = replace.IsChecked == true && existing is not null;
            var shortSecret = shortKey.Text ?? "";
            if (!replacing && (shortSecret.Length == 0 || shortSecret != confirm.Text))
                throw new ArgumentException("请设置本机短密钥，并确认两次输入一致。");
            var backupSecret = passphrase.Text ?? "";
            var usePassword = version.HasKey && !(useFile.IsVisible && useFile.IsChecked == true);
            if (usePassword && string.IsNullOrEmpty(backupSecret))
                throw new ArgumentException("请输入备份口令。");
            var localKey = usePassword ? null : VaultKeyFile.Read(keyFilePath ??
                throw new ArgumentException("请选择对应的 .kpkey 文件。"));
            byte[]? bytes = null;
            var verified = "";
            if (OperatingSystem.IsMacOS() && listedConnection!.Provider == ObjectStorageProvider.Oss)
            {
                _status.Text = "正在验证密钥和备份内容…";
                bytes = await new ObjectStorageClient(listedConnection).DownloadAsync(version, ct);
                try
                {
                    var preview = await Task.Run(() => ObjectBackup.Preview(version.Name, bytes, backupSecret, localKey), ct);
                    ct.ThrowIfCancellationRequested();
                    verified = $"已验证密钥 {preview.KeyId}，共 {preview.Count} 条记录。" +
                        (preview.Count == 0 ? "这是空库备份！" : "") + "\n";
                }
                catch (CredentialRejectedException) when (localKey is not null)
                {
                    throw new CredentialRejectedException($"密钥 {VaultKeyFile.IdOf(localKey)} 无法验证该版本。请确认来源设备和备份时间，或检查备份是否损坏。");
                }
                if (!replacing && !await Dialogs.ConfirmAsync(this, "备份验证通过", verified + "继续恢复到新目录？", "继续"))
                {
                    _status.Text = "已取消恢复。";
                    return;
                }
                ct.ThrowIfCancellationRequested();
            }
            var target = path;
            if (replacing)
            {
                if (!await Dialogs.ConfirmDangerAsync(this, "替换当前保险库",
                    verified + "当前保险库会先保留一份本地加密备份，再用所选版本替换数据。", "替换并恢复"))
                {
                    if (OperatingSystem.IsMacOS()) _status.Text = "已取消恢复。";
                    return;
                }
                ct.ThrowIfCancellationRequested();
            }
            else if (target is null)
            {
                var folder = await SafeStoragePickers.PickFolderAsync(this, "选择恢复保险库的目录", pauseWatcher);
                ct.ThrowIfCancellationRequested();
                if (folder is null)
                    return;
                target = System.IO.Path.Combine(folder, AppDataPaths.VaultFileName);
            }
            if (!replacing && File.Exists(target))
                throw new InvalidOperationException("目标位置已有保险库，请选择其他目录。");

            _status.Text = bytes is null ? "正在下载并验证所选版本…" : "正在恢复所选版本…";
            bytes ??= await new ObjectStorageClient(listedConnection!).DownloadAsync(version, ct);
            ct.ThrowIfCancellationRequested();
            _committing = true;
            ObjectBackupRestoreResult restored;
            try
            {
                restored = await Task.Run(() => replacing
                    ? new ObjectBackupRestoreResult(existing!, ObjectBackup.RestoreInto(existing!, version.Name, bytes, backupSecret, localKey))
                    : new ObjectBackupRestoreResult(ObjectBackup.Restore(store, target!, shortSecret, version.Name, bytes, backupSecret, localKey)), ct);
            }
            finally
            {
                _committing = false;
            }
            Close(restored);
        }, "accent");
        restore.IsVisible = false;
        versionForm.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                restore.IsVisible = versionForm.IsVisible;
        };
        replace.IsCheckedChanged += (_, _) =>
        {
            var replacing = replace.IsChecked == true;
            newShortKeyForm.IsVisible = !replacing;
            restore.Content = replacing ? "替换当前保险库…" : "恢复到其他目录…";
        };
        versionForm.Children.Add(Field("历史版本", versions));
        if (OperatingSystem.IsMacOS()) versionForm.Children.Add(hint);
        if (OperatingSystem.IsMacOS()) versionForm.Children.Add(useFile);
        versionForm.Children.Add(passphraseField);
        versionForm.Children.Add(keyFileField);
        versionForm.Children.Add(replace);
        versionForm.Children.Add(newShortKeyForm);
        _options.Children.Add(versionForm);
        AddFooterButtons(load, restore, CancelButton());
    }

    private void UpdateProvider()
    {
        var provider = (ObjectStorageProvider)_provider.SelectedIndex;
        _region.Watermark = provider switch
        {
            ObjectStorageProvider.Oss => "例如 cn-hangzhou",
            ObjectStorageProvider.Cos => "例如 ap-guangzhou",
            _ => "例如 us-east-1"
        };
        _endpoint.Watermark = provider == ObjectStorageProvider.CustomS3 ? "https://s3.example.com" : "留空时根据 Region 自动填写";
        _pathStyle.IsVisible = provider is ObjectStorageProvider.S3 or ObjectStorageProvider.CustomS3;
    }

    private ObjectStorageConnection ReadConnection()
    {
        var provider = (ObjectStorageProvider)_provider.SelectedIndex;
        var region = _region.Text?.Trim() ?? "";
        var endpoint = _endpoint.Text?.Trim();
        if (string.IsNullOrEmpty(endpoint))
        {
            endpoint = provider switch
            {
                ObjectStorageProvider.S3 => $"https://s3.{region}.amazonaws.com",
                ObjectStorageProvider.Oss => $"https://oss-{region}.aliyuncs.com",
                ObjectStorageProvider.Cos => $"https://cos.{region}.myqcloud.com",
                _ => ""
            };
        }
        var connection = new ObjectStorageConnection(provider, endpoint, region, _bucket.Text?.Trim() ?? "",
            _prefix.Text?.Trim().Trim('/') ?? "", _access.Text?.Trim() ?? "", _secret.Text?.Trim() ?? "",
            _token.Text?.Trim() ?? "", _pathStyle.IsChecked == true);
        ObjectStorageClient.CheckConnection(connection);
        return connection;
    }

    private Button Action(string title, Func<CancellationToken, Task> action, string style = "soft")
    {
        var button = new Button { Content = title, Classes = { style } };
        _operationButtons.Add(button);
        button.Click += async (_, _) =>
        {
            if (_busy)
                return;
            var ct = _cancel.Token;
            _busy = true;
            _connectionForm.IsEnabled = false;
            _options.IsEnabled = false;
            foreach (var operation in _operationButtons)
                operation.IsEnabled = false;
            _status.Text = "正在处理…";
            try
            {
                await action(ct);
            }
            catch (Exception ex) when (ObjectBackupCoordinator.IsExpected(ex))
            {
                if (!ct.IsCancellationRequested)
                    _status.Text = ObjectBackupCoordinator.DescribeError(ex);
            }
            finally
            {
                _busy = false;
                _connectionForm.IsEnabled = true;
                _options.IsEnabled = true;
                foreach (var operation in _operationButtons)
                    operation.IsEnabled = true;
            }
        };
        return button;
    }

    private Button CancelButton()
    {
        var button = new Button { Content = "关闭", Classes = { "soft" } };
        button.Click += (_, _) => Close();
        return button;
    }

    private void AddFooterButtons(params Button[] buttons)
    {
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 4);
            _footerButtons.Children.Add(button);
        }
    }

    private static StackPanel Field(string label, Control input) => new()
    {
        Spacing = 3,
        Children = { new TextBlock { Text = label, Classes = { "muted" } }, input }
    };

    private static TextBox Secret() => new ProtectedTextBox { PasswordChar = '•', MaxLength = 8192 };
}
