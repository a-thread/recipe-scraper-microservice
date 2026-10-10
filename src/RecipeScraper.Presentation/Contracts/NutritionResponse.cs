using System.Text.Json.Serialization;
using RecipeScraper.Core;

namespace RecipeScraper.Presentation.Contracts;

/// <summary>Per-serving nutrition: kcal for calories, grams for the rest.</summary>
public record NutritionResponse(
    [property: JsonPropertyName("calories")] int Calories,
    [property: JsonPropertyName("protein")] decimal Protein,
    [property: JsonPropertyName("carbs")] decimal Carbs,
    [property: JsonPropertyName("fat")] decimal Fat)
{
    public static NutritionResponse FromDomain(NutritionInfo nutrition) =>
        new(nutrition.Calories, nutrition.Protein, nutrition.Carbs, nutrition.Fat);
}
