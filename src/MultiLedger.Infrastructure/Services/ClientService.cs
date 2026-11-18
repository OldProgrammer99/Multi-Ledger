using Microsoft.EntityFrameworkCore;
using MultiLedger.Domain.Common;
using MultiLedger.Domain.Sales;
using MultiLedger.Infrastructure.Contracts;
using MultiLedger.Infrastructure.Data;

namespace MultiLedger.Infrastructure.Services;

public sealed class ClientService(AppDbContext db)
{
    public async Task<IReadOnlyList<ClientDto>> ListAsync(string? search = null, bool includeInactive = false, CancellationToken ct = default)
    {
        var q = db.Clients.AsNoTracking();
        if (!includeInactive) q = q.Where(c => c.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(c => c.Name.Contains(s) || (c.Email != null && c.Email.Contains(s)));
        }
        return (await q.OrderBy(c => c.Name).ToListAsync(ct)).Select(c => c.ToDto()).ToList();
    }

    public async Task<ClientDto> GetAsync(Guid id, CancellationToken ct = default) =>
        (await FindAsync(id, ct)).ToDto();

    public async Task<ClientDto> CreateAsync(UpsertClientRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var client = new Client();
        Apply(client, req);
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return client.ToDto();
    }

    public async Task<ClientDto> UpdateAsync(Guid id, UpsertClientRequest req, CancellationToken ct = default)
    {
        Validate(req);
        var client = await FindAsync(id, ct);
        Apply(client, req);
        await db.SaveChangesAsync(ct);
        return client.ToDto();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var client = await FindAsync(id, ct);
        if (await db.Invoices.AnyAsync(i => i.ClientId == id, ct) || await db.Estimates.AnyAsync(e => e.ClientId == id, ct)
            || await db.Payments.AnyAsync(p => p.ClientId == id, ct))
            throw new DomainException("A client with estimates, invoices or payments cannot be deleted; deactivate it instead.");
        db.Clients.Remove(client);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Client> FindAsync(Guid id, CancellationToken ct) =>
        await db.Clients.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);

    private static void Validate(UpsertClientRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200) throw new DomainException("Client name is required (max 200 characters).");
        if (!string.IsNullOrWhiteSpace(req.Email)) AuthService.ValidateEmail(req.Email);
    }

    private static void Apply(Client c, UpsertClientRequest req)
    {
        c.Name = req.Name.Trim();
        c.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        c.Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();
        c.BillingAddress = string.IsNullOrWhiteSpace(req.BillingAddress) ? null : req.BillingAddress.Trim();
        c.IsActive = req.IsActive;
    }
}
