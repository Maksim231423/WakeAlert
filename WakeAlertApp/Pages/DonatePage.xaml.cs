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
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        var config = await _billingClient.GetAppConfigAsync();
        RenderConfig(config);
    }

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
                TextColor = Color.FromArgb("#F8FAFC"),
                VerticalOptions = LayoutOptions.Center
            });

            if (!string.IsNullOrWhiteSpace(wallet.Tag))
            {
                nameStack.Children.Add(new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = 6 },
                    BackgroundColor = Color.FromArgb("#064E3B"),
                    StrokeThickness = 0,
                    Padding = new Thickness(7, 2),
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = wallet.Tag,
                        FontSize = 10,
                        FontAttributes = FontAttributes.Bold,
                        TextColor = Color.FromArgb("#34D399")
                    }
                });
            }

            var copyBtn = new Button
            {
                Text = loc["DonateCopyBtn"],
                HeightRequest = 32,
                Padding = new Thickness(12, 0),
                CornerRadius = 9,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                BackgroundColor = Color.FromArgb("#1E293B"),
                TextColor = Color.FromArgb("#93C5FD")
            };

            string addr = wallet.Address;
            copyBtn.Clicked += async (_, _) =>
            {
                TriggerHaptic();
                await Clipboard.Default.SetTextAsync(addr);
                copyBtn.Text = loc["CopiedToast"];
                copyBtn.BackgroundColor = Color.FromArgb("#065F46");
                copyBtn.TextColor = Color.FromArgb("#ECFDF5");
                await Task.Delay(1500);
                copyBtn.Text = loc["DonateCopyBtn"];
                copyBtn.BackgroundColor = Color.FromArgb("#1E293B");
                copyBtn.TextColor = Color.FromArgb("#93C5FD");
            };

            topRow.Add(nameStack, 0, 0);
            topRow.Add(copyBtn, 1, 0);

            var addrLabel = new Label
            {
                Text = addr,
                FontSize = 12,
                TextColor = Color.FromArgb("#94A3B8"),
                LineBreakMode = LineBreakMode.MiddleTruncation
            };

            var stack = new VerticalStackLayout { Spacing = 8 };
            stack.Children.Add(topRow);
            stack.Children.Add(new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 10 },
                BackgroundColor = Color.FromArgb("#0B0E14"),
                Stroke = Color.FromArgb("#1E2634"),
                StrokeThickness = 1,
                Padding = new Thickness(10, 8),
                Content = addrLabel
            });

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 16 },
                BackgroundColor = Color.FromArgb("#131822"),
                Stroke = Color.FromArgb("#242D3D"),
                StrokeThickness = 1,
                Padding = new Thickness(14, 12),
                Content = stack
            };

            WalletsListContainer.Children.Add(card);
        }
    }

    private async void OnDonate2Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(2m);
    private async void OnDonate5Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(5m);
    private async void OnDonate10Clicked(object? sender, EventArgs e) => await StartCryptoBotDonateAsync(10m);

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