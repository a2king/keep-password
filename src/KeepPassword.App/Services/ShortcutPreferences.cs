using Avalonia.Input;
using KeepPassword.Core.Autofill;
using KeepPassword.Core.Paths;

namespace KeepPassword.App.Services;

internal enum ShortcutAction
{
    QuickSearch, Autofill, Lock, ToggleWindow, Generator, Totp, Find, NewItem, Save
}

internal sealed record ShortcutDefinition(ShortcutAction Action, string Title, bool Global,
    AutofillHotkey? Default = null, string? Description = null);

internal static class ShortcutPreferences
{
    public static IReadOnlyList<ShortcutDefinition> Definitions { get; } = CreateDefinitions();

    private static IReadOnlyList<ShortcutDefinition> CreateDefinitions()
    {
        var command = OperatingSystem.IsMacOS() ? HotkeyModifiers.Win : HotkeyModifiers.Ctrl;
        return
        [
            new(ShortcutAction.QuickSearch, "快捷搜索", true, new(command | HotkeyModifiers.Alt, "Space"), "按一次打开，再按一次关闭"),
            new(ShortcutAction.Autofill, "程序自动填充", true, new(command | HotkeyModifiers.Alt, "K"), "先点击目标程序的密码框"),
            new(ShortcutAction.Lock, "锁定保险库", true),
            new(ShortcutAction.ToggleWindow, "显示或隐藏主窗口", true),
            new(ShortcutAction.Generator, "打开密码生成器", true),
            new(ShortcutAction.Totp, "打开验证码", true),
            new(ShortcutAction.Find, "搜索条目", false, new(command, "F")),
            new(ShortcutAction.NewItem, "新建条目", false, new(command, "N")),
            new(ShortcutAction.Save, "保存条目", false, new(command, "S"))
        ];
    }

    public static string Describe(AutofillHotkey? hotkey) => hotkey?.ToDisplayString() ?? "未设置";

    public static KeyModifiers CommandModifier =>
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private sealed record Registration(IDisposable Owner, Func<AutofillHotkey, bool> Register, Action Unregister)
    {
        public bool Active { get; set; }
    }

    private static Dictionary<ShortcutAction, AutofillHotkey?> _bindings =
        Definitions.ToDictionary(item => item.Action, item => item.Default);
    private static string? _settingsFile;
    private static readonly Dictionary<ShortcutAction, Registration> Registrations = [];
    internal static bool Capturing { get; private set; }
    public static bool LockedQuickSearch { get; private set; } = true;
    public static event Action? Changed;

    public static void Initialize(string? settingsFile = null)
    {
        var file = _settingsFile = settingsFile ?? CacheDirectory.SettingsFile();
        var saved = CacheDirectory.GetShortcuts(file);
        var legacyAutofill = CacheDirectory.GetAutofillHotkey(file);
        var used = new HashSet<AutofillHotkey>();
        _bindings = new Dictionary<ShortcutAction, AutofillHotkey?>();
        // Existing custom bindings take priority over defaults introduced by an upgrade.
        foreach (var item in Definitions.OrderByDescending(item => saved.ContainsKey(item.Action.ToString())
                     || (item.Action == ShortcutAction.Autofill && legacyAutofill is not null)))
        {
            if (!saved.TryGetValue(item.Action.ToString(), out var value))
                value = item.Action == ShortcutAction.Autofill ? legacyAutofill : null;
            var binding = value == "" ? null : AutofillHotkey.TryParse(value, out var parsed) ? parsed : item.Default;
            _bindings.Add(item.Action, binding is not null && used.Add(binding) ? binding : null);
        }
        LockedQuickSearch = CacheDirectory.GetLockedQuickSearch(file);
    }

    public static AutofillHotkey? Get(ShortcutAction action) => _bindings[action];

    public static bool Supports(ShortcutDefinition item) => !item.Global
        || Registrations.ContainsKey(item.Action) || UsesWindowFallback(item.Action);

    public static bool UsesWindowFallback(ShortcutAction action) =>
        action == ShortcutAction.QuickSearch && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());

    public static bool IsActive(ShortcutAction action) =>
        !Registrations.TryGetValue(action, out var registration) || registration.Active;

    public static void Attach(ShortcutAction action, IDisposable owner, Func<AutofillHotkey, bool> register,
        Action unregister)
    {
        var registration = new Registration(owner, register, unregister);
        Registrations.Add(action, registration);
        Register(registration, Get(action));
    }

    public static void DetachAll()
    {
        foreach (var registration in Registrations.Values)
            registration.Owner.Dispose();
        Registrations.Clear();
        Capturing = false;
    }

    public static void BeginCapture()
    {
        Capturing = true;
        foreach (var registration in Registrations.Values)
            registration.Unregister();
    }

    public static void EndCapture()
    {
        if (!Capturing) return;
        Capturing = false;
        foreach (var (action, registration) in Registrations)
            Register(registration, Get(action));
    }

    public static string? Set(ShortcutAction action, AutofillHotkey? hotkey)
    {
        if (OperatingSystem.IsMacOS() && hotkey is { Modifiers: HotkeyModifiers.Win, Key: "W" or "Q" or "H" or "M" })
        {
            EndCapture();
            return $"{hotkey.ToDisplayString()} 是 macOS 窗口快捷键，请更换组合。";
        }
        var next = new Dictionary<ShortcutAction, AutofillHotkey?>(_bindings) { [action] = hotkey };
        return Apply(next, action);
    }

    public static string? ResetDefaults() =>
        Apply(Definitions.ToDictionary(item => item.Action, item => item.Default));

    private static string? Apply(Dictionary<ShortcutAction, AutofillHotkey?> next, ShortcutAction? edited = null)
    {
        EndCapture();
        var used = new Dictionary<AutofillHotkey, string>();
        foreach (var definition in Definitions)
        {
            if (next[definition.Action] is not { } hotkey) continue;
            if (hotkey.Validate() is { } error) return error;
            if (!used.TryAdd(hotkey, definition.Title))
                return $"{hotkey} 已绑定「{used[hotkey]}」和「{definition.Title}」，请更换组合。";
        }

        var changed = Registrations.Where(pair => next[pair.Key] != Get(pair.Key)
            || (pair.Key == edited && next[pair.Key] is not null && !pair.Value.Active)).ToArray();
        foreach (var (_, registration) in changed) registration.Unregister();
        foreach (var (action, registration) in changed)
        {
            if (Register(registration, next[action])) continue;
            RestoreRegistrations(changed);
            return $"{next[action]} 无法注册，可能已被系统或其他程序占用。";
        }

        try
        {
            CacheDirectory.SetShortcuts(_settingsFile ?? CacheDirectory.SettingsFile(),
                next.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value?.ToString() ?? ""));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RestoreRegistrations(changed);
            return "快捷键设置未能保存。";
        }

        _bindings = next;
        Changed?.Invoke();
        return null;
    }

    private static void RestoreRegistrations(KeyValuePair<ShortcutAction, Registration>[] changed)
    {
        foreach (var (_, registration) in changed) registration.Unregister();
        foreach (var (action, registration) in changed) Register(registration, Get(action));
    }

    private static bool Register(Registration registration, AutofillHotkey? hotkey)
    {
        if (hotkey is null)
        {
            registration.Unregister();
            registration.Active = false;
            return true;
        }

        registration.Active = registration.Register(hotkey);
        return registration.Active;
    }

    public static void SetLockedQuickSearch(bool enabled)
    {
        CacheDirectory.SetLockedQuickSearch(_settingsFile ?? CacheDirectory.SettingsFile(), enabled);
        LockedQuickSearch = enabled;
        Changed?.Invoke();
    }

    public static AutofillHotkey? FromKey(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F12 => e.Key.ToString(),
            >= Key.D0 and <= Key.D9 => ((char)('0' + (e.Key - Key.D0))).ToString(),
            Key.Space => "Space",
            _ => null
        };
        if (key is null) return null;
        var modifiers = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= HotkeyModifiers.Ctrl;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= HotkeyModifiers.Alt;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= HotkeyModifiers.Win;
        return new(modifiers, key);
    }
}
