// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Platform.Windows;

namespace BerthPaisa.App.Tests.Platform;

/// <summary>
/// Non-interactive probe only: reports whether Windows Hello is available on the machine running the tests.
/// Enrollment and unlock require a person at the keyboard and are covered by the manual checklist in docs/TESTING.md.
/// </summary>
public class WindowsHelloProbeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Availability_query_completes_without_prompting()
    {
        var p = new WindowsHelloKeyProtector();
        var availability = await p.GetAvailabilityAsync(TestContext.Current.CancellationToken);
        output.WriteLine($"Windows Hello availability on this machine: {availability}");
        Assert.True(Enum.IsDefined(availability));
    }
}
