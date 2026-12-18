using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Models;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class RuleEditorPage : ContentPage
{
    private readonly IRuleRepository _ruleRepository;
    private readonly IInstalledAppsService _installedAppsService;
    private readonly ICloudAlertClient _cloudClient;
    private readonly AlertRule? _editingRule;

    private InstalledAppInfo? _selectedApp;
    private bool _isCryptoMode;
    private CloudAlertType _selectedCryptoType = CloudAlertType.PriceAbove;
    private int _cooldownSeconds = 60;
    private int _windowMinutes = 5;
    private bool _isSheetAnimating;

    private sealed record TriggerOptionMeta(
        CloudAlertType Type,
        string TitleKey,
        string DescKey,
        string IconGlyph,
        string IconBgHex,
        string IconFgHex,
        bool IsPro);

    private static readonly TriggerOptionMeta[] TriggerOptions =
    [
        new(CloudAlertType.PriceAbove, "CryptoTypePriceAbove", "CryptoDescPriceAbove", "↗", "#064E3B", "#34D399", false),
        new(CloudAlertType.PriceBelow, "CryptoTypePriceBelow", "CryptoDescPriceBelow", "↘", "#450A0A", "#F87171", false),
        new(CloudAlertType.PumpDumpPercent, "CryptoTypePumpDump", "CryptoDescPumpDump", "⚡", "#451A03", "#FBBF24", true),
        new(CloudAlertType.OrderBookWallUsd, "CryptoTypeWall", "CryptoDescWall", "▤", "#1E1B4B", "#A5B4FC", true),
        new(CloudAlertType.OrderBookVolumeSpike, "CryptoTypeDepthSpike", "CryptoDescDepthSpike", "▲", "#172554", "#60A5FA", true),
        new(CloudAlertType.WhaleWalletMove, "CryptoTypeWhale", "CryptoDescWhale", "🐋", "#083344", "#22D3EE", true)
    ];

    public RuleEditorPage(
        IRuleRepository ruleRepository,
        IInstalledAppsService installedAppsService,
        ICloudAlertClient cloudClient,
        AlertRule? editingRule = null)
    {
        InitializeComponent();
        _ruleRepository = ruleRepository;
        _installedAppsService = installedAppsService;
        _cloudClient = cloudClient;
        _editingRule = editingRule;

        var loc = LocalizationManager.Instance;
        HeaderTitleLabel.Text = _editingRule is null ? loc["EditorNewTitle"] : loc["EditorEditTitle"];
        DeleteHeaderButton.IsVisible = _editingRule is not null;

        StartTimePicker.Time = new TimeSpan(23, 0, 0);
        EndTimePicker.Time = new TimeSpan(7, 0, 0);

        PopulateFromEditingRule();
        UpdateCryptoDynamicFields();
        RefreshCooldownButtons();
        RefreshWindowButtons();
    }

    protected override bool OnBackButtonPressed()
    {
        if (TriggerSheetOverlay.IsVisible)
        {
            _ = CloseTriggerSheetAsync();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_editingRule is not null &&
            _editingRule.SourceType == RuleSourceType.Notification &&
            !string.IsNullOrWhiteSpace(_editingRule.PackageName) &&
            _selectedApp is null)
        {
            var apps = await _installedAppsService.GetInstalledAppsAsync();
            _selectedApp = apps.FirstOrDefault(a =>
                string.Equals(a.PackageName, _editingRule.PackageName, StringComparison.OrdinalIgnoreCase));
            UpdateSelectedAppUi();
        }
    }

    private void PopulateFromEditingRule()
    {
        if (_editingRule is null)
        {
            SelectSourceTab(isCrypto: false);
            UpdateSelectedAppUi();
            return;
        }

        _cooldownSeconds = _editingRule.CooldownSeconds > 0 ? _editingRule.CooldownSeconds : 60;

        if (_editingRule.SourceType == RuleSourceType.CloudCrypto)
        {
            SelectSourceTab(isCrypto: true);
            SourceNotifBtn.IsEnabled = false;

            CryptoNameEntry.Text = _editingRule.Name;
            var cfg = CloudRuleConfig.FromJson(_editingRule.CloudConfigJson);
            if (cfg is not null)
            {
                _selectedCryptoType = cfg.AlertType;
                if (cfg.AlertType == CloudAlertType.WhaleWalletMove)
                {
                    CryptoCoinEntry.Text = string.IsNullOrWhiteSpace(cfg.Symbol) ? "BTC" : cfg.Symbol;
                    CryptoWalletEntry.Text = cfg.WalletAddress;
                }
                else
                {
                    CryptoSymbolEntry.Text = string.IsNullOrWhiteSpace(cfg.Symbol) ? "BTCUSDT" : cfg.Symbol;
                }

                CryptoTargetEntry.Text = cfg.TargetValue.ToString(CultureInfo.InvariantCulture);
                _windowMinutes = cfg.WindowMinutes > 0 ? cfg.WindowMinutes : 5;
            }
            return;
        }

        SelectSourceTab(isCrypto: false);
        SourceCryptoBtn.IsEnabled = false;

        NameEntry.Text = _editingRule.Name;
        SenderEntry.Text = _editingRule.SenderFilter;
        KeywordsEntry.Text = _editingRule.IncludeKeywords;
        ExcludeEntry.Text = _editingRule.ExcludeKeywords;
        ScheduleSwitch.IsToggled = _editingRule.UseSchedule;
        ScheduleTimesGrid.IsVisible = _editingRule.UseSchedule;

        if (TimeSpan.TryParseExact(_editingRule.ScheduleStart, @"hh\:mm", CultureInfo.InvariantCulture, out var start))
            StartTimePicker.Time = start;

        if (TimeSpan.TryParseExact(_editingRule.ScheduleEnd, @"hh\:mm", CultureInfo.InvariantCulture, out var end))
            EndTimePicker.Time = end;

        UpdateSelectedAppUi();
    }

    private void SelectSourceTab(bool isCrypto)
    {
        _isCryptoMode = isCrypto;

        SourceNotifBtn.BackgroundColor = !isCrypto ? Color.FromArgb("#3B82F6") : Colors.Transparent;
        SourceNotifBtn.TextColor = !isCrypto ? Colors.White : Color.FromArgb("#94A3B8");

        SourceCryptoBtn.BackgroundColor = isCrypto ? Color.FromArgb("#1E3A8A") : Colors.Transparent;
        SourceCryptoBtn.TextColor = isCrypto ? Color.FromArgb("#93C5FD") : Color.FromArgb("#94A3B8");

        NotificationFormContainer.IsVisible = !isCrypto;
        CryptoFormContainer.IsVisible = isCrypto;
        SaveFooter.IsVisible = true;
    }

    private void OnSourceNotifClicked(object? sender, EventArgs e) { TriggerHaptic(); SelectSourceTab(false); }
    private void OnSourceCryptoClicked(object? sender, EventArgs e) { TriggerHaptic(); SelectSourceTab(true); }

    // ============================================================
    // КАСТОМНЫЙ BOTTOM SHEET ВЫБОРА ТРИГГЕРА
    // ============================================================
    private async void OnOpenTriggerSheetTapped(object? sender, TappedEventArgs e)
    {
        if (_isSheetAnimating) return;
        TriggerHaptic();

        RenderTriggerSheetItems();
        await OpenTriggerSheetAsync();
    }

    private async void OnCloseTriggerSheetTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await CloseTriggerSheetAsync();
    }

    private async Task OpenTriggerSheetAsync()
    {
        _isSheetAnimating = true;
        TriggerSheetBackdrop.Opacity = 0;
        TriggerSheetPanel.TranslationY = 480;
        TriggerSheetOverlay.IsVisible = true;

        await Task.WhenAll(
            TriggerSheetBackdrop.FadeTo(1.0, 220, Easing.CubicOut),
            TriggerSheetPanel.TranslateTo(0, 0, 280, Easing.CubicOut));

        _isSheetAnimating = false;
    }

    private async Task CloseTriggerSheetAsync()
    {
        if (_isSheetAnimating || !TriggerSheetOverlay.IsVisible) return;
        _isSheetAnimating = true;

        await Task.WhenAll(
            TriggerSheetBackdrop.FadeTo(0, 180, Easing.CubicIn),
            TriggerSheetPanel.TranslateTo(0, 480, 220, Easing.CubicIn));

        TriggerSheetOverlay.IsVisible = false;
        _isSheetAnimating = false;
    }

    private void RenderTriggerSheetItems()
    {
        var loc = LocalizationManager.Instance;
        TriggerSheetList.Children.Clear();

        foreach (var opt in TriggerOptions)
        {
            bool isSelected = opt.Type == _selectedCryptoType;

            var rowGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(42),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 12,
                Padding = new Thickness(12, 12)
            };

            var iconBox = new Border
            {
                WidthRequest = 40,
                HeightRequest = 40,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb(opt.IconBgHex),
                StrokeThickness = 0,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = opt.IconGlyph,
                    TextColor = Color.FromArgb(opt.IconFgHex),
                    FontSize = 18,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };

            var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            textStack.Children.Add(new Label
            {
                Text = loc[opt.TitleKey],
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F8FAFC"),
                LineBreakMode = LineBreakMode.TailTruncation
            });
            textStack.Children.Add(new Label
            {
                Text = loc[opt.DescKey],
                FontSize = 11,
                TextColor = Color.FromArgb("#94A3B8"),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 2
            });

            var badge = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 7 },
                BackgroundColor = Color.FromArgb(opt.IsPro ? "#451A03" : "#064E3B"),
                Stroke = Color.FromArgb(opt.IsPro ? "#B45309" : "#059669"),
                StrokeThickness = 1,
                Padding = new Thickness(8, 3),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = opt.IsPro ? "PRO" : "FREE",
                    FontSize = 10,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Color.FromArgb(opt.IsPro ? "#FBBF24" : "#34D399")
                }
            };

            var checkCircle = new Border
            {
                WidthRequest = 22,
                HeightRequest = 22,
                StrokeShape = new RoundRectangle { CornerRadius = 11 },
                BackgroundColor = isSelected ? Color.FromArgb("#3B82F6") : Colors.Transparent,
                Stroke = Color.FromArgb(isSelected ? "#3B82F6" : "#334155"),
                StrokeThickness = 1.5,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = isSelected ? "✓" : string.Empty,
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };

            rowGrid.Add(iconBox, 0, 0);
            rowGrid.Add(textStack, 1, 0);
            rowGrid.Add(badge, 2, 0);
            rowGrid.Add(checkCircle, 3, 0);

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 16 },
                BackgroundColor = Color.FromArgb(isSelected ? "#172235" : "#151C28"),
                Stroke = Color.FromArgb(isSelected ? "#3B82F6" : "#222C3E"),
                StrokeThickness = isSelected ? 1.5 : 1,
                Content = rowGrid
            };

            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                TriggerHaptic();

                // Лёгкая анимация отклика карточки
                await card.ScaleTo(0.97, 70, Easing.CubicOut);
                await card.ScaleTo(1.0, 90, Easing.CubicIn);

                if (opt.IsPro && !AppSettings.IsPro)
                {
                    await CloseTriggerSheetAsync();
                    await DisplayAlert(loc["ProRequiredTitle"], loc["ProRequiredMessage"], "OK");
                    return;
                }

                _selectedCryptoType = opt.Type;
                UpdateCryptoDynamicFields();
                await CloseTriggerSheetAsync();
            };
            card.GestureRecognizers.Add(tap);

            TriggerSheetList.Children.Add(card);
        }
    }

    private void UpdateCryptoDynamicFields()
    {
        var loc = LocalizationManager.Instance;
        var meta = TriggerOptions.First(o => o.Type == _selectedCryptoType);

        // Обновляем карточку выбранного триггера
        SelectedTriggerIconBox.BackgroundColor = Color.FromArgb(meta.IconBgHex);
        SelectedTriggerIconLabel.Text = meta.IconGlyph;
        SelectedTriggerIconLabel.TextColor = Color.FromArgb(meta.IconFgHex);
        SelectedTriggerTitleLabel.Text = loc[meta.TitleKey];
        SelectedTriggerDescLabel.Text = loc[meta.DescKey];

        SelectedTriggerBadge.BackgroundColor = Color.FromArgb(meta.IsPro ? "#451A03" : "#064E3B");
        SelectedTriggerBadgeLabel.Text = meta.IsPro ? "PRO" : "FREE";
        SelectedTriggerBadgeLabel.TextColor = Color.FromArgb(meta.IsPro ? "#FBBF24" : "#34D399");

        bool isWhale = _selectedCryptoType == CloudAlertType.WhaleWalletMove;
        bool usesWindow = _selectedCryptoType is CloudAlertType.PumpDumpPercent or CloudAlertType.OrderBookVolumeSpike;

        CryptoSymbolGroup.IsVisible = !isWhale;
        CryptoWalletGroup.IsVisible = isWhale;
        CryptoWindowGroup.IsVisible = usesWindow;

        UpdateCryptoTargetLabel();
    }

    private void UpdateCryptoTargetLabel()
    {
        var loc = LocalizationManager.Instance;
        var coin = NormalizeCoinTicker(CryptoCoinEntry.Text);

        (CryptoTargetLabel.Text, CryptoTargetEntry.Placeholder) = _selectedCryptoType switch
        {
            CloudAlertType.PriceAbove or CloudAlertType.PriceBelow => (loc["TargetPriceLabel"], "50000"),
            CloudAlertType.PumpDumpPercent or CloudAlertType.OrderBookVolumeSpike => (loc["TargetPercentLabel"], "5"),
            CloudAlertType.OrderBookWallUsd => (loc["TargetWallUsdLabel"], "500000"),
            CloudAlertType.WhaleWalletMove => (string.Format(loc["TargetCoinAmountFormat"], coin), "10"),
            _ => (loc["TargetPriceLabel"], "50000")
        };
    }

    private void OnCryptoCoinTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_selectedCryptoType == CloudAlertType.WhaleWalletMove)
            UpdateCryptoTargetLabel();
    }

    private void OnCoinPresetClicked(object? sender, EventArgs e)
    {
        if (sender is Button btn)
        {
            TriggerHaptic();
            CryptoCoinEntry.Text = btn.Text;
        }
    }

    private void OnPresetBtcClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "BTCUSDT"; }
    private void OnPresetEthClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "ETHUSDT"; }
    private void OnPresetSolClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "SOLUSDT"; }

    private void OnWindow1Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 1; RefreshWindowButtons(); }
    private void OnWindow5Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 5; RefreshWindowButtons(); }
    private void OnWindow15Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 15; RefreshWindowButtons(); }

    private void RefreshWindowButtons()
    {
        StyleChip(Window1Btn, _windowMinutes == 1);
        StyleChip(Window5Btn, _windowMinutes == 5);
        StyleChip(Window15Btn, _windowMinutes == 15);
    }

    private void UpdateSelectedAppUi()
    {
        if (_selectedApp is null || _selectedApp.IsAnyApp)
        {
            SelectedAppLabel.Text = LocalizationManager.Instance["AnyAppLabel"];
            SelectedAppIcon.Source = null;
            SelectedAppIcon.IsVisible = false;
            AnyAppIconBox.IsVisible = true;
        }
        else
        {
            SelectedAppLabel.Text = _selectedApp.DisplayName;
            SelectedAppIcon.Source = _selectedApp.IconSource;
            SelectedAppIcon.IsVisible = _selectedApp.HasIcon;
            AnyAppIconBox.IsVisible = !_selectedApp.HasIcon;
        }
    }

    private async void OnSelectAppTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        var pickerPage = new AppPickerPage(_installedAppsService);
        await Navigation.PushModalAsync(pickerPage);

        var picked = await pickerPage.WaitForSelectionAsync();
        if (picked is not null)
        {
            _selectedApp = picked.IsAnyApp ? null : picked;
            UpdateSelectedAppUi();
        }
    }

    private void OnScheduleToggled(object? sender, ToggledEventArgs e)
    {
        TriggerHaptic();
        ScheduleTimesGrid.IsVisible = e.Value;
    }

    private void OnCooldown15Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 15; RefreshCooldownButtons(); }
    private void OnCooldown60Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 60; RefreshCooldownButtons(); }
    private void OnCooldown300Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 300; RefreshCooldownButtons(); }

    private void RefreshCooldownButtons()
    {
        StyleChip(Cooldown15Btn, _cooldownSeconds == 15);
        StyleChip(Cooldown60Btn, _cooldownSeconds == 60);
        StyleChip(Cooldown300Btn, _cooldownSeconds == 300);
    }

    private static void StyleChip(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#1E3A8A") : Color.FromArgb("#131822");
        btn.TextColor = active ? Color.FromArgb("#93C5FD") : Color.FromArgb("#94A3B8");
        btn.BorderColor = active ? Color.FromArgb("#3B82F6") : Color.FromArgb("#242D3D");
        btn.BorderWidth = 1;
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();

        if (_isCryptoMode)
        {
            await SaveCloudCryptoRuleAsync();
            return;
        }

        await SaveNotificationRuleAsync();
    }

    private async Task SaveCloudCryptoRuleAsync()
    {
        var loc = LocalizationManager.Instance;
        var alertType = _selectedCryptoType;

        bool isProFeature = alertType is not (CloudAlertType.PriceAbove or CloudAlertType.PriceBelow);
        if (isProFeature && !AppSettings.IsPro)
        {
            await DisplayAlert(loc["ProRequiredTitle"], loc["ProRequiredMessage"], "OK");
            return;
        }

        var isWhale = alertType == CloudAlertType.WhaleWalletMove;
        var symbol = isWhale
            ? NormalizeCoinTicker(CryptoCoinEntry.Text)
            : NormalizeBinancePair(CryptoSymbolEntry.Text);

        var wallet = (CryptoWalletEntry.Text ?? string.Empty).Trim();
        var rawTarget = (CryptoTargetEntry.Text ?? string.Empty).Trim().Replace(',', '.');

        if (!decimal.TryParse(rawTarget, NumberStyles.Any, CultureInfo.InvariantCulture, out var targetValue) ||
            targetValue <= 0 ||
            (isWhale ? string.IsNullOrWhiteSpace(wallet) : string.IsNullOrWhiteSpace(symbol)))
        {
            await DisplayAlert(loc["AppTitle"], loc["ErrorInvalidCryptoRule"], "OK");
            return;
        }

        var customName = CryptoNameEntry.Text?.Trim();
        var autoName = alertType switch
        {
            CloudAlertType.PriceAbove => $"{symbol} ≥ ${targetValue:N2}",
            CloudAlertType.PriceBelow => $"{symbol} ≤ ${targetValue:N2}",
            CloudAlertType.PumpDumpPercent => $"{symbol} ±{targetValue}% ({_windowMinutes}m)",
            CloudAlertType.OrderBookWallUsd => $"{symbol} Wall ≥ ${targetValue:N0}",
            CloudAlertType.OrderBookVolumeSpike => $"{symbol} Depth +{targetValue}%",
            CloudAlertType.WhaleWalletMove => $"Whale {symbol} ≥ {targetValue} {symbol}",
            _ => symbol
        };

        var rule = _editingRule ?? new AlertRule();
        var oldCfg = CloudRuleConfig.FromJson(rule.CloudConfigJson);

        rule.Name = string.IsNullOrWhiteSpace(customName) ? autoName : customName;
        rule.SourceType = RuleSourceType.CloudCrypto;
        rule.CooldownSeconds = _cooldownSeconds;
        rule.IsEnabled = true;

        var newCfg = new CloudRuleConfig
        {
            AlertType = alertType,
            Symbol = symbol,
            TargetValue = targetValue,
            WindowMinutes = _windowMinutes,
            WalletAddress = isWhale ? wallet : string.Empty
        };

        if (oldCfg?.ServerRuleId is int oldServerId)
            await _cloudClient.DeleteRuleAsync(oldServerId);

        var (serverRuleId, error) = await _cloudClient.CreateRuleAsync(rule, newCfg);
        if (serverRuleId is null)
        {
            await DisplayAlert(loc["AppTitle"], $"{loc["ErrorCloudSync"]}\n\n{error}", "OK");
            return;
        }

        newCfg.ServerRuleId = serverRuleId;
        rule.CloudConfigJson = newCfg.ToJson();

        await _ruleRepository.SaveAsync(rule);
        await Navigation.PopAsync();
    }

    private static string NormalizeBinancePair(string? raw)
    {
        var s = (raw ?? string.Empty).Trim().Replace("/", "").Replace(" ", "").ToUpperInvariant();
        if (string.IsNullOrEmpty(s))
            return string.Empty;

        // Если пользователь ввёл просто "PEPE" или "SOL", автоматически дописываем USDT
        if (!s.EndsWith("USDT", StringComparison.Ordinal) &&
            !s.EndsWith("USDC", StringComparison.Ordinal) &&
            !s.EndsWith("FDUSD", StringComparison.Ordinal) &&
            !s.EndsWith("BTC", StringComparison.Ordinal) &&
            !s.EndsWith("ETH", StringComparison.Ordinal))
        {
            s += "USDT";
        }

        return s;
    }

    private static string NormalizeCoinTicker(string? raw)
    {
        var s = (raw ?? "BTC").Trim().Replace("/", "").Replace(" ", "").ToUpperInvariant();
        return string.IsNullOrWhiteSpace(s) ? "BTC" : s;
    }

    private async Task SaveNotificationRuleAsync()
    {
        var loc = LocalizationManager.Instance;

        var packageName = _selectedApp?.PackageName ?? string.Empty;
        var senderFilter = SenderEntry.Text?.Trim() ?? string.Empty;
        var keywords = KeywordsEntry.Text?.Trim() ?? string.Empty;
        var excludes = ExcludeEntry.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(packageName) &&
            string.IsNullOrWhiteSpace(senderFilter) &&
            string.IsNullOrWhiteSpace(keywords))
        {
            await DisplayAlert(loc["AppTitle"], loc["ErrorEmptyRule"], "OK");
            return;
        }

        var customName = NameEntry.Text?.Trim();
        var appName = _selectedApp?.DisplayName ?? loc["AnyAppLabel"];
        var autoName = !string.IsNullOrWhiteSpace(keywords)
            ? $"{appName}: {keywords}"
            : !string.IsNullOrWhiteSpace(senderFilter)
                ? $"{appName} ({senderFilter})"
                : appName;

        var rule = _editingRule ?? new AlertRule();
        rule.Name = string.IsNullOrWhiteSpace(customName) ? autoName : customName;
        rule.SourceType = RuleSourceType.Notification;
        rule.PackageName = packageName;
        rule.SenderFilter = senderFilter;
        rule.IncludeKeywords = keywords;
        rule.ExcludeKeywords = excludes;
        rule.UseSchedule = ScheduleSwitch.IsToggled;
        rule.ScheduleStart = StartTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.ScheduleEnd = EndTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.CooldownSeconds = _cooldownSeconds;

        await _ruleRepository.SaveAsync(rule);
        await Navigation.PopAsync();
    }

    private async void OnDeleteTapped(object? sender, TappedEventArgs e)
    {
        if (_editingRule is null)
            return;

        TriggerHaptic();
        var loc = LocalizationManager.Instance;
        bool confirm = await DisplayAlert(
            _editingRule.Name,
            loc["DeleteRuleConfirm"],
            loc["YesDelete"],
            loc["CancelButton"]);

        if (!confirm)
            return;

        if (_editingRule.SourceType == RuleSourceType.CloudCrypto)
        {
            var cfg = CloudRuleConfig.FromJson(_editingRule.CloudConfigJson);
            if (cfg?.ServerRuleId is int serverId)
                await _cloudClient.DeleteRuleAsync(serverId);
        }

        await _ruleRepository.DeleteAsync(_editingRule);
        await Navigation.PopAsync();
    }

    private async void OnBackTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PopAsync();
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
}