namespace MultiLedger.Domain.Common;

public static class Money
{
    /// <summary>Rounds a currency amount to cents using commercial (away-from-zero) rounding.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static bool HasMoreThanTwoDecimals(decimal value) => Round(value) != value;
}
