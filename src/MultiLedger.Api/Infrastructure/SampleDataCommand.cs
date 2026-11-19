using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.SampleData;

namespace MultiLedger.Api.Infrastructure;

/// <summary>
/// Maintenance command, run instead of the web server:
///   dotnet MultiLedger.Api.dll seed-sample-data --org &lt;organization-id&gt; [--months 48] [--seed 20261118] [--replace]
/// In Docker: docker compose run --rm multiledger seed-sample-data --org &lt;organization-id&gt;
/// </summary>
public static class SampleDataCommand
{
    // US dollars regardless of the server's culture (containers often have none, which prints "¤").
    private static string Money(decimal amount) => amount.ToString("C0", CultureInfo.GetCultureInfo("en-US"));

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        string? org = null;
        int months = 48, seed = 20261118;
        var replace = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--org": org = Next(); break;
                case "--months": months = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--replace": replace = true; break;
                default:
                    Console.Error.WriteLine($"Unknown option {args[i]}. Usage: seed-sample-data --org <organization-id> [--months 48] [--seed N] [--replace]");
                    return 2;
            }
        }
        if (org is null)
        {
            Console.Error.WriteLine("Usage: seed-sample-data --org <organization-id> [--months 48] [--seed N] [--replace]");
            return 2;
        }

        using var scope = services.CreateScope();
        var generator = new SampleDataGenerator(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), TimeProvider.System);
        Console.WriteLine($"Generating {months} months of sample data for '{org}' (seed {seed})…");
        var started = DateTime.UtcNow;
        try
        {
            if (replace) Console.WriteLine("Replacing the organization's existing business data (users, accounts, settings and hand-entered clients and vendors are kept)…");
            var s = await generator.GenerateAsync(new SampleDataOptions(org, months, seed, replace));
            Console.WriteLine($"""
                Done in {(DateTime.UtcNow - started).TotalSeconds:0} s: {s.Organization}, {s.From:yyyy-MM-dd} to {s.To:yyyy-MM-dd}
                  Clients {s.Clients}, vendors {s.Vendors}, employees {s.Employees}
                  Estimates {s.Estimates}: accepted {s.Accepted}, rejected {s.Rejected}, awaiting a decision {s.Pending}
                  Jobs completed {s.JobsCompleted}, in progress {s.JobsInProgress}; invoices {s.Invoices}, purchase orders {s.PurchaseOrders}, payments {s.Payments}
                  Timecards {s.Timecards}, payroll runs {s.PayrollRuns}, W-2s {s.W2Forms}, crew utilization {s.Utilization:P1}
                  Employee taxes withheld {Money(s.TaxesWithheld)}, 401(k) deferrals {Money(s.Retirement401k)}, employer match {Money(s.EmployerMatch)}
                  Completed jobs: revenue {Money(s.Revenue)}, materials {s.AverageMaterialsShare:P1}, labor {s.AverageLaborShare:P1},
                    profit {s.AverageJobMargin:P1} on average (lowest {s.MinJobMargin:P1}, highest {s.MaxJobMargin:P1})
                  Cash: lowest {Money(s.LowestCash)}, ending {Money(s.EndingCash)}
                """);
            return 0;
        }
        catch (DomainException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
