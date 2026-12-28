using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KeepPassword.App.Services;
using KeepPassword.App.ViewModels;
using KeepPassword.App.Views;
using KeepPassword.App.Views.Details;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class DetailDrawerTests
{
    [AvaloniaFact]
    public async Task MacLastRowFitsAboveFooter()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var f = await DrawerFixture.CreateAsync(254, 12);
        foreach (var height in new[] { 800, 600, 828 })
        {
            f.Window.Height = height;
            f.Window.UpdateLayout();
            await f.NextFrameAsync();
            f.List.ScrollToEnd();
            await f.NextFrameAsync();
            await f.NextFrameAsync();
            var lastId = f.Window.View!.EntryRows[^1].Items[^1].Id;
            var last = f.List.GetVisualDescendants().OfType<Button>()
                .Single(card => card.Tag is Guid id && id == lastId && card.Classes.Contains("account-card"));
            var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), f.List)!.Value.Y;
            Assert.True(bottom <= f.List.Bounds.Height - 8,
                $"Last card bottom {bottom}, list {f.List.Bounds.Height}, offset {f.List.Offset}, extent {f.List.Extent}");
        }
    }

    [AvaloniaFact]
    public async Task ShareUsesSelectedAccountAndClosesOnLock()
    {
        using var f = await DrawerFixture.CreateAsync(customizeEntries: (first, _) =>
        {
            first.Accounts = [new() { Username = "alpha", Password = "test-a" }, new() { Username = "beta", Password = "test-b" }];
        });
        f.ClickEntry(f.First.Id);
        await f.WaitUntilAsync(() => f.IsOpen);
        f.Modern!.AccountsControl.GetVisualDescendants().OfType<KeepPassword.App.Controls.SegmentedControl>().Single().SelectedIndex = 1;
        f.Modern.Header.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "PART_Share")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.IsType<ShareWindow>(Assert.Single(f.Window.OwnedWindows));
        var preview = dialog.FindControl<TextBox>("Preview")!;
        Assert.Contains("beta", preview.Text);
        Assert.DoesNotContain("alpha", preview.Text);
        f.Window.ShowUnlockScreen();
        Assert.False(dialog.IsVisible);
        Assert.Empty(preview.Text!);
    }

    [AvaloniaTheory]
    [InlineData(VaultItemKind.Server, "ssh")]
    [InlineData(VaultItemKind.Server, "sftp")]
    [InlineData(VaultItemKind.Database, "redis")]
    [InlineData(VaultItemKind.Login, "https://account.microsoft.com")]
    [InlineData(VaultItemKind.Login, "https://sso.cnipa.gov.cn/am/")]
    public async Task DrawerUsesCardArtworkAndClearsItWhenClosed(VaultItemKind kind, string value)
    {
        using var fixture = await DrawerFixture.CreateAsync(customizeEntries: (first, _) =>
        {
            first.Kind = kind;
            if (kind == VaultItemKind.Login) first.Url = value;
            else
            {
                first.SetField(FieldKeys.Host, "server.example");
                first.SetField(kind == VaultItemKind.Server ? FieldKeys.Protocol : FieldKeys.Driver, value);
            }
        });
        var card = fixture.Window.View!.Entries.Single(e => e.Id == fixture.First.Id);
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        var header = fixture.Modern!.Header;
        var image = header.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "PART_Logo");
        var badge = header.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Badge");
        Assert.Same(card.Logo, image.Source);
        Assert.Equal(card.HasLogo ? "" : card.KindBadge, badge.Text);
        if (value.Contains("cnipa")) Assert.Equal("CN", badge.Text);
        else Assert.NotNull(image.Source);

        fixture.ClickClose();
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.Null(header.Logo);
        Assert.Empty(header.Badge);
    }

    [AvaloniaTheory]
    [InlineData(1040, 600)]
    [InlineData(1360, 800)]
    [InlineData(1920, 1080)]
    public async Task ExpandedFiltersKeepAccountListAndLockButtonAccessible(int width, int height)
    {
        using var fixture = await DrawerFixture.CreateAsync(120, 100);
        var window = fixture.Window;
        window.Width = width;
        window.Height = height;
        await fixture.WaitUntilAsync(() => window.ClientSize == new Size(width, height));
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        var page = window.FindControl<Grid>("ItemsPage")!;
        var gap = (page.Bounds.Height - 32) * 0.05;
        Assert.True(fixture.Scrim.IsVisible);
        Assert.InRange(fixture.Host.Bounds.Top - 32, gap - 1, gap + 1);
        Assert.InRange(page.Bounds.Height - fixture.Host.Bounds.Bottom, gap - 1, gap + 1);
        Assert.InRange(page.Bounds.Width - fixture.Host.Bounds.Right, 11, 13);
        Assert.True(fixture.Scroller.Bounds.Height > 160);
        var button = window.FindControl<Button>("VaultLockButton")!;
        var bottom = button.TranslatePoint(new Point(0, button.Bounds.Height), window)!.Value.Y;
        Assert.True(bottom <= height, $"Lock button bottom {bottom} exceeds height {height}");
        Assert.True(window.FindControl<TextBox>("SearchBox")!.Bounds.Width >= 220);
        foreach (var toggle in new[] { "KindFiltersToggleButton", "TagFiltersToggleButton" })
        {
            window.FindControl<Button>(toggle)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.True(fixture.List.Bounds.Height >= 160, $"Only {fixture.List.Bounds.Height} left after {toggle}");
        }
        var tags = window.FindControl<ScrollViewer>("TagViewport")!;
        Assert.True(tags.Extent.Height > tags.Viewport.Height);
        tags.ScrollToEnd();
        window.UpdateLayout();
        Assert.True(tags.Offset.Y > 0);
        window.FindControl<Button>("TagFiltersToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, tags.Offset.Y);
    }

    [AvaloniaFact]
    public async Task PersonalTemplatesSaveAndRemaskInTheDrawer()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        var window = fixture.Window;
        var view = window.View!;
        var menu = Assert.IsType<MenuFlyout>(window.FindControl<Button>("NewItemButton")!.Flyout);
        foreach (var kind in VaultItemKinds.All.Where(VaultItemKinds.IsPersonal))
        {
            var option = menu.Items.OfType<MenuItem>().Single(x => Equals(x.Tag, VaultItemKinds.Code(kind)));
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await fixture.WaitUntilAsync(() => fixture.IsOpen && view.IsNewItem && view.Kind == kind);
            view.Name = "个人资料" + kind;
            Assert.False(view.ShowAccounts);
            foreach (var field in view.PresetFields) field.Value = "test-private";
            Assert.Null(view.Save());
            Assert.All(view.PresetFields, f => { Assert.False(f.Revealed); Assert.Equal("test-private", f.Value); });
        }
        view.Search = "test-private";
        Assert.Empty(view.Entries);
        view.Search = "grzl";
        Assert.Equal(5, view.Entries.Count);
    }

    [AvaloniaFact]
    public async Task SwitchingFromUnsavedNewDatabase_PreservesDraftUntilDiscardIsConfirmed()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        var window = fixture.Window;
        var menu = Assert.IsType<MenuFlyout>(window.FindControl<Button>("NewItemButton")!.Flyout);
        var newDatabase = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "database"));
        newDatabase.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await fixture.WaitUntilAsync(() => fixture.IsOpen && window.View?.IsNewItem == true);
        var view = window.View!;
        view.Name = "Unsaved database";
        window.UpdateLayout();

        fixture.ClickEntry(fixture.First.Id);
        var dialog = Assert.Single(window.OwnedWindows);
        dialog.Close();
        await Task.Yield();
        Assert.True(view.IsNewItem);
        Assert.Equal("Unsaved database", view.Name);

        fixture.ClickEntry(fixture.First.Id);
        dialog = Assert.Single(window.OwnedWindows);
        dialog.UpdateLayout();
        dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "放弃修改"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await fixture.WaitUntilAsync(() => fixture.IsOpen && view.DetailId == fixture.First.Id);
        Assert.False(view.IsNewItem);
        Assert.Equal(fixture.First.Name, fixture.DisplayedTitle);
    }

    [AvaloniaFact]
    public async Task PreparingDrawerLeavesGridAndEditorIdle()
    {
        using var fixture = await DrawerFixture.CreateAsync(20, 5);
        var editor = fixture.Modern!;
        await fixture.WaitUntilAsync(() => editor.Header.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Name == "PART_CloseButton"));
        Assert.True(fixture.IsClosed);
        Assert.False(editor.IsVisible);
        Assert.False(editor.IsBoundTo(fixture.Window.View!));
        Assert.False(fixture.Window.View!.HasDetail);
        Assert.False(fixture.Window.View.IsDirty);
        Assert.Empty(editor.Header.Title);
        Assert.Null(fixture.EntryList.Effect);
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        Assert.Equal(fixture.First.Name, editor.Header.Title);
        Assert.Equal(2.5, Assert.IsType<Avalonia.Media.BlurEffect>(fixture.EntryList.Effect).Radius);
    }

    [AvaloniaFact]
    public async Task EntryAndCloseButtons_SlideFixedWidthDrawerInBothDirections()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        fixture.Window.Width = 1040;
        await fixture.WaitUntilAsync(() => fixture.Window.ClientSize.Width == 1040);
        var listWidthBefore = fixture.List.Bounds.Width;

        fixture.ClickEntry(fixture.First.Id);
        var opening = await fixture.IntermediateFrameAsync(opening: true);

        Assert.InRange(opening, 0.01, fixture.Panel.Width - 0.01);
        Assert.Equal(480, fixture.Host.Bounds.Width, precision: 1);
        Assert.Equal(480, fixture.Panel.Bounds.Width, precision: 1);
        Assert.True(fixture.Window.FindControl<Grid>("ItemsPage")!.ClipToBounds);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        Assert.Equal(listWidthBefore, fixture.List.Bounds.Width, precision: 1);
        Assert.True(Assert.IsType<Avalonia.Media.BlurEffect>(fixture.EntryList.Effect).Radius > 0);
        Assert.True(fixture.Window.View!.HasDetail);

        var scrimPoint = Assert.IsType<Point>(fixture.Scrim.TranslatePoint(new Point(40, 240), fixture.Window));
        Assert.NotSame(fixture.Scrim, fixture.Window.InputHitTest(scrimPoint));
        fixture.Window.MouseDown(scrimPoint, MouseButton.Left);
        fixture.Window.MouseUp(scrimPoint, MouseButton.Left);
        var closing = await fixture.IntermediateFrameAsync(opening: false);

        Assert.InRange(closing, 0.01, fixture.Panel.Width - 0.01);
        Assert.True(fixture.Window.View.HasDetail, "Keep the current fields until closing has finished.");
        Assert.Equal(480, fixture.Host.Bounds.Width, precision: 1);
        Assert.Equal(480, fixture.Panel.Bounds.Width, precision: 1);
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.False(fixture.Window.View.HasDetail);
        Assert.Null(fixture.EntryList.Effect);
        Assert.Equal(480, fixture.Host.Width);
        Assert.Equal(listWidthBefore, fixture.List.Bounds.Width, precision: 1);
    }

    [AvaloniaFact]
    public async Task OutsideClickDismissesBeforeAnotherCardCanOpen()
    {
        using var fixture = await DrawerFixture.CreateAsync(100);
        var rows = fixture.Window.View!.EntryRows;
        fixture.ClickEntry(fixture.First.Id);
        await fixture.IntermediateFrameAsync(true);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        Assert.True(fixture.List.IsHitTestVisible);
        Assert.Null(fixture.List.Clip);
        var button = fixture.List.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("account-card") && b.Tag is Guid id && id == fixture.Second.Id);
        var point = button.TranslatePoint(new Point(40, 20), fixture.Window)!.Value;
        var hit = fixture.Window.InputHitTest(point) as Visual;
        Assert.True(hit == button || hit?.GetVisualAncestors().Contains(button) == true,
            $"Hit {hit} at {point}, expected {button.Bounds}");
        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        Assert.Equal(fixture.First.Id, fixture.Window.View.DetailId);
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.False(fixture.Window.View.HasDetail);
        Assert.Same(rows, fixture.Window.View.EntryRows);

        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        await fixture.WaitUntilAsync(() => fixture.IsOpen && fixture.Window.View.DetailId == fixture.Second.Id);
        Assert.Equal(1, fixture.Scroller.Opacity);
        fixture.Window.Width = 1040;
        await fixture.WaitUntilAsync(() => fixture.Window.ClientSize.Width == 1040);
        Assert.True(fixture.IsOpen);
        Assert.Null(fixture.List.Clip);
        fixture.Window.Width = 1360;
        await fixture.WaitUntilAsync(() => fixture.Window.ClientSize.Width == 1360);
        Assert.True(fixture.IsOpen);
        Assert.Equal(fixture.Second.Id, fixture.Window.View.DetailId);
        fixture.ClickClose();
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.Null(fixture.List.Clip);
        Assert.True(fixture.List.IsHitTestVisible);
    }

    [AvaloniaTheory]
    [InlineData("SearchBox")]
    [InlineData("NewItemButton")]
    [InlineData("NavGenerator")]
    [InlineData("TagFiltersList")]
    public async Task OutsideControlsDismissDrawerWithoutActivating(string name)
    {
        using var fixture = await DrawerFixture.CreateAsync(12, 5);
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        var target = fixture.Window.FindControl<Control>(name)!;
        var point = target.TranslatePoint(new Point(20, 18), fixture.Window)!.Value;
        var clicks = 0;
        target.AddHandler(Button.ClickEvent, (_, _) => clicks++, RoutingStrategies.Bubble, true);
        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.Equal(0, clicks);
        Assert.True(fixture.List.IsEffectivelyVisible);
        Assert.False(target.IsKeyboardFocusWithin);
    }

    [AvaloniaFact]
    public async Task ManyEntriesAndTags_KeepListLayoutAndOpacityStableThroughDrawerMotion()
    {
        using var fixture = await DrawerFixture.CreateAsync(entryCount: 197, tagCount: 17);
        Assert.Equal(197, fixture.Window.View!.Entries.Count);
        Assert.Equal(18, fixture.Window.View.TagFilters.Count); // Includes the all-tags filter.
        Assert.InRange(fixture.List.GetVisualDescendants().OfType<Button>().Count(card => card.Classes.Contains("account-card")), 1, 196);

        var opening = await fixture.ObserveReflowAsync(
            () => fixture.ClickEntry(fixture.First.Id), () => fixture.IsOpen);

        Assert.Equal(0, opening.RowRebuilds);
        Assert.Equal(0, CountChanges(opening.TagHeights));
        Assert.Equal(0, CountChanges(opening.ListWidths));
        Assert.All(opening.ListOpacities, opacity => Assert.Equal(1, opacity));
        Assert.All(opening.TagHeights, height => Assert.Equal(48, height));
        Assert.All(opening.DrawerWidths, width => Assert.Equal(480, width, precision: 1));

        var closing = await fixture.ObserveReflowAsync(fixture.ClickClose, () => fixture.IsClosed);

        Assert.Equal(0, closing.RowRebuilds);
        Assert.Equal(0, CountChanges(closing.TagHeights));
        Assert.Equal(0, CountChanges(closing.ListWidths));
        Assert.All(closing.ListOpacities, opacity => Assert.Equal(1, opacity));
        Assert.All(closing.TagHeights, height => Assert.Equal(48, height));
        Assert.All(closing.DrawerWidths, width => Assert.Equal(480, width, precision: 1));
    }

    [AvaloniaFact]
    public async Task FilterIcons_ExpandIndependentlyAndStayExpandedDuringDrawerMotion()
    {
        using var fixture = await DrawerFixture.CreateAsync(entryCount: 197, tagCount: 17);
        var kinds = fixture.Window.FindControl<ItemsControl>("KindFiltersList")!;
        var kindToggle = fixture.Window.FindControl<Button>("KindFiltersToggleButton")!;
        var tagToggle = fixture.Window.FindControl<Button>("TagFiltersToggleButton")!;
        Assert.Equal(48, kinds.Height);
        Assert.Equal(48, fixture.TagFilters.Height);
        Assert.Empty(fixture.TagFilters.GetVisualDescendants().OfType<ScrollViewer>());

        tagToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(double.IsNaN(fixture.TagFilters.Height));
        Assert.True(fixture.TagFilters.Bounds.Height > 48);
        Assert.Equal(48, kinds.Height);
        Assert.True(fixture.Window.FindControl<PathIcon>("TagFiltersExpandedIcon")!.IsVisible);
        tagToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(48, fixture.TagFilters.Height);
        Assert.True(fixture.Window.FindControl<PathIcon>("TagFiltersCollapsedIcon")!.IsVisible);

        kindToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        tagToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(double.IsNaN(kinds.Height));
        Assert.True(double.IsNaN(fixture.TagFilters.Height));
        var listBounds = fixture.List.Bounds;
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        Assert.True(double.IsNaN(kinds.Height));
        Assert.True(double.IsNaN(fixture.TagFilters.Height));
        Assert.Equal(listBounds, fixture.List.Bounds);
        fixture.ClickClose();
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
        Assert.Equal(listBounds, fixture.List.Bounds);
    }

    [AvaloniaFact]
    public async Task DrawerOverlay_KeepsScrolledEntriesAtTheSameVisiblePosition()
    {
        using var fixture = await DrawerFixture.CreateAsync(entryCount: 197, tagCount: 17);
        fixture.List.Offset = new Vector(0, fixture.List.Extent.Height * 0.43);
        await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(80));
        var beforeOpening = fixture.FirstVisibleEntry();
        Assert.NotEqual(fixture.First.Id, beforeOpening.Id);
        Assert.True(fixture.List.Offset.Y > 0);

        fixture.ClickEntry(beforeOpening.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);

        Assert.True(fixture.Scrim.IsVisible);
        fixture.AssertEntryPosition(beforeOpening.Id, beforeOpening.Top);
        var beforeClosing = fixture.FirstVisibleEntry();
        fixture.ClickClose();
        await fixture.WaitUntilAsync(() => fixture.IsClosed);

        Assert.Equal(beforeOpening.Id, beforeClosing.Id);
        fixture.AssertEntryPosition(beforeClosing.Id, beforeClosing.Top);
    }

    [AvaloniaFact]
    public async Task SelectingAnotherEntryWhileClosing_ReversesWithoutClearingTheNewEntry()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        fixture.ClickClose();
        await fixture.IntermediateFrameAsync(opening: false);
        var positionBeforeReversal = fixture.DrawerOffset;

        fixture.ClickEntry(fixture.Second.Id);

        Assert.InRange(fixture.DrawerOffset, positionBeforeReversal - 0.01, positionBeforeReversal + 0.01);
        Assert.Equal(fixture.Second.Name, fixture.Window.View!.Name);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        // Give the superseded close continuation time to run as well.
        await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(350));
        Assert.True(fixture.Host.IsVisible);
        Assert.True(fixture.Window.View.HasDetail);
        Assert.Equal(fixture.Second.Name, fixture.Window.View.Name);
        Assert.Equal("second-test-password", Assert.Single(fixture.Window.View.Accounts).PasswordField.Value);
    }

    [AvaloniaFact]
    public async Task SwitchingOpenEntries_KeepsDetailAndListStationaryIncludingRapidReselection()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        var initial = fixture.CaptureDetailFrame();
        var frames = new List<DetailFrame>();
        var rowRebuilds = 0;
        var view = fixture.Window.View!;
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainViewModel.EntryRows))
            {
                rowRebuilds++;
            }
        }

        view.PropertyChanged += OnChanged;
        try
        {
            fixture.ClickEntry(fixture.Second.Id);
            Assert.Equal(fixture.Second.Name, view.Name);
            Assert.Equal("second-test-password", Assert.Single(view.Accounts).PasswordField.Value);
            frames.Add(fixture.CaptureDetailFrame());
            await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(45),
                () => frames.Add(fixture.CaptureDetailFrame()));

            // Reselect before the content transition has finished. Cancellation must
            // not move the whole form, nor let the previous selection win later.
            fixture.ClickEntry(fixture.First.Id);
            frames.Add(fixture.CaptureDetailFrame());
            await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(350),
                () => frames.Add(fixture.CaptureDetailFrame()));
        }
        finally
        {
            view.PropertyChanged -= OnChanged;
        }

        Assert.All(frames, frame =>
        {
            // Window-relative coordinates include every ancestor transform. Merely
            // checking Bounds or a particular RenderTransform type misses the shake.
            Assert.Equal(initial.ContentPosition.X, frame.ContentPosition.X, precision: 2);
            Assert.Equal(initial.ContentPosition.Y, frame.ContentPosition.Y, precision: 2);
            Assert.Equal(initial.ContentBounds, frame.ContentBounds);
            Assert.Equal(initial.HostPosition, frame.HostPosition);
            Assert.Equal(initial.HostBounds, frame.HostBounds);
            Assert.Equal(initial.DrawerOffset, frame.DrawerOffset, precision: 2);
            Assert.Equal(initial.ListWidth, frame.ListWidth, precision: 2);
            Assert.Equal(initial.TagHeight, frame.TagHeight, precision: 2);
        });
        Assert.Equal(0, rowRebuilds);
        Assert.True(fixture.IsOpen);
        Assert.True(view.HasDetail);
        Assert.Equal(fixture.First.Name, view.Name);
        Assert.Equal("first-test-password", Assert.Single(view.Accounts).PasswordField.Value);
    }

    [AvaloniaTheory]
    [InlineData(VaultItemKind.Login)]
    [InlineData(VaultItemKind.Cluster)]
    public async Task SwitchingShortAndLongTitles_KeepsScrollerAndLoadedEditorCardsStationary(VaultItemKind kind)
    {
        using var fixture = await DrawerFixture.CreateAsync(customizeEntries: (first, second) =>
        {
            first.Kind = second.Kind = kind;
            first.Name = "Short title";
            second.Name = "Long entry title for the production environment that would otherwise wrap across several lines in the detail header";
            if (kind == VaultItemKind.Cluster)
            {
                first.Nodes = [new ClusterNode { Name = "Test node", Host = "192.0.2.10", Port = "22" }];
                second.Nodes = [new ClusterNode { Name = "Test node", Host = "192.0.2.11", Port = "22" }];
            }
        });
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        var initial = fixture.CaptureEditorFrame();
        Assert.Equal(kind == VaultItemKind.Cluster, initial.NodePosition.HasValue);
        var frames = new List<EditorFrame>();

        foreach (var entry in new[] { fixture.Second, fixture.First })
        {
            fixture.ClickEntry(entry.Id);
            fixture.Window.UpdateLayout();
            Assert.Equal(entry.Name, fixture.DisplayedTitle);
            frames.Add(fixture.CaptureEditorFrame());
            await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(250),
                () => frames.Add(fixture.CaptureEditorFrame()));
        }

        Assert.All(frames, frame =>
        {
            // A longer heading must not push the scrolling form down. The actual
            // editor cards must also stay put when their replacement views attach.
            Assert.Equal(initial.ScrollerPosition, frame.ScrollerPosition);
            Assert.Equal(initial.ScrollerBounds, frame.ScrollerBounds);
            Assert.Equal(initial.TitleHeight, frame.TitleHeight, precision: 2);
            Assert.Equal(initial.AccountPosition, frame.AccountPosition);
            Assert.Equal(initial.AccountBounds, frame.AccountBounds);
            Assert.Equal(initial.NodePosition, frame.NodePosition);
            Assert.Equal(initial.NodeBounds, frame.NodeBounds);
        });
        Assert.Equal(fixture.First.Name, fixture.Window.View!.Name);
        Assert.Equal("first-test-password", Assert.Single(fixture.Window.View.Accounts).PasswordField.Value);
    }

    [AvaloniaFact]
    public async Task ClosingDrawer_InterceptsPointerHitsInItsRemainingVisibleArea()
    {
        using var fixture = await DrawerFixture.CreateAsync();
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);
        fixture.ClickClose();
        await fixture.IntermediateFrameAsync(opening: false);

        var visibleWidth = fixture.Host.Width + fixture.Host.Margin.Right - fixture.DrawerOffset;
        var localPoint = new Point(Math.Min(2, visibleWidth / 2), 200);
        var windowPoint = Assert.IsType<Point>(fixture.Host.TranslatePoint(localPoint, fixture.Window));
        Assert.True(new Rect(fixture.Window.ClientSize).Contains(windowPoint),
            "Hit test must target the part of the closing drawer still inside the window.");

        var hit = fixture.Window.InputHitTest(windowPoint);

        Assert.Same(fixture.Host, hit);
        await fixture.WaitUntilAsync(() => fixture.IsClosed);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockDuringDrawerMotion_HidesAndClearsImmediately(bool whileOpening)
    {
        using var fixture = await DrawerFixture.CreateAsync();
        fixture.ClickEntry(fixture.First.Id);
        if (!whileOpening)
        {
            await fixture.WaitUntilAsync(() => fixture.IsOpen);
            fixture.ClickClose();
        }
        await fixture.IntermediateFrameAsync(opening: whileOpening);
        var previousView = fixture.Window.View!;

        fixture.Window.ShowUnlockScreen();

        // These assertions are synchronous: secrecy must not depend on waiting for an animation.
        Assert.False(fixture.VaultRoot.IsVisible);
        Assert.False(fixture.Host.IsVisible);
        Assert.False(fixture.Scrim.IsVisible);
        Assert.Null(fixture.EntryList.Effect);
        Assert.Equal(480, fixture.Host.Width);
        Assert.True(fixture.DrawerOffset > fixture.Host.Width + fixture.Host.Margin.Right);
        Assert.Null(fixture.Window.View);
        Assert.False(previousView.HasDetail);
        Assert.Empty(previousView.Accounts);
        await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(350));
        Assert.False(fixture.Host.IsVisible);
        Assert.Equal(480, fixture.Host.Width);
        Assert.True(fixture.DrawerOffset > fixture.Host.Width + fixture.Host.Margin.Right);
        Assert.Null(fixture.Window.View);
    }

    private static int CountChanges(IReadOnlyList<double> values) =>
        values.Zip(values.Skip(1)).Count(pair => Math.Abs(pair.First - pair.Second) > 0.1);

    private sealed record ReflowObservation(
        int RowRebuilds, IReadOnlyList<double> TagHeights,
        IReadOnlyList<double> ListWidths, IReadOnlyList<double> ListOpacities, IReadOnlyList<double> DrawerWidths);

    private sealed record DetailFrame(
        Point ContentPosition, Rect ContentBounds, Point HostPosition, Rect HostBounds,
        double DrawerOffset, double ListWidth, double TagHeight);

    private sealed record EditorFrame(
        Point ScrollerPosition, Rect ScrollerBounds, double TitleHeight,
        Point AccountPosition, Rect AccountBounds, Point? NodePosition, Rect? NodeBounds);

    [AvaloniaFact]
    public async Task OpeningClusterEntry_StartsAtTheTopOfTheEditor()
    {
        using var fixture = await DrawerFixture.CreateAsync(customizeEntries: (first, second) =>
        {
            first.Kind = second.Kind = VaultItemKind.Cluster;
            first.Nodes = [new ClusterNode { Name = "graphd-1", Host = "192.0.2.10", Port = "9669" }];
            second.Nodes = [new ClusterNode { Name = "graphd-2", Host = "192.0.2.11", Port = "9669" }];
        });
        foreach (var entry in new[] { fixture.First, fixture.Second })
        {
            fixture.ClickEntry(entry.Id);
            await fixture.WaitUntilAsync(() => fixture.IsOpen);
            await fixture.ObserveFramesAsync(TimeSpan.FromMilliseconds(400));
            Assert.True(fixture.Scroller.Extent.Height > fixture.Scroller.Viewport.Height, "需要内容足够长才能复现下滚");
            Assert.Equal(0, fixture.Scroller.Offset.Y);
        }
    }

    [AvaloniaTheory]
    [InlineData(VaultItemKind.SshKey)]
    [InlineData(VaultItemKind.ApiCredential)]
    [InlineData(VaultItemKind.Cluster)]
    public async Task LegacyEditor_UsesTheSameFooter_UndoAndSaveGreyUntilEdited(VaultItemKind kind)
    {
        using var fixture = await DrawerFixture.CreateAsync(customizeEntries: (first, second) =>
        {
            first.Kind = second.Kind = kind;
            if (kind == VaultItemKind.Cluster)
            {
                first.Nodes = [new ClusterNode { Name = "Test node", Host = "192.0.2.10", Port = "22" }];
                second.Nodes = [new ClusterNode { Name = "Test node", Host = "192.0.2.11", Port = "22" }];
            }
            else
            {
                // SSH 密钥和 API 凭据没有账号列表，只有各自的必填字段。
                first.Accounts = [];
                second.Accounts = [];
                var key = kind == VaultItemKind.SshKey ? FieldKeys.PrivateKey : FieldKeys.ApiKey;
                first.Fields[key] = "test-only-secret-1";
                second.Fields[key] = "test-only-secret-2";
            }
        });
        Assert.Null(fixture.Modern);
        fixture.ClickEntry(fixture.First.Id);
        await fixture.WaitUntilAsync(() => fixture.IsOpen);

        // 头部与新版详情同一个控件、同样位置：类型图标 + 名称 + 类型标签，右上只有收藏和关闭。
        var header = fixture.LegacyHeader;
        Assert.True(header.IsEffectivelyVisible);
        Assert.Equal(fixture.First.Name, header.Title);
        Assert.Equal(VaultItemKinds.DisplayName(kind), header.KindLabel);
        Assert.Same(fixture.Window.View!.Entries.Single(e => e.Id == fixture.First.Id).Logo, header.Logo);
        var headerAt = header.TranslatePoint(default, fixture.Panel)!.Value;
        Assert.Equal(fixture.Panel.BorderThickness.Top, headerAt.Y, precision: 1);
        Assert.Equal(104, header.Bounds.Height, precision: 1);
        Assert.Equal(["PART_CloseButton", "PART_Favorite", "PART_LogoButton", "PART_Share", "PART_TitleButton"],
            header.GetVisualDescendants().OfType<Button>().Select(button => button.Name!).Order().ToArray());
        Assert.DoesNotContain(fixture.Panel.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("count-badge"));
        header.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_Favorite")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await fixture.WaitUntilAsync(() => header.IsFavorite);
        Assert.True(fixture.Window.View!.Favorite);

        var bar = fixture.Window.FindControl<KeepPassword.App.Controls.Details.SaveBar>("LegacyFooter")!;
        Assert.True(bar.IsEffectivelyVisible);
        var buttons = bar.GetVisualDescendants().OfType<Button>().ToDictionary(button => button.Name!);
        Assert.True(buttons["PART_Delete"].IsEnabled);
        Assert.False(buttons["PART_Cancel"].IsEnabled);
        Assert.False(buttons["PART_SaveButton"].IsEnabled);
        SaveBarLayout.AssertDeleteLeftUndoSaveRight(bar);
        // 与新版详情的底栏在面板里的位置、尺寸一致。
        var panelBar = bar.TranslatePoint(default, fixture.Panel)!.Value;
        var border = fixture.Panel.BorderThickness;
        Assert.Equal(border.Left, panelBar.X, precision: 1);
        Assert.Equal(fixture.Panel.Bounds.Width - border.Left - border.Right, bar.Bounds.Width, precision: 1);
        Assert.Equal(64, bar.Bounds.Height, precision: 1);
        var footerBottom = fixture.Panel.Bounds.Height - border.Bottom;
        Assert.InRange(panelBar.Y + bar.Bounds.Height, footerBottom - 1, footerBottom + 1);
        // 不再保留旧的「删除」「保存修改」按钮：这两个文字只出现在底栏里。
        // The inactive editor can have a materialized template after warm-up or a prior login.
        var inactive = fixture.Window.FindControl<DetailPanelView>("ModernDetail")!;
        Assert.False(inactive.IsVisible);
        Assert.False(inactive.IsBoundTo(fixture.Window.View!));
        var outside = fixture.Panel.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => !text.GetVisualAncestors().Any(parent => parent == bar || parent == inactive));
        Assert.DoesNotContain(outside, text => text.Text is "删除" or "保存修改" or "删除条目" or "撤销修改");

        var view = fixture.Window.View!;
        view.Name = "Edited name";
        fixture.Window.UpdateLayout();
        Assert.True(buttons["PART_Cancel"].IsEnabled);
        Assert.True(buttons["PART_SaveButton"].IsEnabled);

        buttons["PART_Cancel"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        fixture.Window.UpdateLayout();
        Assert.Equal(fixture.First.Name, view.Name);
        Assert.False(view.IsDirty);
        Assert.False(buttons["PART_Cancel"].IsEnabled);
        Assert.False(buttons["PART_SaveButton"].IsEnabled);
        Assert.True(view.HasDetail);

        view.Name = "Saved name";
        fixture.Window.UpdateLayout();
        buttons["PART_SaveButton"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await fixture.WaitUntilAsync(() => !buttons["PART_SaveButton"].IsEnabled);
        Assert.Equal("Saved name", view.Name);
        Assert.False(view.IsDirty);
        Assert.False(buttons["PART_Cancel"].IsEnabled);
    }

    [AvaloniaFact]
    public async Task EntryCards_ShowSpaceOnlyInAllSpacesView()
    {
        using var fixture = await DrawerFixture.CreateAsync(customizeEntries: (first, _) => first.Space = "工作");
        var view = fixture.Window.View!;
        fixture.Window.UpdateLayout();
        Assert.True(fixture.SpaceLabel(fixture.First.Id)?.IsEffectivelyVisible);
        Assert.False(fixture.SpaceLabel(fixture.Second.Id)?.IsEffectivelyVisible ?? false);

        view.SelectSpace("工作");
        fixture.Window.UpdateLayout();
        Assert.False(fixture.SpaceLabel(fixture.First.Id)?.IsEffectivelyVisible ?? false);

        view.SelectSpace(MainViewModel.AllKey);
        fixture.Window.UpdateLayout();
        Assert.True(fixture.SpaceLabel(fixture.First.Id)?.IsEffectivelyVisible);
    }

    private sealed class DrawerFixture : IDisposable
    {
        private readonly string _directory;
        private readonly VaultSession _session;

        private DrawerFixture(int entryCount, int tagCount, Action<VaultEntry, VaultEntry>? customizeEntries)
        {
            _directory = Path.Combine(Path.GetTempPath(), "keep-password-ui-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            var store = new VaultStore(KdfProfile.Fast);
            var location = new VaultLocation(Path.Combine(_directory, "settings.json"), _directory);
            _session = store.CreateSession(location.VaultFile, "UI test account", "test master password", "test short key");
            First = new VaultEntry
            {
                Name = "First test entry",
                Accounts = [new VaultAccount { Username = "first-user", Password = "first-test-password" }]
            };
            Second = new VaultEntry
            {
                Name = "Second test entry",
                Accounts = [new VaultAccount { Username = "second-user", Password = "second-test-password" }]
            };
            customizeEntries?.Invoke(First, Second);
            if (tagCount > 0)
            {
                First.Tags = ["Tag 00"];
                Second.Tags = ["Tag 01"];
            }
            _session.Upsert(First);
            _session.Upsert(Second);
            for (var index = 2; index < entryCount; index++)
            {
                _session.Upsert(new VaultEntry
                {
                    Name = $"Test entry {index:D3}",
                    Tags = tagCount > 0 ? [$"Tag {index % tagCount:D2}"] : [],
                    Accounts = [new VaultAccount { Username = $"user-{index:D3}", Password = "test-only-password" }]
                });
            }
            _session.Save();
            Window = new MainWindow(store, location, platformAutofillSupported: false)
            {
                Width = 1360,
                Height = 800
            };
            Window.Show();
            Window.ShowVault(_session);
            Host = Window.FindControl<Grid>("DetailHost")!;
            Panel = Window.FindControl<Border>("DetailPanel")!;
            Modern = First.Kind is VaultItemKind.Login or VaultItemKind.Server or VaultItemKind.Database
                ? Window.FindControl<DetailPanelView>("ModernDetail") : null;
            Content = (Control?)Modern ?? Window.FindControl<Grid>("DetailContent")!;
            Scroller = Modern?.Scroller ?? Window.FindControl<ScrollViewer>("DetailScroller")!;
            LegacyHeader = Window.FindControl<KeepPassword.App.Controls.Details.DetailHeader>("LegacyHeader")!;
            List = Window.FindControl<ScrollViewer>("AccountScroller")!;
            ListPane = Window.FindControl<Grid>("ItemsListPane")!;
            EntryList = Window.FindControl<Grid>("EntryList")!;
            Scrim = Window.FindControl<Border>("DetailScrim")!;
            TagFilters = Window.FindControl<ItemsControl>("TagFiltersList")!;
            VaultRoot = Window.FindControl<Grid>("VaultRoot")!;
        }

        public MainWindow Window { get; }
        public Grid Host { get; }
        public Border Panel { get; }
        public DetailPanelView? Modern { get; }
        public Control Content { get; }
        public ScrollViewer Scroller { get; }
        public KeepPassword.App.Controls.Details.DetailHeader LegacyHeader { get; }
        public string? DisplayedTitle => Modern?.Header.Title ?? LegacyHeader.Title;
        public ScrollViewer List { get; }
        public Grid ListPane { get; }
        public Grid EntryList { get; }
        public Border Scrim { get; }
        public ItemsControl TagFilters { get; }
        public Grid VaultRoot { get; }
        public VaultEntry First { get; }
        public VaultEntry Second { get; }
        public double DrawerOffset => Host.RenderTransform?.Value.M31 ?? 0;
        public bool IsOpen => Host.IsVisible && DrawerOffset == 0 &&
            Scrim.IsVisible && Scrim.Opacity == 1;
        public bool IsClosed => !Host.IsVisible && !Scrim.IsVisible && Scrim.Opacity == 0;

        public static async Task<DrawerFixture> CreateAsync(int entryCount = 2, int tagCount = 0,
            Action<VaultEntry, VaultEntry>? customizeEntries = null)
        {
            Assert.True(Motion.IsEnabled,
                "The isolated test app must use full motion even when Windows client-area animations are disabled.");
            var fixture = new DrawerFixture(entryCount, tagCount, customizeEntries);
            try
            {
                await fixture.WaitUntilAsync(() => fixture.VaultRoot.Opacity == 1 && fixture.List.Bounds.Width > 0);
                return fixture;
            }
            catch
            {
                fixture.Dispose();
                throw;
            }
        }

        public void ClickEntry(Guid id)
        {
            Window.UpdateLayout();
            var button = Window.GetVisualDescendants().OfType<Button>()
                .Single(control => control.Classes.Contains("account-card") && control.Tag is Guid tag && tag == id);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        public TextBlock? SpaceLabel(Guid id) =>
            Window.GetVisualDescendants().OfType<Button>()
                .Single(control => control.Classes.Contains("account-card") && control.Tag is Guid tag && tag == id)
                .GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(text => text.DataContext is EntryItemView item && text.Text == item.Space && item.Space.Length > 0);

        public void ClickClose()
        {
            // 两种编辑器共用同一个头部控件，关闭按钮相同。
            var header = Modern?.Header ?? LegacyHeader;
            var button = header.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "PART_CloseButton");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        public (Guid Id, double Top) FirstVisibleEntry()
        {
            var visible = List.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("account-card") && button.Tag is Guid)
                .Select(button => (Button: button, Position: button.TranslatePoint(default, List)))
                .Where(item => item.Position is { } point && point.Y + item.Button.Bounds.Height > 0
                    && point.Y < List.Viewport.Height)
                .OrderBy(item => item.Position!.Value.Y)
                .ThenBy(item => item.Position!.Value.X)
                .First();
            return ((Guid)visible.Button.Tag!, visible.Position!.Value.Y);
        }

        public void AssertEntryPosition(Guid id, double expectedTop)
        {
            var card = List.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("account-card") && button.Tag is Guid tag && tag == id);
            var point = Assert.IsType<Point>(card.TranslatePoint(default, List));
            Assert.InRange(point.Y, expectedTop - 1, expectedTop + 1);
            Assert.True(point.Y + card.Bounds.Height > 0 && point.Y < List.Viewport.Height,
                "The same entry should remain visible at the original scroll position.");
        }

        public DetailFrame CaptureDetailFrame() => new(
            Assert.IsType<Point>(Content.TranslatePoint(new Point(), Window)), Content.Bounds,
            Assert.IsType<Point>(Host.TranslatePoint(new Point(), Window)), Host.Bounds,
            DrawerOffset, List.Bounds.Width, TagFilters.Bounds.Height);

        public EditorFrame CaptureEditorFrame()
        {
            if (Modern is not null)
            {
                var section = Modern.AccountsControl;
                return new EditorFrame(
                    Assert.IsType<Point>(Scroller.TranslatePoint(default, Window)), Scroller.Bounds, Modern.Header.Bounds.Height,
                    Assert.IsType<Point>(section.TranslatePoint(default, Window)), section.Bounds, null, null);
            }
            // Locate each data template's outer card, excluding nested text box
            // borders that inherit the same editor view as their DataContext.
            var editorCards = Scroller.GetVisualDescendants().OfType<Border>()
                .Where(border => border.DataContext is AccountEditorView or NodeEditorView)
                .Where(border => !border.GetVisualAncestors().OfType<Border>()
                    .Any(parent => ReferenceEquals(parent.DataContext, border.DataContext)))
                .ToArray();
            var account = Assert.Single(editorCards.Where(card => card.DataContext is AccountEditorView));
            var node = editorCards.SingleOrDefault(card => card.DataContext is NodeEditorView);
            return new EditorFrame(
                Assert.IsType<Point>(Scroller.TranslatePoint(new Point(), Window)), Scroller.Bounds, LegacyHeader.Bounds.Height,
                Assert.IsType<Point>(account.TranslatePoint(new Point(), Window)), account.Bounds,
                node?.TranslatePoint(new Point(), Window), node?.Bounds);
        }

        public async Task<double> IntermediateFrameAsync(bool opening)
        {
            var positions = new List<double>();
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                await NextFrameAsync();
                var position = DrawerOffset;
                positions.Add(position);
                if (Host.IsVisible && position > 0.01 && position < Panel.Width - 0.01)
                {
                    return position;
                }
                if ((opening && position <= 0) || (!opening && position >= Panel.Width))
                {
                    break;
                }
            }
            Assert.Fail($"No intermediate slide frame while {(opening ? "opening" : "closing")}. Positions: {string.Join(", ", positions.Select(x => x.ToString("F1")))}");
            return 0;
        }

        public async Task<ReflowObservation> ObserveReflowAsync(Action action, Func<bool> completed)
        {
            var rowRebuilds = 0;
            var tagHeights = new List<double> { TagFilters.Bounds.Height };
            var listWidths = new List<double> { List.Bounds.Width };
            var listOpacities = new List<double> { ListPane.Opacity };
            var drawerWidths = new List<double>();
            var view = Window.View!;
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(MainViewModel.EntryRows))
                {
                    rowRebuilds++;
                }
            }

            view.PropertyChanged += OnChanged;
            try
            {
                action();
                await WaitUntilAsync(() =>
                {
                    tagHeights.Add(TagFilters.Bounds.Height);
                    listWidths.Add(List.Bounds.Width);
                    listOpacities.Add(ListPane.Opacity);
                    if (Host.IsVisible)
                    {
                        drawerWidths.Add(Host.Bounds.Width);
                    }
                    return completed();
                });
            }
            finally
            {
                view.PropertyChanged -= OnChanged;
            }

            return new ReflowObservation(rowRebuilds, tagHeights, listWidths, listOpacities, drawerWidths);
        }

        public async Task WaitUntilAsync(Func<bool> predicate)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                await NextFrameAsync();
                if (predicate())
                {
                    return;
                }
            } while (clock.Elapsed < TimeSpan.FromSeconds(3));
            Assert.Fail($"UI did not reach its expected state. Drawer X: {DrawerOffset:F1}; visible: {Host.IsVisible}; scrim opacity: {Scrim.Opacity:F2}.");
        }

        public async Task ObserveFramesAsync(TimeSpan duration, Action? observe = null)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                await NextFrameAsync();
                observe?.Invoke();
            } while (clock.Elapsed < duration);
        }

        public async Task NextFrameAsync()
        {
            await Task.Delay(15);
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.ShowUnlockScreen();
            Window.PrepareClose();
            Window.Close();
            _session.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
