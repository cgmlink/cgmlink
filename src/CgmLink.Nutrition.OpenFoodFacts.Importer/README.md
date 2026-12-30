# CgmLink.Nutrition.OpenFoodFacts.Importer

Imports Open Food Facts JSONL product exports into the local Open Food Facts SQL Server database (`products` and `product_servings`).

## Prerequisites

- SQL Server connection string in `ConnectionStrings:DefaultConnection` (with Full-Text Search installed).
- An Open Food Facts JSONL export file (e.g. `openfoodfacts-products.jsonl`).

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=...;Database=CgmLinkOpenFoodFacts;User Id=...;Password=...;TrustServerCertificate=True"
  },
  "OpenFoodFacts": {
    "Path": "/absolute/path/to/openfoodfacts-products.jsonl"
  }
}
```

## Usage

```bash
dotnet run --project src/CgmLink.Nutrition.OpenFoodFacts.Importer -- \
  --path "/absolute/path/to/openfoodfacts-products.jsonl" \
  --truncate
```

## Options

- `--path <file>` — Path to the JSONL export (or set `OpenFoodFacts:Path`).
- `--batch-size <n>` — Rows per bulk-copy batch (default `10000`).
- `--truncate` — Clears existing `product_servings` and `products` rows before importing.
