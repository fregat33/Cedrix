using System.Diagnostics;
using Cedrix.Bench;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

/// <summary>Guards the per-request allocation of Authorizer.IsAuthorized: bounded, and independent of the policy count.</summary>
public sealed class AllocationGuardTests
{
    private const long CeilingBytesPerRequest = 1024;
    private const long GrowthCeilingBytes = 256;

    private static (long BytesPerRequest, int Allowed) Measure(int policyCount)
    {
        var workload = Synthetic.Generate(policyCount);
        var entities = EntityStore.FromJson(workload.EntitiesJson);
        var policies = PolicySet.Parse(string.Join("\n", workload.Policies));
        var context = Request.ContextFromJson("{}");
        Assert.True(entities.IsSuccess && policies.IsSuccess && context.IsSuccess, "synthetic workload does not load");
        var requests = workload.Requests
            .Select(r => new Request(new EntityUid("User", r.Principal), new EntityUid("Action", r.Action),
                new EntityUid("Document", r.Document), context.Value!))
            .ToArray();

        // Warm-up loop, not measured.
        foreach (var r in requests)
        {
            Authorizer.IsAuthorized(r, policies.Value!, entities.Value!);
        }

        var allowed = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var r in requests)
        {
            if (Authorizer.IsAuthorized(r, policies.Value!, entities.Value!).Decision == Decision.Allow)
            {
                allowed++;
            }
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        return (bytes / requests.Length, allowed);
    }

    [Fact]
    public void AuthorizeAllocationIsBoundedAndIndependentOfPolicyCount()
    {
        var stopwatch = Stopwatch.StartNew();
        var small = Measure(100);
        var large = Measure(1000);
        stopwatch.Stop();
        var message = $"per request: N=100 {small.BytesPerRequest} B, N=1000 {large.BytesPerRequest} B (elapsed {stopwatch.ElapsedMilliseconds} ms)";

        Assert.True(small.BytesPerRequest <= CeilingBytesPerRequest, message);
        Assert.True(large.BytesPerRequest <= CeilingBytesPerRequest, message);
        Assert.True(large.BytesPerRequest - small.BytesPerRequest <= GrowthCeilingBytes, message);
        Assert.True(small.Allowed == 53, $"allow count N=100 {small.Allowed}; {message}");
        Assert.True(large.Allowed == 73, $"allow count N=1000 {large.Allowed}; {message}");
    }
}
