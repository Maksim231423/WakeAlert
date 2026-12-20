using System.Text.Json;

namespace WakeAlertApp.Models;

public sealed class CallRuleConfig
{
    public bool AllowGsm { get; set; } = true;
    public bool AllowTelegram { get; set; } = true;
    public bool AllowWhatsApp { get; set; }
    public bool AllowViber { get; set; }
    public bool AllowInstagram { get; set; }
    public bool AllowOtherSocial { get; set; }

    // Автоматически глушить сирену, как только пользователь взял трубку или звонок сбросился
    public bool AutoStopOnCallEnd { get; set; } = true;

    public bool HasAnyChannel =>
        AllowGsm || AllowTelegram || AllowWhatsApp || AllowViber || AllowInstagram || AllowOtherSocial;

    public string ToJson() => JsonSerializer.Serialize(this);

    public static CallRuleConfig FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new CallRuleConfig();

        try
        {
            return JsonSerializer.Deserialize<CallRuleConfig>(json) ?? new CallRuleConfig();
        }
        catch
        {
            return new CallRuleConfig();
        }
    }
}