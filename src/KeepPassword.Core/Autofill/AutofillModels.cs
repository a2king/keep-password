namespace KeepPassword.Core.Autofill;

public enum AutofillOrigin
{
    Browser,
    WindowsApplication,
    MacOsApplication,
    LinuxApplication
}

public sealed class AutofillRequest
{
    public string Operation { get; init; } = "discover";

    public AutofillOrigin Origin { get; init; }

    public string? Url { get; init; }

    public string? WindowTitle { get; init; }

    public string? TargetProcess { get; init; }

    public bool PasswordOnly { get; init; }

    public string? ClientToken { get; init; }

    public string? Browser { get; init; }

    public Guid? EntryId { get; init; }

    public Guid? AccountId { get; init; }

    public string? ShortKey { get; init; }

    public string? Username { get; init; }

    public string? Password { get; init; }

    public string? Space { get; init; }

    public string? IconPng { get; init; }
}

public sealed class AutofillCandidate
{
    public required Guid Id { get; init; }

    public required Guid AccountId { get; init; }

    public required string Name { get; init; }

    public int? RecentRank { get; set; }

    public bool HasTotp { get; init; }

    public required string Username { get; init; }

    public string AccountNote { get; init; } = "";

    public required string Domain { get; init; }

    public string KindName { get; init; } = "";

    public string? Website { get; init; }

    public string MatchMode { get; init; } = "";
}

public sealed class DetectedPasswordField
{
    public required string FieldKey { get; init; }

    public string WindowTitle { get; init; } = "";

    public int ProcessId { get; init; }

    public nint PasswordHandle { get; init; }

    public nint UsernameHandle { get; init; }

    public bool HasUsernameField { get; init; }

    public string ProcessName { get; init; } = "";

    public bool IsElevated { get; init; }
}

public sealed class AutofillDecision
{
    public required Guid EntryId { get; init; }

    public required Guid AccountId { get; init; }

    public string? ShortKey { get; init; }
}

public interface IAutofillPrompter
{
    Task<AutofillDecision?> PromptAsync(
        AutofillRequest request,
        IReadOnlyList<AutofillCandidate> matches,
        CancellationToken cancellationToken);
}

public interface IPasswordFieldDetector
{
    bool IsSupported { get; }

    IReadOnlyList<DetectedPasswordField> DetectForeground();
}

public interface ICredentialFiller
{
    bool IsSupported { get; }

    bool TryFill(DetectedPasswordField field, string username, string password);
}
