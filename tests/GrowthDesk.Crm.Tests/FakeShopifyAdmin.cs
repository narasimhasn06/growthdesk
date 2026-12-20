using GrowthDesk.Crm.Api.Commerce;

namespace GrowthDesk.Crm.Tests;

/// Day 18: stands in for the Shopify Admin API in the tests (registered by CrmFactory). It serves a catalogue two
/// products a page, so paging is exercised, and records every stock change it is asked for.
public sealed class FakeShopifyAdmin : IShopifyAdmin
{
    public const long LocationId = 70000001;

    public bool IsConfigured { get; set; } = true;
    public ShopInfo Shop { get; set; } = Default;
    public List<ShopifyProduct> Catalog { get; } = [];
    public List<StockChange> StockChanges { get; } = [];
    public List<DiscountRequest> Discounts { get; } = [];
    public Func<DiscountRequest, DiscountResult>? OnCreateDiscount { get; set; }
    public Func<StockChange, StockSetResult>? OnSetStock { get; set; }
    public string? FailWith { get; set; }

    private static readonly ShopInfo Default = new("Northpaw Treats (test store)", "INR", CommerceSeeder.DemoStore,
        [new ShopLocation(LocationId - 1, "Old warehouse", false), new ShopLocation(LocationId, "Shop location", true),
         new ShopLocation(LocationId + 1, "Closed pop-up", false)], LocationId);

    public void Reset()
    {
        IsConfigured = true;
        Shop = Default;
        Catalog.Clear();
        StockChanges.Clear();
        Discounts.Clear();
        OnCreateDiscount = null;
        OnSetStock = null;
        FailWith = null;
    }

    public bool Configured(string slug) => IsConfigured && slug == "northpaw";

    public Task<ShopInfo> ShopAsync(string slug, string shop, CancellationToken ct)
    {
        if (FailWith is not null) throw new ShopifyAdminException(FailWith);
        return Task.FromResult(Shop);
    }

    public Task<ProductPage> ProductsAsync(string slug, string shop, string? after, CancellationToken ct)
    {
        var start = after is null ? 0 : int.Parse(after);
        var page = Catalog.Skip(start).Take(2).ToList();
        var next = start + 2 < Catalog.Count ? (start + 2).ToString() : null;
        return Task.FromResult(new ProductPage(page, next));
    }

    public Task<StockSetResult> SetStockAsync(string slug, string shop, StockChange change, CancellationToken ct)
    {
        StockChanges.Add(change);
        return Task.FromResult(OnSetStock?.Invoke(change) ?? new StockSetResult(StockSetOutcome.Set, "Stock set."));
    }

    public Task<DiscountResult> CreateDiscountAsync(string slug, string shop, DiscountRequest request, CancellationToken ct)
    {
        if (FailWith is not null) throw new ShopifyAdminException(FailWith);
        Discounts.Add(request);
        return Task.FromResult(OnCreateDiscount?.Invoke(request)
            ?? new DiscountResult(true, $"gid://shopify/DiscountCodeNode/{9_000_000 + Discounts.Count}", "Discount code created in Shopify."));
    }
}
