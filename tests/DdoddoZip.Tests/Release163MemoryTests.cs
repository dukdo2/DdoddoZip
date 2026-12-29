using DdoddoZip.App.Services;

namespace DdoddoZip.Tests;

public sealed class Release163MemoryTests
{
    [Fact]
    public void IconCacheRemainsBoundedAfterManyDistinctExtensions()
    {
        ShellNative.ClearIconCache();
        try
        {
            for (int i = 0; i < ShellNative.IconCacheCapacity * 2; i++)
                ShellNative.GetTypeInfo($"sample.extension{i:D3}", isFolder: false);

            Assert.Equal(ShellNative.IconCacheCapacity, ShellNative.CachedIconCount);

            // A cache hit remains usable after eviction pressure and promotes its entry in LRU order.
            ShellNative.GetTypeInfo($"sample.extension{ShellNative.IconCacheCapacity:D3}", isFolder: false);
            Assert.Equal(ShellNative.IconCacheCapacity, ShellNative.CachedIconCount);
        }
        finally
        {
            ShellNative.ClearIconCache();
        }

        Assert.Equal(0, ShellNative.CachedIconCount);
    }
}
