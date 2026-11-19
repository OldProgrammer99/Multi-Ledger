using System.Globalization;
using System.Runtime.CompilerServices;

namespace MultiLedger.Tests.TestSupport;

/// <summary>
/// Runs every test with the invariant culture, like the Linux server container (which has no locale), so
/// culture-dependent formatting such as "{amount:C}" printing "¤" fails here instead of in production.
/// </summary>
internal static class ServerCulture
{
    [ModuleInitializer]
    internal static void UseInvariantCulture()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }
}
