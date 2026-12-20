using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace KeepPassword.App.Views;

/// <summary>Preserve focus and field labels without publishing secrets as UI Automation values.</summary>
public sealed class ProtectedTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override AutomationPeer OnCreateAutomationPeer() => new ProtectedPeer(this);

    // TextBoxAutomationPeer exposes the underlying text even with PasswordChar set.
    // Exclude the text presenter too, including while the reveal button is held.
    private sealed class ProtectedPeer(ProtectedTextBox field) : ControlAutomationPeer(field)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
        protected override string GetNameCore() =>
            AutomationProperties.GetName(field) is { Length: > 0 } label ? label :
            field.Watermark is { Length: > 0 } hint ? hint : "受保护的输入框";
        protected override IReadOnlyList<AutomationPeer> GetChildrenCore() => [];
    }
}
