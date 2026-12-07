using FamilyBudget.Models;
using FamilyBudget.Services;

namespace FamilyBudget.Tests;

// Each test creates its own groups, users, categories and products.
public class ProductServiceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private readonly ProductService _service = new(fixture.DbFactory);
    private readonly TestData _data = new(fixture.DbFactory);

    private async Task<(int GroupId, int UserId)> CreateUserInNewGroupAsync(string groupName)
    {
        var group = await _data.CreateGroupAsync(groupName);
        var user = await _data.CreateUserAsync(group.Id);
        return (group.Id, user.Id);
    }

    // ---------- Merge ----------

    // Every stored field of a purchase, to check that a merge changes only ProductId.
    private sealed record PurchaseSnapshot(
        int Id, int ProductId, decimal Price, decimal Quantity, PaymentMethod PaymentMethod, DateOnly Date,
        int? StoreId, int UserId, int FamilyGroupId, string Currency, string? Notes);

    private static PurchaseSnapshot Snapshot(Purchase p) =>
        new(p.Id, p.ProductId, p.Price, p.Quantity, p.PaymentMethod, p.Date,
            p.StoreId, p.UserId, p.FamilyGroupId, p.Currency, p.Notes);

    private async Task<List<PurchaseSnapshot>> GetPurchaseSnapshotsAsync(int groupId) =>
        (await _data.GetPurchasesAsync(groupId)).Select(Snapshot).ToList();

    // A purchase whose fields all differ from the defaults.
    private async Task<Purchase> CreateDetailedPurchaseAsync(
        int groupId, int buyerId, int productId, int storeId, decimal price, string notes)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();

        var purchase = new Purchase
        {
            FamilyGroupId = groupId,
            UserId = buyerId,
            ProductId = productId,
            StoreId = storeId,
            Price = price,
            Quantity = 2.125m,
            PaymentMethod = PaymentMethod.Cash,
            Date = new DateOnly(2026, 3, 14),
            Currency = "BGN",
            Notes = notes
        };
        db.Purchases.Add(purchase);
        await db.SaveChangesAsync();

        return purchase;
    }

    [Fact]
    public async Task Merge_TwoProducts_MovesPurchasesDeletesSource_TargetUnchanged()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for merging two");
        var buyer = await _data.CreateUserAsync(groupId);
        var store = await _data.CreateStoreAsync(groupId, "corner shop");
        var targetCategory = await _data.CreateCategoryAsync(groupId, "Dairy");
        var sourceCategory = await _data.CreateCategoryAsync(groupId, "Other");
        var target = await _data.CreateProductAsync(groupId, "milk", targetCategory.Id);
        var source = await _data.CreateProductAsync(groupId, "milk 3.2%", sourceCategory.Id);
        await _data.CreatePurchaseAsync(groupId, userId, target.Id);
        await CreateDetailedPurchaseAsync(groupId, buyer.Id, source.Id, store.Id, 1.99m, "first");
        await CreateDetailedPurchaseAsync(groupId, buyer.Id, source.Id, store.Id, -0.50m, "discount");
        var before = await GetPurchaseSnapshotsAsync(groupId);

        var result = await _service.MergeAsync(userId, target.Id, [source.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.Ok, 2), result);
        Assert.Equal(
            before.Select(p => p with { ProductId = target.Id }),
            await GetPurchaseSnapshotsAsync(groupId));
        Assert.Equal(
            [new ProductRow(target.Id, "milk", targetCategory.Id, groupId)],
            await _data.GetProductsAsync(groupId));
    }

    [Fact]
    public async Task Merge_SeveralSources_MovesAllAndDeletesAll()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for merging several");
        var target = await _data.CreateProductAsync(groupId, "bread", null);
        var first = await _data.CreateProductAsync(groupId, "bread white", null);
        var second = await _data.CreateProductAsync(groupId, "bread rye", null);
        await _data.CreatePurchaseAsync(groupId, userId, first.Id);
        await _data.CreatePurchaseAsync(groupId, userId, second.Id);
        await _data.CreatePurchaseAsync(groupId, userId, second.Id);

        var result = await _service.MergeAsync(userId, target.Id, [first.Id, second.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.Ok, 3), result);
        Assert.All(await _data.GetPurchasesAsync(groupId), p => Assert.Equal(target.Id, p.ProductId));
        Assert.Equal([target.Id], (await _data.GetProductsAsync(groupId)).Select(p => p.Id));
    }

    [Fact]
    public async Task Merge_SourceWithoutPurchases_DeletedWithZeroMoved()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for merging unused");
        var target = await _data.CreateProductAsync(groupId, "eggs", null);
        var source = await _data.CreateProductAsync(groupId, "egg", null);

        var result = await _service.MergeAsync(userId, target.Id, [source.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.Ok, 0), result);
        Assert.Null(await _data.FindProductAsync(source.Id));
        Assert.NotNull(await _data.FindProductAsync(target.Id));
    }

    [Fact]
    public async Task Merge_OtherProductsPurchases_NotTouched()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for merging with bystanders");
        var target = await _data.CreateProductAsync(groupId, "apples", null);
        var source = await _data.CreateProductAsync(groupId, "apple", null);
        var bystander = await _data.CreateProductAsync(groupId, "pears", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);
        var targetPurchase = await _data.CreatePurchaseAsync(groupId, userId, target.Id);
        var bystanderPurchase = await _data.CreatePurchaseAsync(groupId, userId, bystander.Id);

        await _service.MergeAsync(userId, target.Id, [source.Id]);

        Assert.Equal(target.Id, (await _data.FindPurchaseAsync(targetPurchase.Id))!.ProductId);
        Assert.Equal(bystander.Id, (await _data.FindPurchaseAsync(bystanderPurchase.Id))!.ProductId);
        Assert.NotNull(await _data.FindProductAsync(bystander.Id));
    }

    // The state of the group before a merge that must change nothing.
    private async Task<(List<ProductRow> Products, List<PurchaseSnapshot> Purchases)> GroupStateAsync(int groupId) =>
        (await _data.GetProductsAsync(groupId), await GetPurchaseSnapshotsAsync(groupId));

    private async Task AssertUnchangedAsync(
        int groupId, (List<ProductRow> Products, List<PurchaseSnapshot> Purchases) before)
    {
        var after = await GroupStateAsync(groupId);
        Assert.Equal(before.Products, after.Products);
        Assert.Equal(before.Purchases, after.Purchases);
    }

    [Fact]
    public async Task Merge_EmptySources_InvalidSelection_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for empty merge");
        var target = await _data.CreateProductAsync(groupId, "rice", null);
        await _data.CreatePurchaseAsync(groupId, userId, target.Id);
        var before = await GroupStateAsync(groupId);

        var result = await _service.MergeAsync(userId, target.Id, []);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.InvalidSelection, 0), result);
        await AssertUnchangedAsync(groupId, before);
    }

    [Fact]
    public async Task Merge_SourcesContainTarget_InvalidSelection_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for self merge");
        var target = await _data.CreateProductAsync(groupId, "pasta", null);
        var source = await _data.CreateProductAsync(groupId, "spaghetti", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);
        var before = await GroupStateAsync(groupId);

        var result = await _service.MergeAsync(userId, target.Id, [source.Id, target.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.InvalidSelection, 0), result);
        await AssertUnchangedAsync(groupId, before);
    }

    [Fact]
    public async Task Merge_DuplicateSourceIds_TreatedAsOne()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for duplicate source ids");
        var target = await _data.CreateProductAsync(groupId, "tea", null);
        var source = await _data.CreateProductAsync(groupId, "green tea", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);

        var result = await _service.MergeAsync(userId, target.Id, [source.Id, source.Id, source.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.Ok, 1), result);
        Assert.Null(await _data.FindProductAsync(source.Id));
        Assert.Equal(target.Id, Assert.Single(await _data.GetPurchasesAsync(groupId)).ProductId);
    }

    [Fact]
    public async Task Merge_MissingTarget_NotFound_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for missing target");
        var source = await _data.CreateProductAsync(groupId, "coffee", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);
        var before = await GroupStateAsync(groupId);

        var result = await _service.MergeAsync(userId, int.MaxValue, [source.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.NotFound, 0), result);
        await AssertUnchangedAsync(groupId, before);
    }

    [Fact]
    public async Task Merge_MissingSourceAmongValid_NotFound_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for missing source");
        var target = await _data.CreateProductAsync(groupId, "cheese", null);
        var source = await _data.CreateProductAsync(groupId, "gouda", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);
        var before = await GroupStateAsync(groupId);

        var result = await _service.MergeAsync(userId, target.Id, [source.Id, int.MaxValue]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.NotFound, 0), result);
        await AssertUnchangedAsync(groupId, before);
    }

    [Fact]
    public async Task Merge_TargetOfAnotherGroup_NotFound_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for foreign target");
        var (otherGroupId, _) = await CreateUserInNewGroupAsync("Other group with target");
        var source = await _data.CreateProductAsync(groupId, "juice", null);
        await _data.CreatePurchaseAsync(groupId, userId, source.Id);
        var foreignTarget = await _data.CreateProductAsync(otherGroupId, "juice orange", null);
        var before = await GroupStateAsync(groupId);
        var otherBefore = await GroupStateAsync(otherGroupId);

        var result = await _service.MergeAsync(userId, foreignTarget.Id, [source.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.NotFound, 0), result);
        await AssertUnchangedAsync(groupId, before);
        await AssertUnchangedAsync(otherGroupId, otherBefore);
    }

    [Fact]
    public async Task Merge_SourceOfAnotherGroup_NotFound_NothingChanges()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for foreign source");
        var (otherGroupId, otherUserId) = await CreateUserInNewGroupAsync("Other group with source");
        var target = await _data.CreateProductAsync(groupId, "water", null);
        var ownSource = await _data.CreateProductAsync(groupId, "still water", null);
        await _data.CreatePurchaseAsync(groupId, userId, ownSource.Id);
        var foreignSource = await _data.CreateProductAsync(otherGroupId, "sparkling water", null);
        await _data.CreatePurchaseAsync(otherGroupId, otherUserId, foreignSource.Id);
        var before = await GroupStateAsync(groupId);
        var otherBefore = await GroupStateAsync(otherGroupId);

        var result = await _service.MergeAsync(userId, target.Id, [ownSource.Id, foreignSource.Id]);

        Assert.Equal(new MergeProductsResult(MergeProductsStatus.NotFound, 0), result);
        await AssertUnchangedAsync(groupId, before);
        await AssertUnchangedAsync(otherGroupId, otherBefore);
    }

    [Fact]
    public async Task Merge_ThenFindOrCreateMergedAwayName_CreatesNewProduct()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for merged-away name");
        var target = await _data.CreateProductAsync(groupId, "yogurt", null);
        var source = await _data.CreateProductAsync(groupId, "yoghurt", null);
        await _service.MergeAsync(userId, target.Id, [source.Id]);

        var result = await _service.FindOrCreateAsync(userId, "Yoghurt", null);

        Assert.Equal(ProductStatus.Ok, result.Status);
        Assert.True(result.Created);
        Assert.NotEqual(source.Id, result.Product!.Id);
        Assert.NotEqual(target.Id, result.Product.Id);
        Assert.Equal(["yoghurt", "yogurt"], (await _data.GetProductsAsync(groupId)).Select(p => p.Name).Order());
    }

    // ---------- Get all with usage ----------

    [Fact]
    public async Task GetAllWithUsage_ReturnsGroupProductsWithPurchaseCounts()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for usage counts");
        var category = await _data.CreateCategoryAsync(groupId, "Dairy");
        var unused = await _data.CreateProductAsync(groupId, "unused", null);
        var once = await _data.CreateProductAsync(groupId, "once", category.Id);
        var often = await _data.CreateProductAsync(groupId, "often", null);
        await _data.CreatePurchaseAsync(groupId, userId, once.Id);
        for (var i = 0; i < 3; i++)
        {
            await _data.CreatePurchaseAsync(groupId, userId, often.Id);
        }

        var products = await _service.GetAllWithUsageAsync(userId);

        Assert.Equal(
            [
                new ProductUsageInfo(often.Id, "often", null, 3),
                new ProductUsageInfo(once.Id, "once", category.Id, 1),
                new ProductUsageInfo(unused.Id, "unused", null, 0)
            ],
            products);
    }

    [Fact]
    public async Task GetAllWithUsage_IgnoresOtherGroups()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for own usage");
        var (otherGroupId, otherUserId) = await CreateUserInNewGroupAsync("Other group for usage");
        var own = await _data.CreateProductAsync(groupId, "bread", null);
        var foreign = await _data.CreateProductAsync(otherGroupId, "bread", null);
        var foreignOnly = await _data.CreateProductAsync(otherGroupId, "foreign only", null);
        await _data.CreatePurchaseAsync(otherGroupId, otherUserId, foreign.Id);
        await _data.CreatePurchaseAsync(otherGroupId, otherUserId, foreign.Id);
        await _data.CreatePurchaseAsync(otherGroupId, otherUserId, foreignOnly.Id);

        var products = await _service.GetAllWithUsageAsync(userId);

        Assert.Equal([new ProductUsageInfo(own.Id, "bread", null, 0)], products);
    }

    [Fact]
    public async Task GetAllWithUsage_OrderedByName()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for usage order");
        await _data.CreateProductAsync(groupId, "cherry", null);
        await _data.CreateProductAsync(groupId, "apple", null);
        await _data.CreateProductAsync(groupId, "banana", null);

        var products = await _service.GetAllWithUsageAsync(userId);

        Assert.Equal(["apple", "banana", "cherry"], products.Select(p => p.Name));
    }

    // ---------- Find or create ----------

    [Fact]
    public async Task FindOrCreate_NewName_CreatesNormalizedProduct()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for new product");

        var result = await _service.FindOrCreateAsync(userId, "  Молоко   3,2% ", null);

        Assert.Equal(ProductStatus.Ok, result.Status);
        Assert.True(result.Created);
        Assert.Equal("молоко 3,2%", result.Product!.Name);
        Assert.Null(result.Product.CategoryId);
        var row = Assert.Single(await _data.GetProductsAsync(groupId));
        Assert.Equal(new ProductRow(result.Product.Id, "молоко 3,2%", null, groupId), row);
    }

    [Fact]
    public async Task FindOrCreate_SameNameDifferentCaseAndSpaces_ReturnsExisting_NoNewRow()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for existing product");
        var first = await _service.FindOrCreateAsync(userId, "Bread", null);

        var second = await _service.FindOrCreateAsync(userId, "  BREAD\t", null);

        Assert.Equal(ProductStatus.Ok, second.Status);
        Assert.False(second.Created);
        Assert.Equal(first.Product, second.Product);
        Assert.Single(await _data.GetProductsAsync(groupId));
    }

    [Fact]
    public async Task FindOrCreate_SameNameInTwoGroups_CreatesTwoProducts()
    {
        var (firstGroupId, firstUserId) = await CreateUserInNewGroupAsync("First group");
        var (secondGroupId, secondUserId) = await CreateUserInNewGroupAsync("Second group");

        var first = await _service.FindOrCreateAsync(firstUserId, "Eggs", null);
        var second = await _service.FindOrCreateAsync(secondUserId, "Eggs", null);

        Assert.True(first.Created);
        Assert.True(second.Created);
        Assert.NotEqual(first.Product!.Id, second.Product!.Id);
        Assert.Equal(first.Product.Id, Assert.Single(await _data.GetProductsAsync(firstGroupId)).Id);
        Assert.Equal(second.Product.Id, Assert.Single(await _data.GetProductsAsync(secondGroupId)).Id);
    }

    [Fact]
    public async Task FindOrCreate_OwnCategory_SetsCategory()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group with category");
        var category = await _data.CreateCategoryAsync(groupId, "Dairy");

        var result = await _service.FindOrCreateAsync(userId, "Butter", category.Id);

        Assert.True(result.Created);
        Assert.Equal(category.Id, result.Product!.CategoryId);
        Assert.Equal(category.Id, (await _data.FindProductAsync(result.Product.Id))!.CategoryId);
    }

    [Fact]
    public async Task FindOrCreate_OtherGroupCategory_ReturnsCategoryNotFound_NothingCreated()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group without products");
        var otherGroup = await _data.CreateGroupAsync("Group with foreign category");
        var foreignCategory = await _data.CreateCategoryAsync(otherGroup.Id, "Foreign");

        var result = await _service.FindOrCreateAsync(userId, "Butter", foreignCategory.Id);

        Assert.Equal(new FindOrCreateProductResult(ProductStatus.CategoryNotFound, null, false), result);
        Assert.Empty(await _data.GetProductsAsync(groupId));
        Assert.Empty(await _data.GetProductsAsync(otherGroup.Id));
    }

    [Fact]
    public async Task FindOrCreate_ExistingProductWithDifferentCategory_CategoryUnchanged()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for category check");
        var dairy = await _data.CreateCategoryAsync(groupId, "Dairy");
        var other = await _data.CreateCategoryAsync(groupId, "Other");
        var created = await _service.FindOrCreateAsync(userId, "Cheese", dairy.Id);

        var found = await _service.FindOrCreateAsync(userId, "cheese", other.Id);

        Assert.Equal(ProductStatus.Ok, found.Status);
        Assert.False(found.Created);
        Assert.Equal(dairy.Id, found.Product!.CategoryId);
        Assert.Equal(dairy.Id, (await _data.FindProductAsync(created.Product!.Id))!.CategoryId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\u00A0")]
    public async Task FindOrCreate_EmptyOrWhitespaceName_ReturnsEmptyName(string name)
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for empty product name");

        var result = await _service.FindOrCreateAsync(userId, name, null);

        Assert.Equal(new FindOrCreateProductResult(ProductStatus.EmptyName, null, false), result);
        Assert.Empty(await _data.GetProductsAsync(groupId));
    }

    // Smoke test for the race handled by the unique index (Architecture Decision #2):
    // whether or not the calls actually collide, the outcome must be one product.
    [Fact]
    public async Task FindOrCreate_ParallelCallsSameName_OneProduct()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for parallel calls");

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => _service.FindOrCreateAsync(userId, "Coffee", null)));

        Assert.All(results, r => Assert.Equal(ProductStatus.Ok, r.Status));
        Assert.Single(results.Select(r => r.Product!.Id).Distinct());
        Assert.Single(results, r => r.Created);
        Assert.Single(await _data.GetProductsAsync(groupId));
    }

    // ---------- Get all ----------

    [Fact]
    public async Task GetAll_ReturnsOnlyOwnGroupProducts_OrderedByName()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for get all");
        var cherry = await _data.CreateProductAsync(groupId, "cherry", null);
        var apple = await _data.CreateProductAsync(groupId, "apple", null);
        var category = await _data.CreateCategoryAsync(groupId, "Fruit");
        var banana = await _data.CreateProductAsync(groupId, "banana", category.Id);
        var otherGroup = await _data.CreateGroupAsync("Other group for get all");
        await _data.CreateProductAsync(otherGroup.Id, "avocado", null);

        var products = await _service.GetAllAsync(userId);

        Assert.Equal(
            [
                new ProductInfo(apple.Id, "apple", null),
                new ProductInfo(banana.Id, "banana", category.Id),
                new ProductInfo(cherry.Id, "cherry", null)
            ],
            products);
    }

    // ---------- Rename ----------

    [Fact]
    public async Task Rename_StoresNormalizedName()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for product rename");
        var product = await _data.CreateProductAsync(groupId, "old name", null);

        var status = await _service.RenameAsync(userId, product.Id, "  New   NAME ");

        Assert.Equal(ProductStatus.Ok, status);
        Assert.Equal("new name", (await _data.FindProductAsync(product.Id))!.Name);
    }

    [Fact]
    public async Task Rename_ToOtherProductsNameDifferentCase_ReturnsNameTaken_BothUnchanged()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for name taken");
        await _data.CreateProductAsync(groupId, "milk", null);
        await _data.CreateProductAsync(groupId, "kefir", null);
        var before = await _data.GetProductsAsync(groupId);
        var kefirId = before.Single(p => p.Name == "kefir").Id;

        var status = await _service.RenameAsync(userId, kefirId, "MILK");

        Assert.Equal(ProductStatus.NameTaken, status);
        Assert.Equal(before, await _data.GetProductsAsync(groupId));
    }

    [Fact]
    public async Task Rename_ToOwnName_ReturnsOk()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for own name");
        var product = await _data.CreateProductAsync(groupId, "tea", null);

        var status = await _service.RenameAsync(userId, product.Id, " TEA ");

        Assert.Equal(ProductStatus.Ok, status);
        Assert.Equal("tea", (await _data.FindProductAsync(product.Id))!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Rename_EmptyName_ReturnsEmptyName(string name)
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for empty rename");
        var product = await _data.CreateProductAsync(groupId, "juice", null);

        var status = await _service.RenameAsync(userId, product.Id, name);

        Assert.Equal(ProductStatus.EmptyName, status);
        Assert.Equal("juice", (await _data.FindProductAsync(product.Id))!.Name);
    }

    [Fact]
    public async Task Rename_OtherGroupProduct_ReturnsNotFound()
    {
        var (_, userId) = await CreateUserInNewGroupAsync("Renaming group");
        var otherGroup = await _data.CreateGroupAsync("Group with foreign product");
        var foreign = await _data.CreateProductAsync(otherGroup.Id, "foreign", null);

        var status = await _service.RenameAsync(userId, foreign.Id, "hacked");

        Assert.Equal(ProductStatus.NotFound, status);
        Assert.Equal("foreign", (await _data.FindProductAsync(foreign.Id))!.Name);
    }

    // ---------- Set category ----------

    [Fact]
    public async Task SetCategory_SetThenClear()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for set category");
        var category = await _data.CreateCategoryAsync(groupId, "Snacks");
        var product = await _data.CreateProductAsync(groupId, "chips", null);

        var setStatus = await _service.SetCategoryAsync(userId, product.Id, category.Id);
        var afterSet = (await _data.FindProductAsync(product.Id))!.CategoryId;
        var clearStatus = await _service.SetCategoryAsync(userId, product.Id, null);
        var afterClear = (await _data.FindProductAsync(product.Id))!.CategoryId;

        Assert.Equal(ProductStatus.Ok, setStatus);
        Assert.Equal(category.Id, afterSet);
        Assert.Equal(ProductStatus.Ok, clearStatus);
        Assert.Null(afterClear);
    }

    [Fact]
    public async Task SetCategory_OtherGroupCategory_ReturnsCategoryNotFound_Unchanged()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for foreign category");
        var own = await _data.CreateCategoryAsync(groupId, "Own");
        var product = await _data.CreateProductAsync(groupId, "rice", own.Id);
        var otherGroup = await _data.CreateGroupAsync("Group owning the category");
        var foreign = await _data.CreateCategoryAsync(otherGroup.Id, "Foreign");

        var status = await _service.SetCategoryAsync(userId, product.Id, foreign.Id);

        Assert.Equal(ProductStatus.CategoryNotFound, status);
        Assert.Equal(own.Id, (await _data.FindProductAsync(product.Id))!.CategoryId);
    }

    [Fact]
    public async Task SetCategory_OtherGroupProduct_ReturnsNotFound()
    {
        var (_, userId) = await CreateUserInNewGroupAsync("Group setting foreign product");
        var otherGroup = await _data.CreateGroupAsync("Group owning the product");
        var foreign = await _data.CreateProductAsync(otherGroup.Id, "foreign", null);

        var status = await _service.SetCategoryAsync(userId, foreign.Id, null);

        Assert.Equal(ProductStatus.NotFound, status);
    }

    // ---------- Delete ----------

    [Fact]
    public async Task Delete_WithoutPurchases_Deleted()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for product delete");
        var product = await _data.CreateProductAsync(groupId, "salt", null);
        var keep = await _data.CreateProductAsync(groupId, "pepper", null);

        var status = await _service.DeleteAsync(userId, product.Id);

        Assert.Equal(ProductStatus.Ok, status);
        Assert.Null(await _data.FindProductAsync(product.Id));
        Assert.NotNull(await _data.FindProductAsync(keep.Id));
    }

    [Fact]
    public async Task Delete_WithPurchase_ReturnsInUse_ProductAndPurchaseRemain()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for product in use");
        var product = await _data.CreateProductAsync(groupId, "sugar", null);
        var purchase = await _data.CreatePurchaseAsync(groupId, userId, product.Id);

        var status = await _service.DeleteAsync(userId, product.Id);

        Assert.Equal(ProductStatus.InUse, status);
        Assert.NotNull(await _data.FindProductAsync(product.Id));
        Assert.NotNull(await _data.FindPurchaseAsync(purchase.Id));
    }

    [Fact]
    public async Task Delete_OtherGroupProduct_ReturnsNotFound()
    {
        var (_, userId) = await CreateUserInNewGroupAsync("Group deleting foreign product");
        var otherGroup = await _data.CreateGroupAsync("Victim group");
        var foreign = await _data.CreateProductAsync(otherGroup.Id, "foreign", null);

        var status = await _service.DeleteAsync(userId, foreign.Id);

        Assert.Equal(ProductStatus.NotFound, status);
        Assert.NotNull(await _data.FindProductAsync(foreign.Id));
    }
}
