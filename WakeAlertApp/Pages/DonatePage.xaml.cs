using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class DonatePage : ContentPage
{
    private readonly IBillingClient _billingClient;
    private bool _isBusy;

    public DonatePage(IBillingClient billingClient)
    {
        InitializeComponent();
        _billingClient = billingClient;
        ApplyCustomDonateTexts();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ApplyCustomDonateTexts();

        var config = await _billingClient.GetAppConfigAsync();
        RenderConfig(config);
    }

    private void ApplyCustomDonateTexts()
    {
        var lang = LocalizationManager.Instance.CurrentLanguageCode;

        (CustomAmountEntry.Placeholder, DonateCustomBtn.Text) = lang switch
        {
            "ru" => ("—во€ сумма (1Ц500)", "ƒонат"),
            "uk" => ("—во€ сума (1Ц500)", "ƒонат"),
            _ => ("Custom (1Ц500)", "Donate")
        };
    }

    private static string GetInvalidAmountMessage() =>
        LocalizationManager.Instance.CurrentLanguageCode switch
        {
            "ru" => "¬ведите сумму от $1 до $500",
            "uk" => "¬вед≥ть суму в≥д $1 до $500",
            _ => "Enter an amount from $1 to $500"
        };

    private void RenderConfig(AppRemoteConfigDto? config)
    {
        CryptoBotDonateCard.IsVisible = config?.CryptoPayReady ?? false;
        TestnetNoticeLabel.IsVisible = config?.IsTestnet ?? false;

        WalletsListContainer.Children.Clear();
        var wallets = config?.Wallets ?? [];

        NoWalletsLabel.IsVisible = wallets.Count == 0;
        var loc = LocalizationManager.Instance;

        foreach (var wallet in wallets)
        {
            var topRow = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 8
            };

            var nameStack = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center };
            nameStack.Children.Add(new Label
            {
                Text = wallet.Network,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F1F4F9"),
                VerticalOptions = LayoutOptions.Center
            });

            if (!string.IsNullOrWhiteSpace(wallet.Tag))
            {
                nameStack.Children.Add(new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = 20 },
                    BackgroundColor = Color.FromArgb("#112621"),
                    Stroke = Color.FromArgb("#1F4D40"),
                    StrokeThickness = 1,
                    Padding = new Thickness(8, 2),
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = wallet.Tag,
                        FontSize = 10,
                        FontAttributes = FontAttributes.Bold,
                        TextColor = Color.FromArgb("#36B389")
                    }
                });
            }

            var copyBtn = new Button
            {
                Text = loc["DonateCopyBtn"],
                HeightRequest = 32,
                MinimumHeightRequest = 32,
                Padding = new Thickness(12, 0),
                CornerRadius = 16,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                BackgroundColor = Color.FromArgb("#1B212E"),
                TextColor = Color.FromArgb("#5E8BFF"),
                BorderColor = Color.FromArgb("#252C3D"),
                BorderWidth = 1
            };

            string addr = wallet.Address;
            copyBtn.Clicked += async (_, _) =>
            {
                TriggerHaptic();
                await Clipboard.Default.SetTextAsync(addr);
                copyBtn.Text = loc["CopiedToast"];
                copyBtn.BackgroundColor = Color.FromArgb("#112621");
                copyBtn.BorderColor = Color.FromArgb("#1F4D40");
                copyBtn.TextColor = Color.FromArgb("#36B389");
                await Task.Delay(1500);
                copyBtn.Text = loc["DonateCopyBtn"];
                copyBtn.BackgroundColor = Color.FromArgb("#1B212E");
                copyBtn.BorderColor = Color.FromArgb("#252C3D");
                copyBtn.TextColor = Color.FromArgb("#5E8BFF");
            };

            topRow.Add(nameStack, 0, 0);
            topRow.Add(copyBtn, 1, 0);

            var addrLabel = new Label
            {
                Text = addr,
                FontSize = 12,
                TextColor = Color.FromArgb("#8E98AB"),
                LineBreakMode = LineBreakMode.MiddleTruncation
            };

            var stack = new VerticalStackLayout { Spacing = 10 };
            stack.Children.Add(topRow);
            stack.Children.Add(new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#1B212E"),
                Stroke = Color.FromArgb("#252C3D"),
                StrokeThickness = 1,
                Padding = new Thickness(12, 9),
                Content = addrLabel
            });

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 18 },
                BackgroundColor = Color.FromArgb("#131720"),
                Stroke = Color.FromArgb("#252C3D"),
                StrokeThickness = 1,
                Padding = new Thickness(16, 14),
                Content = stack
            };

            WalletsListContainer.Children.Add(card);
        }
    }

    private void OnCustomAmountTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (CustomAmountErrorLabel.IsVisible)
            CustomAmountErrorLabel.IsVisible = false;
    }

    private async void OnDonate2Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(2m);
    private async void OnDonate5Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(5m);
    private async void OnDonate10Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(10m);

    private async void OnCustomDonateClicked(object? sender, EventArgs e)
    {
        var raw = (CustomAmountEntry.Text ?? string.Empty).Trim().Replace(',', '.');
        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ||
            amount < 1m || amount > 500m)
        {
            TriggerHaptic();
            CustomAmountErrorLabel.Text = GetInvalidAmountMessage();
            CustomAmountErrorLabel.IsVisible = true;
            return;
        }

        CustomAmountErrorLabel.IsVisible = false;
        CustomAmountEntry.Unfocus();
        await StartCryptoBotDonateAsync(Math.Round(amount, 2));
    }

    private async Task StartCryptoBotDonateAsync(decimal amountUsd)
    {
        if (_isBusy) return;
        TriggerHaptic();
        _isBusy = true;
        SetDonateButtonsEnabled(false);

        try
        {
            var (invoice, error) = await _billingClient.CreateDonationInvoiceAsync(amountUsd);
            if (invoice is null || string.IsNullOrWhiteSpace(invoice.PayUrl))
            {
                await DisplayAlert(LocalizationManager.Instance["AppTitle"], error ?? "Failed to create invoice", "OK");
                return;
            }

            await Launcher.Default.OpenAsync(new Uri(invoice.PayUrl));
        }
        catch (Exception ex)
        {
            await DisplayAlert(LocalizationManager.Instance["AppTitle"], ex.Message, "OK");
        }
        finally
        {
            SetDonateButtonsEnabled(true);
            _isBusy = false;
        }
    }

    private void SetDonateButtonsEnabled(bool enabled)
    {
        Donate2Btn.IsEnabled = enabled;
        Donate5Btn.IsEnabled = enabled;
        Donate10Btn.IsEnabled = enabled;
        DonateCustomBtn.IsEnabled = enabled;
        CustomAmountEntry.IsEnabled = enabled;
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