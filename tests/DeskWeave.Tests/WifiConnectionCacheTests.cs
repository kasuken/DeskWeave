using DeskWeave.Services;

namespace DeskWeave.Tests;

public class WifiConnectionCacheTests
{
    [Fact]
    public void ReadsOnlyWhenTheConnectionOrInterfaceChanges()
    {
        var reads = 0;
        var cache = new WifiConnectionCache(name => $"{name}-{++reads}");

        Assert.Equal("Wi-Fi-1", cache.Get("adapter", "Wi-Fi", 0));
        Assert.Equal("Wi-Fi-1", cache.Get("adapter", "Wi-Fi", 0));
        Assert.Equal("Wi-Fi-2", cache.Get("adapter", "Wi-Fi", 1));
        Assert.Equal("Other-3", cache.Get("other", "Other", 1));
        cache.Clear();
        Assert.Equal("Other-4", cache.Get("other", "Other", 1));
    }

    [Fact]
    public void AChangeDuringAReadIsNotLost()
    {
        long version = 0;
        var reads = 0;
        var cache = new WifiConnectionCache(_ =>
        {
            reads++;
            version++;
            return "network";
        });

        cache.Get("adapter", "Wi-Fi", version);
        cache.Get("adapter", "Wi-Fi", version);

        Assert.Equal(2, reads);
    }
}
