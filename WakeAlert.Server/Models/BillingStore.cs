using SQLite;
using WakeAlert.Server.Models;

namespace WakeAlert.Server.Services;

public sealed class BillingStore
{
    private readonly SQLiteAsyncConnection _db;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public BillingStore(IHostEnvironment env)
    {
        var dbPath = Path.Combine(env.ContentRootPath, "wakealert_billing.db3");
        _db = new SQLiteAsyncConnection(dbPath);
    }

    private async Task EnsureInitAsync()
    {
        if (_initialized) return;

        await _initLock.WaitAsync();
        try
        {
            if (_initialized) return;
            await _db.CreateTableAsync<ProSubscription>();
            await _db.CreateTableAsync<PaymentInvoice>();
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<ProSubscription?> GetActiveSubscriptionForDeviceAsync(string deviceId)
    {
        await EnsureInitAsync();
        var now = DateTime.UtcNow;
        return await _db.Table<ProSubscription>()
            .Where(s => s.ActiveDeviceId == deviceId && s.ExpiresAtUtc > now)
            .OrderByDescending(s => s.ExpiresAtUtc)
            .FirstOrDefaultAsync();
    }

    public async Task<ProSubscription?> GetLatestSubscriptionForDeviceAsync(string deviceId)
    {
        await EnsureInitAsync();
        return await _db.Table<ProSubscription>()
            .Where(s => s.ActiveDeviceId == deviceId)
            .OrderByDescending(s => s.ExpiresAtUtc)
            .FirstOrDefaultAsync();
    }

    public async Task<ProSubscription?> GetSubscriptionByKeyAsync(string normalizedKey)
    {
        await EnsureInitAsync();
        return await _db.Table<ProSubscription>()
            .Where(s => s.RecoveryKey == normalizedKey)
            .FirstOrDefaultAsync();
    }

    public async Task SaveSubscriptionAsync(ProSubscription sub)
    {
        await EnsureInitAsync();
        sub.UpdatedAtUtc = DateTime.UtcNow;
        if (sub.Id == 0)
            await _db.InsertAsync(sub);
        else
            await _db.UpdateAsync(sub);
    }

    public async Task SaveInvoiceAsync(PaymentInvoice invoice)
    {
        await EnsureInitAsync();
        await _db.InsertOrReplaceAsync(invoice);
    }

    public async Task<PaymentInvoice?> GetInvoiceAsync(long invoiceId)
    {
        await EnsureInitAsync();
        return await _db.FindAsync<PaymentInvoice>(invoiceId);
    }
}