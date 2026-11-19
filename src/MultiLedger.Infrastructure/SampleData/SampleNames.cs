using MultiLedger.Domain.Common;
using MultiLedger.Domain.Payroll;
using MultiLedger.Infrastructure.Contracts;

namespace MultiLedger.Infrastructure.SampleData;

/// <summary>
/// Plausible but fictional names, addresses and catalogs for sample data. Email addresses use the reserved
/// example.com/.net/.org domains and phone numbers the fictional 555-01xx range, so nothing reaches a real person.
/// </summary>
internal static class SampleNames
{
    public sealed record Catalog(string Category, (string Item, int MinQty, int MaxQty)[] Items, string Lot);

    public static readonly string[] JobKinds =
    [
        "Kitchen remodel", "Bathroom remodel", "Deck replacement", "Basement finish", "Window replacement",
        "Fence installation", "Siding repair", "Office build-out", "Porch rebuild", "Garage conversion",
        "Accessible ramp and entry", "Laundry room update", "Built-in shelving", "Dry rot repair", "Covered patio",
    ];

    private static readonly string[] First =
    [
        "Avery", "Jordan", "Morgan", "Riley", "Casey", "Taylor", "Jamie", "Alex", "Sam", "Drew", "Robin", "Quinn",
        "Maria", "David", "Priya", "Wei", "Elena", "Marcus", "Hannah", "Omar", "Grace", "Luis", "Nora", "Ethan",
    ];

    private static readonly string[] Last =
    [
        "Nguyen", "Patel", "Garcia", "Johnson", "Okafor", "Lindqvist", "Brennan", "Castillo", "Yamamoto", "Fischer",
        "Holloway", "Ramirez", "Chen", "Abernathy", "Delgado", "Marsh", "Kowalski", "Sutherland", "Ortega", "Whitfield",
    ];

    private static readonly string[] Streets =
    [
        "Alder", "Birch", "Cedar Hills", "Division", "Elm", "Fremont", "Glisan", "Hawthorne", "Ivy", "Juniper",
        "Killingsworth", "Lombard", "Madrona", "Northrup", "Oak Grove", "Prescott", "Quimby", "Rosewood", "Sandy", "Thurman",
    ];

    private static readonly string[] Suffixes = ["St", "Ave", "Blvd", "Ct", "Way", "Dr"];

    private static readonly (string City, string Zip)[] Cities =
    [
        ("Portland", "972"), ("Beaverton", "970"), ("Lake Oswego", "970"), ("Milwaukie", "972"), ("Gresham", "970"), ("Tigard", "972"),
    ];

    private static readonly string[] Businesses =
    [
        "Riverbend Dental Group", "Hawthorne Property Management", "Copper Kettle Cafe", "Northgate Veterinary Clinic",
        "Summit Physical Therapy", "Bluebird Montessori", "Ironwood Law Offices", "Greenline Bike Works",
        "Harborview Apartments HOA", "Lakeside Family Chiropractic", "Old Mill Brewing Co.", "Pinecrest Senior Living",
    ];

    private static readonly (string Category, string[] Names, (string, int, int)[] Items, string Lot)[] VendorTypes =
    [
        ("Lumber", ["Cascade Lumber & Supply", "Timberline Building Materials", "Columbia Lumber Yard"],
            [("2x4x8 kiln-dried studs", 20, 160), ("2x6x12 Douglas fir", 10, 60), ("3/4\" CDX plywood, 4x8", 6, 40), ("Pressure-treated 4x4x10 posts", 4, 24),
             ("5/4x6 cedar decking, 12 ft", 10, 80), ("LVL beam 1-3/4x11-7/8, 16 ft", 1, 4)], "Lumber and sheet goods (lot)"),
        ("Electrical", ["Northside Electrical Supply", "Bridgetown Electric Wholesale"],
            [("12/2 NM-B cable, 250 ft", 1, 4), ("20A tamper-resistant outlets", 6, 30), ("LED recessed lights, 6\"", 4, 16), ("Single-pole switches", 4, 20),
             ("20A AFCI/GFCI breakers", 1, 6)], "Electrical supplies (lot)"),
        ("Plumbing", ["Rose City Plumbing Supply", "Willamette Pipe & Fixture"],
            [("PEX-A tubing 1/2\", 100 ft", 1, 4), ("Shower valve and trim kit", 1, 2), ("Elongated toilet, comfort height", 1, 2), ("Vanity faucet, brushed nickel", 1, 3),
             ("ABS fittings assortment", 1, 3)], "Plumbing fittings (lot)"),
        ("Hardware", ["Pioneer Hardware & Fasteners", "Eastside Builders Hardware"],
            [("Structural screws, 3\" (box of 250)", 2, 12), ("Joist hangers, 2x8", 10, 60), ("Construction adhesive, 28 oz", 6, 24), ("Exterior trim nails, 5 lb", 1, 6),
             ("Concrete anchors 1/2\" (box of 25)", 1, 4)], "Fasteners and hardware (lot)"),
        ("Drywall & Paint", ["Mt. Hood Drywall & Paint Supply", "Sellwood Paint & Wallboard"],
            [("1/2\" drywall 4x8 sheets", 10, 80), ("Joint compound, 4.5 gal", 2, 10), ("Interior paint, eggshell, 5 gal", 1, 6), ("Primer, 5 gal", 1, 4),
             ("Corner bead, 8 ft", 6, 30)], "Finishing supplies (lot)"),
        ("Concrete", ["Tualatin Ready-Mix & Masonry", "Basalt Concrete Products"],
            [("Concrete mix, 80 lb bags", 10, 80), ("Rebar #4, 20 ft", 6, 40), ("Sonotube forms, 10\"", 2, 12), ("Gravel base, cubic yard", 1, 8)], "Masonry supplies (lot)"),
    ];

    private static readonly (string Title, decimal MinPay, decimal MaxPay)[] Roles =
    [
        ("Foreman", 40, 44), ("Lead Carpenter", 34, 38), ("Carpenter", 28, 32), ("Carpenter", 28, 32), ("Laborer", 21, 24), ("Apprentice", 18, 20),
    ];

    private static readonly Dictionary<string, string[]> Tasks = new()
    {
        ["default"] = ["Demolition and haul-off", "Framing", "Finish carpentry", "Trim and punch list", "Site prep and protection", "Install and adjust"],
        ["Kitchen remodel"] = ["Cabinet install", "Demolition", "Countertop templating", "Backsplash tile", "Trim and punch list"],
        ["Bathroom remodel"] = ["Demolition", "Shower pan and waterproofing", "Tile setting", "Vanity install", "Trim and punch list"],
        ["Deck replacement"] = ["Demolition", "Footings and posts", "Framing", "Decking", "Railings"],
        ["Fence installation"] = ["Layout and post holes", "Setting posts", "Panels and rails", "Gates and hardware"],
    };

    private static readonly string[] Overhead =
        ["Shop time and tool maintenance", "Material pickup", "Estimating site visit", "Safety training", "Yard cleanup", "Vehicle maintenance"];

    public static IEnumerable<UpsertClientRequest> Clients(Random rng, int count)
    {
        var used = new HashSet<string>();
        var businesses = Businesses.OrderBy(_ => rng.Next()).ToList();
        for (var i = 0; i < count; i++)
        {
            var (city, zip) = Cities[rng.Next(Cities.Length)];
            var address = $"{rng.Next(100, 9999)} {(rng.Next(2) == 0 ? "SE" : "NE")} {Streets[rng.Next(Streets.Length)]} {Suffixes[rng.Next(Suffixes.Length)]}, {city}, OR {zip}{rng.Next(10, 99)}";
            var phone = $"(503) 555-01{rng.Next(0, 100):00}";
            if (businesses.Count > 0 && rng.NextDouble() < 0.3)
            {
                var name = businesses[^1];
                businesses.RemoveAt(businesses.Count - 1);
                yield return new UpsertClientRequest(name, $"billing@{Slug(name)}.example.com", phone, address);
                continue;
            }
            string first, last;
            do { first = First[rng.Next(First.Length)]; last = Last[rng.Next(Last.Length)]; } while (!used.Add($"{first} {last}"));
            var domain = new[] { "example.com", "example.net", "example.org" }[rng.Next(3)];
            yield return new UpsertClientRequest($"{first} {last}", $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}@{domain}", phone, address);
        }
    }

    /// <summary>Four vendors: always a lumber yard, plus three other trades.</summary>
    public static IEnumerable<(UpsertVendorRequest Request, Catalog Catalog)> Vendors(Random rng)
    {
        var types = new[] { VendorTypes[0] }.Concat(VendorTypes.Skip(1).OrderBy(_ => rng.Next()).Take(3));
        foreach (var t in types)
        {
            var name = t.Names[rng.Next(t.Names.Length)];
            var (city, zip) = Cities[rng.Next(Cities.Length)];
            yield return (new UpsertVendorRequest(name, $"orders@{Slug(name)}.example.com", $"(503) 555-01{rng.Next(0, 100):00}",
                    $"{rng.Next(1000, 19999)} {(rng.Next(2) == 0 ? "N" : "SW")} {Streets[rng.Next(Streets.Length)]} {Suffixes[rng.Next(Suffixes.Length)]}, {city}, OR {zip}{rng.Next(10, 99)}"),
                new Catalog(t.Category, t.Items, t.Lot));
        }
    }

    /// <summary>
    /// A deliberate mix of W-4s (both versions, every filing status, 0–3 allowances, dependents credits, the multiple-jobs
    /// box, extra withholding) and 401(k) elections (percent and fixed dollars, including catch-up ages), one per role.
    /// </summary>
    private static readonly (W4Version W4, FederalFilingStatus Status, bool MultipleJobs, decimal Dependents, int Allowances, decimal Extra,
        StateFilingStatus State, int StateAllowances, DeferralType Deferral, decimal DeferralValue, int MinAge, int MaxAge)[] TaxSetups =
    [
        (W4Version.Form2020OrLater, FederalFilingStatus.MarriedFilingJointly, false, 4_400, 0, 0, StateFilingStatus.Married, 3, DeferralType.Percent, 6, 58, 62),
        (W4Version.Form2019OrEarlier, FederalFilingStatus.Single, false, 0, 2, 10, StateFilingStatus.Single, 2, DeferralType.Percent, 4, 35, 45),
        (W4Version.Form2020OrLater, FederalFilingStatus.HeadOfHousehold, false, 2_200, 0, 0, StateFilingStatus.Single, 1, DeferralType.FixedAmount, 100, 30, 40),
        (W4Version.Form2020OrLater, FederalFilingStatus.MarriedFilingJointly, true, 0, 0, 20, StateFilingStatus.Married, 2, DeferralType.None, 0, 28, 38),
        (W4Version.Form2020OrLater, FederalFilingStatus.Single, false, 0, 0, 0, StateFilingStatus.Single, 0, DeferralType.Percent, 3, 22, 30),
        (W4Version.Form2019OrEarlier, FederalFilingStatus.Single, false, 0, 0, 0, StateFilingStatus.Single, 1, DeferralType.None, 0, 18, 21),
    ];

    public static IEnumerable<UpsertEmployeeRequest> Employees(Random rng, DateOnly firstWorkday)
    {
        var used = new HashSet<string>();
        var year = firstWorkday.Year;
        foreach (var ((title, minPay, maxPay), tax) in Roles.Zip(TaxSetups))
        {
            string first, last;
            do { first = First[rng.Next(First.Length)]; last = Last[rng.Next(Last.Length)]; } while (!used.Add(first) || !used.Add(last));
            var pay = Math.Round((minPay + (maxPay - minPay) * (decimal)rng.NextDouble()) * 4, MidpointRounding.AwayFromZero) / 4; // to the quarter
            var bill = Math.Round(pay * (1.55m + 0.15m * (decimal)rng.NextDouble()) / 5, MidpointRounding.AwayFromZero) * 5;
            var (city, zip) = Cities[rng.Next(Cities.Length)];
            var birth = new DateOnly(year - rng.Next(tax.MinAge, tax.MaxAge + 1), rng.Next(1, 13), rng.Next(1, 29));
            var profile = new EmployeeTaxProfile(birth, $"{rng.Next(1, 10000):0000}",
                $"{rng.Next(100, 9999)} {(rng.Next(2) == 0 ? "SE" : "N")} {Streets[rng.Next(Streets.Length)]} {Suffixes[rng.Next(Suffixes.Length)]}, {city}, OR {zip}{rng.Next(10, 99)}",
                tax.W4, tax.Status, tax.MultipleJobs, tax.Dependents, 0, 0, tax.Extra, tax.Allowances, tax.State, tax.StateAllowances, 0, tax.Deferral, tax.DeferralValue);
            var hired = firstWorkday.AddDays(-rng.Next(30, 1500));
            if (hired < birth.AddYears(16)) hired = birth.AddYears(16); // everyone is at least 18 when the history starts
            yield return new UpsertEmployeeRequest($"{first} {last}", $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}@example.com", title,
                pay, bill, hired, true, profile);
        }
    }

    /// <summary>1–4 plausible lines from the vendor's catalog totaling exactly <paramref name="amount"/>.</summary>
    public static IReadOnlyList<LineItemInput> MaterialLines(Random rng, Catalog catalog, decimal amount)
    {
        var picks = catalog.Items.OrderBy(_ => rng.Next()).Take(rng.Next(1, Math.Min(4, catalog.Items.Length) + 1)).ToList();
        var lines = new List<LineItemInput>();
        var remaining = amount;
        // Named items take roughly 80% of the order; the rest is a "lot" line that makes the total exact.
        var weights = picks.Select(_ => 0.5 + rng.NextDouble()).ToList();
        foreach (var (pick, w) in picks.Zip(weights))
        {
            var share = amount * 0.8m * (decimal)(w / weights.Sum());
            var qty = rng.Next(pick.MinQty, pick.MaxQty + 1);
            var unit = Money.Round(share / qty);
            if (unit <= 0 || qty * unit >= remaining) continue;
            lines.Add(new LineItemInput(pick.Item, qty, unit));
            remaining -= qty * unit;
        }
        lines.Add(new LineItemInput(catalog.Lot, 1, remaining));
        return lines;
    }

    public static string TaskFor(Random rng, string kind)
    {
        var options = Tasks.TryGetValue(kind, out var specific) ? specific : Tasks["default"];
        return options[rng.Next(options.Length)];
    }

    public static string NonBillableTask(Random rng) => Overhead[rng.Next(Overhead.Length)];

    private static string Slug(string name) =>
        new string(name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Replace(' ', '-').Trim('-');
}
