using CgmLink.Api.Endpoints.Ingredients;
using CgmLink.Api.Endpoints.Ingredients.ListIngredients;
using CgmLink.Api.Endpoints.Meals.NewMeal;
using CgmLink.Data;
using CgmLink.Data.Entities;
using CgmLink.Identity.Services;
using CgmLink.Nutrition.Caching.Ef;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Reqnroll;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Testcontainers.MsSql;
using CachedProduct = CgmLink.Nutrition.Caching.Entities.NutritionProduct;
using CachedServing = CgmLink.Nutrition.Caching.Entities.NutritionServing;

namespace CgmLink.IntegrationTests.Steps;

[Binding]
internal sealed class FatSecretComplianceSteps
{
    private static MsSqlContainer _sqlContainer = null!;
    private static StubFatSecretBackend _fatSecret = null!;
    private static WebApplicationFactory<Program> _factory = null!;
    private static HttpClient _client = null!;

    private string[]? _lastSearchProductIds;

    [BeforeTestRun]
    public static async Task BeforeTestRun()
    {
        _sqlContainer = new MsSqlBuilder()
            .WithImage("mcr.microsoft.com/mssql/server:2025-latest")
            .Build();
        await _sqlContainer.StartAsync();

        var primaryConnectionString = new SqlConnectionStringBuilder(_sqlContainer.GetConnectionString())
        {
            InitialCatalog = "CgmLink",
        }.ConnectionString;

        var cacheConnectionString = new SqlConnectionStringBuilder(_sqlContainer.GetConnectionString())
        {
            InitialCatalog = "CgmLinkNutritionCache",
        }.ConnectionString;

        _fatSecret = new StubFatSecretBackend();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Data:DbProvider", "mssql");
            builder.UseSetting("Data:ConnectionString", primaryConnectionString);
            builder.UseSetting("Nutrition:CacheProvider", "ef");
            builder.UseSetting("Nutrition:CacheConnectionString", cacheConnectionString);
            builder.UseSetting("Nutrition:CacheExpiry", "00:00:02");
            builder.UseSetting("Nutrition:CacheCleanupInterval", "00:00:00.5");
            builder.UseSetting("FatSecret:ClientId", "test-client-id");
            builder.UseSetting("FatSecret:ClientSecret", Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            builder.UseSetting("Identity:TokenSigningKey", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("Identity:TokenExpirationInMinutes", "60");
            builder.UseSetting("Identity:Issuer", "cgmlink-test");
            builder.UseSetting("Identity:Audience", "cgmlink-test");
            builder.UseSetting("Identity:RefreshTokenCookiePath", "/");
            builder.UseSetting("Swagger:Enabled", "false");

            builder.ConfigureServices(services =>
            {
                services.ConfigureAll<HttpClientFactoryOptions>(options =>
                {
                    options.HttpMessageHandlerBuilderActions.Add(httpBuilder =>
                    {
                        httpBuilder.PrimaryHandler = new StubHttpMessageHandler(_fatSecret);
                    });
                });
            });
        });

        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        var user = new Patient
        {
            Email = "fatsecret-test@example.com",
            PasswordHash = "unused",
            AcceptedTerms = true,
            IsVerified = true,
        };
        db.Patients.Add(user);
        await db.SaveChangesAsync();

        var jwt = tokenService.GenerateJwtToken(user);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
    }

    [AfterTestRun]
    public static async Task AfterTestRun()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
        if (_sqlContainer is not null)
        {
            await _sqlContainer.DisposeAsync();
        }
    }

    [BeforeScenario]
    public async Task ResetState()
    {
        _fatSecret.Reset();
        _lastSearchProductIds = null;

        using var scope = _factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        await cacheDb.NutritionProducts.ExecuteDeleteAsync();

        var primaryDb = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        await primaryDb.MealNutritionIngredients.ExecuteDeleteAsync();
        await primaryDb.Meals.ExecuteDeleteAsync();
        await primaryDb.NutritionServings.ExecuteDeleteAsync();
        await primaryDb.NutritionIngredients.ExecuteDeleteAsync();
    }

    [Given(@"an unexpired product ""(.*)"" with serving ""(.*)"" exists in the nutrition cache database")]
    public static async Task GivenUnexpiredProductExistsInCache(string productId, string servingId)
    {
        using var scope = _factory.Services.CreateScope();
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
        var response = await _client.GetAsync($"/api/v1/ingredients?type=External&name={Uri.EscapeDataString(query)}&page=0&pageSize=20");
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
        var response = await _client.PostAsJsonAsync("/api/v1/meals", new NewMealRequest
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
            using var scope = _factory.Services.CreateScope();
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
        using var scope = _factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        Assert.That(await cacheDb.NutritionProducts.CountAsync(), Is.EqualTo(expectedCount));
    }

    [Then(@"FatSecret was called (.*) times? for product lookup")]
    public static void ThenFatSecretWasCalledForProductLookup(int expectedCalls)
    {
        Assert.That(_fatSecret.CountRequests("/rest/food/v5"), Is.EqualTo(expectedCalls));
    }

    [Then(@"FatSecret was called (.*) times? for barcode lookup")]
    public static void ThenFatSecretWasCalledForBarcodeLookup(int expectedCalls)
    {
        Assert.That(_fatSecret.CountRequests("/rest/food/barcode/find-by-id/v2"), Is.EqualTo(expectedCalls));
    }

    [Then(@"the primary database stores only identity ""(.*)"" / ""(.*)"" / ""(.*)"" and aggregated meal totals (.*) calories, (.*) carbs, (.*) protein, (.*) fat")]
    public static async Task ThenPrimaryDbStoresOnlyIdentityAndAggregatedTotals(
        string source, string productId, string servingId,
        decimal calories, decimal carbs, decimal protein, decimal fat)
    {
        using var scope = _factory.Services.CreateScope();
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
        using var scope = _factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        var cachedIds = await cacheDb.NutritionProducts.Select(p => p.ProductId).ToListAsync();
        Assert.That(cachedIds, Is.EquivalentTo(new[] { p1, p2, p3 }));
    }

    [Then(@"the nutrition cache database contains only product ""(.*)"" and serving ""(.*)""")]
    public static async Task ThenCacheDbContainsOnlyProductAndServing(string productId, string servingId)
    {
        using var scope = _factory.Services.CreateScope();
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
        using var scope = _factory.Services.CreateScope();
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
        var response = await _client.GetAsync(uri);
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

    private sealed class StubHttpMessageHandler(StubFatSecretBackend backend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(backend.Handle(request));
    }

    private sealed class StubFatSecretBackend
    {
        private readonly ConcurrentBag<string> _paths = [];

        public void Reset() => _paths.Clear();

        public int CountRequests(string pathPrefix) =>
            _paths.Count(path => path.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase));

        public HttpResponseMessage Handle(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            _paths.Add(path);

            string json = path switch
            {
                "/connect/token" => """{"access_token":"test-token","expires_in":3600,"token_type":"Bearer"}""",
                "/rest/server.api" => """
                    {"foods":{"food":[
                      {"food_id":"fs-100","food_name":"Whole Grain Cheerios"},
                      {"food_id":"fs-search-only","food_name":"Honey Nut Cheerios"}
                    ]}}
                    """,
                "/rest/food/v5" => """
                    {
                      "food": {
                        "food_id": "fs-100",
                        "food_name": "Whole Grain Cheerios",
                        "servings": {
                          "serving": [{
                            "serving_id": "srv-1",
                            "serving_description": "1 cup",
                            "metric_serving_amount": "30.000",
                            "metric_serving_unit": "g",
                            "calories": "100",
                            "carbohydrate": "20.00",
                            "protein": "3.00",
                            "fat": "2.00"
                          }]
                        }
                      }
                    }
                    """,
                "/rest/food/barcode/find-by-id/v2" => """
                    {
                      "food": {
                        "food_id": "fs-200",
                        "food_name": "Barcode Oats",
                        "servings": {
                          "serving": [{
                            "serving_id": "srv-200",
                            "serving_description": "100g",
                            "metric_serving_amount": "100.000",
                            "metric_serving_unit": "g",
                            "calories": "380",
                            "carbohydrate": "66.00",
                            "protein": "13.00",
                            "fat": "7.00"
                          }]
                        }
                      }
                    }
                    """,
                _ => throw new InvalidOperationException($"Unexpected FatSecret request: {request.RequestUri}"),
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
