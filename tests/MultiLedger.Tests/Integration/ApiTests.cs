using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using MultiLedger.Domain.Payroll;
using MultiLedger.Domain.Sales;
using MultiLedger.Domain.Tenancy;
using MultiLedger.Infrastructure.Contracts;

namespace MultiLedger.Tests.Integration;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "integration-test-signing-key-0123456789abcdef";
    public const string RegistrationCode = "integration-test-registration-code";
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"multiledger-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = $"Data Source={_dbPath};Pooling=False",
            ["Database:Provider"] = "Sqlite",
            ["Jwt:SigningKey"] = SigningKey,
            ["RateLimiting:AuthPermitPerMinute"] = "1000",
            ["Security:UseHttpsRedirection"] = "false",
            ["Registration:Code"] = RegistrationCode,
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_dbPath); } catch (IOException) { /* best effort */ }
    }
}

public sealed class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string Password = "Integration1Pass";

    private HttpClient Anonymous() => factory.CreateClient();

    private async Task<(HttpClient Client, AuthResponse Auth)> RegisterAsync(string? slug = null)
    {
        slug ??= "org-" + Guid.NewGuid().ToString("N")[..10];
        var client = factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterTenantRequest($"{slug} LLC", slug, $"owner@{slug}.test", "Owner", Password, ApiFactory.RegistrationCode), Json);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return (client, auth);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static Task<HttpResponseMessage> Post<T>(HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, Json);

    [Fact]
    public async Task Health_endpoint_is_public()
    {
        var res = await Anonymous().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Theory]
    [InlineData("/api/clients")]
    [InlineData("/api/invoices")]
    [InlineData("/api/journal")]
    [InlineData("/api/ledger/trial-balance")]
    [InlineData("/api/exports/clients")]
    public async Task Api_requires_authentication(string url) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous().GetAsync(url)).StatusCode);

    [Fact]
    public async Task Unknown_api_route_returns_404_not_the_spa()
    {
        var (client, _) = await RegisterAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/does-not-exist")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-code")]
    [InlineData("integration-test-registration-cod")]
    public async Task Register_without_the_correct_code_is_forbidden_and_creates_nothing(string? code)
    {
        var slug = "org-" + Guid.NewGuid().ToString("N")[..10];
        var res = await Post(Anonymous(), "/api/auth/register",
            new RegisterTenantRequest($"{slug} LLC", slug, $"owner@{slug}.test", "Owner", Password, code));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);

        // Nothing was created: the owner can't sign in, and the organization ID is still free.
        var login = await Post(Anonymous(), "/api/auth/login", new LoginRequest(slug, $"owner@{slug}.test", Password));
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        await RegisterAsync(slug);
    }

    [Fact]
    public async Task Register_is_closed_to_everyone_when_no_code_is_configured()
    {
        using var closed = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Registration:Code"] = "" })));
        var slug = "org-" + Guid.NewGuid().ToString("N")[..10];
        // Even the code that works on the default configuration is rejected once no code is configured.
        var res = await closed.CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterTenantRequest($"{slug} LLC", slug, $"owner@{slug}.test", "Owner", Password, ApiFactory.RegistrationCode), Json);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Register_needs_no_code_when_registration_is_open()
    {
        using var open = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Registration:Open"] = "true" })));
        var slug = "org-" + Guid.NewGuid().ToString("N")[..10];
        var res = await open.CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterTenantRequest($"{slug} LLC", slug, $"owner@{slug}.test", "Owner", Password), Json);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Theory]
    [InlineData("balance-sheet")]
    [InlineData("income-statement")]
    [InlineData("profit-and-loss")]
    [InlineData("cash-flow")]
    public async Task Financial_reports_download_as_pdf_excel_and_csv(string report)
    {
        var (client, auth) = await RegisterAsync();
        var range = "from=2026-01-01&to=2026-03-31";

        var pdf = await client.GetAsync($"/api/reports/{report}?{range}&format=pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..5]));
        var disposition = pdf.Content.Headers.ContentDisposition!;
        Assert.Equal($"{auth.Tenant.Slug}-{report}-20260101-20260331.pdf", disposition.FileNameStar ?? disposition.FileName!.Trim('"'));

        var xlsx = await client.GetAsync($"/api/reports/{report}?{range}&format=xlsx&columns=month");
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        using var wb = new XLWorkbook(await xlsx.Content.ReadAsStreamAsync());
        Assert.Equal(auth.Tenant.Name, wb.Worksheet(1).Cell(1, 1).GetString());

        var csv = await client.GetAsync($"/api/reports/{report}?{range}&format=csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("Section,Line type,Code,Account", (await csv.Content.ReadAsStringAsync()).TrimStart('﻿'));
    }

    [Fact]
    public async Task Financial_reports_validate_input_and_are_readable_by_viewers()
    {
        var (admin, reg) = await RegisterAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/reports/balance-sheet?format=docx")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/reports/profit-and-loss?columns=week")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/reports/income-statement?from=2026-05-01&to=2026-04-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, // 24 monthly columns don't fit on a PDF page
            (await admin.GetAsync("/api/reports/profit-and-loss?from=2024-01-01&to=2025-12-31&columns=month&format=pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/reports/trial-balance-sheet")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous().GetAsync("/api/reports/balance-sheet")).StatusCode);

        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("viewer@reports.test", "Viewer", Password, UserRole.Viewer)));
        var viewer = Anonymous();
        var login = await Ok<AuthResponse>(await Post(viewer, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, "viewer@reports.test", Password)));
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/reports/income-statement?format=csv")).StatusCode);
    }

    [Fact]
    public async Task Register_login_and_me_round_trip()
    {
        var (_, reg) = await RegisterAsync();
        var anon = Anonymous();
        var login = await Ok<AuthResponse>(await Post(anon, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, reg.User.Email, Password)));
        Assert.Equal(reg.Tenant.Id, login.Tenant.Id);

        var bad = await Post(anon, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, reg.User.Email, "WrongPassword9"));
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);

        anon.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        var me = await anon.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Contains(reg.Tenant.Slug, await me.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task One_customer_cannot_see_or_change_another_customers_data_over_http()
    {
        var (alpha, _) = await RegisterAsync();
        var (bravo, _) = await RegisterAsync();

        var client = await Ok<ClientDto>(await Post(alpha, "/api/clients", new UpsertClientRequest("Alpha Confidential", "a@a.test", null, null)));
        var invoice = await Ok<InvoiceDto>(await Post(alpha, "/api/invoices", new UpsertInvoiceRequest(client.Id,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), null, 0, [new LineItemInput("Work", 1, 500)])));

        // Read
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.GetAsync($"/api/clients/{client.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.GetAsync($"/api/invoices/{invoice.Id}")).StatusCode);
        Assert.DoesNotContain("Alpha Confidential", await bravo.GetStringAsync("/api/clients?includeInactive=true"));
        Assert.DoesNotContain(invoice.Id.ToString(), await bravo.GetStringAsync("/api/invoices"));

        // Write
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.PutAsJsonAsync($"/api/clients/{client.Id}",
            new UpsertClientRequest("Hacked", null, null, null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.DeleteAsync($"/api/clients/{client.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.PostAsync($"/api/invoices/{invoice.Id}/issue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.DeleteAsync($"/api/invoices/{invoice.Id}")).StatusCode);

        // Reference
        Assert.Equal(HttpStatusCode.NotFound, (await Post(bravo, "/api/invoices", new UpsertInvoiceRequest(client.Id,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), null, 0, [new LineItemInput("x", 1, 1)]))).StatusCode);

        // Export
        var csv = await bravo.GetStringAsync("/api/exports/clients");
        Assert.DoesNotContain("Alpha Confidential", csv);

        // Alpha's data is intact
        Assert.Equal("Alpha Confidential", (await Ok<ClientDto>(await alpha.GetAsync($"/api/clients/{client.Id}"))).Name);
        Assert.Equal(InvoiceStatus.Draft, (await Ok<InvoiceDto>(await alpha.GetAsync($"/api/invoices/{invoice.Id}"))).Status);
    }

    [Fact]
    public async Task Forged_token_claiming_another_tenant_is_rejected()
    {
        var (_, alpha) = await RegisterAsync();
        var (_, bravo) = await RegisterAsync();

        // Signed with the WRONG key: rejected by signature validation.
        var forged = CreateToken(alpha.User.Id, bravo.Tenant.Id, "attacker-key-that-is-long-enough-0123456789");
        var c1 = Anonymous();
        c1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c1.GetAsync("/api/clients")).StatusCode);

        // Even validly signed, a user id that does not exist in the claimed tenant is rejected.
        var mismatched = CreateToken(alpha.User.Id, bravo.Tenant.Id, ApiFactory.SigningKey);
        var c2 = Anonymous();
        c2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", mismatched);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c2.GetAsync("/api/clients")).StatusCode);
    }

    [Fact]
    public async Task Viewer_can_read_but_not_write_and_cannot_manage_users()
    {
        var (admin, reg) = await RegisterAsync();
        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("viewer@x.test", "Viewer", Password, UserRole.Viewer)));

        var viewer = Anonymous();
        var login = await Ok<AuthResponse>(await Post(viewer, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, "viewer@x.test", Password)));
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/clients")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/ledger/trial-balance")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(viewer, "/api/clients", new UpsertClientRequest("X", null, null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/exports/clients")).StatusCode);
    }

    [Fact]
    public async Task Organization_settings_are_readable_by_all_and_changeable_by_admins_only()
    {
        var (admin, reg) = await RegisterAsync();
        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("viewer@settings.test", "Viewer", Password, UserRole.Viewer)));
        var viewer = Anonymous();
        var login = await Ok<AuthResponse>(await Post(viewer, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, "viewer@settings.test", Password)));
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);

        Assert.Equal(CheckPaperColor.Blue, (await Ok<OrganizationSettingsDto>(await viewer.GetAsync("/api/organization/settings"))).CheckPaperColor);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PutAsJsonAsync("/api/organization/settings", new UpdateOrganizationSettingsRequest(CheckPaperColor.Green), Json)).StatusCode);

        var updated = await Ok<OrganizationSettingsDto>(await admin.PutAsJsonAsync("/api/organization/settings", new UpdateOrganizationSettingsRequest(CheckPaperColor.Green), Json));
        Assert.Equal(CheckPaperColor.Green, updated.CheckPaperColor);
        Assert.Equal(CheckPaperColor.Green, (await Ok<OrganizationSettingsDto>(await viewer.GetAsync("/api/organization/settings"))).CheckPaperColor);

        var invalid = await admin.PutAsync("/api/organization/settings", new StringContent("""{"checkPaperColor":"Purple"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous().GetAsync("/api/organization/settings")).StatusCode);
    }

    [Fact]
    public async Task Payroll_runs_over_http_and_is_hidden_from_viewers()
    {
        var (admin, reg) = await RegisterAsync();
        var employee = await Ok<EmployeeDto>(await Post(admin, "/api/employees",
            new UpsertEmployeeRequest("Pat Foreman", null, "Foreman", 40m, 65m, new DateOnly(2025, 1, 1))));
        var monday = new DateOnly(2026, 3, 2);
        var card = await Ok<TimecardDto>(await Post(admin, "/api/timecards", new UpsertTimecardRequest(employee.Id, monday, 8, false, null, "Shop")));
        Assert.Equal(320m, card.Cost);
        var listed = await Ok<List<TimecardDto>>(await admin.GetAsync($"/api/timecards?from={monday:yyyy-MM-dd}&to={monday.AddDays(6):yyyy-MM-dd}"));
        Assert.Single(listed);

        var period = new PayrollPeriodRequest(monday, monday.AddDays(13), monday.AddDays(18));
        Assert.Equal(320m, (await Ok<PayrollPreviewDto>(await Post(admin, "/api/payroll/preview", period))).GrossPay);
        var run = await Ok<PayrollRunDto>(await Post(admin, "/api/payroll/runs", period));
        Assert.Equal((320m, 0m, 320m), (run.GrossPay, run.DirectLabor, run.IndirectWages));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(admin, "/api/payroll/runs", period)).StatusCode); // already paid
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/timecards/{card.Id}")).StatusCode); // paid time is locked
        var hours = await Ok<HoursSummaryDto>(await admin.GetAsync($"/api/payroll/hours?from={monday:yyyy-MM-dd}&to={monday.AddDays(13):yyyy-MM-dd}"));
        Assert.Equal(8m, hours.TotalHours);

        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("viewer@payroll.test", "Viewer", Password, UserRole.Viewer)));
        var viewer = Anonymous();
        var login = await Ok<AuthResponse>(await Post(viewer, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, "viewer@payroll.test", Password)));
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        foreach (var url in new[] { "/api/employees", "/api/timecards", "/api/payroll/runs", $"/api/payroll/hours?from={monday:yyyy-MM-dd}&to={monday:yyyy-MM-dd}" })
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Withholding_settings_and_w2s_over_http()
    {
        var (admin, reg) = await RegisterAsync();
        var settings = await Ok<PayrollSettingsDto>(await admin.PutAsJsonAsync("/api/payroll/settings",
            new UpdatePayrollSettingsRequest(26, StateTaxMethod.Oregon, 0, "12-3456789", "1 Main St, Portland, OR 97201", "123", 100, 2, [6, 4]), Json));
        Assert.Equal([6m, 4m], settings.MatchCaps);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/payroll/settings",
            new UpdatePayrollSettingsRequest(26, StateTaxMethod.Oregon, 0, "bad-ein", null, null, 100, 2, [6, 4]), Json)).StatusCode);
        Assert.Equal(2, (await Ok<List<OtherTaxDto>>(await Post(admin, "/api/payroll/other-taxes/oregon", new { }))).Count);

        var tax = new EmployeeTaxProfile(new DateOnly(1980, 5, 1), "4321", "9 Oak Ave, Portland, OR 97203", W4Version.Form2020OrLater,
            FederalFilingStatus.MarriedFilingJointly, false, 2_200, 0, 0, 0, 0, StateFilingStatus.Married, 2, 0, DeferralType.Percent, 5);
        var employee = await Ok<EmployeeDto>(await Post(admin, "/api/employees", new UpsertEmployeeRequest("Pat Foreman", null, "Foreman", 40m, 65m, new DateOnly(2024, 1, 1), true, tax)));
        Assert.Equal((DeferralType.Percent, 5m, "4321"), (employee.Tax.RetirementDeferralType, employee.Tax.RetirementDeferralValue, employee.Tax.SsnLast4));
        await Ok<TimecardDto>(await Post(admin, "/api/timecards", new UpsertTimecardRequest(employee.Id, new DateOnly(2025, 3, 3), 8, false, null, null)));
        var run = await Ok<PayrollRunDto>(await Post(admin, "/api/payroll/runs", new PayrollPeriodRequest(new DateOnly(2025, 3, 3), new DateOnly(2025, 3, 16), new DateOnly(2025, 3, 21))));
        Assert.Equal((320m, 16m), (run.GrossPay, run.Retirement));
        Assert.True(run.NetPay < 320m);

        var batch = await Ok<W2BatchDto>(await Post(admin, "/api/payroll/w2/2025", new { }));
        Assert.Equal(304m, Assert.Single(batch.Forms).Wages);
        var pdf = await admin.GetAsync("/api/payroll/w2/2025/pdf");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);

        var stub = Assert.Single(await Ok<List<PayStubDto>>(await admin.GetAsync($"/api/payroll/runs/{run.Id}/stubs")));
        Assert.Equal((320m, run.NetPay, 16m), (stub.Gross.Current, stub.NetPay.Current, stub.Deductions.Single(d => d.Label.StartsWith("401(k)")).Current));
        var stubPdf = await admin.GetAsync($"/api/payroll/runs/{run.Id}/stubs/pdf?employeeId={employee.Id}");
        Assert.Equal("application/pdf", stubPdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/payroll/runs/{Guid.NewGuid()}/stubs")).StatusCode);

        // Accountants can see payroll settings but not change them; viewers can't see payroll at all.
        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("acct@w2.test", "Acct", Password, UserRole.Accountant)));
        await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("view@w2.test", "View", Password, UserRole.Viewer)));
        async Task<HttpClient> As(string email)
        {
            var c = Anonymous();
            var login = await Ok<AuthResponse>(await Post(c, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, email, Password)));
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
            return c;
        }
        var accountant = await As("acct@w2.test");
        Assert.Equal(HttpStatusCode.OK, (await accountant.GetAsync("/api/payroll/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PutAsJsonAsync("/api/payroll/settings", new UpdatePayrollSettingsRequest(26, StateTaxMethod.None, 0, null, null, null, 0, 1, [0]), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(accountant, "/api/payroll/w2/2025", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await accountant.GetAsync("/api/payroll/w2/2025/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await accountant.GetAsync($"/api/payroll/runs/{run.Id}/stubs/pdf")).StatusCode);
        var viewer = await As("view@w2.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/payroll/w2/2025/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/payroll/runs/{run.Id}/stubs")).StatusCode);
    }

    [Fact]
    public async Task Role_changes_and_deactivation_take_effect_immediately()
    {
        var (admin, reg) = await RegisterAsync();
        var user = await Ok<UserDto>(await Post(admin, "/api/users", new CreateUserRequest("acct@x.test", "Acct", Password, UserRole.Accountant)));
        var acct = Anonymous();
        var login = await Ok<AuthResponse>(await Post(acct, "/api/auth/login", new LoginRequest(reg.Tenant.Slug, "acct@x.test", Password)));
        acct.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        Assert.Equal(HttpStatusCode.OK, (await Post(acct, "/api/clients", new UpsertClientRequest("Allowed", null, null, null))).StatusCode);

        // Demote to viewer: the existing token loses write access.
        await Ok<UserDto>(await admin.PutAsJsonAsync($"/api/users/{user.Id}", new UpdateUserRequest("Acct", UserRole.Viewer, true), Json));
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(acct, "/api/clients", new UpsertClientRequest("Denied", null, null, null))).StatusCode);

        // Deactivate: the existing token stops working.
        await Ok<UserDto>(await admin.PutAsJsonAsync($"/api/users/{user.Id}", new UpdateUserRequest("Acct", UserRole.Viewer, false), Json));
        Assert.Equal(HttpStatusCode.Unauthorized, (await acct.GetAsync("/api/clients")).StatusCode);
    }

    [Fact]
    public async Task End_to_end_estimate_invoice_payment_and_reports()
    {
        var (api, _) = await RegisterAsync();
        var client = await Ok<ClientDto>(await Post(api, "/api/clients", new UpsertClientRequest("Globex", "ap@globex.test", "555-0100", "1 Main St")));

        var estimate = await Ok<EstimateDto>(await Post(api, "/api/estimates", new UpsertEstimateRequest(client.Id,
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), null, 10, [new LineItemInput("Design", 4, 125)])));
        await Ok<EstimateDto>(await api.PostAsync($"/api/estimates/{estimate.Id}/accept", null));
        var invoice = await Ok<InvoiceDto>(await api.PostAsync($"/api/estimates/{estimate.Id}/convert", null));
        Assert.Equal(550m, invoice.Total);

        invoice = await Ok<InvoiceDto>(await api.PostAsync($"/api/invoices/{invoice.Id}/issue", null));
        Assert.Equal(InvoiceStatus.Issued, invoice.Status);

        var declined = await Post(api, "/api/payments", new RecordPaymentRequest(invoice.Id, new DateOnly(2026, 3, 5), 550, PaymentMethod.Card, null, "tok_decline"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, declined.StatusCode);

        var payment = await Ok<PaymentDto>(await Post(api, "/api/payments", new RecordPaymentRequest(invoice.Id, new DateOnly(2026, 3, 5), 550, PaymentMethod.Card, null, "tok_visa")));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);

        var overpay = await Post(api, "/api/payments", new RecordPaymentRequest(invoice.Id, new DateOnly(2026, 3, 6), 1, PaymentMethod.Cash, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, overpay.StatusCode);

        var tb = await Ok<TrialBalanceDto>(await api.GetAsync("/api/ledger/trial-balance"));
        Assert.True(tb.IsBalanced);
        Assert.Equal(550m, tb.TotalDebit);

        var journal = await Ok<List<JournalEntryDto>>(await api.GetAsync("/api/journal"));
        Assert.Equal(2, journal.Count);

        var zip = await api.GetAsync("/api/exports/all");
        Assert.Equal("application/zip", zip.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Purchase_orders_and_outgoing_payments_over_http_with_tenant_isolation()
    {
        var (api, _) = await RegisterAsync();
        var (other, _) = await RegisterAsync();

        var client = await Ok<ClientDto>(await Post(api, "/api/clients", new UpsertClientRequest("Homeowner", null, null, null)));
        var estimate = await Ok<EstimateDto>(await Post(api, "/api/estimates", new UpsertEstimateRequest(client.Id,
            new DateOnly(2026, 4, 1), null, null, 0, [new LineItemInput("Deck", 1, 8000)])));
        var vendor = await Ok<VendorDto>(await Post(api, "/api/vendors", new UpsertVendorRequest("Lumber Yard", null, null, null)));
        var cogs = (await Ok<List<AccountDto>>(await api.GetAsync("/api/accounts"))).Single(a => a.Code == "5000");

        var po = await Ok<PurchaseOrderDto>(await Post(api, "/api/purchase-orders", new UpsertPurchaseOrderRequest(
            vendor.Id, estimate.Id, cogs.Id, new DateOnly(2026, 4, 2), null, null, 0, [new LineItemInput("Boards", 100, 25)])));
        po = await Ok<PurchaseOrderDto>(await api.PostAsync($"/api/purchase-orders/{po.Id}/issue", null));
        Assert.Equal(estimate.Number, po.EstimateNumber);

        var payment = await Ok<PaymentDto>(await Post(api, "/api/payments", new RecordPaymentRequest(
            null, new DateOnly(2026, 4, 3), 2500, PaymentMethod.BankTransfer, "ACH-1", null, PaymentDirection.Outgoing, po.Id)));
        Assert.Equal(PaymentDirection.Outgoing, payment.Direction);
        Assert.Contains("\"Outgoing\"", await api.GetStringAsync("/api/payments?direction=Outgoing"));

        var deposit = await Ok<PaymentDto>(await Post(api, "/api/payments", new RecordPaymentRequest(
            null, new DateOnly(2026, 4, 3), 1000, PaymentMethod.Check, null, null, ClientId: client.Id)));
        var invoice = await Ok<InvoiceDto>(await Post(api, "/api/invoices", new UpsertInvoiceRequest(client.Id,
            new DateOnly(2026, 4, 10), new DateOnly(2026, 5, 10), null, 0, [new LineItemInput("Deck", 1, 8000)], estimate.Id)));
        await Ok<InvoiceDto>(await api.PostAsync($"/api/invoices/{invoice.Id}/issue", null));
        var linked = await Ok<PaymentDto>(await Post(api, $"/api/payments/{deposit.Id}/link", new LinkPaymentRequest(invoice.Id, null)));
        Assert.Equal(invoice.Id, linked.InvoiceId);
        Assert.True((await Ok<TrialBalanceDto>(await api.GetAsync("/api/ledger/trial-balance"))).IsBalanced);

        // The other tenant can't see or touch any of it.
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/purchase-orders/{po.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/vendors/{vendor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/purchase-orders/{po.Id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(other, $"/api/payments/{payment.Id}/link", new LinkPaymentRequest(null, po.Id))).StatusCode);
        Assert.DoesNotContain("Lumber Yard", await other.GetStringAsync("/api/exports/vendors"));
        Assert.Equal("[]", await other.GetStringAsync("/api/purchase-orders"));
    }

    private static string CreateToken(Guid userId, Guid tenantId, string key)
    {
        var token = new JwtSecurityToken("MultiLedger", "MultiLedger",
            [new Claim("sub", userId.ToString()), new Claim("tenant_id", tenantId.ToString()), new Claim("role", "Admin")],
            DateTime.UtcNow, DateTime.UtcNow.AddHours(1),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
