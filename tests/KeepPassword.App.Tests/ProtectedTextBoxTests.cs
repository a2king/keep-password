using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using KeepPassword.App.Views;

namespace KeepPassword.App.Tests;

public class ProtectedTextBoxTests
{
    [AvaloniaFact]
    public void UnlockInputKeepsLabelAndDoesNotPublishText()
    {
        var view = new UnlockView();
        var input = Assert.IsType<ProtectedTextBox>(view.FindControl<TextBox>("UnlockShortBox"));
        input.Text = "synthetic-secret";
        var peer = ControlAutomationPeer.CreatePeerForElement(input);
        Assert.NotNull(peer);
        Assert.Equal(AutomationControlType.Edit, peer.GetAutomationControlType());
        Assert.Equal(input.Watermark, peer.GetName());
        Assert.False(string.IsNullOrWhiteSpace(peer.GetName()));
        Assert.IsNotAssignableFrom<IValueProvider>(peer);
        Assert.Empty(peer.GetChildren()!);
        input.RevealPassword = true;
        Assert.Empty(peer.GetChildren()!);
        Assert.DoesNotContain(input.Text, peer.GetName());
    }
}
