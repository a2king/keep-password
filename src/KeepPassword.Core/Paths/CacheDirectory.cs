using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeepPassword.Core.Paths;

/// <summary>
/// 缓存目录可以改。配置文件放在固定位置，不跟缓存文件一起搬走。
/// </summary>
public static class CacheDirectory
{
    public const string SettingsFileName = "settings.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static string SettingsFile()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return SettingsFileFor(AppDataPaths.Current, home, roaming);
    }

    public static string SettingsFileFor(PlatformKind platform, string home, string? roamingAppData)
    {
        return platform switch
        {
            PlatformKind.Windows => Join('\\', Require(roamingAppData), AppDataPaths.FolderName, SettingsFileName),
            PlatformKind.MacOS => Join('/', Trim(home), "Library", "Preferences", AppDataPaths.FolderName, SettingsFileName),
            PlatformKind.Linux => Join('/', Trim(home), ".config", AppDataPaths.FolderName, SettingsFileName),
            _ => throw new ArgumentOutOfRangeException(nameof(platform))
        };
    }

    public static string Resolve(string settingsFile, string defaultDirectory)
    {
        if (!File.Exists(settingsFile))
        {
            return Normalize(defaultDirectory);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options);
            if (string.IsNullOrWhiteSpace(settings?.Directory))
            {
                return Normalize(defaultDirectory);
            }

            return Normalize(settings.Directory);
        }
        catch (JsonException)
        {
            return Normalize(defaultDirectory);
        }
    }

    public static string Switch(string settingsFile, string currentDirectory, string newDirectory)
    {
        if (string.IsNullOrWhiteSpace(newDirectory))
        {
            throw new ArgumentException("请填写缓存目录。", nameof(newDirectory));
        }

        var source = Normalize(currentDirectory);
        var destination = Normalize(newDirectory);
        if (Same(source, destination))
        {
            Write(settingsFile, destination);
            return destination;
        }

        if (IsInside(source, destination) || IsInside(destination, source))
        {
            throw new InvalidOperationException("新目录不能放在当前缓存目录里面，当前缓存目录也不能放在新目录里面。");
        }

        var settingsDirectory = Path.GetDirectoryName(Path.GetFullPath(settingsFile));
        if (!string.IsNullOrEmpty(settingsDirectory)
            && (Same(destination, Normalize(settingsDirectory)) || IsInside(destination, Path.GetFullPath(settingsFile))))
        {
            throw new InvalidOperationException("缓存目录不能使用配置文件所在的目录。");
        }

        Directory.CreateDirectory(destination);
        var entries = Directory.Exists(source)
            ? Directory.EnumerateFileSystemEntries(source).ToList()
            : [];
        foreach (var entry in entries)
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new InvalidOperationException("目标目录里已经有同名文件：" + Path.GetFileName(entry));
            }
        }

        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var entry in entries)
            {
                var target = Path.Combine(destination, Path.GetFileName(entry));
                MoveEntry(entry, target);
                moved.Add((entry, target));
            }

            Write(settingsFile, destination);
        }
        catch
        {
            foreach (var (from, to) in Enumerable.Reverse(moved))
            {
                try
                {
                    MoveEntry(to, from);
                }
                catch (IOException)
                {
                }
            }

            throw;
        }

        if (Directory.Exists(source))
        {
            try
            {
                Directory.Delete(source, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("缓存文件已转移到新目录，但旧目录未能完全清除：" + ex.Message, ex);
            }
        }

        return destination;
    }

    private static void MoveEntry(string source, string destination)
    {
        if (Directory.Exists(source))
        {
            Directory.CreateDirectory(destination);
            foreach (var child in Directory.EnumerateFileSystemEntries(source).ToList())
            {
                MoveEntry(child, Path.Combine(destination, Path.GetFileName(child)));
            }

            Directory.Delete(source, recursive: false);
            return;
        }

        try
        {
            File.Move(source, destination);
        }
        catch (IOException)
        {
            File.Copy(source, destination, overwrite: false);
            File.Delete(source);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (PlatformNotSupportedException)
                {
                }
            }
        }
    }

    public static string GetTheme(string settingsFile)
    {
        if (!File.Exists(settingsFile))
        {
            return "System";
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options);
            return settings?.Theme is "Light" or "Dark" ? settings.Theme : "System";
        }
        catch (JsonException)
        {
            return "System";
        }
    }

    public static void SetTheme(string settingsFile, string theme)
    {
        var folder = Path.GetDirectoryName(settingsFile);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        SettingsDto dto;
        try
        {
            dto = File.Exists(settingsFile)
                ? JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options) ?? new SettingsDto()
                : new SettingsDto();
        }
        catch
        {
            dto = new SettingsDto();
        }

        dto.Theme = theme is "Light" or "Dark" ? theme : "System";
        var json = JsonSerializer.Serialize(dto, Options);
        var temp = settingsFile + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, settingsFile, overwrite: true);
    }

    public static string GetMotionMode(string settingsFile)
    {
        if (!File.Exists(settingsFile))
        {
            return "Full";
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options);
            return settings?.MotionMode is "System" or "Reduced" ? settings.MotionMode : "Full";
        }
        catch (JsonException)
        {
            return "Full";
        }
    }

    public static void SetMotionMode(string settingsFile, string mode) =>
        Update(settingsFile, dto => dto.MotionMode = mode is "System" or "Reduced" ? mode : "Full");

    public static string? GetAutofillHotkey(string settingsFile)
    {
        if (!File.Exists(settingsFile))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options)?.AutofillHotkey;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void SetAutofillHotkey(string settingsFile, string hotkey) =>
        Update(settingsFile, dto => dto.AutofillHotkey = hotkey);

    public static IReadOnlyDictionary<string, string> GetShortcuts(string settingsFile)
    {
        try
        {
            if (File.Exists(settingsFile))
                return JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options)?.Shortcuts ?? new();
        }
        catch (JsonException) { }
        return new Dictionary<string, string>();
    }

    public static void SetShortcuts(string settingsFile, Dictionary<string, string> shortcuts) =>
        Update(settingsFile, dto => dto.Shortcuts = shortcuts);

    public static bool GetLockedQuickSearch(string settingsFile) =>
        ReadBool(settingsFile, dto => dto.LockedQuickSearch, defaultValue: true);

    public static void SetLockedQuickSearch(string settingsFile, bool enabled) =>
        Update(settingsFile, dto => dto.LockedQuickSearch = enabled);

    public static DesktopOptions GetDesktopOptions(string settingsFile)
    {
        try
        {
            if (File.Exists(settingsFile)
                && JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options)?.Desktop is { } options)
                return options;
        }
        catch (JsonException) { }
        return new DesktopOptions();
    }

    public static void SetDesktopOptions(string settingsFile, DesktopOptions options) =>
        Update(settingsFile, dto => dto.Desktop = options);

    public sealed record DesktopOptions
    {
        public bool HideToTray { get; init; } = true;
        public bool LockOnWorkstationLock { get; init; } = true;
        public bool LockOnSuspend { get; init; } = true;
        public int IdleMinutes { get; init; } = 5;
        public int ClipboardSeconds { get; init; } = 30;
        public int AfterQuickCopy { get; init; }
        public bool CompactList { get; init; }
        public int EntrySort { get; init; }
        public bool PrivateLockedSearch { get; init; }
    }

    /// <summary>未配置时默认不开启：全新安装不再悄悄加入开机启动，由用户在安装向导或设置里自己打开。</summary>
    public static bool GetLaunchAtStartup(string settingsFile) =>
        ReadBool(settingsFile, dto => dto.LaunchAtStartup, defaultValue: false);

    /// <summary>用户是否明确选择过；从未选择（旧版靠默认值自动登记的用户也算）返回 null，由调用方决定如何沿用。</summary>
    public static bool? TryGetLaunchAtStartup(string settingsFile)
    {
        if (!File.Exists(settingsFile))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options)?.LaunchAtStartup;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void SetLaunchAtStartup(string settingsFile, bool enabled) =>
        Update(settingsFile, dto => dto.LaunchAtStartup = enabled);

    /// <summary>未配置时默认开机（及带 --minimized 启动）时最小化到托盘。</summary>
    public static bool GetStartMinimized(string settingsFile) =>
        ReadBool(settingsFile, dto => dto.StartMinimized, defaultValue: true);

    public static void SetStartMinimized(string settingsFile, bool enabled) =>
        Update(settingsFile, dto => dto.StartMinimized = enabled);

    private static bool ReadBool(string settingsFile, Func<SettingsDto, bool?> read, bool defaultValue)
    {
        if (!File.Exists(settingsFile))
        {
            return defaultValue;
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options);
            return read(settings ?? new SettingsDto()) ?? defaultValue;
        }
        catch (JsonException)
        {
            return defaultValue;
        }
    }

    private static void Update(string settingsFile, Action<SettingsDto> change)
    {
        var folder = Path.GetDirectoryName(settingsFile);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        SettingsDto dto;
        try
        {
            dto = File.Exists(settingsFile)
                ? JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options) ?? new SettingsDto()
                : new SettingsDto();
        }
        catch (JsonException)
        {
            dto = new SettingsDto();
        }

        change(dto);
        var temp = settingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(dto, Options));
        File.Move(temp, settingsFile, overwrite: true);
    }

    private static void Write(string settingsFile, string directory)
    {
        var folder = Path.GetDirectoryName(settingsFile);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        SettingsDto dto;
        try
        {
            dto = File.Exists(settingsFile)
                ? JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsFile), Options) ?? new SettingsDto()
                : new SettingsDto();
        }
        catch
        {
            dto = new SettingsDto();
        }

        dto.Directory = directory;
        var json = JsonSerializer.Serialize(dto, Options);
        var temp = settingsFile + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, settingsFile, overwrite: true);
    }

    private static bool IsInside(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return relative != "."
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string Require(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("需要配置目录。", nameof(path));
        }

        return Trim(path);
    }

    private static string Trim(string path) => path.Trim().TrimEnd('\\', '/');

    private static string Join(char separator, params string[] parts) => string.Join(separator, parts);

    private sealed class SettingsDto
    {
        public string? Directory { get; set; }
        public string? Theme { get; set; }
        public string? MotionMode { get; set; }
        public string? AutofillHotkey { get; set; }
        public Dictionary<string, string>? Shortcuts { get; set; }
        public bool? LockedQuickSearch { get; set; }
        public DesktopOptions? Desktop { get; set; }
        public bool? LaunchAtStartup { get; set; }
        public bool? StartMinimized { get; set; }
    }
}
