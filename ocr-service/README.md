# GoldSettle OCR Receipt Reading Service — Skeleton (OCR-05A)

Independent .NET 10 OCR service skeleton and frozen generic contract (bank-agnostic, synthetic-only, no business logic yet).

- **Contract:** [`contracts/openapi.v1.json`](contracts/openapi.v1.json), [`contracts/receipt-reading-v2.schema.json`](contracts/receipt-reading-v2.schema.json), synthetic examples in `contracts/examples/`.
- **Contract document:** `docs/review/ocr-service-contract.md`.
- **Solution:** `GoldSettle.Ocr.sln` — independent of `GoldSettle.sln`; no GoldSettle server/web/DB reference.
- **Contract tests:** `tests/GoldSettle.Ocr.ContractTests/` (`Category=Contract`), runnable with `dotnet test tests/GoldSettle.Ocr.ContractTests --filter "Category=Contract"`.

## Ownership boundaries

Each area is its own SDK-style `net10.0` project inside its own folder; downstream cards add code under their owned folder without editing a shared csproj. OCR-05A adds only boundary markers — no endpoints, authentication, engines, parsing, thresholds, auto-approval, database access, external provider connection, real Kimia integration or private data.

| Folder | Project | Downstream owner |
|---|---|---|
| `src/Host/` | `GoldSettle.Ocr.Host.csproj` | OCR-06A |
| `src/Auth/` | `GoldSettle.Ocr.Auth.csproj` | OCR-06A |
| `src/Jobs/` | `GoldSettle.Ocr.Jobs.csproj` | OCR-07A / OCR-07B |
| `src/Segmentation/` | `GoldSettle.Ocr.Segmentation.csproj` | OCR-08 |
| `src/Extraction/` | `GoldSettle.Ocr.Extraction.csproj` | OCR-09A / OCR-09B |
| `src/Parsing/` | `GoldSettle.Ocr.Parsing.csproj` | OCR-10A / OCR-10B |
| `src/Confidence/` | `GoldSettle.Ocr.Confidence.csproj` | OCR-11 |
| `src/Retention/` | `GoldSettle.Ocr.Retention.csproj` | OCR-14 |
| `src/Observability/` | `GoldSettle.Ocr.Observability.csproj` | OCR-15 |

`OCR-06B` owns `src/Storage/` and `migrations/001_init.sql` in its own folder/project. Bank-specific labels, templates and tracking rules are not part of this generic skeleton; they require separate owner approval under `OCR-05B`.

## Build

```text
dotnet build ocr-service/GoldSettle.Ocr.sln --nologo
```

No database, Python toolchain, provider credential or live service is needed.