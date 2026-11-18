namespace MultiLedger.Infrastructure.Payments;

public record PaymentChargeRequest(Guid IdempotencyKey, Guid TenantId, decimal Amount, string Currency, string Token, string Description);

public record PaymentGatewayResult(bool Succeeded, string? TransactionId, string? FailureReason)
{
    public static PaymentGatewayResult Success(string transactionId) => new(true, transactionId, null);
    public static PaymentGatewayResult Failure(string reason) => new(false, null, reason);
}

/// <summary>
/// Abstraction over a card processor (Stripe, Authorize.Net, Adyen, ...). Implementations receive
/// only a token produced by the processor's client-side SDK; this application never sees or stores
/// raw card numbers, keeping it out of PCI-DSS cardholder-data scope.
/// </summary>
public interface IPaymentGateway
{
    string Name { get; }
    Task<PaymentGatewayResult> ChargeAsync(PaymentChargeRequest request, CancellationToken ct = default);
}

/// <summary>
/// Development/test gateway. Tokens must start with "tok_".
/// "tok_decline*" simulates a declined card; any other "tok_*" value succeeds.
/// Replace with a real provider implementation for production (see README).
/// </summary>
public sealed class SimulatedPaymentGateway : IPaymentGateway
{
    public string Name => "Simulated";

    public Task<PaymentGatewayResult> ChargeAsync(PaymentChargeRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || !request.Token.StartsWith("tok_", StringComparison.Ordinal))
            return Task.FromResult(PaymentGatewayResult.Failure("Invalid or missing card token."));
        if (request.Token.StartsWith("tok_decline", StringComparison.Ordinal))
            return Task.FromResult(PaymentGatewayResult.Failure("The card was declined."));
        if (request.Amount <= 0)
            return Task.FromResult(PaymentGatewayResult.Failure("Amount must be positive."));
        return Task.FromResult(PaymentGatewayResult.Success($"sim_{request.IdempotencyKey:N}"));
    }
}
