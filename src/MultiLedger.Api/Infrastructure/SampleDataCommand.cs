using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Infrastructure.Data;
using MultiLedger.Infrastructure.SampleData;

namespace MultiLedger.Api.Infrastructure;

/// <summary>
/// Maintenance command, run instead of the web server:
///   dotnet MultiLedger.Api.dll seed-sample-data --org &lt;organization-id&gt; [--months 48] [--seed 20261118]
/// In Docker: docker compose run --rm multiledger seed-sample-data --org &lt;organization-id&gt;
/// </summary>
public static class SampleDataCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        string? org = null;
        int months = 48, seed = 20261118;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--org": org = Next(); break;
                case "--months": months = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                default:
                    Console.Error.WriteLine($"Unknown option {args[i]}. Usage: seed-sample-data --org <organization-id> [--months 48] [--seed N]");
                    return 2;
            }
        }
        if (org is null)
        {
            Console.Error.WriteLine("Usage: seed-sample-data --org <organization-id> [--months 48] [--seed N]");
            return 2;
        }

        using var scope = services.CreateScope();
        var generator = new SampleDataGenerator(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), TimeProvider.System);
        Console.WriteLine($"Generating {months} months of sample data for '{org}' (seed {seed})…");
        var started = DateTime.UtcNow;
        try
        {
            var s = await generator.GenerateAsync(new SampleDataOptions(org, months, seed));
            Console.WriteLine($"""
                Done in {(DateTime.UtcNow - started).TotalSeconds:0} s: {s.Organization}, {s.From:yyyy-MM-dd} to {s.To:yyyy-MM-dd}
                  Clients {s.Clients}, vendors {s.Vendors}, employees {s.Employees}
                  Estimates {s.Estimates}: accepted {s.Accepted}, rejected {s.Rejected}, awaiting a decision {s.Pending}
                  Jobs completed {s.JobsCompleted}, in progress {s.JobsInProgress}; invoices {s.Invoices}, purchase orders {s.PurchaseOrders}, payments {s.Payments}
                  Timecards {s.Timecards}, payroll runs {s.PayrollRuns}, crew utilization {s.Utilization:P1}
                  Completed jobs: revenue {s.Revenue:C0}, materials {s.AverageMaterialsShare:P1}, labor {s.AverageLaborShare:P1},
                    profit {s.AverageJobMargin:P1} on average (lowest {s.MinJobMargin:P1}, highest {s.MaxJobMargin:P1})
                  Cash: lowest {s.LowestCash:C0}, ending {s.EndingCash:C0}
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
