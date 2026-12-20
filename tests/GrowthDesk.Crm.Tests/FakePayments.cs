using GrowthDesk.Crm.Api.Payments;

namespace GrowthDesk.Crm.Tests;

/// Day 22: stands in for the Razorpay API in the tests (registered by CrmFactory). Records every link it is asked for.
public sealed class FakeRazorpay : IRazorpay
{
    public bool IsConfigured { get; set; } = true;
    public string? FailWith { get; set; }
    public List<RzpLinkRequest> Links { get; } = [];

    public bool Configured(string slug) => IsConfigured;

    public Task<RzpLinkCreated> CreateLinkAsync(string slug, RzpLinkRequest request, CancellationToken ct)
    {
        if (FailWith is not null) throw new RazorpayException(FailWith);
        lock (Links) Links.Add(request);
        var id = $"plink_test{Guid.NewGuid():N}"[..24];
        return Task.FromResult(new RzpLinkCreated(id, $"https://rzp.io/test/{id[6..]}", "created"));
    }
}

/// Day 22: stands in for the access provider (Kajabi, Skool, Whop). Records every change it is told about; Fail makes it
/// answer as a provider that is down.
public sealed class FakeAccessProvider : IAccessProvider
{
    public bool Fail { get; set; }
    public List<AccessChange> Changes { get; } = [];

    public string Describe(string slug) => "Test provider";

    public Task<ProviderResult> SendAsync(string slug, AccessChange change, CancellationToken ct)
    {
        if (Fail) return Task.FromResult(new ProviderResult("Failed", "test provider answered 503."));
        lock (Changes) Changes.Add(change);
        return Task.FromResult(new ProviderResult("Synced", "test provider answered 200."));
    }

    public List<AccessChange> For(Guid grantId)
    {
        lock (Changes) return Changes.Where(c => c.GrantId == grantId).ToList();
    }
}
