namespace MultiLedger.Domain.Common;

public static class Money
{
    /// <summary>Rounds a currency amount to cents using commercial (away-from-zero) rounding.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static bool HasMoreThanTwoDecimals(decimal value) => Round(value) != value;

    private static readonly System.Globalization.CultureInfo UsCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");

    /// <summary>"$1,234.56" regardless of the server's culture (Linux containers often have none, which prints "¤").</summary>
    public static string Usd(decimal value) => value.ToString("C", UsCulture);
}
