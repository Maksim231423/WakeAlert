using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public sealed class OfflineCheckPage : ContentPage
{
    private readonly IBillingClient _billingClient;
    private readonly Action _onDismissed;
    private readonly Button _retryBtn;
    private readonly Label _errorLabel;
    private bool _isBusy;

    public OfflineCheckPage(IBillingClient billingClient, Action onDismissed)
    {
        _billingClient = billingClient;
        _onDismissed = onDismissed;

        Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Color.FromArgb("#0B0D12");

        var loc = LocalizationManager.Instance;

        var signalBars = new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new BoxView { WidthRequest = 4, HeightRequest = 9, CornerRadius = 2, Color = Color.FromArgb("#5E8BFF"), VerticalOptions = LayoutOptions.End },
                new BoxView { WidthRequest = 4, HeightRequest = 15, CornerRadius = 2, Color = Color.FromArgb("#5E8BFF"), Opacity = 0.55, VerticalOptions = LayoutOptions.End },
                new BoxView { WidthRequest = 4, HeightRequest = 21, CornerRadius = 2, Color = Color.FromArgb("#5A6478"), Opacity = 0.4, VerticalOptions = LayoutOptions.End }
            }
        };

        var iconBadge = new Border
        {
            WidthRequest = 56,
            HeightRequest = 56,
            HorizontalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            BackgroundColor = Color.FromArgb("#1A243B"),
            Stroke = Color.FromArgb("#304778"),
            StrokeThickness = 1,
            Content = signalBars
        };

        _errorLabel = new Label
        {
            Text = string.Empty,
            IsVisible = false,
            FontSize = 12,
            TextColor = Color.FromArgb("#D9535B"),
            HorizontalTextAlignment = TextAlignment.Center
        };

        _retryBtn = new Button
        {
            Text = loc["OfflineCheckRetryBtn"],
            HeightRequest = 52,
            CornerRadius = 14,
            BackgroundColor = Color.FromArgb("#5E8BFF"),
            TextColor = Color.FromArgb("#F1F4F9"),
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 6, 0, 0)
        };
        _retryBtn.Clicked += OnRetryClicked;

        var cardGradient = new LinearGradientBrush(
            [
                new GradientStop(Color.FromArgb("#181E2B"), 0.0f),
                new GradientStop(Color.FromArgb("#12161F"), 1.0f)
            ],
            new Point(0, 0),
            new Point(1, 1));

        Content = new Grid
        {
            Padding = new Thickness(20),
            Children =
            {
                new Border
                {
                    VerticalOptions = LayoutOptions.Center,
                    StrokeShape = new RoundRectangle { CornerRadius = 20 },
                    Background = cardGradient,
                    Stroke = Color.FromArgb("#252C3D"),
                    StrokeThickness = 1,
                    Padding = new Thickness(22, 28),
                    Content = new VerticalStackLayout
                    {
                        Spacing = 14,
                        Children =
                        {
                            iconBadge,
                            new Label
                            {
                                Text = loc["OfflineCheckTitle"],
                                FontSize = 20,
                                FontAttributes = FontAttributes.Bold,
                                TextColor = Color.FromArgb("#F1F4F9"),
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            new Label
                            {
                                Text = loc["OfflineCheckMessage"],
                                FontSize = 13,
                                TextColor = Color.FromArgb("#8E98AB"),
                                HorizontalTextAlignment = TextAlignment.Center,
                                LineHeight = 1.35
                            },
                            _errorLabel,
                            _retryBtn
                        }
                    }
                }
            }
        };
    }

    protected override bool OnBackButtonPressed() => true;

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_isBusy)
            return;

        _isBusy = true;
        var loc = LocalizationManager.Instance;
        _retryBtn.IsEnabled = false;
        _retryBtn.Text = loc["OfflineCheckCheckingBtn"];
        _errorLabel.IsVisible = false;

        try
        {
            var config = await _billingClient.GetAppConfigAsync();
            var status = AppVersionGuard.EvaluateLocalStatus();

            if (status == VersionGuardStatus.Outdated)
            {
                await Navigation.PopModalAsync(animated: false);
                await Navigation.PushModalAsync(
                    new ForceUpdatePage(
                        AppInfo.Current.VersionString,
                        config?.MinAppVersion ?? AppVersionGuard.CachedMinVersion,
                        config?.UpdateUrl ?? AppVersionGuard.CachedUpdateUrl),
                    animated: false);
                return;
            }

            if (status == VersionGuardStatus.Ok)
            {
                _onDismissed();
                await Navigation.PopModalAsync(animated: false);
                return;
            }

            _errorLabel.Text = loc["OfflineCheckStillNoNet"];
            _errorLabel.IsVisible = true;
        }
        finally
        {
            _retryBtn.IsEnabled = true;
            _retryBtn.Text = loc["OfflineCheckRetryBtn"];
            _isBusy = false;
        }
    }
}