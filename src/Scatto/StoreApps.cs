using System.Runtime.InteropServices;
using Windows.Management.Deployment;

namespace Scatto;

static class StoreApps
{
    /// <summary>Il nome di un'app dello Store dalla sua "famiglia". Null se non è installata.</summary>
    public static string? NameOf(string family)
    {
        try { return new PackageManager().FindPackagesForUser("", family).FirstOrDefault()?.DisplayName is { Length: > 0 } name ? name : null; }
        catch (Exception e) when (e is COMException or ArgumentException or UnauthorizedAccessException or System.IO.IOException) { return null; } // non è il nome di una famiglia
    }
}
