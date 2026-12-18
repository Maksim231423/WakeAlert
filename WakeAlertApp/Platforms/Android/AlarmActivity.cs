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
    private TextView? _titleView;
    private TextView? _messageView;
    private TextView? _bubbleTimeView;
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

        // Edge-to-Edge с белыми иконками строки состояния (как на iOS)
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

        BuildTelegramIosUi();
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

    private void BuildTelegramIosUi()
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
                AndroidColor.ParseColor("#131D2B").ToArgb(),
                AndroidColor.ParseColor("#0E1621").ToArgb(),
                AndroidColor.ParseColor("#080D14").ToArgb()
            ]);
        _rootLayout.Background = bgGradient;

        // ============================================================
        // 1. ВЕРХНЯЯ ЧАСТЬ: пульсирующая иконка приложения + время + бейдж
        // ============================================================
        _headerContainer = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _headerContainer.SetGravity(GravityFlags.CenterHorizontal);
        _headerContainer.SetPadding(Dp(24), Dp(28), Dp(24), Dp(14));

        var pulseContainer = new FrameLayout(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(108), Dp(108))
        };

        var outerRing = CreatePulseRing(Dp(86), "#44FF453A");
        var innerRing = CreatePulseRing(Dp(86), "#663B82F6");

        _avatarCircle = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(68), Dp(68), GravityFlags.Center),
            Elevation = Dp(8)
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
        _avatarIconView.SetPadding(Dp(10), Dp(10), Dp(10), Dp(10));

        _avatarLetterView = new TextView(this)
        {
            Text = "!",
            Gravity = GravityFlags.Center,
            LayoutParameters = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent)
        };
        _avatarLetterView.SetTextColor(AndroidColor.White);
        _avatarLetterView.SetTextSize(ComplexUnitType.Sp, 26);
        _avatarLetterView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        _avatarCircle.AddView(_avatarIconView);
        _avatarCircle.AddView(_avatarLetterView);

        // Красный индикатор критической тревоги в углу круга
        var liveDot = new AndroidView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(16), Dp(16), GravityFlags.Center)
            {
                LeftMargin = Dp(23),
                TopMargin = Dp(23)
            },
            Elevation = Dp(10)
        };
        var dotBg = new GradientDrawable();
        dotBg.SetShape(ShapeType.Oval);
        dotBg.SetColor(AndroidColor.ParseColor("#FF453A").ToArgb());
        dotBg.SetStroke(Dp(2.5f), AndroidColor.ParseColor("#0E1621"));
        liveDot.Background = dotBg;

        pulseContainer.AddView(outerRing);
        pulseContainer.AddView(innerRing);
        pulseContainer.AddView(_avatarCircle);
        pulseContainer.AddView(liveDot);
        StartRingPulseAnimation(outerRing, innerRing);

        _clockView = new TextView(this)
        {
            Gravity = GravityFlags.Center,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(4)
            }
        };
        _clockView.SetTextColor(AndroidColor.White);
        _clockView.SetTextSize(ComplexUnitType.Sp, 38);
        _clockView.SetTypeface(Typeface.Create("sans-serif-light", TypefaceStyle.Normal), TypefaceStyle.Normal);

        _badgeView = new TextView(this)
        {
            Text = LocalizationManager.Instance["AlarmBadge"],
            Gravity = GravityFlags.Center,
            LetterSpacing = 0.08f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(8)
            }
        };
        _badgeView.SetTextColor(AndroidColor.ParseColor("#FF6961"));
        _badgeView.SetTextSize(ComplexUnitType.Sp, 11);
        _badgeView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);
        _badgeView.SetPadding(Dp(14), Dp(5), Dp(14), Dp(5));

        var badgeBg = new GradientDrawable();
        badgeBg.SetCornerRadius(Dp(20));
        badgeBg.SetColor(AndroidColor.ParseColor("#26FF453A").ToArgb());
        badgeBg.SetStroke(Dp(1), AndroidColor.ParseColor("#44FF453A"));
        _badgeView.Background = badgeBg;

        _headerContainer.AddView(pulseContainer);
        _headerContainer.AddView(_clockView);
        _headerContainer.AddView(_badgeView);

        // ============================================================
        // 2. ЦЕНТР: Скроллируемый «пузырь» сообщения Telegram iOS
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
        scrollContent.SetPadding(Dp(18), Dp(8), Dp(18), Dp(18));

        var messageBubble = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Elevation = Dp(6),
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        messageBubble.SetPadding(Dp(18), Dp(16), Dp(18), Dp(14));

        float r = Dp(20);
        float tail = Dp(6);
        var bubbleBg = new GradientDrawable();
        bubbleBg.SetColor(AndroidColor.ParseColor("#182533").ToArgb());
        bubbleBg.SetCornerRadii([r, r, r, r, r, r, tail, tail]);
        bubbleBg.SetStroke(Dp(1), AndroidColor.ParseColor("#26384C"));
        messageBubble.Background = bubbleBg;

        _titleView = new TextView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _titleView.SetTextColor(AndroidColor.ParseColor("#64B5F6"));
        _titleView.SetTextSize(ComplexUnitType.Sp, 17);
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
        _messageView.SetTextColor(AndroidColor.ParseColor("#F1F5F9"));
        _messageView.SetTextSize(ComplexUnitType.Sp, 16);
        _messageView.SetLineSpacing(Dp(3), 1.15f);

        _bubbleTimeView = new TextView(this)
        {
            Gravity = GravityFlags.End,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10)
            }
        };
        _bubbleTimeView.SetTextColor(AndroidColor.ParseColor("#6C8299"));
        _bubbleTimeView.SetTextSize(ComplexUnitType.Sp, 12);

        messageBubble.AddView(_titleView);
        messageBubble.AddView(_messageView);
        messageBubble.AddView(_bubbleTimeView);

        scrollContent.AddView(messageBubble);
        scrollView.AddView(scrollContent);

        // ============================================================
        // 3. НИЖНЯЯ ПАНЕЛЬ С ВЕРХНЕЙ РАЗДЕЛИТЕЛЬНОЙ ПОЛОСКОЙ И КНОПКОЙ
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
        topDivider.SetBackgroundColor(AndroidColor.ParseColor("#2B3B4E"));

        _bottomDock = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
        };
        _bottomDock.SetBackgroundColor(AndroidColor.ParseColor("#0F1824"));
        _bottomDock.SetPadding(Dp(20), Dp(16), Dp(20), Dp(24));

        _stopButton = new AndroidButton(this)
        {
            Text = LocalizationManager.Instance["StopSirenButton"],
            LetterSpacing = 0.04f,
            StateListAnimator = null,
            Elevation = Dp(6),
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                Dp(58))
        };
        _stopButton.SetAllCaps(false);
        _stopButton.SetTextColor(AndroidColor.White);
        _stopButton.SetTextSize(ComplexUnitType.Sp, 17);
        _stopButton.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);

        var btnContent = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [
                AndroidColor.ParseColor("#FF453A").ToArgb(),
                AndroidColor.ParseColor("#DC2626").ToArgb()
            ]);
        btnContent.SetCornerRadius(Dp(16));
        btnContent.SetStroke(Dp(1), AndroidColor.ParseColor("#38FFFFFF"));

        var btnMask = new GradientDrawable();
        btnMask.SetCornerRadius(Dp(16));
        btnMask.SetColor(AndroidColor.White.ToArgb());

        var rippleColor = AndroidColorStateList.ValueOf(AndroidColor.ParseColor("#55FFFFFF"));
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
                        .ScaleX(0.94f)
                        .ScaleY(0.94f)
                        .Alpha(0.90f)
                        .SetDuration(90)
                        .SetInterpolator(new DecelerateInterpolator())
                        .Start();
                    break;

                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    _stopButton.Animate()?
                        .ScaleX(1.0f)
                        .ScaleY(1.0f)
                        .Alpha(1.0f)
                        .SetDuration(240)
                        .SetInterpolator(new OvershootInterpolator(2.2f))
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
                _headerContainer.SetPadding(Dp(24), topInset + Dp(20), Dp(24), Dp(14));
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
            _badgeView.Text = loc["AlarmBadge"];

        if (_stopButton is not null)
            _stopButton.Text = loc["StopSirenButton"];

        if (_titleView is not null)
            _titleView.Text = title;

        if (_messageView is not null)
        {
            _messageView.Text = message;
            _messageView.Visibility = string.IsNullOrWhiteSpace(message)
                ? ViewStates.Gone
                : ViewStates.Visible;
        }

        if (_bubbleTimeView is not null)
            _bubbleTimeView.Text = $"{loc["AppTitle"]} • {nowText}";

        UpdateAvatarIcon(packageName, title);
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

        if (hasAppIcon)
        {
            var darkBg = new GradientDrawable();
            darkBg.SetShape(ShapeType.Oval);
            darkBg.SetColor(AndroidColor.ParseColor("#182533").ToArgb());
            darkBg.SetStroke(Dp(1.5f), AndroidColor.ParseColor("#334D66"));
            _avatarCircle.Background = darkBg;
        }
        else
        {
            var gradientBg = new GradientDrawable(
                GradientDrawable.Orientation.TlBr,
                [
                    AndroidColor.ParseColor("#38BDF8").ToArgb(),
                    AndroidColor.ParseColor("#2563EB").ToArgb()
                ]);
            gradientBg.SetShape(ShapeType.Oval);
            gradientBg.SetStroke(Dp(1.5f), AndroidColor.ParseColor("#55FFFFFF"));
            _avatarCircle.Background = gradientBg;
        }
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
        drawable.SetStroke(Dp(2.5f), AndroidColor.ParseColor(hexColor));
        ring.Background = drawable;
        return ring;
    }

    private void StartRingPulseAnimation(AndroidView ring1, AndroidView ring2)
    {
        var set = new AnimatorSet();
        var a1 = BuildSingleRingWave(ring1, startDelayMs: 0);
        var a2 = BuildSingleRingWave(ring2, startDelayMs: 750);
        set.PlayTogether(a1, a2);
        set.Start();
        _ringPulseSet = set;
    }

    private static AnimatorSet BuildSingleRingWave(AndroidView ring, long startDelayMs)
    {
        var sx = ObjectAnimator.OfFloat(ring, "scaleX", 0.78f, 1.48f)!;
        var sy = ObjectAnimator.OfFloat(ring, "scaleY", 0.78f, 1.48f)!;
        var alpha = ObjectAnimator.OfFloat(ring, "alpha", 0.9f, 0f)!;

        foreach (var anim in new[] { sx, sy, alpha })
        {
            anim.SetDuration(1500);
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
        var anim = ObjectAnimator.OfFloat(button, "alpha", 1.0f, 0.86f)!;
        anim.SetDuration(950);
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
        _rootLayout.ScaleX = 0.96f;
        _rootLayout.ScaleY = 0.96f;
        _rootLayout.Animate()?
            .Alpha(1f)
            .ScaleX(1f)
            .ScaleY(1f)
            .SetDuration(240)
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
            .ScaleX(0.95f)
            .ScaleY(0.95f)
            .SetDuration(170)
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