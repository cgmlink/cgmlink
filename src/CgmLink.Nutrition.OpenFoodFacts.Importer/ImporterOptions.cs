using Microsoft.Extensions.Configuration;

namespace CgmLink.Nutrition.OpenFoodFacts.Importer;

public sealed record ImporterOptions(
    string Path,
    int BatchSize,
    bool Truncate)
{
    private const int DefaultBatchSize = 10000;

    public static ImporterOptions Parse(string[] args, IConfiguration configuration)
    {
        var path = configuration["OpenFoodFacts:Path"];
        var batchSize = DefaultBatchSize;
        var truncate = false;

        var index = 0;
        while (index < args.Length)
        {
            switch (args[index])
            {
                case "--path":
                    path = GetValue(args, ++index, "--path");
                    break;
                case "--batch-size":
                    batchSize = int.Parse(GetValue(args, ++index, "--batch-size"));
                    break;
                case "--truncate":
                    truncate = true;
                    break;
            }

            index++;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException(
                "Open Food Facts import path must be provided via --path or OpenFoodFacts:Path configuration.");
        }

        if (batchSize <= 0)
        {
            throw new InvalidOperationException("Batch size must be greater than zero.");
        }

        return new ImporterOptions(path, batchSize, truncate);
    }

    private static string GetValue(string[] args, int index, string optionName)
    {
        if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
        {
            throw new InvalidOperationException($"{optionName} requires a value.");
        }

        return args[index];
    }
}
