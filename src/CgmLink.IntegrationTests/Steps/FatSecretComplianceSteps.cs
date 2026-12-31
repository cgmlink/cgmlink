using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CgmLink.Api.Endpoints.Meals.NewMeal;
using CgmLink.Data;
using CgmLink.Nutrition.Caching.Ef;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reqnroll;
using CachedProduct = CgmLink.Nutrition.Caching.Entities.NutritionProduct;
using CachedServing = CgmLink.Nutrition.Caching.Entities.NutritionServing;

namespace CgmLink.IntegrationTests.Steps;

[Binding]
internal sealed class FatSecretComplianceSteps
{
    private string[]? _lastSearchProductIds;

    [BeforeScenario]
    public void ResetScenarioState()
    {
        _lastSearchProductIds = null;
    }

    [Given(@"an unexpired product ""(.*)"" with serving ""(.*)"" exists in the nutrition cache database")]
    public static async Task GivenUnexpiredProductExistsInCache(string productId, string servingId)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        cacheDb.NutritionProducts.Add(new CachedProduct
        {
            Source = "fatsecret",
            ProductId = productId,
            Name = "Unexpired Product",
            CachedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            Servings =
            [
                new CachedServing
                {
                    Source = "fatsecret",
                    ProductId = productId,
                    ServingId = servingId,
                    Description = "1 cup",
                    Calories = 100,
                    Carbs = 20,
                    Protein = 5,
                    Fat = 2,
                },
            ],
        });
        await cacheDb.SaveChangesAsync();
    }

    [When(@"I search external ingredients for ""(.*)""")]
    public async Task WhenISearchExternalIngredients(string query)
    {
        var response = await IntegrationTestHost.Client.GetAsync($"/api/v1/ingredients?type=External&name={Uri.EscapeDataString(query)}&page=0&pageSize=20");
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var doc = JsonDocument.Parse(body);
        _lastSearchProductIds = doc.RootElement
            .GetProperty("ingredients")
            .EnumerateArray()
            .Select(item => item.GetProperty("productId").GetString()!)
            .ToArray();
    }

    [When(@"I look up external ingredient ""(.*)"" twice")]
    public static async Task WhenILookUpExternalIngredientTwice(string productId)
    {
        using var first = await GetOkJsonAsync($"/api/v1/ingredients/{productId}?type=External");
        using var second = await GetOkJsonAsync($"/api/v1/ingredients/{productId}?type=External");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.RootElement.GetProperty("name").GetString(), Is.EqualTo("Whole Grain Cheerios"));
            Assert.That(second.RootElement.GetProperty("name").GetString(), Is.EqualTo("Whole Grain Cheerios"));
        }
    }

    [When(@"I look up external ingredient ""(.*)"" again")]
    public static async Task WhenILookUpExternalIngredientAgain(string productId)
    {
        using var refreshed = await GetOkJsonAsync($"/api/v1/ingredients/{productId}?type=External");
        Assert.That(refreshed.RootElement.GetProperty("name").GetString(), Is.EqualTo("Whole Grain Cheerios"));
    }

    [When(@"I look up external ingredient by barcode ""(.*)"" twice")]
    public static async Task WhenILookUpExternalIngredientByBarcodeTwice(string barcode)
    {
        using var first = await GetOkJsonAsync($"/api/v1/ingredients/barcode/{barcode}");
        using var second = await GetOkJsonAsync($"/api/v1/ingredients/barcode/{barcode}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.RootElement.GetProperty("productId").GetString(), Is.EqualTo("fs-200"));
            Assert.That(second.RootElement.GetProperty("productId").GetString(), Is.EqualTo("fs-200"));
        }
    }

    [When(@"I create a meal ""(.*)"" with external product ""(.*)"" serving ""(.*)"" and quantity (.*)")]
    public static async Task WhenICreateAMealWithExternalProduct(string mealName, string productId, string servingId, decimal quantity)
    {
        var response = await IntegrationTestHost.Client.PostAsJsonAsync("/api/v1/meals", new NewMealRequest
        {
            Name = mealName,
            NutritionIngredients =
            [
                new NewMealRequest.NewMealNutritionIngredientRequest
                {
                    ProductId = productId,
                    ServingId = servingId,
                    Quantity = quantity,
                },
            ],
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), body);
    }

    [When(@"the cache expires and the cleanup service runs")]
    public static async Task WhenTheCacheExpiresAndCleanupRuns()
    {
        var cleanedUp = await WaitUntilAsync(async () =>
        {
            using var scope = IntegrationTestHost.Factory.Services.CreateScope();
            var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
            var ids = await cacheDb.NutritionProducts.Select(p => p.ProductId).ToListAsync();
            return ids.Count == 1 && ids[0] == "keep-1";
        }, TimeSpan.FromSeconds(10));

        Assert.That(cleanedUp, Is.True, "Expired FatSecret products were not deleted by SqlCacheCleanupService.");
    }

    [Then(@"the search results include product ""(.*)""")]
    public void ThenTheSearchResultsIncludeProduct(string productId)
    {
        Assert.That(_lastSearchProductIds, Contains.Item(productId));
    }

    [Then(@"the nutrition cache database contains (.*) products")]
    public static async Task ThenTheNutritionCacheContainsCount(int expectedCount)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        Assert.That(await cacheDb.NutritionProducts.CountAsync(), Is.EqualTo(expectedCount));
    }

    [Then(@"FatSecret was called (.*) times? for product lookup")]
    public static void ThenFatSecretWasCalledForProductLookup(int expectedCalls)
    {
        Assert.That(IntegrationTestHost.FatSecret.CountRequests("/rest/food/v5"), Is.EqualTo(expectedCalls));
    }

    [Then(@"FatSecret was called (.*) times? for barcode lookup")]
    public static void ThenFatSecretWasCalledForBarcodeLookup(int expectedCalls)
    {
        Assert.That(IntegrationTestHost.FatSecret.CountRequests("/rest/food/barcode/find-by-id/v2"), Is.EqualTo(expectedCalls));
    }

    [Then(@"the primary database stores only identity ""(.*)"" / ""(.*)"" / ""(.*)"" and aggregated meal totals (.*) calories, (.*) carbs, (.*) protein, (.*) fat")]
    public static async Task ThenPrimaryDbStoresOnlyIdentityAndAggregatedTotals(
        string source, string productId, string servingId,
        decimal calories, decimal carbs, decimal protein, decimal fat)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var primaryDb = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        var nutritionIngredient = await primaryDb.NutritionIngredients
            .Include(i => i.Servings)
            .SingleAsync();
        var meal = await primaryDb.Meals
            .Include(m => m.NutritionIngredients)
            .SingleAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nutritionIngredient.Source, Is.EqualTo(source));
            Assert.That(nutritionIngredient.ProductId, Is.EqualTo(productId));
            Assert.That(nutritionIngredient.Servings.Select(s => s.ServingId), Is.EqualTo(new[] { servingId }));
            Assert.That(meal.Calories, Is.EqualTo(calories));
            Assert.That(meal.Carbs, Is.EqualTo(carbs));
            Assert.That(meal.Protein, Is.EqualTo(protein));
            Assert.That(meal.Fat, Is.EqualTo(fat));
        }
    }

    [Then(@"the nutrition cache database contains products ""(.*)"", ""(.*)"", ""(.*)""")]
    public static async Task ThenCacheDbContainsProducts(string p1, string p2, string p3)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        var cachedIds = await cacheDb.NutritionProducts.Select(p => p.ProductId).ToListAsync();
        Assert.That(cachedIds, Is.EquivalentTo(new[] { p1, p2, p3 }));
    }

    [Then(@"the nutrition cache database contains only product ""(.*)"" and serving ""(.*)""")]
    public static async Task ThenCacheDbContainsOnlyProductAndServing(string productId, string servingId)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        var remainingProducts = await cacheDb.NutritionProducts.Select(p => p.ProductId).ToListAsync();
        var remainingServings = await cacheDb.NutritionServings.Select(s => s.ServingId).ToListAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(remainingProducts, Is.EqualTo(new[] { productId }));
            Assert.That(remainingServings, Is.EqualTo(new[] { servingId }));
        }
    }

    [Then(@"the primary database still contains (.*) nutrition ingredient and (.*) meal")]
    public static async Task ThenPrimaryDbStillContains(int ingredientCount, int mealCount)
    {
        using var scope = IntegrationTestHost.Factory.Services.CreateScope();
        var primaryDb = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        var actualIngredients = await primaryDb.NutritionIngredients.CountAsync();
        var actualMeals = await primaryDb.Meals.CountAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(actualIngredients, Is.EqualTo(ingredientCount));
            Assert.That(actualMeals, Is.EqualTo(mealCount));
        }
    }

    private static async Task<JsonDocument> GetOkJsonAsync(string uri)
    {
        var response = await IntegrationTestHost.Client.GetAsync(uri);
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return JsonDocument.Parse(body);
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return await condition();
    }
}
