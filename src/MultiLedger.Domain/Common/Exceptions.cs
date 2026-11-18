namespace MultiLedger.Domain.Common;

/// <summary>A business rule was violated (maps to HTTP 400).</summary>
public class DomainException(string message) : Exception(message);

/// <summary>The requested record does not exist for the current tenant (maps to HTTP 404).</summary>
public class NotFoundException(string entity, object key)
    : Exception($"{entity} '{key}' was not found.");

/// <summary>
/// An attempt was made to write data belonging to another tenant, or to write tenant
/// data without an established tenant context (maps to HTTP 403 and is logged).
/// </summary>
public class TenantAccessViolationException(string message) : Exception(message);
