using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Neobank.Data;

public class NeobankDbContext(DbContextOptions<NeobankDbContext> options) : DbContext(options)
{
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<LoginOtp> LoginOtps => Set<LoginOtp>();
    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Card> Cards => Set<Card>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<CardAuthorization> CardAuthorizations => Set<CardAuthorization>();
    public DbSet<IncomingTransfer> IncomingTransfers => Set<IncomingTransfer>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<InboundEvent> InboundEvents => Set<InboundEvent>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<ExternalRecord> ExternalRecords => Set<ExternalRecord>();
    public DbSet<OpsCase> Cases => Set<OpsCase>();
    public DbSet<Correction> Corrections => Set<Correction>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AccountBalance> Balances => Set<AccountBalance>();
    public DbSet<AccountHistory> History => Set<AccountHistory>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("neobank");

        b.Entity<Business>().ToTable("business");
        b.Entity<AppUser>(e =>
        {
            e.ToTable("app_user");
            e.Property(x => x.PasswordHash).HasColumnName("password_hash");
            e.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId);
        });
        b.Entity<LoginOtp>(e =>
        {
            e.ToTable("login_otp");
            e.Property(x => x.CodeHash).HasColumnName("code_hash");
        });
        b.Entity<LedgerAccount>().ToTable("ledger_account");
        b.Entity<Account>(e =>
        {
            e.ToTable("account");
            e.HasOne<Business>().WithOne().HasForeignKey<Account>(x => x.BusinessId);
            e.HasOne<LedgerAccount>().WithOne().HasForeignKey<Account>(x => x.LedgerAccountId);
        });
        b.Entity<Card>(e =>
        {
            e.ToTable("card");
            e.HasOne<Account>().WithOne().HasForeignKey<Card>(x => x.AccountId);
        });
        b.Entity<JournalEntry>(e =>
        {
            // The table has triggers that forbid UPDATE and DELETE.
            e.ToTable("journal_entry");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
            e.HasOne<JournalEntry>().WithOne().HasForeignKey<JournalEntry>(x => x.ReversesEntryId);
        });
        b.Entity<JournalLine>(e =>
        {
            e.ToTable("journal_line");
            e.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId);
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.LedgerAccountId);
        });
        b.Entity<CardAuthorization>(e =>
        {
            e.ToTable("card_authorization");
            e.HasOne<Card>().WithMany().HasForeignKey(x => x.CardId);
        });
        b.Entity<IncomingTransfer>(e =>
        {
            e.ToTable("incoming_transfer");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
        });
        b.Entity<Payment>(e =>
        {
            e.ToTable("payment");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
        });
        b.Entity<InboundEvent>(e =>
        {
            e.ToTable("inbound_event");
            e.HasKey(x => new { x.Provider, x.EventId });
            e.Property(x => x.Payload).HasColumnType("jsonb");
        });
        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox");
            e.Property(x => x.Payload).HasColumnType("jsonb");
        });
        b.Entity<ExternalRecord>().ToTable("external_record");
        b.Entity<OpsCase>(e =>
        {
            e.ToTable("ops_case");
            e.Property(x => x.Details).HasColumnType("jsonb");
        });
        b.Entity<Correction>(e =>
        {
            e.ToTable("correction");
            e.HasOne<OpsCase>().WithMany().HasForeignKey(x => x.CaseId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ProposedBy);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ApprovedBy);
        });
        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_log");
            e.Property(x => x.Details).HasColumnType("jsonb");
        });
        b.Entity<AccountBalance>().HasNoKey().ToView("account_balance");
        b.Entity<AccountHistory>().HasNoKey().ToView("account_history");

        foreach (var property in b.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            property.SetColumnName(Regex.Replace(property.Name, "(?<!^)([A-Z])", "_$1").ToLowerInvariant());
            if (property.ClrType == typeof(DateTimeOffset)) property.SetDefaultValueSql("now()");
        }
    }
}

public static class DataRegistration
{
    public static IServiceCollection AddNeobankData(this IServiceCollection services, string? connectionString)
    {
        var configuredConnectionString = connectionString
            ?? throw new InvalidOperationException("ConnectionStrings:Neobank is missing");

        return services.AddScoped<LedgerService>().AddDbContext<NeobankDbContext>(o =>
            o.UseNpgsql(NormalizeConnectionString(configuredConnectionString)));
    }

    private static string NormalizeConnectionString(string connectionString)
    {
        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("postgres" or "postgresql"))
        {
            return connectionString;
        }

        var separator = uri.UserInfo.IndexOf(':');
        if (separator < 0)
            throw new InvalidOperationException("PostgreSQL URL must include a username and password.");

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(uri.UserInfo[..separator]),
            Password = Uri.UnescapeDataString(uri.UserInfo[(separator + 1)..]),
            SslMode = SslMode.Require
        };

        return builder.ConnectionString;
    }
}
