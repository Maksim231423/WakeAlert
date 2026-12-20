using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public enum CallChannelKind
{
    Gsm,
    Telegram,
    WhatsApp,
    Viber,
    Instagram,
    OtherSocial
}

public static class CallChannelCatalog
{
    private static readonly HashSet<string> KnownDialerPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.samsung.android.incallui",
        "com.samsung.android.dialer",
        "com.google.android.dialer",
        "com.android.incallui",
        "com.android.dialer",
        "com.android.phone",
        "com.android.server.telecom",
        "com.miui.phone",
        "com.xiaomi.phone",
        "com.oplus.incallui",
        "com.coloros.incallui",
        "com.oneplus.dialer",
        "com.huawei.contacts",
        "com.hihonor.contacts",
        "com.vivo.dialer",
        "com.asus.contacts",
        "com.sonyericsson.android.socialphonebook"
    };

    private static readonly HashSet<string> TelegramPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "org.telegram.messenger",
        "org.telegram.messenger.web",
        "org.telegram.plus",
        "org.thunderdog.challegram",
        "nekox.messenger",
        "tw.nekomimi.nekogram",
        "com.exteragram.messenger",
        "xyz.nextalone.nagram",
        "app.nicegram"
    };

    private static readonly HashSet<string> WhatsAppPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.whatsapp",
        "com.whatsapp.w4b"
    };

    private static readonly HashSet<string> ViberPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.viber.voip"
    };

    private static readonly HashSet<string> InstagramPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.instagram.android"
    };

    public static bool IsDialerPackage(string? packageName, string? defaultDialerPackage)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return false;

        if (!string.IsNullOrWhiteSpace(defaultDialerPackage) &&
            string.Equals(packageName, defaultDialerPackage, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return KnownDialerPackages.Contains(packageName) ||
               packageName.Contains("incallui", StringComparison.OrdinalIgnoreCase) ||
               packageName.EndsWith(".dialer", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsKnownCallApp(string? packageName, string? defaultDialerPackage)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return false;

        return IsDialerPackage(packageName, defaultDialerPackage) ||
               TelegramPackages.Contains(packageName) ||
               WhatsAppPackages.Contains(packageName) ||
               ViberPackages.Contains(packageName) ||
               InstagramPackages.Contains(packageName);
    }

    public static CallChannelKind ClassifyPackage(string packageName, string? defaultDialerPackage)
    {
        if (IsDialerPackage(packageName, defaultDialerPackage))
            return CallChannelKind.Gsm;
        if (TelegramPackages.Contains(packageName))
            return CallChannelKind.Telegram;
        if (WhatsAppPackages.Contains(packageName))
            return CallChannelKind.WhatsApp;
        if (ViberPackages.Contains(packageName))
            return CallChannelKind.Viber;
        if (InstagramPackages.Contains(packageName))
            return CallChannelKind.Instagram;

        return CallChannelKind.OtherSocial;
    }

    public static bool IsChannelAllowed(CallRuleConfig cfg, CallChannelKind kind) => kind switch
    {
        CallChannelKind.Gsm => cfg.AllowGsm,
        CallChannelKind.Telegram => cfg.AllowTelegram,
        CallChannelKind.WhatsApp => cfg.AllowWhatsApp,
        CallChannelKind.Viber => cfg.AllowViber,
        CallChannelKind.Instagram => cfg.AllowInstagram,
        CallChannelKind.OtherSocial => cfg.AllowOtherSocial,
        _ => false
    };
}