using InterlinedList.Api.Auth;
using InterlinedList.App.Services;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace InterlinedList.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860));

        BuildNavigation();
        var navigation = App.Services.GetRequiredService<FrameNavigationService>();
        navigation.Attach(ContentFrame);
        navigation.Navigated += (_, e) => SelectNavItem(e.Page);

        AddAccelerators();
        App.Services.GetRequiredService<PowerAndNetworkWatcher>().Start();
    }

    public ShellViewModel Shell { get; }

    public nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public Task StartAsync() => Shell.StartAsync();

    public Task<bool> OpenLinkAsync(string link) => Shell.OpenLinkAsync(link);

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        AppWindow.Show();
        Activate();
    }

    private void BuildNavigation()
    {
        foreach (var item in Shell.MainItems) Nav.MenuItems.Add(MakeItem(item));
        foreach (var item in Shell.FooterItems) Nav.FooterMenuItems.Add(MakeItem(item));
        var help = new NavigationViewItem { Content = "Help", Icon = new FontIcon { Glyph = "" }, Tag = "help" };
        Nav.FooterMenuItems.Add(help);
    }

    private NavigationViewItem MakeItem(NavItem item)
    {
        var nvi = new NavigationViewItem
        {
            Content = item.Label,
            Icon = new FontIcon { Glyph = item.Glyph },
            Tag = item.Page,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(nvi, "Nav_" + item.Page);
        if (item.BadgeKey is { } key)
        {
            var badge = new InfoBadge();
            nvi.InfoBadge = badge;
            void Update()
            {
                var value = key switch
                {
                    nameof(Badges.NewTimelineMessages) => Shell.Badges.NewTimelineMessages,
                    nameof(Badges.Drafts) => Shell.Badges.Drafts,
                    nameof(Badges.Scheduled) => Shell.Badges.Scheduled,
                    nameof(Badges.UnreadNotifications) => Shell.Badges.UnreadNotifications,
                    nameof(Badges.FollowRequests) => Shell.Badges.FollowRequests,
                    _ => 0,
                };
                badge.Value = value;
                badge.Visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            Update();
            Shell.Badges.PropertyChanged += (_, e) => { if (e.PropertyName == key) Update(); };
        }
        return nvi;
    }

    private void SelectNavItem(string page)
    {
        var all = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>();
        Nav.SelectedItem = all.FirstOrDefault(i => (string)i.Tag == page);
        Nav.IsPaneVisible = page != Pages.SignIn;
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is not string tag) return;
        if (tag == "help") { Shell.OpenHelpCommand.Execute(null); return; }
        Shell.NavigateCommand.Execute(tag);
    }

    private void OnBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => Shell.GoBackCommand.Execute(null);

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        Shell.SubmitSearchCommand.Execute(null);

    private void OnAccountMenuOpening(object sender, object e)
    {
        Shell.ReloadAccounts();
        AccountMenu.Items.Clear();
        foreach (var account in Shell.Accounts)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"{account.DisplayName} (@{account.Handle})",
                IsChecked = account.AccountId == Shell.Session.Account?.AccountId,
            };
            var captured = account;
            item.Click += (_, _) => Shell.SwitchAccountCommand.Execute(captured);
            AccountMenu.Items.Add(item);
        }
        AccountMenu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "Add account", Icon = new FontIcon { Glyph = "" } };
        add.Click += (_, _) => Shell.AddAccountCommand.Execute(null);
        AccountMenu.Items.Add(add);
        var settings = new MenuFlyoutItem { Text = "Settings", Icon = new FontIcon { Glyph = "" } };
        settings.Click += (_, _) => Shell.NavigateCommand.Execute(Pages.Settings);
        AccountMenu.Items.Add(settings);
        var signOut = new MenuFlyoutItem { Text = "Sign out", Icon = new FontIcon { Glyph = "" } };
        signOut.Click += (_, _) => Shell.SignOutCommand.Execute(null);
        AccountMenu.Items.Add(signOut);
    }

    /// <summary>Keyboard shortcuts from spec Appendix B.</summary>
    private void AddAccelerators()
    {
        var root = (UIElement)Content;
        void Add(VirtualKey key, VirtualKeyModifiers mods, Action action)
        {
            var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
            acc.Invoked += (_, e) => { action(); e.Handled = true; };
            root.KeyboardAccelerators.Add(acc);
        }
        Add(VirtualKey.K, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard));
        Add(VirtualKey.N, VirtualKeyModifiers.Control, () => Shell.NavigateCommand.Execute(Pages.Compose));
        Add(VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Shell.NavigateCommand.Execute(Pages.Documents));
        Add(VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Shell.NavigateCommand.Execute(Pages.Lists));
        Add((VirtualKey)188, VirtualKeyModifiers.Control, () => Shell.NavigateCommand.Execute(Pages.Settings)); // Ctrl+,
        var pages = Shell.MainItems.Select(i => i.Page).ToList();
        for (var i = 0; i < Math.Min(9, pages.Count); i++)
        {
            var page = pages[i];
            Add(VirtualKey.Number1 + i, VirtualKeyModifiers.Control, () => Shell.NavigateCommand.Execute(page));
        }
    }
}
