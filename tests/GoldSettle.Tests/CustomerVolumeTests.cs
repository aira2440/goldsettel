using System.Diagnostics;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    [Fact]
    public async Task CM_HistoryVolumeIsScopedAndStableUnderConcurrentReads()
    {
        using var sandbox = new Sandbox();
        var clock = PolicyClock();
        MutateMatchStore(sandbox, state =>
        {
            for (int id = 1; id <= 5000; id++)
            {
                bool payer = id % 2 == 0;
                state.Messages.Add(new(id, payer ? Group21 : Group12, id, CustomerSender,
                    payer ? "21" : "12", "document", "", clock.Now.AddSeconds(-id), "sample", "review"));
            }
        });
        using var pilot = new Pilot(LoadPolicySettings(),clock);
        var customer = pilot.Snapshot().CustomerProfiles.Single(c=>c.KimiaCode=="21");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = Enumerable.Range(1,20).Select(async page =>
        {
            await start.Task;
            var watch = Stopwatch.StartNew();
            var view = JsonSerializer.SerializeToElement(pilot.CustomerHistory(OwnerAccount, customer.Id,
                new(Kind:"message", Page:page, PageSize:100)));
            var elapsed = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(2500, view.GetProperty("total").GetInt32());
            var ids = view.GetProperty("items").EnumerateArray().Select(r=>int.Parse(r.GetProperty("Id").GetString()!)).ToArray();
            Assert.All(ids,id=>Assert.Equal(0,id%2));
            return (elapsed,ids);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(reads);
        Assert.Equal(2000,results.SelectMany(x=>x.ids).Distinct().Count());
        output.WriteLine($"Synthetic history: messages=5000 reads=20 pageSize=100 p95_ms={results.Select(x=>x.elapsed).Order().ElementAt(18):F2}");
    }
}
