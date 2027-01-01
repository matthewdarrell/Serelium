using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BudgetApp.Infrastructure.Security;

/// <summary>
/// Rewrites leftover plaintext (or ciphertext under a previous key) for the columns
/// that use <see cref="FieldEncryption"/>. Safe to run on every startup: already
/// current rows are left alone. Uses parameterized SQL so EF converters do not hide
/// the stored form.
/// </summary>
public static class SensitiveDataRewrap
{
    public static async Task RunAsync(BudgetDbContext db, ILogger logger, CancellationToken cancellationToken = default)
    {
        var encryptor = FieldEncryption.Current;
        if (encryptor == null)
            return;
        if (!db.Database.IsRelational())
            return;

        var bank = await RewrapBankTransactionsAsync(db, encryptor, cancellationToken);
        var plaid = await RewrapPlaidTokensAsync(db, encryptor, cancellationToken);
        if (bank + plaid > 0)
            logger.LogInformation("Rewrapped {Count} sensitive stored values with the current data-encryption key.", bank + plaid);
    }

    private static async Task<int> RewrapBankTransactionsAsync(
        BudgetDbContext db,
        FieldEncryptor encryptor,
        CancellationToken cancellationToken)
    {
        var rows = await db.Database
            .SqlQuery<BankTxnSecretRow>($"""
                SELECT "Id" AS "Id", "Name" AS "Name", "MerchantName" AS "MerchantName"
                FROM "BankTransactions"
                """)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var row in rows)
        {
            var name = row.Name ?? string.Empty;
            var merchant = row.MerchantName;
            var nameNeeds = encryptor.NeedsRewrap(name);
            var merchantNeeds = merchant != null && encryptor.NeedsRewrap(merchant);
            if (!nameNeeds && !merchantNeeds)
                continue;

            var newName = nameNeeds ? encryptor.Protect(encryptor.Unprotect(name)) : name;
            var newMerchant = merchantNeeds ? encryptor.Protect(encryptor.Unprotect(merchant!)) : merchant;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE "BankTransactions"
                SET "Name" = {newName}, "MerchantName" = {newMerchant}
                WHERE "Id" = {row.Id}
                """,
                cancellationToken);
            changed++;
        }

        return changed;
    }

    private static async Task<int> RewrapPlaidTokensAsync(
        BudgetDbContext db,
        FieldEncryptor encryptor,
        CancellationToken cancellationToken)
    {
        var rows = await db.Database
            .SqlQuery<PlaidSecretRow>($"""
                SELECT "Id" AS "Id", "AccessToken" AS "AccessToken"
                FROM "PlaidItems"
                """)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var row in rows)
        {
            var token = row.AccessToken ?? string.Empty;
            if (!encryptor.NeedsRewrap(token))
                continue;

            var wrapped = encryptor.Protect(encryptor.Unprotect(token));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE "PlaidItems"
                SET "AccessToken" = {wrapped}
                WHERE "Id" = {row.Id}
                """,
                cancellationToken);
            changed++;
        }

        return changed;
    }

    private sealed class BankTxnSecretRow
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? MerchantName { get; set; }
    }

    private sealed class PlaidSecretRow
    {
        public int Id { get; set; }
        public string? AccessToken { get; set; }
    }
}
