using SQLite;

namespace WakeAlertApp.Models;

public enum RuleSourceType
{
    Notification = 0,
    CloudCrypto = 1,
    IncomingCall = 2
}

[Table("AlertRules")]
public sealed class AlertRule
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public RuleSourceType SourceType { get; set; } = RuleSourceType.Notification;

    public bool IsEnabled { get; set; } = true;

    // Для уведомлений: пакет приложения (пусто = любое приложение)
    public string PackageName { get; set; } = string.Empty;

    // Для уведомлений: отправитель; для звонков: имя контакта и/или номер телефона (через запятую)
    public string SenderFilter { get; set; } = string.Empty;

    // Ключевые слова для срабатывания (через запятую)
    public string IncludeKeywords { get; set; } = string.Empty;

    // Слова-исключения (через запятую)
    public string ExcludeKeywords { get; set; } = string.Empty;

    // Ночное расписание (поддерживает переход через полночь, напр. 23:00 - 07:00)
    public bool UseSchedule { get; set; }
    public string ScheduleStart { get; set; } = "23:00";
    public string ScheduleEnd { get; set; } = "07:00";

    // Защита от спама (не будить повторно чаще раза в N секунд)
    public int CooldownSeconds { get; set; } = 30;
    public DateTime? LastTriggeredAtUtc { get; set; }

    public string? SoundId { get; set; }

    // Конфиг облачных крипто-правил (JSON)
    public string? CloudConfigJson { get; set; }

    // Конфиг правил для входящих звонков (JSON)
    public string? CallConfigJson { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}