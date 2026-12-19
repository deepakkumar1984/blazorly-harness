using Blazorly.Harness.Core.Portfolio;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class PortfolioEndpoints
{
    public static void MapPortfolioEndpoints(this WebApplication app)
    {
        app.MapGet("/api/portfolio.get", async (PortfolioService portfolio, CancellationToken ct) =>
        {
            try { return Results.Json(await portfolio.BuildAsync(ct)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPut("/api/portfolio.set", async (HttpContext http, HarnessBootstrapper harness, PortfolioService portfolio) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PortfolioUpdateRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "request body is required" });
            var allowedRoles = PortfolioService.RoleDefinitions.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var roles = new Dictionary<string, ModelRoleRoute>(StringComparer.Ordinal);
            if (body.Roles is not null)
            {
                foreach (var (role, route) in body.Roles)
                {
                    if (!allowedRoles.Contains(role)) continue;
                    if (route is null) continue;
                    var provider = route.Provider?.Trim() ?? "";
                    var model = route.Model?.Trim() ?? "";
                    if (provider.Length == 0 || model.Length == 0) continue;
                    roles[role] = new ModelRoleRoute(provider, model);
                }
            }
            var pricing = new List<ModelPrice>();
            foreach (var price in body.Pricing ?? [])
            {
                if (string.IsNullOrWhiteSpace(price.Provider) || string.IsNullOrWhiteSpace(price.Model)) continue;
                if (price.InputUsdPerMillion < 0 || price.OutputUsdPerMillion < 0
                    || price.CacheReadUsdPerMillion is < 0 || price.CacheWriteUsdPerMillion is < 0)
                    return Results.BadRequest(new { error = "prices must not be negative" });
                pricing.Add(new ModelPrice(
                    price.Provider.Trim(), price.Model.Trim(),
                    price.InputUsdPerMillion, price.OutputUsdPerMillion,
                    price.CacheReadUsdPerMillion, price.CacheWriteUsdPerMillion));
            }
            harness.Settings.EnableModelPortfolio = body.Enabled;
            harness.Settings.ModelPortfolio = roles;
            harness.Settings.ModelPricing = pricing;
            harness.SaveSettings();
            return Results.Json(await portfolio.BuildAsync(http.RequestAborted));
        });
    }

    public sealed record PortfolioRoleInput(string? Provider, string? Model);
    public sealed record PortfolioPriceInput(
        string? Provider,
        string? Model,
        double InputUsdPerMillion,
        double OutputUsdPerMillion,
        double? CacheReadUsdPerMillion,
        double? CacheWriteUsdPerMillion);
    public sealed record PortfolioUpdateRequest(
        bool Enabled,
        Dictionary<string, PortfolioRoleInput?>? Roles,
        IReadOnlyList<PortfolioPriceInput>? Pricing);
}
