using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Models;
using WakeAlertApp.Pages;
using WakeAlertApp.Services;

namespace WakeAlertApp;

public partial class MainPage : ContentPage
{
    private readonly ISirenService _sirenService;
    private readonly IAlarmPermissionsService _permissionsService;
    private readonly IRuleRepository _ruleRepository;
    private readonly IInstalledAppsService _installedAppsService;
    private readonly ICloudAlertClient _cloudClient;
    private readonly IPushTokenService _pushTokenService;
    private readonly IBillingClient _billingClient;

    private Window? _attachedWindow;
    private CancellationTokenSource? _pulseCts;
    private Dictionary<string, InstalledAppInfo> _appsByPackage = new(StringComparer.OrdinalIgnoreCase);
    private List<AlertRule> _rules = [];
    private RuleSourceType? _activeFilter; // null = Все
    private string _searchQuery = string.Empty;

    public MainPage(
        ISirenService sirenService,
        IAlarmPermissionsService permissionsService,
        IRuleRepository ruleRepository,
        IInstalledAppsService installedAppsService,
        ICloudAlertClient cloudClient,
        IPushTokenService pushTokenService,
        IBillingClient billingClient)
    {
        InitializeComponent();
        _sirenService = sirenService;
        _permissionsService = permissionsService;
        _ruleRepository = ruleRepository;
        _installedAppsService = installedAppsService;
        _cloudClient = cloudClient;
        _pushTokenService = pushTokenService;
        _billingClient = billingClient;

        _sirenService.StateChanged += OnSirenStateChanged;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        RefreshFilterButtons();
    }

    private void OnPageLoaded(object? sender, EventArgs e)
    {
        if (Window is not null && _attachedWindow != Window)
        {
            if (_attachedWindow is not null)
                _attachedWindow.Activated -= OnWindowActivated;

            _attachedWindow = Window;
            _attachedWindow.Activated += OnWindowActivated;
        }
    }

    private void OnPageUnloaded(object? sender, EventArgs e)
    {
        if (_attachedWindow is not null)
        {
            _attachedWindow.Activated -= OnWindowActivated;
            _attachedWindow = null;
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshGuardCard);

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        ActiveSirenBanner.IsVisible = _sirenService.IsPlaying;

        if (_appsByPackage.Count == 0)
        {
            var apps = await _installedAppsService.GetInstalledAppsAsync();
            _appsByPackage = apps.ToDictionary(a => a.PackageName, StringComparer.OrdinalIgnoreCase);
        }

        _ = _pushTokenService.SyncTokenWithServerAsync();
        _ = SyncBillingAndConfigAsync();
        await LoadRulesAsync();
        StartPulseAnimation();
    }

    protected override void OnDisappearing()
    {
        _pulseCts?.Cancel();
        base.OnDisappearing();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(async () => await LoadRulesAsync());
    }

    private void OnSirenStateChanged(object? sender, bool isPlaying)
    {
        MainThread.BeginInvokeOnMainThread(() => ActiveSirenBanner.IsVisible = isPlaying);
    }

    private async Task LoadRulesAsync()
    {
        _rules = await _ruleRepository.GetAllAsync();
        RulesCountLabel.Text = _rules.Count.ToString();

        RefreshGuardCard();
        RenderRuleCards();
    }

    private bool HasAllPermissions() =>
        _permissionsService.HasNotificationPermission() &&
        _permissionsService.CanUseFullScreenIntent() &&
        _permissionsService.HasNotificationListenerAccess();

    private void RefreshGuardCard()
    {
        var loc = LocalizationManager.Instance;
        bool permsOk = HasAllPermissions();
        int activeCount = _rules.Count(r => r.IsEnabled);

        if (!permsOk)
        {
            GuardStatusCard.Stroke = Color.FromArgb("#4A3E26");
            StatusDot.Fill = Color.FromArgb("#D4AF6A");
            PulseRing.Fill = Color.FromArgb("#D4AF6A");
            GuardTitleLabel.Text = loc["GuardSetupTitle"];
            GuardSubtitleLabel.Text = loc["GuardSetupSubtitle"];
            GuardActionPill.IsVisible = true;
        }
        else if (activeCount == 0)
        {
            GuardStatusCard.Stroke = Color.FromArgb("#252C3D");
            StatusDot.Fill = Color.FromArgb("#5A6478");
            PulseRing.Fill = Color.FromArgb("#5A6478");
            GuardTitleLabel.Text = loc["GuardIdleTitle"];
            GuardSubtitleLabel.Text = loc["GuardIdleSubtitle"];
            GuardActionPill.IsVisible = false;
        }
        else
        {
            GuardStatusCard.Stroke = Color.FromArgb("#1F4D40");
            StatusDot.Fill = Color.FromArgb("#36B389");
            PulseRing.Fill = Color.FromArgb("#36B389");
            GuardTitleLabel.Text = loc["GuardActiveTitle"];
            GuardSubtitleLabel.Text = string.Format(loc["GuardActiveSubtitle"], activeCount);
            GuardActionPill.IsVisible = false;
        }
    }

    private void RenderRuleCards()
    {
        RulesListContainer.Children.Clear();
        EmptyStateCard.IsVisible = _rules.Count == 0;
        SearchFilterSection.IsVisible = _rules.Count > 0;

        if (_rules.Count == 0)
        {
            NoFilterMatchesCard.IsVisible = false;
            return;
        }

        var filtered = _rules.Where(MatchesCurrentFilter).ToList();
        RulesCountLabel.Text = filtered.Count == _rules.Count
            ? _rules.Count.ToString()
            : $"{filtered.Count}/{_rules.Count}";

        NoFilterMatchesCard.IsVisible = filtered.Count == 0;

        foreach (var rule in filtered)
        {
            RulesListContainer.Children.Add(BuildRuleCard(rule));
        }
    }

    private bool MatchesCurrentFilter(AlertRule rule)
    {
        if (_activeFilter.HasValue && rule.SourceType != _activeFilter.Value)
            return false;

        if (string.IsNullOrWhiteSpace(_searchQuery))
            return true;

        var q = _searchQuery.Trim();
        if (rule.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            rule.SenderFilter.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            rule.IncludeKeywords.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (rule.SourceType == RuleSourceType.CloudCrypto)
        {
            var cfg = CloudRuleConfig.FromJson(rule.CloudConfigJson);
            if (cfg is not null &&
                (cfg.Symbol.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 cfg.Exchange.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        else if (rule.SourceType == RuleSourceType.IncomingCall)
        {
            var callCfg = CallRuleConfig.FromJson(rule.CallConfigJson);
            var channels = GetCallChannelLabels(callCfg);
            if (channels.Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private void OnSearchRulesTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = e.NewTextValue ?? string.Empty;
        ClearSearchBtn.IsVisible = !string.IsNullOrEmpty(_searchQuery);
        RenderRuleCards();
    }

    private void OnClearSearchTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        SearchRulesEntry.Text = string.Empty;
    }

    private void OnFilterAllClicked(object? sender, EventArgs e) { TriggerHaptic(); _activeFilter = null; RefreshFilterButtons(); RenderRuleCards(); }
    private void OnFilterNotifClicked(object? sender, EventArgs e) { TriggerHaptic(); _activeFilter = RuleSourceType.Notification; RefreshFilterButtons(); RenderRuleCards(); }
    private void OnFilterCallClicked(object? sender, EventArgs e) { TriggerHaptic(); _activeFilter = RuleSourceType.IncomingCall; RefreshFilterButtons(); RenderRuleCards(); }
    private void OnFilterCryptoClicked(object? sender, EventArgs e) { TriggerHaptic(); _activeFilter = RuleSourceType.CloudCrypto; RefreshFilterButtons(); RenderRuleCards(); }

    private void RefreshFilterButtons()
    {
        StyleFilterChip(FilterAllBtn, _activeFilter is null, "#1A243B", "#5E8BFF", "#304778");
        StyleFilterChip(FilterNotifBtn, _activeFilter == RuleSourceType.Notification, "#1A243B", "#5E8BFF", "#304778");
        StyleFilterChip(FilterCallBtn, _activeFilter == RuleSourceType.IncomingCall, "#112621", "#36B389", "#1F4D40");
        StyleFilterChip(FilterCryptoBtn, _activeFilter == RuleSourceType.CloudCrypto, "#241F16", "#D4AF6A", "#4A3E26");
    }

    private static void StyleFilterChip(Button btn, bool active, string bgHex, string fgHex, string strokeHex)
    {
        btn.BackgroundColor = Color.FromArgb(active ? bgHex : "#1B212E");
        btn.TextColor = Color.FromArgb(active ? fgHex : "#8E98AB");
        btn.BorderColor = Color.FromArgb(active ? strokeHex : "#252C3D");
        btn.BorderWidth = 1;
    }

    private View BuildRuleCard(AlertRule rule)
    {
        var cloudConfig = rule.SourceType == RuleSourceType.CloudCrypto
            ? CloudRuleConfig.FromJson(rule.CloudConfigJson)
            : null;

        var cardGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(42),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 14,
            Padding = new Thickness(16, 15)
        };

        // 1. Иконка источника
        View iconView;
        if (rule.SourceType == RuleSourceType.CloudCrypto)
        {
            var isWhale = cloudConfig?.AlertType == CloudAlertType.WhaleWalletMove;
            var exchangeInfo = !isWhale && cloudConfig is not null
                ? ExchangeCatalog.Get(cloudConfig.Exchange)
                : null;
            var installedExchange = exchangeInfo is not null
                ? ExchangeCatalog.FindInstalledApp(exchangeInfo, _appsByPackage)
                : null;

            if (installedExchange is not null && installedExchange.HasIcon)
            {
                iconView = new Border
                {
                    WidthRequest = 42,
                    HeightRequest = 42,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    BackgroundColor = Color.FromArgb("#1B212E"),
                    Stroke = Color.FromArgb("#252C3D"),
                    StrokeThickness = 1,
                    Padding = 6,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Image { Source = installedExchange.IconSource, Aspect = Aspect.AspectFit }
                };
            }
            else
            {
                iconView = new Border
                {
                    WidthRequest = 42,
                    HeightRequest = 42,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    BackgroundColor = Color.FromArgb(isWhale ? "#112621" : "#1A243B"),
                    Stroke = Color.FromArgb(isWhale ? "#1F4D40" : "#304778"),
                    StrokeThickness = 1,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = isWhale ? "◎" : (exchangeInfo?.ShortGlyph ?? "◈"),
                        TextColor = Color.FromArgb(isWhale ? "#36B389" : "#5E8BFF"),
                        FontSize = isWhale ? 18 : 13,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    }
                };
            }
        }
        else if (rule.SourceType == RuleSourceType.IncomingCall)
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#112621"),
                Stroke = Color.FromArgb("#1F4D40"),
                StrokeThickness = 1,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = "CALL",
                    TextColor = Color.FromArgb("#36B389"),
                    FontSize = 10,
                    FontAttributes = FontAttributes.Bold,
                    CharacterSpacing = 0.6,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };
        }
        else if (!string.IsNullOrWhiteSpace(rule.PackageName) &&
                 _appsByPackage.TryGetValue(rule.PackageName, out var appInfo) &&
                 appInfo.HasIcon)
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#1B212E"),
                Stroke = Color.FromArgb("#252C3D"),
                StrokeThickness = 1,
                Padding = 6,
                VerticalOptions = LayoutOptions.Center,
                Content = new Image { Source = appInfo.IconSource, Aspect = Aspect.AspectFit }
            };
        }
        else
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#1A243B"),
                Stroke = Color.FromArgb("#304778"),
                StrokeThickness = 1,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = "ALL",
                    TextColor = Color.FromArgb("#5E8BFF"),
                    FontSize = 10,
                    FontAttributes = FontAttributes.Bold,
                    CharacterSpacing = 0.6,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };
        }

        // 2. Заголовок и чипы
        var textStack = new VerticalStackLayout { Spacing = 7, VerticalOptions = LayoutOptions.Center };

        var titleLabel = new Label
        {
            Text = rule.Name,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            TextColor = rule.IsEnabled ? Color.FromArgb("#F1F4F9") : Color.FromArgb("#5A6478"),
            LineBreakMode = LineBreakMode.TailTruncation
        };
        textStack.Children.Add(titleLabel);

        var chipsRow = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row
        };

        if (rule.SourceType == RuleSourceType.CloudCrypto)
        {
            if (cloudConfig is not null)
            {
                if (cloudConfig.AlertType == CloudAlertType.WhaleWalletMove)
                {
                    chipsRow.Children.Add(MakeChip("WHALE 24/7", "#112621", "#36B389", "#1F4D40"));
                    chipsRow.Children.Add(MakeChip($"{cloudConfig.Symbol} ≥ {cloudConfig.TargetValue}", "#1A243B", "#5E8BFF", "#304778"));
                }
                else
                {
                    var marketTag = cloudConfig.Market == MarketType.Futures ? "FUTURES" : "SPOT";
                    chipsRow.Children.Add(MakeChip($"{cloudConfig.Exchange.ToString().ToUpperInvariant()} · {marketTag}", "#1B212E", "#8E98AB", "#252C3D"));
                    chipsRow.Children.Add(MakeChip(FormatCloudChip(cloudConfig), "#1A243B", "#5E8BFF", "#304778"));
                }
            }
            else
            {
                chipsRow.Children.Add(MakeChip("CLOUD 24/7", "#1A243B", "#5E8BFF", "#304778"));
            }
        }
        else if (rule.SourceType == RuleSourceType.IncomingCall)
        {
            var callCfg = CallRuleConfig.FromJson(rule.CallConfigJson);
            var channels = GetCallChannelLabels(callCfg);
            if (channels.Count > 0)
                chipsRow.Children.Add(MakeChip(string.Join(" · ", channels), "#112621", "#36B389", "#1F4D40"));

            var callerText = string.IsNullOrWhiteSpace(rule.SenderFilter)
                ? LocalizationManager.Instance["CallAnyCallerChip"]
                : rule.SenderFilter;
            chipsRow.Children.Add(MakeChip(callerText, "#1A243B", "#5E8BFF", "#304778"));

            var scheduleText = rule.UseSchedule ? $"{rule.ScheduleStart}–{rule.ScheduleEnd}" : "24/7";
            chipsRow.Children.Add(MakeChip(scheduleText, "#1B212E", "#8E98AB", "#252C3D"));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(rule.SenderFilter))
                chipsRow.Children.Add(MakeChip($"@{rule.SenderFilter}", "#1B212E", "#F1F4F9", "#252C3D"));

            if (!string.IsNullOrWhiteSpace(rule.IncludeKeywords))
                chipsRow.Children.Add(MakeChip(rule.IncludeKeywords, "#1A243B", "#5E8BFF", "#304778"));

            if (!string.IsNullOrWhiteSpace(rule.ExcludeKeywords))
                chipsRow.Children.Add(MakeChip($"-{rule.ExcludeKeywords}", "#2A1519", "#D9535B", "#57252B"));

            var scheduleText = rule.UseSchedule ? $"{rule.ScheduleStart}–{rule.ScheduleEnd}" : "24/7";
            chipsRow.Children.Add(MakeChip(scheduleText, "#1B212E", "#8E98AB", "#252C3D"));
        }

        textStack.Children.Add(chipsRow);

        // 3. Тумблер активности
        var toggle = new Switch
        {
            IsToggled = rule.IsEnabled,
            OnColor = Color.FromArgb(rule.SourceType == RuleSourceType.IncomingCall ? "#36B389" : "#5E8BFF"),
            ThumbColor = Color.FromArgb("#F1F4F9"),
            VerticalOptions = LayoutOptions.Center
        };

        var cardBorder = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            BackgroundColor = Color.FromArgb("#131720"),
            Stroke = Color.FromArgb(rule.IsEnabled ? "#252C3D" : "#1B212E"),
            StrokeThickness = 1,
            Opacity = rule.IsEnabled ? 1.0 : 0.65,
            Content = cardGrid
        };

        bool suppressToggleEvent = false;
        toggle.Toggled += async (_, args) =>
        {
            if (suppressToggleEvent)
                return;

            TriggerHaptic();
            var newValue = args.Value;

            // Проверка лимита одновременно активных правил (Free: 1 / PRO: 15)
            if (newValue && !PlanLimits.CanEnableRule(_rules, rule.Id, AppSettings.IsPro))
            {
                suppressToggleEvent = true;
                toggle.IsToggled = false;
                suppressToggleEvent = false;

                var loc = LocalizationManager.Instance;
                await Navigation.PushAsync(new ProPaywallPage(_billingClient, loc["LimitActiveReachedMsg"]));
                return;
            }

            if (rule.SourceType == RuleSourceType.CloudCrypto &&
                cloudConfig?.ServerRuleId is int serverId)
            {
                var synced = await _cloudClient.SetRuleEnabledAsync(serverId, newValue);
                if (!synced)
                {
                    suppressToggleEvent = true;
                    toggle.IsToggled = !newValue;
                    suppressToggleEvent = false;

                    var loc = LocalizationManager.Instance;
                    await DisplayAlert(loc["AppTitle"], loc["ErrorCloudSync"], "OK");
                    return;
                }
            }

            rule.IsEnabled = newValue;
            await _ruleRepository.SaveAsync(rule);

            titleLabel.TextColor = rule.IsEnabled ? Color.FromArgb("#F1F4F9") : Color.FromArgb("#5A6478");
            cardBorder.Stroke = Color.FromArgb(rule.IsEnabled ? "#252C3D" : "#1B212E");
            cardBorder.Opacity = rule.IsEnabled ? 1.0 : 0.65;
            RefreshGuardCard();
        };

        // Нажатие по карточке открывает редактирование
        async void OpenEditor(object? _, TappedEventArgs __)
        {
            TriggerHaptic();
            await Navigation.PushAsync(new RuleEditorPage(_ruleRepository, _installedAppsService, _cloudClient, _billingClient, rule));
        }

        var textTap = new TapGestureRecognizer();
        textTap.Tapped += OpenEditor;
        textStack.GestureRecognizers.Add(textTap);

        var iconTap = new TapGestureRecognizer();
        iconTap.Tapped += OpenEditor;
        iconView.GestureRecognizers.Add(iconTap);

        cardGrid.Add(iconView, 0, 0);
        cardGrid.Add(textStack, 1, 0);
        cardGrid.Add(toggle, 2, 0);

        return cardBorder;
    }

    private async Task OpenNewRuleEditorWithLimitCheckAsync()
    {
        if (!PlanLimits.CanCreateNewRule(_rules, AppSettings.IsPro))
        {
            var loc = LocalizationManager.Instance;
            if (AppSettings.IsPro)
                await DisplayAlert(loc["AppTitle"], loc["LimitProMaxReachedMsg"], "OK");
            else
                await Navigation.PushAsync(new ProPaywallPage(_billingClient, loc["LimitSlotsReachedMsg"]));
            return;
        }

        await Navigation.PushAsync(new RuleEditorPage(_ruleRepository, _installedAppsService, _cloudClient, _billingClient));
    }

    private static string FormatCloudChip(CloudRuleConfig cfg)
    {
        var sideLiq = cfg.SideFilter switch
        {
            AlertSideFilter.LongOrBuy => "LONG",
            AlertSideFilter.ShortOrSell => "SHORT",
            _ => "ANY"
        };
        var sideWall = cfg.SideFilter switch
        {
            AlertSideFilter.LongOrBuy => "BUY",
            AlertSideFilter.ShortOrSell => "SELL",
            _ => "WALL"
        };

        return cfg.AlertType switch
        {
            CloudAlertType.PriceAbove => $"{cfg.Symbol} ≥ ${cfg.TargetValue:N2}",
            CloudAlertType.PriceBelow => $"{cfg.Symbol} ≤ ${cfg.TargetValue:N2}",
            CloudAlertType.PumpDumpPercent => $"{cfg.Symbol} ±{cfg.TargetValue}% ({cfg.WindowMinutes}m)",
            CloudAlertType.Liquidation => $"{cfg.Symbol} LIQ {sideLiq} ≥ ${cfg.TargetValue:N0}",
            CloudAlertType.OrderBookWallUsd => cfg.TargetPrice > 0
                ? $"{cfg.Symbol} {sideWall} ≥ ${cfg.TargetValue:N0} @ ${cfg.TargetPrice:N2}"
                : $"{cfg.Symbol} {sideWall} ≥ ${cfg.TargetValue:N0}",
            CloudAlertType.OrderBookVolumeSpike => $"{cfg.Symbol} Depth +{cfg.TargetValue}%",
            _ => cfg.Symbol
        };
    }

    private static List<string> GetCallChannelLabels(CallRuleConfig callCfg)
    {
        var channels = new List<string>();
        if (callCfg.AllowGsm) channels.Add("GSM");
        if (callCfg.AllowTelegram) channels.Add("Telegram");
        if (callCfg.AllowWhatsApp) channels.Add("WhatsApp");
        if (callCfg.AllowViber) channels.Add("Viber");
        if (callCfg.AllowInstagram) channels.Add("Instagram");
        if (callCfg.AllowOtherSocial) channels.Add("Social");
        return channels;
    }

    private static View MakeChip(string text, string bgHex, string fgHex, string strokeHex)
    {
        return new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            BackgroundColor = Color.FromArgb(bgHex),
            Stroke = Color.FromArgb(strokeHex),
            StrokeThickness = 1,
            Padding = new Thickness(9, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Content = new Label
            {
                Text = text,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb(fgHex),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            }
        };
    }

    private void StartPulseAnimation()
    {
        _pulseCts?.Cancel();
        _pulseCts = new CancellationTokenSource();
        var token = _pulseCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await MainThread.InvokeOnMainThreadAsync(async () =>
                    {
                        if (token.IsCancellationRequested) return;
                        await Task.WhenAll(
                            PulseRing.ScaleTo(1.35, 1100, Easing.SinInOut),
                            PulseRing.FadeTo(0.06, 1100, Easing.SinInOut));

                        if (token.IsCancellationRequested) return;
                        await Task.WhenAll(
                            PulseRing.ScaleTo(0.95, 1100, Easing.SinInOut),
                            PulseRing.FadeTo(0.28, 1100, Easing.SinInOut));
                    });
                }
                catch
                {
                    break;
                }
            }
        }, token);
    }

    private async void OnSettingsTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new SettingsPage(_sirenService, _permissionsService, _billingClient));
    }

    private async void OnGuardCardTapped(object? sender, TappedEventArgs e)
    {
        if (!HasAllPermissions())
        {
            TriggerHaptic();
            await Navigation.PushAsync(new SettingsPage(_sirenService, _permissionsService, _billingClient));
        }
    }

    private async void OnFabTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await OpenNewRuleEditorWithLimitCheckAsync();
    }

    private async void OnAddRuleClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await OpenNewRuleEditorWithLimitCheckAsync();
    }

    private async void OnStopSirenClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await _sirenService.StopAsync();
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }

    private bool _guardModalOpen;
    private bool _forceUpdateModalOpen;

    private async Task SyncBillingAndConfigAsync()
    {
        if (AppVersionGuard.IsOutdated())
        {
            await ShowForceUpdateModalAsync(AppVersionGuard.CachedMinVersion, AppVersionGuard.CachedUpdateUrl);
        }

        var config = await _billingClient.GetAppConfigAsync();
        var status = AppVersionGuard.EvaluateLocalStatus();

        if (status == VersionGuardStatus.Ok)
        {
            if (_forceUpdateModalOpen)
            {
                _forceUpdateModalOpen = false;
                _guardModalOpen = false;
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    if (Navigation.ModalStack.LastOrDefault() is ForceUpdatePage)
                        await Navigation.PopModalAsync(animated: false);
                });
            }

            _ = _billingClient.SyncStatusAsync();
            return;
        }

        if (status == VersionGuardStatus.Outdated)
        {
            await ShowForceUpdateModalAsync(
                config?.MinAppVersion ?? AppVersionGuard.CachedMinVersion,
                config?.UpdateUrl ?? AppVersionGuard.CachedUpdateUrl);
        }
        else if (status == VersionGuardStatus.OfflineSyncRequired)
        {
            await ShowOfflineCheckModalAsync();
        }
    }

    private async Task ShowForceUpdateModalAsync(string requiredVersion, string? updateUrl)
    {
        if (_guardModalOpen)
            return;

        _guardModalOpen = true;
        _forceUpdateModalOpen = true;
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await Navigation.PushModalAsync(
                new ForceUpdatePage(AppInfo.Current.VersionString, requiredVersion, updateUrl),
                animated: false);
        });
    }

    private async Task ShowOfflineCheckModalAsync()
    {
        if (_guardModalOpen)
            return;

        _guardModalOpen = true;
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await Navigation.PushModalAsync(
                new OfflineCheckPage(_billingClient, () => _guardModalOpen = false),
                animated: false);
        });
    }
}