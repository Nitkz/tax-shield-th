# AGENTS.md — TaxShieldTH Project Rules & Architecture Memory

This file is automatically loaded into every agent session. Follow all conventions, architectural boundaries, and domain invariants below before editing or adding code.

---

## 1. Project Snapshot & Active Roadmap

- **System:** Thailand Mutual Fund Analyzer, Tax-Shield Simulator & December Execution Tool (`.NET 10` Modular Monolith).
- **Completed Baseline (Phase 01 & Phase 02 — All Plans Done):**
  - Solution builds with **0 Warnings / 0 Errors** and passes **45/45 xUnit tests**.
  - **Phase 01:** LiteDB storage + `IMemoryCache`, Zero-Key resilient market feeds + Outlier Spike Filter, Quant & Tax-Shield Scoring Engine + Short-History Penalty Matrix, December Tranche Planner + Tax-Lot Vault, and 4 MudBlazor WASM pages over **gRPC-Web**.
  - **Phase 02:** All-Thailand Tax-Deductible Fund Explorer (`/explorer`, SEC Open Data v2 `/v2/fund/general-info/profiles` catalog sweep + On-Demand Deep Sync + live polling progress), 2–4 Fund Head-to-Head Comparison Engine (`TaxFundComparisonService`), and Comparator UI (`/compare`, Base-100 overlay + Tax Break-Even Floor, 4-dimension metric matrix, 5-year fee drag in THB, and Pairwise Correlation Matrix).

### Key Documentation Map (Relative to `source/`)
- `docs/architecture/SYSTEM_SPEC.md` — Core architecture, data models, and mathematical formulas.
- `docs/architecture/DATA_SOURCES.md` — Verified external APIs (SEC, BOT, Yahoo, Frankfurter, Nager) & key registration.
- `docs/guides/USER_GUIDE.md` — End-user workflow and CSV import format.
- `docs/plan/archive/phase02/phase02.md` — Completed Phase 02 historical plans (for reference only).
- `docs/plan/archive/phase01/` — Completed Phase 01 historical plans (for reference only).

---

## 2. Solution Structure & Build Rules (`TaxShieldTH/TaxShieldTH.slnx`)

All `.NET 10` projects live under `TaxShieldTH/` (inside Git root `source/`):

| Project | Layer & Strict Boundary Rules |
| :--- | :--- |
| `TaxShieldTH.Domain` | **Zero external NuGet dependencies.** Pure C# Entities, Enums, DTOs, and Interfaces shared across Server & WASM. Never add `LiteDB` or `Grpc` packages here. |
| `TaxShieldTH.Contracts` | Shared Protobuf (`.proto`) files (`GrpcServices="Both"`). All Frontend ↔ Backend communication uses **gRPC-Web**. |
| `TaxShieldTH.Data` | `LiteDB` (`LiteDbContext`, `LiteDbMapperFactory`), `IMemoryCache` read caching, Repositories, and `DatabaseSeeder`. |
| `TaxShieldTH.DataCollector` | External HTTP clients (`Yahoo`, `Stooq`, `Frankfurter`, `Nager`, `SEC`, `BOT`), `CsvNavImportService`, `TokenBucketRateLimiter`, and `DataValidationService`. |
| `TaxShieldTH.Services` | **Pure business & quant logic** (`Scoring/` and `Execution/`). No `HttpClient` dependencies. |
| `TaxShieldTH` | ASP.NET Core Host, `UseGrpcWeb`, `GrpcServices/*`, and the `.NET 10` `Components/App.razor` HTML shell. |
| `TaxShieldTH.Client` | Blazor Interactive WebAssembly UI (`MudBlazor v9.15+` + `Grpc.Net.Client.Web`). All routes, layouts, pages, and UI components live here. |
| `TaxShieldTH.Tests` | `xUnit` unit and integration tests (In-memory `LiteDbContext(new MemoryStream())` + Mock `HttpMessageHandler`). |

### Central Package Management (CRITICAL)
- `TaxShieldTH/Directory.Build.props` sets `net10.0`, `ImplicitUsings`, and `Nullable`.
- `TaxShieldTH/Directory.Packages.props` enforces `<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>`.
- **NEVER add `Version="..."` on `<PackageReference>` inside any `.csproj` file** (causes NuGet `NU1008`). Always declare versions in `TaxShieldTH/Directory.Packages.props`.

### Standard CLI Commands (from `source/`)
```powershell
dotnet build "TaxShieldTH/TaxShieldTH.slnx"
dotnet test "TaxShieldTH/TaxShieldTH.slnx"
dotnet run --project "TaxShieldTH/TaxShieldTH/TaxShieldTH.csproj"
```

---

## 3. Mandatory C# & Backend Coding Conventions

1. **Single-Line C# Attributes on Properties (Always Enforced):**
   Place property attributes on the **exact same line** as the property declaration:
   ```csharp
   [Key, Required] public string FundCode { get; init; } = string.Empty;
   [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;
   [Inject] private SimulatorGrpc.SimulatorGrpcClient SimulatorClient { get; set; } = default!;
   ```
2. **Pure Deterministic Services:**
   Calculation classes in `TaxShieldTH.Services` must never call `DateTime.Now` directly inside business formulas; pass `DateOnly asOfDate` or `DateTimeOffset asOfNow` parameters so edge cases and December dates are 100% unit-testable.
3. **gRPC-Web Transport Only:**
   Do not add ad-hoc REST controllers for Blazor UI features. Add RPCs to `TaxShieldTH.Contracts/Protos/*.proto`, implement them in `TaxShieldTH/GrpcServices/`, map via `app.MapGrpcService<...>()`, and register the typed client in `TaxShieldTH.Client/Program.cs`.

---

## 4. Mandatory Blazor & MudBlazor v9 Conventions (`TaxShieldTH.Client`)

1. **Strict 3-File Component Triad (No Exceptions):**
   Every page, layout, dialog, and shared component MUST be separated into 3 files:
   - `ComponentName.razor` — Pure declarative markup ONLY. **NEVER put `@code { ... }` or `<style>` inside `.razor` files.** *(Also never name a Razor `foreach` variable `code`, as `@code` triggers Razor directive error `RZ2005`.)*
   - `ComponentName.razor.cs` — `public partial class ComponentName` containing all state, `[Inject]`, `[Parameter]`, and handlers.
   - `ComponentName.razor.css` — Scoped CSS styles.
2. **Blazor CSS Isolation + MudBlazor (`::deep` Rule):**
   Blazor does **not** stamp scoped `[b-xxxx]` attributes onto child Razor components (`<MudPaper>`, `<MudSimpleTable>`, `<MudChip>`, `<MudText>`, `<MudIcon>`). Always wrap MudBlazor roots in a native HTML `<div class="...-host">` and use **`::deep`** in `.razor.css` so padding/borders are never stripped:
   ```css
   .kpi-host ::deep .kpi-card { padding: 1.25rem 1.5rem; border-radius: 14px; }
   ```
3. **MudBlazor v9.15+ API Rules (Zero Analyzer Warnings `MUD0002`):**
   - `MudChart` is generic: `<MudChart T="double" ChartSeries="@_series" ChartLabels="@_labels" />` using `List<ChartSeries<double>>` and `Data = new ChartData<double>(array)`.
   - Dialogs use `[CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;` (not v6/v7 `MudDialogInstance`).
   - `MudTabs` uses `TabPanelsClass="..."` (not removed `PanelClass`).
   - Form inputs (`MudTextField`, `MudNumericField`, `MudSelect`) use `Margin="Margin.Dense"` (not `Dense="true"`).
4. **Reuse Shared Components First (`TaxShieldTH.Client/Components/Shared/`):**
   Always reuse existing components (`PageSectionHeader`, `KpiStatCard`, `StatusSignalChip`, `AsyncStateContainer`, `CushionSafetyBar`, `ScoreBreakdownPanel`, `CutoffCountdownBadge`, `FundComparisonTable`, `MarketRadarCard`) and extract new reusable widgets rather than duplicating markup. Format financial numbers right-aligned with `JetBrains Mono` and `font-variant-numeric: tabular-nums`.
5. **Host Shell Preservation:**
   Keep `TaxShieldTH/Components/App.razor` as the lightweight `.NET 10` HTML host shell (`InteractiveWebAssemblyRenderMode(prerender: false)`). Do not add UI pages to the Server project.

---

## 5. Data, Resilience & Domain Invariants (Hard-Won Technical Facts)

1. **LiteDB `.NET 10` Serialization & Concurrency:**
   - `LiteDbMapperFactory` serializes `DateOnly` as ISO `"yyyy-MM-dd"`, `TimeOnly` as `"HH:mm:ss"`, and `DateTimeOffset` as `"O"`. Query `DateOnly` ranges using `LiteDB.Query.GTE/LTE` with `LiteDbMapperFactory.ToIsoDate(...)`.
   - Deterministic composite keys prevent duplicates on re-sync: `NavRecord.Id = "{FUND}:{yyyy-MM-dd}"`, `MarketIndicator.Id = "{SYMBOL}:{yyyy-MM-dd}"`.
   - All DB access runs through `LiteDbContext` (`SemaphoreSlim(1, 1)` async lock, `ExecuteWriteAsync` / `ExecuteAsync`), backed by `IMemoryCache` on `LiteTaxProfileRepository` and `LiteFundMasterRepository`.
2. **External Feeds, Proven Tickers & Rate Limits:**
   - **Zero-Key First:** System must function 100% without SEC or BOT API keys using free feeds + LiteDB seed + CSV importer.
   - **Verified Tickers:** `SPX` → Yahoo `^GSPC` (Stooq `^spx`); `MSCI_WORLD` → Yahoo `URTH` (Stooq `urth.us`); `SETESG` proxy → Yahoo **`TDEX.BK`** with backup `BMSCITH.BK` (**NEVER use `^SET.BK`** — Yahoo returns empty series); `USDTHB` → Frankfurter ECB API + Yahoo `THB=X` + optional BOT API.
   - **Throttling & Validation:** Free feeds are rate-limited to **2 req/sec** + **180s UI Sync Cooldown**. SEC API (`Ocp-Apim-Subscription-Key`) is rate-limited to **4 req/sec** and fetches daily NAV 1 day per request (`/FundDailyInfo/{proj_id}/dailynav/{yyyy-MM-dd}`), so always use **Incremental Sync** or **On-Demand Sync** — never brute-force millions of historical calls.
   - **Spike Filter (`DataValidationService`):** Single-day jumps `> 10%` (market/FX) or `> 15%` (fund NAV) are flagged as Outliers and **Forward-Filled** with the previous clean value; `> 3` consecutive flat closes trigger `HasLowLiquidityWarning`.
3. **Thai Tax & Quantitative Rules (Tax Year 2569):**
   - **Tax Cushion:** `25%` on first `166,098` THB (`BaseBracketCap`) + `20%` on overflow; warn if Thai ESG exceeds `Min(300,000, 30% income)` or RMF exceeds `Min(500,000, 30% income)`.
   - **Short-History Penalty Matrix ($\mu$):** `>= 700` trading days = `1.00x` (`Full History (3Y)`), `378–699` days = `0.90x` (`Partial History (< 3Y)`), `120–377` days = `0.80x` (`Short History (< 1.5Y)`), `< 120` days = `0.00x` (`Insufficient Data`).
   - **Cutoff & Maturity:** Cutoff order precedence: `LastTaxOrderDateOverride` → `CutoffTimeOverride` → Holiday-adjusted auto-calculation (`TH` + foreign `US`/`LU` via Nager.Date). `<= 3` remaining business days forces `MandatoryDeadlineOverride`. **Thai ESG** unlocks after **5 full years day-for-day** (`Feb 29` leap-day purchase advances safely to `Mar 1` in non-leap year); **RMF** unlocks only when **>= 5 full years from `FirstRmfPurchaseDate` AND investor reaches age 55 full years (`BirthDate + 55Y`)**.
