using RecipeScraper.Core;
using RecipeScraper.Infrastructure.Parsing;

namespace RecipeScraper.Tests;

public class JsonLdNutritionParserTests
{
    private const string BaseUrl = "https://example.com/recipes/soup";
    private static readonly AngleSharpRecipeParser Parser = new();

    private static string Page(string jsonLd) =>
        $"<html><head><script type=\"application/ld+json\">{jsonLd}</script></head><body></body></html>";

    private static NutritionInfo? Nutrition(string jsonLd) => Parser.Parse(Page(jsonLd), BaseUrl).Nutrition;

    [Fact]
    public void ReadsPerServingNutritionFromARecipeObjectWithUnitsInTheText()
    {
        var nutrition = Nutrition("""
            {"@context":"https://schema.org","@type":"Recipe","name":"Soup",
             "nutrition":{"@type":"NutritionInformation","calories":"250 calories",
               "proteinContent":"12.5 g","carbohydrateContent":"30 grams","fatContent":"8g"}}
            """);

        Assert.Equal(new NutritionInfo(250, 12.5m, 30m, 8m), nutrition);
    }

    [Fact]
    public void FindsTheRecipeInsideAGraphAndAcceptsNumericValues()
    {
        var nutrition = Nutrition("""
            {"@context":"https://schema.org","@graph":[
              {"@type":"WebSite","name":"Site"},
              {"@type":["Recipe","Thing"],"nutrition":{"calories":410,"proteinContent":20,
                "carbohydrateContent":45.25,"fatContent":"15.04 g"}}]}
            """);

        Assert.Equal(new NutritionInfo(410, 20m, 45.3m, 15m), nutrition);
    }

    [Fact]
    public void FindsTheRecipeInARootArray()
    {
        var nutrition = Nutrition("""
            [{"@type":"BreadcrumbList"},
             {"@type":"Recipe","nutrition":{"calories":"100 kcal","proteinContent":"1 g",
               "carbohydrateContent":"2 g","fatContent":"3 g"}}]
            """);

        Assert.Equal(new NutritionInfo(100, 1m, 2m, 3m), nutrition);
    }

    [Fact]
    public void ConvertsKilojoulesWhenNoCaloriesAreGiven()
    {
        var nutrition = Nutrition("""
            {"@type":"Recipe","nutrition":{"calories":"1046 kJ","proteinContent":"5 g",
              "carbohydrateContent":"10 g","fatContent":"2 g"}}
            """);

        Assert.Equal(250, nutrition!.Calories);
    }

    [Fact]
    public void IsNullWhenAnyOfTheFourValuesIsMissing()
    {
        Assert.Null(Nutrition("""
            {"@type":"Recipe","nutrition":{"calories":"250 calories","proteinContent":"12 g"}}
            """));
    }

    [Fact]
    public void IsNullWhenThereIsNoRecipeOrNoNutritionOrNoNumber()
    {
        Assert.Null(Parser.Parse("<html><body></body></html>", BaseUrl).Nutrition);
        Assert.Null(Nutrition("""{"@type":"Recipe","name":"Soup"}"""));
        Assert.Null(Nutrition("""{"@type":"Article","nutrition":{"calories":"250"}}"""));
        Assert.Null(Nutrition("""
            {"@type":"Recipe","nutrition":{"calories":"unknown","proteinContent":"1 g",
              "carbohydrateContent":"2 g","fatContent":"3 g"}}
            """));
    }

    [Fact]
    public void IgnoresMalformedStructuredDataAndKeepsLookingInOtherScripts()
    {
        var html = """
            <html><head>
            <script type="application/ld+json">{ not json </script>
            <script type="application/ld+json">
              {"@type":"Recipe","nutrition":{"calories":"90","proteinContent":"1 g",
                "carbohydrateContent":"2 g","fatContent":"3 g"}}
            </script>
            </head><body></body></html>
            """;

        Assert.Equal(new NutritionInfo(90, 1m, 2m, 3m), Parser.Parse(html, BaseUrl).Nutrition);
    }
}
