namespace RecipeScraper.Core;

/// <summary>Nutrition for one serving: kcal for <see cref="Calories"/>, grams for the rest.</summary>
public record NutritionInfo(int Calories, decimal Protein, decimal Carbs, decimal Fat);
