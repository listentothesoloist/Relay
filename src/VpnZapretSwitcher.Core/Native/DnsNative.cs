using System.Runtime.InteropServices;

namespace VpnZapretSwitcher.Core.Native;

public static class DnsNative
{
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DnsFlushResolverCacheNative();

    public static bool FlushResolverCache()
    {
        try
        {
            return DnsFlushResolverCacheNative();
        }
        catch
        {
            return false;
        }
    }
}
