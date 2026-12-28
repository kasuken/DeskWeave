using System.IO;
using DeskWeave.Services;

namespace DeskWeave.Tests;

public class SystemMetricsSamplerTests
{
    [Fact]
    public void OtherFixedRoots_KeepsOtherFixedVolumesInLetterOrder()
    {
        var roots = SystemMetricsSampler.OtherFixedRoots(
            [
                (@"E:\", DriveType.Fixed),
                (@"c:\", DriveType.Fixed),
                (@"Z:\", DriveType.Network),
                (@"F:\", DriveType.Removable),
                (@"S:\", DriveType.Fixed),
                (@"D:\", DriveType.Fixed),
                (@"G:\", DriveType.CDRom),
            ],
            @"C:\",
            root => root == @"S:\");

        Assert.Equal([@"D:\", @"E:\"], roots);
    }
}