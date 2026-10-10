using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using RecipeScraper.Core;

namespace RecipeScraper.Infrastructure.Parsing;

/// <summary>
/// Reads per-serving nutrition from a page's schema.org Recipe structured data
/// (<c>&lt;script type="application/ld+json"&gt;</c>), which most major recipe sites publish.
/// Values arrive as free text ("250 calories", "12 g"), so the first number in each is used.
/// Returns null unless calories, protein, carbohydrates and fat are all present.
/// </summary>
internal static partial class JsonLdNutritionParser
{
    private const string ScriptSelector = "script[type='application/ld+json']";

    public static NutritionInfo? Parse(IParentNode document)
    {
        foreach (var script in document.QuerySelectorAll(ScriptSelector))
        {
            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(script.TextContent, new JsonDocumentOptions { AllowTrailingCommas = true });
            }
            catch (JsonException)
            {
                continue; // malformed structured data on one script must not hide the others
            }

            using (json)
            {
                foreach (var recipe in FindRecipes(json.RootElement))
                {
                    if (recipe.TryGetProperty("nutrition", out var nutrition) && FromNutrition(nutrition) is { } info)
                        return info;
                }
            }
        }
        return null;
    }

    // Recipes appear as the root object, as items of a root array, or inside an "@graph" array.
    private static IEnumerable<JsonElement> FindRecipes(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    foreach (var found in FindRecipes(item))
                        yield return found;
                break;
            case JsonValueKind.Object:
                if (IsRecipe(element)) yield return element;
                if (element.TryGetProperty("@graph", out var graph))
                    foreach (var found in FindRecipes(graph))
                        yield return found;
                break;
        }
    }

    private static bool IsRecipe(JsonElement element)
    {
        if (!element.TryGetProperty("@type", out var type)) return false;
        return type.ValueKind switch
        {
            JsonValueKind.String => type.GetString()!.EndsWith("Recipe", StringComparison.OrdinalIgnoreCase),
            JsonValueKind.Array => type.EnumerateArray().Any(t =>
                t.ValueKind == JsonValueKind.String && t.GetString()!.EndsWith("Recipe", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    private static NutritionInfo? FromNutrition(JsonElement nutrition)
    {
        if (nutrition.ValueKind != JsonValueKind.Object) return null;

        var calories = ReadNumber(nutrition, "calories", isEnergy: true);
        var protein = ReadNumber(nutrition, "proteinContent");
        var carbs = ReadNumber(nutrition, "carbohydrateContent");
        var fat = ReadNumber(nutrition, "fatContent");
        if (calories is null || protein is null || carbs is null || fat is null) return null;
        if (calories <= 0) return null;

        return new NutritionInfo(
            (int)Math.Round(calories.Value, MidpointRounding.AwayFromZero),
            Math.Round(protein.Value, 1, MidpointRounding.AwayFromZero),
            Math.Round(carbs.Value, 1, MidpointRounding.AwayFromZero),
            Math.Round(fat.Value, 1, MidpointRounding.AwayFromZero));
    }

    private static decimal? ReadNumber(JsonElement nutrition, string property, bool isEnergy = false)
    {
        if (!nutrition.TryGetProperty(property, out var value)) return null;

        string text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString() ?? "",
            _ => "",
        };

        var match = NumberRegex().Match(text);
        if (!match.Success) return null;
        if (!decimal.TryParse(match.Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var number) || number < 0)
            return null;

        // Some sites publish energy in kilojoules only.
        if (isEnergy && KilojouleRegex().IsMatch(text) && !CalorieRegex().IsMatch(text))
            number /= 4.184m;

        // A milligram value is not grams (rare, but would be off by 1000x).
        if (!isEnergy && MilligramRegex().IsMatch(text)) number /= 1000m;

        return number;
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\bkj\b|kilojoule", RegexOptions.IgnoreCase)]
    private static partial Regex KilojouleRegex();

    [GeneratedRegex(@"cal", RegexOptions.IgnoreCase)]
    private static partial Regex CalorieRegex();

    [GeneratedRegex(@"\d\s*mg\b|milligram", RegexOptions.IgnoreCase)]
    private static partial Regex MilligramRegex();
}
