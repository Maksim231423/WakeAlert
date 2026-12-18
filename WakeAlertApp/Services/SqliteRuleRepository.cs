using SQLite;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public sealed class SqliteRuleRepository : IRuleRepository
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SQLiteAsyncConnection? _db;

    public static string DatabasePath =>
        Path.Combine(FileSystem.AppDataDirectory, "wakealert.db3");

    private async Task<SQLiteAsyncConnection> GetConnectionAsync()
    {
        if (_db is not null)
            return _db;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_db is not null)
                return _db;

            SQLitePCL.Batteries_V2.Init();

            var connection = new SQLiteAsyncConnection(
                DatabasePath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);

            await connection.CreateTableAsync<AlertRule>().ConfigureAwait(false);
            _db = connection;
            return _db;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<List<AlertRule>> GetAllAsync()
    {
        var db = await GetConnectionAsync().ConfigureAwait(false);
        return await db.Table<AlertRule>()
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<List<AlertRule>> GetActiveNotificationRulesAsync()
    {
        var db = await GetConnectionAsync().ConfigureAwait(false);
        return await db.Table<AlertRule>()
            .Where(r => r.IsEnabled && r.SourceType == RuleSourceType.Notification)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<int> SaveAsync(AlertRule rule)
    {
        var db = await GetConnectionAsync().ConfigureAwait(false);
        return rule.Id == 0
            ? await db.InsertAsync(rule).ConfigureAwait(false)
            : await db.UpdateAsync(rule).ConfigureAwait(false);
    }

    public async Task MarkTriggeredAsync(int ruleId, DateTime utcNow)
    {
        var db = await GetConnectionAsync().ConfigureAwait(false);
        var rule = await db.FindAsync<AlertRule>(ruleId).ConfigureAwait(false);
        if (rule is null)
            return;

        rule.LastTriggeredAtUtc = utcNow;
        await db.UpdateAsync(rule).ConfigureAwait(false);
    }

    public async Task DeleteAsync(AlertRule rule)
    {
        var db = await GetConnectionAsync().ConfigureAwait(false);
        await db.DeleteAsync(rule).ConfigureAwait(false);
    }
}