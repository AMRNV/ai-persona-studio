using Microsoft.Extensions.Time.Testing;
using PersonaStudio.Infrastructure.Generation;

namespace PersonaStudio.Application.Tests;

public sealed class GenerationWakeupTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Requesting_generation_wakes_the_worker_after_saving()
    {
        await using var c = new TestCatalog();
        var item = await c.PlanAsync();
        Assert.Equal(1, c.Wakeup.Signals);

        await c.Studio.RequestGenerationAsync(item.Id, "warmer light", "operator", None);
        Assert.Equal(2, c.Wakeup.Signals);
    }

    [Fact]
    public async Task Planning_without_generating_sends_no_signal()
    {
        await using var c = new TestCatalog();
        await c.Studio.PlanAsync(c.Character.Id, c.SfwRecipe.Id, Domain.Common.Platform.Fanvue, TestCatalog.Now.AddDays(2), null, generateNow: false, "operator", None);
        Assert.Equal(0, c.Wakeup.Signals);
    }

    [Fact]
    public async Task Polling_wakeup_reports_work_every_interval()
    {
        var time = new FakeTimeProvider();
        var wait = new PollingWakeup(time).WaitAsync(TimeSpan.FromHours(1), None);
        time.Advance(PollingWakeup.Interval);
        Assert.True(await wait);
    }
}
