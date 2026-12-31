using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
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
using Testcontainers.MsSql;

namespace CgmLink.IntegrationTests.Steps;

[Binding]
internal sealed class IntegrationTestHost
{
    private static MsSqlContainer _sqlContainer = null!;

    public static StubFatSecretBackend FatSecret { get; private set; } = null!;
    public static WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public static HttpClient Client { get; private set; } = null!;
    public static Guid TestUserId { get; private set; }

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

        FatSecret = new StubFatSecretBackend();

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Data:DbProvider", "mssql");
            builder.UseSetting("Data:ConnectionString", primaryConnectionString);
            builder.UseSetting("DataService:RunInterval", "24:00:00");
            builder.UseSetting("DataService:DataAggregationAge", "30");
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
                        httpBuilder.PrimaryHandler = new StubHttpMessageHandler(FatSecret);
                    });
                });
            });
        });

        Client = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        TestUserId = Guid.NewGuid();
        var user = new Patient
        {
            Id = TestUserId,
            Email = "integration-test@example.com",
            PasswordHash = "unused",
            AcceptedTerms = true,
            IsVerified = true,
            Settings = new UserSettings
            {
                UserId = TestUserId,
                LowSugarThreshold = 4.0,
                HighSugarThreshold = 10.0,
            },
        };
        db.Patients.Add(user);
        await db.SaveChangesAsync();

        var jwt = tokenService.GenerateJwtToken(user);
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
    }

    [AfterTestRun]
    public static async Task AfterTestRun()
    {
        Client?.Dispose();
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }
        if (_sqlContainer is not null)
        {
            await _sqlContainer.DisposeAsync();
        }
    }

    [BeforeScenario]
    public static async Task ResetState()
    {
        FatSecret.Reset();

        using var scope = Factory.Services.CreateScope();
        var cacheDb = scope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        await cacheDb.NutritionProducts.ExecuteDeleteAsync();

        var primaryDb = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        await primaryDb.DailyInsights.ExecuteDeleteAsync();
        await primaryDb.Treatments.ExecuteDeleteAsync();
        await primaryDb.Injections.ExecuteDeleteAsync();
        await primaryDb.Readings.ExecuteDeleteAsync();
        await primaryDb.Insulins.ExecuteDeleteAsync();
        await primaryDb.MealNutritionIngredients.ExecuteDeleteAsync();
        await primaryDb.Meals.ExecuteDeleteAsync();
        await primaryDb.NutritionServings.ExecuteDeleteAsync();
        await primaryDb.NutritionIngredients.ExecuteDeleteAsync();
    }

    private sealed class StubHttpMessageHandler(StubFatSecretBackend backend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(backend.Handle(request));
    }

    internal sealed class StubFatSecretBackend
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
