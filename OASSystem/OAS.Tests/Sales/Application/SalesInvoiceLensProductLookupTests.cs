using NUnit.Framework;
using OAS.Application.Sales.Lookups;
using OAS.Contracts.Inventory.Products;
using OAS.Domain.Entities.Inventory;
using OAS.Tests.Inventory.Fakes;

namespace OAS.Tests.Sales.Application;

[TestFixture]
public sealed class SalesInvoiceLensProductLookupTests
{
    [Test]
    public async Task ProductsOnly_PagesByProductInsteadOfMeasurement()
    {
        var type = new ProductType("LENS", "Lens", ProductTypeSystemKeys.Lens);
        var category = new ProductCategory("SV", "Single vision", type.Id);
        var first = new Product("P1", "Clear 1.56", category.Id);
        var second = new Product("P2", "Clear 1.67", category.Id);
        var third = new Product("P3", "Clear without template", category.Id);
        var variants = Enumerable.Range(1, 30).Select(i => new ProductVariant(first.Id, $"P1-{i:D2}", 10m, 20m)).ToList();
        var secondVariant = new ProductVariant(second.Id, "P2-1", 15m, 30m);
        variants.Add(secondVariant);
        var details = variants.Select((v, i) => new LensDetails(v.Id, "Single Vision", true, sph: i * 0.25m, cyl: 0m, diameter: 55m)).ToList();
        var handler = new SearchSalesProductVariantsQueryHandler(
            new FakeGenericRepository<ProductVariant, Guid>(variants),
            new FakeGenericRepository<Product, Guid>([first, second, third]),
            new FakeGenericRepository<ProductCategory, Guid>([category]),
            new FakeGenericRepository<ProductType, Guid>([type]),
            new FakeGenericRepository<Unit, Guid>(),
            new FakeGenericRepository<LensDetails, Guid>(details));

        var products = await handler.Handle(new(type.Id, null, null, 2, ProductsOnly: true), CancellationToken.None);
        Assert.That(products.Select(x => x.ProductId), Is.EquivalentTo(new[] { first.Id, second.Id }));
        Assert.That(products.Select(x => x.ProductName), Is.EquivalentTo(new[] { first.Name, second.Name }));
        var search = await handler.Handle(new(type.Id, null, "1.67", 20, ProductsOnly: true), CancellationToken.None);
        Assert.That(search.Select(x => x.ProductId), Is.EqualTo(new[] { second.Id }));
        var variantsOnly = await handler.Handle(new(type.Id, null, null, 2), CancellationToken.None);
        Assert.That(variantsOnly.All(x => x.ProductId == first.Id), Is.True);
        Assert.That(variantsOnly.Count, Is.EqualTo(2));
    }
}
