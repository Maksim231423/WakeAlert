using SQLite;
using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public sealed class ServerDatabase
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SQLiteAsyncConnection? _db;

    private static string DbPath =>
        Path.Combine(AppContext.BaseDirectory, "wakealert_server.db3");

    private async Task<SQLiteAsyncConnection> GetDbAsync()
    {
        if (_db is not null)
            return _db;

        await _initLock.WaitAsync();
        try
        {
            if (_db is not null)
                return _db;

            SQLitePCL.Batteries_V2.Init();
            var conn = new SQLiteAsyncConnection(
                DbPath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);

            await conn.CreateTableAsync<DeviceRegistration>();
            await conn.CreateTableAsync<CloudAlertRule>();
            await conn.CreateTableAsync<FiredAlertEvent>();

            _db = conn;
            return _db;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task UpsertDeviceAsync(DeviceRegistration device)
    {
        var db = await GetDbAsync();
        device.UpdatedAtUtc = DateTime.UtcNow;
        await db.InsertOrReplaceAsync(device);
    }

    public async Task<DeviceRegistration?> GetDeviceAsync(string deviceId)
    {
        var db = await GetDbAsync();
        return await db.FindAsync<DeviceRegistration>(deviceId);
    }

    public async Task<List<CloudAlertRule>> GetRulesByDeviceAsync(string deviceId)
    {
        var db = await GetDbAsync();
        return await db.Table<CloudAlertRule>()
            .Where(r => r.DeviceId == deviceId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync();
    }

    public async Task<List<CloudAlertRule>> GetAllActiveRulesAsync()
    {
        var db = await GetDbAsync();
        return await db.Table<CloudAlertRule>()
            .Where(r => r.IsEnabled)
            .ToListAsync();
    }

    public async Task<CloudAlertRule> CreateRuleAsync(CloudAlertRule rule)
    {
        var db = await GetDbAsync();
        await db.InsertAsync(rule);
        return rule;
    }

    public async Task<bool> DeleteRuleAsync(int id)
    {
        var db = await GetDbAsync();
        var affected = await db.DeleteAsync<CloudAlertRule>(id);
        return affected > 0;
    }

    public async Task MarkRuleTriggeredAsync(int ruleId, DateTime utcNow)
    {
        var db = await GetDbAsync();
        var rule = await db.FindAsync<CloudAlertRule>(ruleId);
        if (rule is null) return;

        rule.LastTriggeredAtUtc = utcNow;
        await db.UpdateAsync(rule);
    }

    public async Task UpdateLastSeenTxAsync(int ruleId, string txId)
    {
        var db = await GetDbAsync();
        var rule = await db.FindAsync<CloudAlertRule>(ruleId);
        if (rule is null) return;

        rule.LastSeenTxId = txId;
        await db.UpdateAsync(rule);
    }

    public async Task SaveFiredEventAsync(FiredAlertEvent alertEvent)
    {
        var db = await GetDbAsync();
        await db.InsertAsync(alertEvent);
    }

    public async Task<List<FiredAlertEvent>> GetRecentEventsAsync(string deviceId, int limit = 30)
    {
        var db = await GetDbAsync();
        return await db.Table<FiredAlertEvent>()
            .Where(e => e.DeviceId == deviceId)
            .OrderByDescending(e => e.TriggeredAtUtc)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<bool> SetRuleEnabledAsync(int ruleId, bool isEnabled)
    {
        var db = await GetDbAsync();
        var rule = await db.FindAsync<CloudAlertRule>(ruleId);
        if (rule is null) return false;

        rule.IsEnabled = isEnabled;
        await db.UpdateAsync(rule);
        return true;
    }
}