using System.Collections.ObjectModel;
namespace ShopifyCrm.Services;

public static class ProductPricingPolicy
{
    public static IReadOnlyDictionary<string, (decimal Price, string Sku)> CustomSizeVariants { get; } =
        new ReadOnlyDictionary<string, (decimal Price, string Sku)>(new Dictionary<string, (decimal Price, string Sku)>(StringComparer.Ordinal)
        {
            ["20in | 50cm"] = (249.00m, "SIZE-20"),
            ["24in | 61cm"] = (319.00m, "SIZE-24"),
            ["30in | 75cm"] = (379.00m, "SIZE-30"),
            ["35in | 88cm"] = (476.00m, "SIZE-35"),
            ["40in | 100cm"] = (580.00m, "SIZE-40"),
            ["47in | 120cm"] = (729.00m, "SIZE-47"),
            ["50in | 127cm"] = (779.00m, "SIZE-50"),
            ["60in | 152cm"] = (1029.00m, "SIZE-60"),
            ["70in | 178cm"] = (1249.00m, "SIZE-70"),
            ["80in | 203cm"] = (1846.00m, "SIZE-80")
        });


    public static IReadOnlyDictionary<string, (decimal Price, string Sku)> TextSizeVariants { get; } =
        new ReadOnlyDictionary<string, (decimal Price, string Sku)>(new Dictionary<string, (decimal Price, string Sku)>(StringComparer.Ordinal)
        {
            ["20in | 50cm"] = (166.00m, "SIZE-20"),
            ["25in | 65cm"] = (167.00m, "SIZE-25"),
            ["30in | 75cm"] = (180.00m, "SIZE-30"),
            ["35in | 90cm"] = (225.00m, "SIZE-35"),
            ["40in | 100cm"] = (258.00m, "SIZE-40"),
            ["45in | 115cm"] = (301.00m, "SIZE-45"),
            ["50in | 125cm"] = (318.00m, "SIZE-50"),
            ["55in | 140cm"] = (353.00m, "SIZE-55"),
            ["60in | 150cm"] = (405.00m, "SIZE-60"),
            ["71in | 180cm"] = (518.00m, "SIZE-71")
        });

    public static IReadOnlyDictionary<string, (decimal Price, string Sku)> GetVariants(string? logoType) => logoType switch
    {
        "text" => TextSizeVariants,
        "custom" or null => CustomSizeVariants,
        _ => throw new ArgumentException("Invalid LogoType.", nameof(logoType))
    };
    public static int[] GetSupportedSizes(string? logoType) => GetVariants(logoType).Keys
        .Select(label => int.Parse(label[..label.IndexOf("in", StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture))
        .OrderBy(size => size).ToArray();

    public static int GetNearestSize(string? logoType, decimal requestedSize) =>
        GetSupportedSizes(logoType).OrderBy(size => Math.Abs(size - requestedSize)).ThenByDescending(size => size).First();

    public static string GetSizeLabel(string? logoType, int size) =>
        GetVariants(logoType).Keys.Single(label => label.StartsWith(size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "in | ", StringComparison.Ordinal));
}
