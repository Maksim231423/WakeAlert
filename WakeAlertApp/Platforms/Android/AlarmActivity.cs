using Android.Animation;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AndroidX.Core.View;
using AndroidButton = Android.Widget.Button;
using AndroidColor = Android.Graphics.Color;
using AndroidColorStateList = Android.Content.Res.ColorStateList;
using AndroidImageView = Android.Widget.ImageView;
using AndroidScrollView = Android.Widget.ScrollView;
using AndroidView = Android.Views.View;

namespace WakeAlertApp.Services;

[Activity(
    Exported = false,
    LaunchMode = LaunchMode.SingleTask,
    ExcludeFromRecents = true,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar")]
public sealed class AlarmActivity : Activity
{
    private LinearLayout? _rootLayout;
    private LinearLayout? _headerContainer;
    private LinearLayout? _bottomDock;
    private FrameLayout? _avatarCircle;
    private AndroidImageView? _avatarIconView;
    private TextView? _avatarLetterView;
    private TextView? _clockView;
    private TextView? _badgeView;
    private TextView? _sourceMetaView;
    private TextView? _bubbleTimeView;
    private TextView? _titleView;
    private TextView? _messageView;
    private AndroidButton? _stopButton;

    private AnimatorSet? _ringPulseSet;
    private ObjectAnimator? _buttonBreathAnim;
    private bool _isDismissing;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (OperatingSystem.IsAndroidVersionAtLeast(27))
        {
            SetShowWhenLocked(true);
            SetTurnScreenOn(true);
        }

        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        // Edge-to-Edge со светлыми иконками строки состояния
        if (Window is not null)
        {
            WindowCompat.SetDecorFitsSystemWindows(Window, false);
            var controller = WindowCompat.GetInsetsController(Window, Window.DecorView);
            if (controller is not null)
            {
                controller.AppearanceLightStatusBars = false;
                controller.AppearanceLightNavigationBars = false;
            }
        }

        BuildWakeAlertUi();
        UpdateContent(Intent);
        PlayEntranceAnimation();

        SirenForegroundService.RunningStateChanged += OnSirenStateChanged;

        if (!SirenForegroundService.IsRunning)
        {
            Finish();
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        UpdateContent(intent);
    }

    protected override void OnDestroy()
    {
        SirenForegroundService.RunningStateChanged -= OnSirenStateChanged;
        _ringPulseSet?.Cancel();
        _ringPulseSet?.Dispose();
        _buttonBreathAnim?.Cancel();
        _buttonBreathAnim?.Dispose();
        base.OnDestroy();
    }

    private void OnSirenStateChanged(object? sender, bool isRunning)
    {
        if (!isRunning && !_isDismissing)
        {
            RunOnUiThread(Finish);
        }
    }

    private void BuildWakeAlertUi()
    {
        _rootLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };

        var bgGradient = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [
                AndroidColor.ParseColor("#11151E").ToArgb(),
                AndroidColor.ParseColor("#0B0D12").ToArgb(),
                AndroidColor.ParseColor("#0B0D12").ToArgb()
            ]);
        _rootLayout.Background = bgGradient;

        // ============================================================
        // 1. ВЕРХНЯЯ ЧАСТЬ: радар-кольца, иконка, время, статус-пилюля
        // ============================================================
        _headerContainer = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _headerContainer.SetGravity(GravityFlags.CenterHorizontal);
        _headerContainer.SetPadding(Dp(20), Dp(28), Dp(20), Dp(12));

        var pulseContainer = new FrameLayout(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(116), Dp(116))
        };

        var outerRing = CreatePulseRing(Dp(86), "#66D9535B");
        var innerRing = CreatePulseRing(Dp(86), "#3AD9535B");

        _avatarCircle = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(68), Dp(68), GravityFlags.Center)
        };
        ApplyAvatarBackground(hasAppIcon: false);

        _avatarIconView = new AndroidImageView(this)
        {
            Visibility = ViewStates.Gone,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        _avatarIconView.SetScaleType(AndroidImageView.ScaleType.FitCenter);
        _avatarIconView.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));

        _avatarLetterView = new TextView(this)
        {
            Text = "!",
            Gravity = GravityFlags.Center,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        _avatarLetterView.SetTextColor(AndroidColor.ParseColor("#5E8BFF"));
        _avatarLetterView.SetTextSize(ComplexUnitType.Sp, 24);
        _avatarLetterView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        _avatarCircle.AddView(_avatarIconView);
        _avatarCircle.AddView(_avatarLetterView);

        pulseContainer.AddView(outerRing);
        pulseContainer.AddView(innerRing);
        pulseContainer.AddView(_avatarCircle);
        StartRingPulseAnimation(outerRing, innerRing);

        _clockView = new TextView(this)
        {
            Gravity = GravityFlags.Center,
            LetterSpacing = -0.02f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(8)
            }
        };
        _clockView.SetTextColor(AndroidColor.ParseColor("#F1F4F9"));
        _clockView.SetTextSize(ComplexUnitType.Sp, 44);
        _clockView.SetTypeface(Typeface.Create("sans-serif-light", TypefaceStyle.Normal), TypefaceStyle.Normal);

        // Аккуратная статус-пилюля (точка 8x8 + текст)
        var badgePill = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10)
            }
        };
        badgePill.SetGravity(GravityFlags.CenterVertical);
        badgePill.SetPadding(Dp(12), Dp(6), Dp(14), Dp(6));

        var badgeBg = new GradientDrawable();
        badgeBg.SetCornerRadius(Dp(20));
        badgeBg.SetColor(AndroidColor.ParseColor("#2A1519").ToArgb());
        badgeBg.SetStroke(Math.Max(1, Dp(1)), AndroidColor.ParseColor("#57252B"));
        badgePill.Background = badgeBg;

        var badgeDot = new AndroidView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(8), Dp(8))
            {
                RightMargin = Dp(8)
            }
        };
        var badgeDotBg = new GradientDrawable();
        badgeDotBg.SetShape(ShapeType.Oval);
        badgeDotBg.SetColor(AndroidColor.ParseColor("#D9535B").ToArgb());
        badgeDot.Background = badgeDotBg;

        _badgeView = new TextView(this)
        {
            Text = LocalizationManager.Instance["AlarmBadge"],
            Gravity = GravityFlags.CenterVertical,
            LetterSpacing = 0.09f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _badgeView.SetTextColor(AndroidColor.ParseColor("#D9535B"));
        _badgeView.SetTextSize(ComplexUnitType.Sp, 11);
        _badgeView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        badgePill.AddView(badgeDot);
        badgePill.AddView(_badgeView);

        _headerContainer.AddView(pulseContainer);
        _headerContainer.AddView(_clockView);
        _headerContainer.AddView(badgePill);

        // ============================================================
        // 2. ЦЕНТР: Премиальная карточка события
        // ============================================================
        var scrollView = new AndroidScrollView(this)
        {
            FillViewport = true,
            VerticalScrollBarEnabled = true,
            OverScrollMode = OverScrollMode.IfContentScrolls,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                0,
                1f)
        };

        var scrollContent = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        scrollContent.SetGravity(GravityFlags.CenterVertical);
        scrollContent.SetPadding(Dp(20), Dp(10), Dp(20), Dp(20));

        var alertCard = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        alertCard.SetPadding(Dp(20), Dp(16), Dp(20), Dp(20));

        var cardBg = new GradientDrawable(
            GradientDrawable.Orientation.TlBr,
            [
                AndroidColor.ParseColor("#181E2B").ToArgb(),
                AndroidColor.ParseColor("#12161F").ToArgb()
            ]);
        cardBg.SetCornerRadius(Dp(18));
        cardBg.SetStroke(Math.Max(1, Dp(1)), AndroidColor.ParseColor("#252C3D"));
        alertCard.Background = cardBg;

        // Мета-строка карточки: источник слева, время справа
        var metaRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        metaRow.SetGravity(GravityFlags.CenterVertical);

        var metaAccentDot = new AndroidView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(6), Dp(6))
            {
                RightMargin = Dp(8)
            }
        };
        var metaDotBg = new GradientDrawable();
        metaDotBg.SetShape(ShapeType.Oval);
        metaDotBg.SetColor(AndroidColor.ParseColor("#5E8BFF").ToArgb());
        metaAccentDot.Background = metaDotBg;

        _sourceMetaView = new TextView(this)
        {
            LetterSpacing = 0.08f,
            LayoutParameters = new LinearLayout.LayoutParams(
                0,
                ViewGroup.LayoutParams.WrapContent,
                1f)
        };
        _sourceMetaView.SetTextColor(AndroidColor.ParseColor("#8E98AB"));
        _sourceMetaView.SetTextSize(ComplexUnitType.Sp, 11);
        _sourceMetaView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        _bubbleTimeView = new TextView(this)
        {
            Gravity = GravityFlags.End,
            LetterSpacing = 0.04f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _bubbleTimeView.SetTextColor(AndroidColor.ParseColor("#5A6478"));
        _bubbleTimeView.SetTextSize(ComplexUnitType.Sp, 11);
        _bubbleTimeView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        metaRow.AddView(metaAccentDot);
        metaRow.AddView(_sourceMetaView);
        metaRow.AddView(_bubbleTimeView);

        var cardDivider = new AndroidView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                Math.Max(1, Dp(1)))
            {
                TopMargin = Dp(12),
                BottomMargin = Dp(14)
            }
        };
        cardDivider.SetBackgroundColor(AndroidColor.ParseColor("#1F2534"));

        _titleView = new TextView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _titleView.SetTextColor(AndroidColor.ParseColor("#F1F4F9"));
        _titleView.SetTextSize(ComplexUnitType.Sp, 19);
        _titleView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        _messageView = new TextView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(8)
            }
        };
        _messageView.SetTextColor(AndroidColor.ParseColor("#B8C1D1"));
        _messageView.SetTextSize(ComplexUnitType.Sp, 15);
        _messageView.SetLineSpacing(Dp(3), 1.2f);

        alertCard.AddView(metaRow);
        alertCard.AddView(cardDivider);
        alertCard.AddView(_titleView);
        alertCard.AddView(_messageView);

        scrollContent.AddView(alertCard);
        scrollView.AddView(scrollContent);

        // ============================================================
        // 3. НИЖНЯЯ ПАНЕЛЬ С ТОНКИМ РАЗДЕЛИТЕЛЕМ И КНОПКОЙ ОСТАНОВКИ
        // ============================================================
        var bottomWrapper = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };

        var topDivider = new AndroidView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                Math.Max(1, Dp(1)))
        };
        topDivider.SetBackgroundColor(AndroidColor.ParseColor("#1F2534"));

        _bottomDock = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _bottomDock.SetBackgroundColor(AndroidColor.ParseColor("#0B0D12"));
        _bottomDock.SetPadding(Dp(20), Dp(16), Dp(20), Dp(24));

        _stopButton = new AndroidButton(this)
        {
            Text = LocalizationManager.Instance["StopSirenButton"],
            LetterSpacing = 0.03f,
            StateListAnimator = null,
            Elevation = 0f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                Dp(54))
        };
        _stopButton.SetAllCaps(false);
        _stopButton.SetTextColor(AndroidColor.ParseColor("#F1F4F9"));
        _stopButton.SetTextSize(ComplexUnitType.Sp, 15);
        _stopButton.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        var btnContent = new GradientDrawable();
        btnContent.SetCornerRadius(Dp(14));
        btnContent.SetColor(AndroidColor.ParseColor("#D9535B").ToArgb());

        var btnMask = new GradientDrawable();
        btnMask.SetCornerRadius(Dp(14));
        btnMask.SetColor(AndroidColor.White.ToArgb());

        var rippleColor = AndroidColorStateList.ValueOf(AndroidColor.ParseColor("#33FFFFFF"));
        _stopButton.Background = new RippleDrawable(rippleColor, btnContent, btnMask);

        _stopButton.Touch += (_, e) =>
        {
            if (e.Event is null || _isDismissing)
                return;

            switch (e.Event.Action)
            {
                case MotionEventActions.Down:
                    _stopButton.PerformHapticFeedback(FeedbackConstants.KeyboardTap);
                    _stopButton.Animate()?
                        .ScaleX(0.96f)
                        .ScaleY(0.96f)
                        .Alpha(0.90f)
                        .SetDuration(85)
                        .SetInterpolator(new DecelerateInterpolator())
                        .Start();
                    break;

                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    _stopButton.Animate()?
                        .ScaleX(1.0f)
                        .ScaleY(1.0f)
                        .Alpha(1.0f)
                        .SetDuration(220)
                        .SetInterpolator(new OvershootInterpolator(1.8f))
                        .Start();
                    break;
            }

            e.Handled = false;
        };

        _stopButton.Click += (_, _) => StopSirenWithAnimation();

        StartButtonBreathingAnimation(_stopButton);

        _bottomDock.AddView(_stopButton);
        bottomWrapper.AddView(topDivider);
        bottomWrapper.AddView(_bottomDock);

        _rootLayout.AddView(_headerContainer);
        _rootLayout.AddView(scrollView);
        _rootLayout.AddView(bottomWrapper);

        ViewCompat.SetOnApplyWindowInsetsListener(
            _rootLayout,
            new EdgeToEdgeInsetsListener((topInset, bottomInset) =>
            {
                _headerContainer.SetPadding(Dp(20), topInset + Dp(24), Dp(20), Dp(12));
                _bottomDock.SetPadding(Dp(20), Dp(16), Dp(20), bottomInset + Dp(20));
            }));

        SetContentView(_rootLayout);
    }

    private void UpdateContent(Intent? intent)
    {
        var loc = LocalizationManager.Instance;
        var payload = SirenForegroundService.ActivePayload;

        var rawTitle = intent?.GetStringExtra(SirenForegroundService.ExtraTitle) ?? payload?.Title;
        var title = string.IsNullOrWhiteSpace(rawTitle) ? loc["AppTitle"] : rawTitle;

        var message = intent?.GetStringExtra(SirenForegroundService.ExtraMessage)
                      ?? payload?.Message
                      ?? string.Empty;

        var packageName = intent?.GetStringExtra(SirenForegroundService.ExtraPackageName)
                          ?? payload?.PackageName;

        var nowText = DateTime.Now.ToString("HH:mm");

        if (_clockView is not null)
            _clockView.Text = nowText;

        if (_badgeView is not null)
            _badgeView.Text = loc["AlarmBadge"].ToUpperInvariant();

        if (_stopButton is not null)
            _stopButton.Text = loc["StopSirenButton"];

        if (_sourceMetaView is not null)
            _sourceMetaView.Text = ResolveSourceLabel(packageName, loc["AppTitle"]).ToUpperInvariant();

        if (_bubbleTimeView is not null)
            _bubbleTimeView.Text = nowText;

        if (_titleView is not null)
            _titleView.Text = title;

        if (_messageView is not null)
        {
            _messageView.Text = message;
            _messageView.Visibility = string.IsNullOrWhiteSpace(message)
                ? ViewStates.Gone
                : ViewStates.Visible;
        }

        UpdateAvatarIcon(packageName, title);
    }

    private string ResolveSourceLabel(string? packageName, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(packageName) && PackageManager is not null)
        {
            try
            {
                var appInfo = PackageManager.GetApplicationInfo(packageName, 0);
                var label = PackageManager.GetApplicationLabel(appInfo)?.ToString();
                if (!string.IsNullOrWhiteSpace(label))
                    return label;
            }
            catch
            {
            }
        }

        return fallback;
    }

    private void UpdateAvatarIcon(string? packageName, string fallbackTitle)
    {
        Drawable? appIcon = null;

        if (!string.IsNullOrWhiteSpace(packageName) && PackageManager is not null)
        {
            try
            {
                appIcon = PackageManager.GetApplicationIcon(packageName);
            }
            catch (PackageManager.NameNotFoundException)
            {
                appIcon = null;
            }
        }

        if (appIcon is not null && _avatarIconView is not null && _avatarLetterView is not null)
        {
            ApplyAvatarBackground(hasAppIcon: true);
            _avatarIconView.SetImageDrawable(appIcon);
            _avatarIconView.Visibility = ViewStates.Visible;
            _avatarLetterView.Visibility = ViewStates.Gone;
        }
        else if (_avatarIconView is not null && _avatarLetterView is not null)
        {
            ApplyAvatarBackground(hasAppIcon: false);
            _avatarIconView.SetImageDrawable(null);
            _avatarIconView.Visibility = ViewStates.Gone;
            _avatarLetterView.Text = ExtractAvatarInitial(fallbackTitle);
            _avatarLetterView.Visibility = ViewStates.Visible;
        }
    }

    private void ApplyAvatarBackground(bool hasAppIcon)
    {
        if (_avatarCircle is null)
            return;

        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Oval);

        if (hasAppIcon)
        {
            bg.SetColor(AndroidColor.ParseColor("#131720").ToArgb());
            bg.SetStroke(Math.Max(1, Dp(1)), AndroidColor.ParseColor("#252C3D"));
        }
        else
        {
            bg.SetColor(AndroidColor.ParseColor("#1A243B").ToArgb());
            bg.SetStroke(Math.Max(1, Dp(1)), AndroidColor.ParseColor("#304778"));
        }

        _avatarCircle.Background = bg;
    }

    private static string ExtractAvatarInitial(string title)
    {
        foreach (var ch in title)
        {
            if (char.IsLetterOrDigit(ch))
                return char.ToUpperInvariant(ch).ToString();
        }
        return "!";
    }

    private AndroidView CreatePulseRing(int sizePx, string hexColor)
    {
        var ring = new AndroidView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(sizePx, sizePx, GravityFlags.Center)
        };
        var drawable = new GradientDrawable();
        drawable.SetShape(ShapeType.Oval);
        drawable.SetColor(AndroidColor.Transparent.ToArgb());
        drawable.SetStroke(Math.Max(1, Dp(1.5f)), AndroidColor.ParseColor(hexColor));
        ring.Background = drawable;
        return ring;
    }

    private void StartRingPulseAnimation(AndroidView ring1, AndroidView ring2)
    {
        var set = new AnimatorSet();
        var a1 = BuildSingleRingWave(ring1, startDelayMs: 0);
        var a2 = BuildSingleRingWave(ring2, startDelayMs: 850);
        set.PlayTogether(a1, a2);
        set.Start();
        _ringPulseSet = set;
    }

    private static AnimatorSet BuildSingleRingWave(AndroidView ring, long startDelayMs)
    {
        var sx = ObjectAnimator.OfFloat(ring, "scaleX", 0.80f, 1.44f)!;
        var sy = ObjectAnimator.OfFloat(ring, "scaleY", 0.80f, 1.44f)!;
        var alpha = ObjectAnimator.OfFloat(ring, "alpha", 0.85f, 0f)!;

        foreach (var anim in new[] { sx, sy, alpha })
        {
            anim.SetDuration(1700);
            anim.StartDelay = startDelayMs;
            anim.RepeatCount = ValueAnimator.Infinite;
            anim.RepeatMode = ValueAnimatorRepeatMode.Restart;
            anim.SetInterpolator(new DecelerateInterpolator());
        }

        var wave = new AnimatorSet();
        wave.PlayTogether(sx, sy, alpha);
        return wave;
    }

    private void StartButtonBreathingAnimation(AndroidView button)
    {
        var anim = ObjectAnimator.OfFloat(button, "alpha", 1.0f, 0.88f)!;
        anim.SetDuration(1100);
        anim.RepeatCount = ValueAnimator.Infinite;
        anim.RepeatMode = ValueAnimatorRepeatMode.Reverse;
        anim.SetInterpolator(new AccelerateDecelerateInterpolator());
        anim.Start();
        _buttonBreathAnim = anim;
    }

    private void PlayEntranceAnimation()
    {
        if (_rootLayout is null)
            return;

        _rootLayout.Alpha = 0f;
        _rootLayout.ScaleX = 0.97f;
        _rootLayout.ScaleY = 0.97f;
        _rootLayout.Animate()?
            .Alpha(1f)
            .ScaleX(1f)
            .ScaleY(1f)
            .SetDuration(220)
            .SetInterpolator(new DecelerateInterpolator())
            .Start();
    }

    private void StopSirenWithAnimation()
    {
        if (_isDismissing)
            return;

        _isDismissing = true;
        _buttonBreathAnim?.Cancel();

        var stopIntent = new Intent(this, typeof(SirenForegroundService));
        stopIntent.SetAction(SirenForegroundService.ActionStop);
        StartService(stopIntent);

        if (_rootLayout is null)
        {
            Finish();
            return;
        }

        _rootLayout.Animate()?
            .Alpha(0f)
            .ScaleX(0.96f)
            .ScaleY(0.96f)
            .SetDuration(160)
            .SetInterpolator(new AccelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(Finish))
            .Start();
    }

    private int Dp(float dp) =>
        (int)Math.Round(dp * (Resources?.DisplayMetrics?.Density ?? 3f));

    private sealed class EdgeToEdgeInsetsListener(Action<int, int> onInsets)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat? OnApplyWindowInsets(AndroidView? v, WindowInsetsCompat? insets)
        {
            if (insets is null)
                return null;

            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            if (bars is not null)
            {
                onInsets(bars.Top, bars.Bottom);
            }

            return insets;
        }
    }
}