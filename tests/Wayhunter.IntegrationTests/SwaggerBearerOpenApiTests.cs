using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Wayhunter.IntegrationTests;

public sealed class SwaggerBearerOpenApiTests
{
    [Fact]
    public async Task DevelopmentOpenApi_DeclaresBearerForProtectedRoutesAndLeavesPublicRoutesOpen()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var bearer = root.GetProperty("components")
            .GetProperty("securitySchemes")
            .GetProperty("Bearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("JWT", bearer.GetProperty("bearerFormat").GetString());

        AssertOperationUsesBearer(root, "/api/mobile/trip-plans/suggested", "get");
        AssertOperationUsesBearer(root, "/api/mobile/trips/{tripPlanId}/sessions/current", "get");
        AssertOperationIsPublic(root, "/api/mobile/identity/login", "post");
        AssertOperationIsPublic(root, "/health", "get");
    }

    [Fact]
    public async Task Swagger_IsUnavailableOutsideDevelopment()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static void AssertOperationUsesBearer(
        JsonElement root,
        string path,
        string method)
    {
        var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
        Assert.True(operation.TryGetProperty("security", out var security));
        Assert.Contains(security.EnumerateArray(), requirement =>
            requirement.TryGetProperty("Bearer", out _));
    }

    private static void AssertOperationIsPublic(
        JsonElement root,
        string path,
        string method)
    {
        var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
        Assert.False(operation.TryGetProperty("security", out var security) &&
                     security.ValueKind == JsonValueKind.Array &&
                     security.GetArrayLength() > 0);
    }
}
