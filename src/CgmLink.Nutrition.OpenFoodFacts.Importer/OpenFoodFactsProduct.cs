using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CgmLink.Nutrition.OpenFoodFacts.Importer;

public sealed class OpenFoodFactsProduct
{
    [JsonPropertyName("_id")]
    public string? Id { get; set; }

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("product_name")]
    public string? ProductName { get; set; }

    [JsonPropertyName("product_name_en")]
    public string? ProductNameEn { get; set; }

    [JsonPropertyName("generic_name")]
    public string? GenericName { get; set; }

    [JsonPropertyName("nutrition_data_per")]
    public string? NutritionDataPer { get; set; }

    [JsonPropertyName("serving_size")]
    public string? ServingSize { get; set; }

    [JsonPropertyName("serving_quantity")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? ServingQuantity { get; set; }

    [JsonPropertyName("serving_quantity_unit")]
    public string? ServingQuantityUnit { get; set; }

    [JsonPropertyName("nutriments")]
    public OpenFoodFactsNutriments? Nutriments { get; set; }
}

public sealed class OpenFoodFactsNutriments
{
    [JsonPropertyName("energy_unit")]
    public string? EnergyUnit { get; set; }

    [JsonPropertyName("energy-kcal_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? EnergyKcal100g { get; set; }

    [JsonPropertyName("energy-kcal_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? EnergyKcalServing { get; set; }

    [JsonPropertyName("energy-kj_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? EnergyKj100g { get; set; }

    [JsonPropertyName("energy-kj_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? EnergyKjServing { get; set; }

    [JsonPropertyName("energy_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? Energy100g { get; set; }

    [JsonPropertyName("energy_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? EnergyServing { get; set; }

    [JsonPropertyName("carbohydrates_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? Carbohydrates100g { get; set; }

    [JsonPropertyName("carbohydrates_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? CarbohydratesServing { get; set; }

    [JsonPropertyName("proteins_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? Proteins100g { get; set; }

    [JsonPropertyName("proteins_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? ProteinsServing { get; set; }

    [JsonPropertyName("fat_100g")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? Fat100g { get; set; }

    [JsonPropertyName("fat_serving")]
    [JsonConverter(typeof(FlexibleNullableDoubleConverter))]
    public double? FatServing { get; set; }
}

internal sealed class FlexibleNullableDoubleConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var number))
        {
            return number;
        }

        if (reader.TokenType == JsonTokenType.String &&
            double.TryParse(reader.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            reader.Skip();
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
