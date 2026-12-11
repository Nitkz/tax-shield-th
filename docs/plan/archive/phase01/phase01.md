# Phase 01 Master Plan: TaxShieldTH (.NET 10 Modular Monolith)

เอกสารฉบับนี้เป็น **Master Roadmap** ที่ปรับปรุงจากแผนเดิม โดยแยกสเปกการทำงานของแต่ละโมดูลออกเป็น 5 ไฟล์อิสระ เพื่อให้พัฒนาและเขียน Unit Test ขนานกันได้โดยไม่ติด Dependency ข้ามทีม พร้อมผนวกผลการทดสอบจริงจาก `DATA_SOURCES.md` และ `poc/DataSourcePoC`

---

## 1. สารบัญแผนงานย่อย (Modular Plan Files)

| ลำดับ | ไฟล์แผนงาน | โมดูล / โปรเจกต์ที่รับผิดชอบ | บทบาท (Agent Role) | เงื่อนไขก่อนเริ่ม (Dependencies) |
| :---: | :--- | :--- | :--- | :--- |
| **01** | [01-core-domain-litedb.md](./01-core-domain-litedb.md) | `TaxShieldTH.Domain`<br>`TaxShieldTH.Data` | Senior .NET Software Architect | เริ่มเป็นลำดับแรก (Lock Interfaces & Models) |
| **02** | [02-data-collector.md](./02-data-collector.md) | `TaxShieldTH.DataCollector`<br>`TaxShieldTH.Tests` | Backend Integration Engineer | ทำขนานได้ทันทีหลัง **01** เสร็จ |
| **03** | [03-quant-scoring-engine.md](./03-quant-scoring-engine.md) | `TaxShieldTH.Services` (`Scoring/`)<br>`TaxShieldTH.Tests` | Quantitative Developer | ทำขนานได้ทันทีหลัง **01** เสร็จ |
| **04** | [04-december-execution-tracker.md](./04-december-execution-tracker.md) | `TaxShieldTH.Services` (`Execution/`)<br>`TaxShieldTH.Tests` | Trading Execution & Workflow Engineer | ทำขนานได้ทันทีหลัง **01** เสร็จ |
| **05** | [05-blazor-dashboard-ui.md](./05-blazor-dashboard-ui.md) | `TaxShieldTH.Contracts` (gRPC `.proto`)<br>`TaxShieldTH` (Host) + `TaxShieldTH.Client` (WASM) | Senior Blazor & gRPC-Web Developer | รวมระบบเมื่อ **01–04** พร้อมใช้งาน |
| **06** | [06-data-resilience-quant-guardrails.md](./06-data-resilience-quant-guardrails.md) | `TaxShieldTH.DataCollector`, `TaxShieldTH.Services`, `TaxShieldTH.Data`, `TaxShieldTH.Client` | Lead Data Architect & Principal Quant Developer | เสริมความทนทานข้อมูล, Penalty Matrix, Cooldown & Concurrency |

---

## 2. แผนผังลำดับการพัฒนา (Execution & Dependency Flow)

```mermaid
flowchart TD
    P01["01: Core Domain & LiteDB<br/>(Models, Interfaces, BsonMapper, Seed Data)"]
    P02["02: Hybrid Data Collector<br/>(Zero-Key Yahoo/Frankfurter/Nager + SEC/BOT Live)"]
    P03["03: Quant & Tax Scoring Engine<br/>(Tax Cushion, CAGR, MDD, Sharpe, FX Score)"]
    P04["04: December Execution & Tax-Lot<br/>(Tranches, Dip Override, Cutoff, 5Y/55Y Vault)"]
    P05["05: Blazor Interactive Dashboard<br/>(Simulator, Screener, Execution Plan, Vault, Sync UI)"]

    P01 --> P02
    P01 --> P03
    P01 --> P04
    P02 --> P05
    P03 --> P05
    P04 --> P05
```

---

## 3. โครงสร้าง Solution มาตรฐาน (`D:\OtherProject\NitkSoft\TaxShieldTH\source`)

โฟลเดอร์ `source/` เชื่อมกับ Git Remote `https://github.com/Nitkz/tax-shield-th.git` โดยวางโครงสร้าง Solution ดังนี้:

```text
TaxShieldTH/
├── poc/                                 # โปรเจกต์ทดสอบต้นแบบ (DataSourcePoC - นอก Git)
└── source/                              # Git Repository Root (origin -> tax-shield-th.git)
    ├── .gitignore
    ├── docs/                            # เอกสารสเปกและแผนงาน (SYSTEM_SPEC, DATA_SOURCES, plan/)
    └── TaxShieldTH/
        ├── Directory.Build.props        # กำหนด net10.0, Nullable, ImplicitUsings กลางจุดเดียว
        ├── Directory.Packages.props     # Central Package Management คุมเวอร์ชัน NuGet ทั้งระบบ
        ├── TaxShieldTH.slnx             # VS2026 Unified Solution File (8 Projects + Solution Items)
        ├── TaxShieldTH.Domain/          # Pure C# Models, Enums & Interfaces (Zero NuGet deps)
        ├── TaxShieldTH.Contracts/       # Shared Protobuf (.proto) Contracts for gRPC-Web
        ├── TaxShieldTH.Data/            # LiteDB Context, BsonMapper, Repositories & Seed Loader
        ├── TaxShieldTH.DataCollector/   # External HTTP Feeds (SEC, BOT, Yahoo, Frankfurter, CSV)
        ├── TaxShieldTH.Services/        # Pure Business & Quant Engines (Scoring & Execution)
        ├── TaxShieldTH/                 # ASP.NET Core Blazor Host & gRPC-Web Backend Server
        ├── TaxShieldTH.Client/          # Blazor Interactive WebAssembly Frontend (gRPC-Web Client)
        └── TaxShieldTH.Tests/           # xUnit + Mock HttpMessageHandler Tests ครบทุกโมดูล
```

> **หมายเหตุเรื่องโครงสร้างโปรเจกต์ Services:** สามารถรวมไว้ใน `TaxShieldTH.Services` โปรเจกต์เดียวแยกโฟลเดอร์ (`DataCollector/`, `Scoring/`, `Execution/`) เพื่อลด Overhead การคอมไพล์ใน Modular Monolith หรือแยกเป็น 3 Class Libraries ได้โดยใช้ Namespace เดียวกัน

---

## 4. สิ่งสำคัญที่ปรับปรุงเพิ่มเติมจากแผนเดิม (Key Plan Improvements)

1. **Zero-Key First Architecture:** ออกแบบให้แอปเปิดรันและใช้งานได้ครบ 100% ตั้งแต่วินาทีแรกแม้ยังไม่มี API Key ของ ก.ล.ต./ธปท. (ดึงดัชนีจาก `^GSPC`, `URTH`, `TDEX.BK` และค่าเงินจาก `Frankfurter` + โหลดกองทุนและประวัติ NAV 3 ปีจำลอง/จริงจากไฟล์ Seed CSV/JSON พร้อมระบบอัปโหลด CSV หน้าเว็บ)
2. **แก้จุดตาย LiteDB + .NET 10 (`DateOnly` / `TimeOnly` & Concurrency):** บังคับลงทะเบียน Custom `BsonMapper` สำหรับ `DateOnly` และ `TimeOnly` ใน `LiteDbContext` และจัดการ Thread-safe Access สำหรับ Blazor Interactive Server
3. **เติมฟิลด์ที่ขาดใน `FundMaster` และ `TaxProfile`:**
   - เพิ่ม `BenchmarkSymbol` ใน `FundMaster` เพื่อให้ระบบรู้ว่ากองทุนไหนต้องผูกสัญญาณ Dip กับ `SPX`, `MSCI_WORLD`, `SETESG` หรือไม่ผูกเลย (ตราสารหนี้)
   - เพิ่ม `SecProjId` และ `LastTaxOrderDateOverride` รองรับประกาศวันหยุดปลายปีเฉพาะกิจของแต่ละ บลจ.
   - เพิ่ม `BirthDate` และ `FirstRmfPurchaseDate` ใน `TaxProfile` เพื่อคำนวณวันขายคืน **RMF (อายุครบ 55 ปีบริบูรณ์ + ถือครบ 5 ปี)** แยกจาก **Thai ESG (5 ปีเต็มวันชนวัน)** ได้อย่างถูกต้องตามกฎหมายสรรพากร
4. **รองรับกองทุน Thai ESG อายุไม่ครบ 3 ปี:** ปรับสูตร Quant ให้คำนวณจากจำนวนวันทำการที่มีจริง (ขั้นต่ำ 120 วันทำการ) พร้อมติดป้าย `IsPartialHistory` แทนการเกิด Error หรือตัดกองทุนดีๆ ทิ้ง
5. **ปรับสูตรคะแนนเป็น Continuous Linear Scaling:** เปลี่ยนเกณฑ์ให้คะแนนจากแบบขั้นบันไดหยาบๆ เป็นสเกลต่อเนื่อง 0–100 พร้อมส่งออก `ScoreBreakdown` อธิบายที่มาของคะแนนรายหมวดบน UI ได้ทันที

---

## 5. กฎการเขียนโค้ดร่วมกัน (Coding Conventions)

- **Target Framework:** `.NET 10` (`net10.0`), เปิด `<Nullable>enable</Nullable>` และ `<TreatWarningsAsErrors>false</TreatWarningsAsErrors>`
- **C# Attribute Formatting:** **วาง Attribute ไว้บรรทัดเดียวกับ Property เสมอ** เช่น:
  ```csharp
  [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;
  ```
- **Blazor Component Triad & Reusability (`TaxShieldTH.Client`):**
  - ใช้ **MudBlazor** ใน `TaxShieldTH.Client`
  - **บังคับแยก 3 ไฟล์ต่อ 1 คอมโพเนนต์เสมอ:** `.razor` (เฉพาะ Markup ห้ามมี `@code` หรือ `<style>`), `.razor.cs` (Partial Class Logic), และ `.razor.css` (Scoped CSS Isolation)
  - สกัด UI ที่ใช้ซ้ำได้ไว้ใน `TaxShieldTH.Client/Components/Shared/` (เช่น `PageSectionHeader`, `KpiStatCard`, `StatusSignalChip`, `AsyncStateContainer`) เพื่อลดโค้ดซ้ำซ้อนข้ามหน้า
- **Pure Calculation Services:** โมดูล `Scoring` และสูตรคำนวณวันครบกำหนดใน `Execution` ต้องรับเวลาปัจจุบันผ่านพารามิเตอร์ (`DateOnly asOfDate`) แทนการเรียก `DateTime.Now` ตรงๆ เพื่อให้เขียน Unit Test ย้อนหลังหรือจำลองวันที่ในเดือนธันวาคมได้ 100%
