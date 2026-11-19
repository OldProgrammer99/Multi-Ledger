using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Ledger;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Purchasing;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Tenancy;

namespace MultiLedger.Infrastructure.Data;

/// <summary>
/// Shared-database, shared-schema multi-tenant context.
///
/// Isolation is enforced in two independent layers:
///  1. READ:  a global query filter (TenantId == current tenant) is applied to every
///            <see cref="ITenantOwned"/> entity. With no tenant context, queries return nothing.
///  2. WRITE: <see cref="SaveChanges()"/> stamps new rows with the current tenant and throws
///            <see cref="TenantAccessViolationException"/> if any added, modified or deleted row
///            belongs to a different tenant, or if a row's TenantId is changed.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenantContext) : DbContext(options)
{
    private readonly ITenantContext _tenantContext = tenantContext;

    /// <summary>Referenced by the query filters; evaluated per context instance.</summary>
    public Guid CurrentTenantId => _tenantContext.TenantId ?? Guid.Empty;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Estimate> Estimates => Set<Estimate>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Timecard> Timecards => Set<Timecard>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<PayrollRunLine> PayrollRunLines => Set<PayrollRunLine>();
    public DbSet<OtherPayrollTax> OtherPayrollTaxes => Set<OtherPayrollTax>();
    public DbSet<W2Form> W2Forms => Set<W2Form>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
        configurationBuilder.Properties<string>().HaveMaxLength(500);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Tenant>(e =>
        {
            e.HasIndex(t => t.Slug).IsUnique();
            e.Property(t => t.Name).HasMaxLength(200).IsRequired();
            e.Property(t => t.Slug).HasMaxLength(40).IsRequired();
            e.Property(t => t.EmployerEin).HasMaxLength(20);
            e.Property(t => t.EmployerAddress).HasMaxLength(300);
            e.Property(t => t.StateEmployerId).HasMaxLength(30);
            e.Property(t => t.RetirementMatchCaps).HasMaxLength(200).IsRequired();
        });

        b.Entity<User>(e =>
        {
            e.HasIndex(u => new { u.TenantId, u.Email }).IsUnique();
            e.Property(u => u.Email).HasMaxLength(256).IsRequired();
            e.Property(u => u.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(u => u.PasswordHash).HasMaxLength(1000).IsRequired();
            e.Property(u => u.Role).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<Account>(e =>
        {
            e.HasIndex(a => new { a.TenantId, a.Code }).IsUnique();
            e.Property(a => a.Code).HasMaxLength(20).IsRequired();
            e.Property(a => a.Name).HasMaxLength(200).IsRequired();
            e.Property(a => a.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(a => a.SystemTag).HasConversion<string>().HasMaxLength(30);
        });

        b.Entity<JournalEntry>(e =>
        {
            e.HasIndex(j => new { j.TenantId, j.Number }).IsUnique();
            e.HasIndex(j => new { j.TenantId, j.Date });
            e.Property(j => j.Memo).IsRequired();
            e.Property(j => j.Status).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
            e.Property(j => j.Source).HasConversion<string>().HasMaxLength(20);
            e.HasMany(j => j.Lines).WithOne(l => l.JournalEntry!).HasForeignKey(l => l.JournalEntryId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(j => j.TotalDebits);
            e.Ignore(j => j.TotalCredits);
        });

        b.Entity<JournalLine>(e =>
        {
            e.HasIndex(l => new { l.TenantId, l.AccountId });
            e.HasOne(l => l.Account).WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Client>(e =>
        {
            e.HasIndex(c => new { c.TenantId, c.Name });
            e.Property(c => c.Name).HasMaxLength(200).IsRequired();
        });

        b.Entity<Estimate>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TaxRate).HasPrecision(9, 4);
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            ConfigureLines(e.OwnsMany(x => x.Lines), "EstimateLines", "EstimateId");
        });

        b.Entity<Invoice>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.Status });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
            e.Property(x => x.AmountPaid).IsConcurrencyToken();
            e.Property(x => x.TaxRate).HasPrecision(9, 4);
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Estimate).WithMany().HasForeignKey(x => x.EstimateId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.BalanceDue);
            ConfigureLines(e.OwnsMany(x => x.Lines), "InvoiceLines", "InvoiceId");
        });

        b.Entity<Vendor>(e =>
        {
            e.HasIndex(v => new { v.TenantId, v.Name });
            e.Property(v => v.Name).HasMaxLength(200).IsRequired();
        });

        b.Entity<PurchaseOrder>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.Status });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
            e.Property(x => x.AmountPaid).IsConcurrencyToken();
            e.Property(x => x.TaxRate).HasPrecision(9, 4);
            e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Estimate).WithMany().HasForeignKey(x => x.EstimateId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ExpenseAccount).WithMany().HasForeignKey(x => x.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.BalanceDue);
            ConfigureLines(e.OwnsMany(x => x.Lines), "PurchaseOrderLines", "PurchaseOrderId");
        });

        b.Entity<Payment>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.InvoiceId });
            e.HasIndex(x => new { x.TenantId, x.PurchaseOrderId });
            e.HasIndex(x => new { x.TenantId, x.Direction });
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Invoice).WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OffsetAccount).WithMany().HasForeignKey(x => x.OffsetAccountId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.IsLinked);
        });

        b.Entity<Employee>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Name });
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Title).HasMaxLength(100).IsRequired();
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.SsnLast4).HasMaxLength(4);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Ignore(x => x.TaxProfile);
        });

        b.Entity<PayrollRunLine>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.PayrollRunId });
            e.HasIndex(x => new { x.TenantId, x.EmployeeId });
            e.Property(x => x.OtherTaxDetail).HasMaxLength(500);
            e.HasOne<PayrollRun>().WithMany().HasForeignKey(x => x.PayrollRunId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.EmployeeDeductions);
            e.Ignore(x => x.EmployerTaxes);
        });

        b.Entity<OtherPayrollTax>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.W2Label).HasMaxLength(12).IsRequired();
            e.Property(x => x.RatePercent).HasPrecision(9, 4);
        });

        b.Entity<W2Form>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.TaxYear, x.EmployeeId }).IsUnique();
            e.Property(x => x.EmployeeName).HasMaxLength(200).IsRequired();
            e.Property(x => x.EmployerName).HasMaxLength(200).IsRequired();
            e.Property(x => x.EmployeeAddress).HasMaxLength(300);
            e.Property(x => x.EmployerAddress).HasMaxLength(300);
            e.Property(x => x.SsnLast4).HasMaxLength(4);
            e.Property(x => x.EmployerEin).HasMaxLength(20);
            e.Property(x => x.StateCode).HasMaxLength(2);
            e.Property(x => x.StateEmployerId).HasMaxLength(30);
            e.Property(x => x.OtherTaxes).HasMaxLength(500);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Timecard>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Date });
            e.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Date });
            e.HasIndex(x => new { x.TenantId, x.EstimateId });
            e.HasIndex(x => new { x.TenantId, x.PayrollRunId });
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Estimate).WithMany().HasForeignKey(x => x.EstimateId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PayrollRun>().WithMany().HasForeignKey(x => x.PayrollRunId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.IsPaid);
            e.Ignore(x => x.Cost);
        });

        b.Entity<PayrollRun>(e =>
        {
            e.HasIndex(x => new { x.TenantId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.PeriodStart });
        });

        // Apply tenant isolation to every tenant-owned entity type.
        foreach (var entityType in b.Model.GetEntityTypes().ToList())
        {
            var clr = entityType.ClrType;
            if (entityType.IsOwned() || entityType.BaseType is not null || !typeof(ITenantOwned).IsAssignableFrom(clr)) continue;
            typeof(AppDbContext)
                .GetMethod(nameof(ConfigureTenantEntity), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(clr)
                .Invoke(this, [b]);
        }
    }

    private void ConfigureTenantEntity<T>(ModelBuilder b) where T : class, ITenantOwned
    {
        b.Entity<T>().HasQueryFilter(e => e.TenantId == CurrentTenantId);
        b.Entity<T>().HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<T>().HasIndex(e => e.TenantId);
    }

    private static void ConfigureLines<TOwner>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.OwnedNavigationBuilder<TOwner, LineItem> l,
        string table, string ownerKey) where TOwner : class
    {
        l.ToTable(table);
        l.WithOwner().HasForeignKey(ownerKey);
        l.Property<int>("Id").ValueGeneratedOnAdd();
        l.HasKey("Id");
        l.Property(x => x.Description).HasMaxLength(500).IsRequired();
        l.Property(x => x.Quantity).HasPrecision(18, 4);
        l.Property(x => x.UnitPrice).HasPrecision(18, 4);
        l.Ignore(x => x.LineTotal);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenantIsolation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenantIsolation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceTenantIsolation()
    {
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;

            var current = _tenantContext.TenantId
                ?? throw new TenantAccessViolationException(
                    $"Cannot save {entry.Metadata.ClrType.Name}: no tenant context has been established.");

            switch (entry.State)
            {
                case EntityState.Added:
                    if (entry.Entity.TenantId == Guid.Empty) entry.Entity.TenantId = current;
                    else if (entry.Entity.TenantId != current) throw Violation(entry, "add");
                    break;

                case EntityState.Modified:
                case EntityState.Deleted:
                    var original = (Guid)entry.Property(nameof(ITenantOwned.TenantId)).OriginalValue!;
                    if (original != current || entry.Entity.TenantId != current)
                        throw Violation(entry, entry.State == EntityState.Modified ? "modify" : "delete");
                    break;
            }
        }
    }

    private static TenantAccessViolationException Violation(EntityEntry<ITenantOwned> entry, string action) =>
        new($"Attempt to {action} a {entry.Metadata.ClrType.Name} belonging to another tenant was blocked.");
}
