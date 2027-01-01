using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using RecipeScraper.Presentation.Contracts;
using RecipeScraper.Core;
using RecipeScraper.Core.UseCases;
using RecipeScraper.Infrastructure;
using RecipeScraper.Infrastructure.Ocr;
using RecipeScraper.Presentation.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRecipeScraperCore();
builder.Services.AddRecipeScraperInfrastructure(builder.Configuration);

builder.Services.AddCors(options =>
{
    // Access is controlled by request headers, not by origin: no cookies or other ambient credentials exist.
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
});

builder.Services.AddSupabaseTokens(builder.Configuration);

// One window per caller, so one user can't use up another's. Client addresses aren't used: behind a
// hosting proxy they aren't dependable.
const string RateLimitPolicy = "api";
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var limit = builder.Configuration.GetValue("RATE_LIMIT_PER_MINUTE", 60);
    options.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        AccessGate.CallerOf(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddHealthChecks();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Recipe Scraper API",
        Version = "v1",
        Description = "Scrapes structured recipe data (title, ingredients, steps, timings) out of a recipe web page.",
    });
    options.AddSecurityDefinition(AccessGate.HeaderName, new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = AccessGate.HeaderName,
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
    });
    // Either one is enough.
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference(AccessGate.HeaderName, document)] = [],
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = [],
    });
});

var app = builder.Build();

// Logs whether tesseract is actually invocable in this environment at boot time, rather than only
// discovering it's broken on the first real /import/images request — surfaces in the same application
// logs a container platform (e.g. Render) already exposes, no request/infra log access needed.
using (var startupScope = app.Services.CreateScope())
{
    var startupLogger = startupScope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var tesseractParser = startupScope.ServiceProvider.GetRequiredService<TesseractRecipeImageParser>();
    try
    {
        var version = await tesseractParser.CheckAvailabilityAsync(CancellationToken.None);
        startupLogger.LogInformation("tesseract available at startup: {Version}", version);
    }
    catch (Exception ex)
    {
        startupLogger.LogError(ex, "tesseract is NOT available — /import/images will fail on every request");
    }
}

app.UseCors();
// Before the rate limiter, which counts per caller and shouldn't count refused requests.
app.UseAccessGate();
app.UseRateLimiter();

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Recipe Scraper API v1");
    options.RoutePrefix = "swagger";
});

app.MapHealthChecks("/healthz");

app.MapGet("/", async (string? url, HttpContext context, ScrapeRecipeUseCase useCase, CancellationToken cancellationToken) =>
{
    var result = await useCase.ExecuteAsync(url, cancellationToken);

    switch (result)
    {
        case ScrapeRecipeResult.Success success:
            // Private: a shared cache would serve the result to callers without credentials.
            context.Response.Headers["Cache-Control"] = "private, max-age=86400";
            return Results.Json(RecipeResponse.FromDomain(success.Recipe));
        case ScrapeRecipeResult.InvalidUrl invalid:
            return Results.Text(invalid.Reason, statusCode: StatusCodes.Status400BadRequest);
        case ScrapeRecipeResult.FetchFailed failed:
            return Results.Text(failed.Reason, statusCode: StatusCodes.Status502BadGateway);
        default:
            throw new InvalidOperationException($"Unhandled {nameof(ScrapeRecipeResult)}: {result.GetType()}");
    }
})
.WithName("ScrapeRecipe")
.WithMetadata(new RequiresCaller())
.RequireRateLimiting(RateLimitPolicy)
.WithSummary("Scrape a recipe from a web page URL")
.WithDescription("Fetches the page at ?url=, parses it for recipe data, and returns it as JSON. Rejects non-http(s) " +
    "and internal/private-network targets.")
.Produces<RecipeResponse>(StatusCodes.Status200OK, "application/json")
.Produces<string>(StatusCodes.Status400BadRequest, "text/plain")
.Produces<string>(StatusCodes.Status502BadGateway, "text/plain");

app.MapPost("/import/images", async (
    HttpRequest request,
    ImportRecipeFromImagesUseCase useCase,
    CancellationToken cancellationToken) =>
{
    // Read the form manually rather than binding an `IFormFileCollection` parameter — that binding is
    // what makes ASP.NET Core auto-attach an antiforgery requirement (a same-origin-cookie-session
    // protection this stateless, header-authenticated API has no use for, per the CORS comment above).
    // Reading it this way sidesteps the inference instead of disabling the protection outright.
    var form = await request.ReadFormAsync(cancellationToken);
    var images = form.Files;

    var recipeImages = new List<RecipeImage>(images.Count);
    foreach (var file in images)
    {
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        recipeImages.Add(new RecipeImage(stream.ToArray(), file.ContentType));
    }

    var result = await useCase.ExecuteAsync(recipeImages, cancellationToken);

    switch (result)
    {
        case ImportRecipeFromImagesResult.Success success:
            return Results.Json(RecipeResponse.FromDomain(success.Recipe));
        case ImportRecipeFromImagesResult.InvalidInput invalid:
            return Results.Text(invalid.Reason, statusCode: StatusCodes.Status400BadRequest);
        case ImportRecipeFromImagesResult.ParseFailed failed:
            return Results.Text(failed.Reason, statusCode: StatusCodes.Status502BadGateway);
        default:
            throw new InvalidOperationException(
                $"Unhandled {nameof(ImportRecipeFromImagesResult)}: {result.GetType()}");
    }
})
.WithName("ImportRecipeFromImages")
.WithMetadata(new RequiresCaller())
.RequireRateLimiting(RateLimitPolicy)
.WithSummary("Extract a recipe from one or more photographed/scanned recipe-page images")
.WithDescription("Accepts multipart/form-data with one or more files under the \"images\" field — photos or " +
    "scans of a recipe (e.g. cookbook pages) — and uses self-hosted OCR (Tesseract) plus heuristic text " +
    "parsing to extract structured recipe data. Useful for importing recipes that only exist on paper or " +
    $"in photos, where URL/HTML import doesn't apply. Up to {ImportRecipeFromImagesUseCase.MaxImages} " +
    $"images, {ImportRecipeFromImagesUseCase.MaxImageBytes / (1024 * 1024)}MB each.")
.WithMetadata(new RequestSizeLimitAttribute(
    ImportRecipeFromImagesUseCase.MaxImages * ImportRecipeFromImagesUseCase.MaxImageBytes))
.Produces<RecipeResponse>(StatusCodes.Status200OK, "application/json")
.Produces<string>(StatusCodes.Status400BadRequest, "text/plain")
.Produces<string>(StatusCodes.Status502BadGateway, "text/plain");

app.MapPost("/import/pdf/bulk", async (
    HttpRequest request,
    ImportRecipesFromPdfUseCase useCase,
    CancellationToken cancellationToken) =>
{
    var form = await request.ReadFormAsync(cancellationToken);
    var file = form.Files.Count > 0 ? form.Files[0] : null;
    if (file is null)
    {
        return Results.Text("No file provided", statusCode: StatusCodes.Status400BadRequest);
    }

    using var stream = new MemoryStream();
    await file.CopyToAsync(stream, cancellationToken);

    var result = await useCase.ExecuteAsync(stream.ToArray(), file.ContentType, cancellationToken);

    switch (result)
    {
        case ImportRecipesFromPdfResult.Success success:
            return Results.Json(success.Recipes.Select(RecipeResponse.FromDomain).ToList());
        case ImportRecipesFromPdfResult.InvalidInput invalid:
            return Results.Text(invalid.Reason, statusCode: StatusCodes.Status400BadRequest);
        case ImportRecipesFromPdfResult.ParseFailed failed:
            return Results.Text(failed.Reason, statusCode: StatusCodes.Status502BadGateway);
        default:
            throw new InvalidOperationException(
                $"Unhandled {nameof(ImportRecipesFromPdfResult)}: {result.GetType()}");
    }
})
.WithName("ImportRecipesFromPdf")
.WithMetadata(new RequiresCaller())
.RequireRateLimiting(RateLimitPolicy)
.WithSummary("Bulk-extract every recipe from a born-digital cookbook PDF")
.WithDescription("Accepts multipart/form-data with a single PDF file and returns an array of every " +
    "recipe found in it. Reads the PDF's real text layer (no OCR involved) and reconstructs each " +
    "page's two-column ingredients/instructions layout by text position, so it works only for PDFs " +
    $"built on that kind of template. Up to {ImportRecipesFromPdfUseCase.MaxPdfBytes / (1024 * 1024)}MB.")
.WithMetadata(new RequestSizeLimitAttribute(ImportRecipesFromPdfUseCase.MaxPdfBytes))
.Produces<RecipeResponse[]>(StatusCodes.Status200OK, "application/json")
.Produces<string>(StatusCodes.Status400BadRequest, "text/plain")
.Produces<string>(StatusCodes.Status502BadGateway, "text/plain");

app.Run();
