using TaskbarTools.Core.Toggles;

namespace TaskbarTools.Core.Tests;

public class QuickToggleCatalogTests
{
    [Fact]
    public void Catalog_ContainsEveryQuickToggleKindOnce()
    {
        var allKinds = Enum.GetValues<QuickToggleKind>();
        var catalogKinds = QuickToggleService.Catalog.Select(t => t.Kind).ToList();

        Assert.Equal(allKinds.Length, catalogKinds.Count);
        Assert.Equal(allKinds.ToHashSet(), catalogKinds.ToHashSet());
        Assert.All(QuickToggleService.Catalog, info =>
        {
            Assert.False(string.IsNullOrWhiteSpace(info.Name));
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.False(string.IsNullOrWhiteSpace(info.Glyph));
        });
    }
}
