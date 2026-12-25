using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public sealed class ForceUpdatePage : ContentPage
{
    private readonly string? _updateUrl;

    public ForceUpdatePage(string currentVersion, string requiredVersion, string? updateUrl)
    {
        _updateUrl = updateUrl;
        Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Color.FromArgb("#0B0D12");

        var loc = LocalizationManager.Instance;

        var iconBadge = new Border
        {
            WidthRequest = 56,
            HeightRequest = 56,
            HorizontalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            BackgroundColor = Color.FromArgb("#241F16"),
            Stroke = Color.FromArgb("#4A3E26"),
            StrokeThickness = 1,
            Content = new Label
            {
                Text = "↑",
                FontSize = 24,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#D4AF6A"),
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }
        };

        var versionPill = new Border
        {
            HorizontalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            BackgroundColor = Color.FromArgb("#1B212E"),
            Stroke = Color.FromArgb("#252C3D"),
            StrokeThickness = 1,
            Padding = new Thickness(12, 4),
            Content = new Label
            {
                Text = $"v{currentVersion}  →  v{requiredVersion}",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                CharacterSpacing = 0.6,
                TextColor = Color.FromArgb("#8E98AB")
            }
        };

        var downloadBtn = new Button
        {
            Text = loc["ForceUpdateButton"],
            HeightRequest = 52,
            CornerRadius = 14,
            BackgroundColor = Color.FromArgb("#5E8BFF"),
            TextColor = Color.FromArgb("#F1F4F9"),
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        };
        downloadBtn.Clicked += OnDownloadClicked;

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
                                Text = loc["ForceUpdateTitle"],
                                FontSize = 21,
                                FontAttributes = FontAttributes.Bold,
                                TextColor = Color.FromArgb("#F1F4F9"),
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            versionPill,
                            new Label
                            {
                                Text = string.Format(loc["ForceUpdateMessage"], currentVersion, requiredVersion),
                                FontSize = 13,
                                TextColor = Color.FromArgb("#8E98AB"),
                                HorizontalTextAlignment = TextAlignment.Center,
                                LineHeight = 1.35
                            },
                            downloadBtn
                        }
                    }
                }
            }
        };
    }

    protected override bool OnBackButtonPressed() => true;

    private async void OnDownloadClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_updateUrl))
            return;

        try
        {
            await Launcher.Default.OpenAsync(new Uri(_updateUrl));
        }
        catch
        {
        }
    }
}