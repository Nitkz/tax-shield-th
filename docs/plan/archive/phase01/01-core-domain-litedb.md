# Plan 01: Core Domain, Contracts & LiteDB Storage

- **อ้างอิง:** `SYSTEM_SPEC.md` (หัวข้อ 2, 3, 4), `DATA_SOURCES.md`
- **บทบาท:** Senior .NET Software Architect
- **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.Domain`, `TaxShieldTH.Data` (พร้อมตั้งค่า `TaxShieldTH.sln`, `Directory.Build.props`, `Directory.Packages.props`)

---

## 1. เป้าหมายและสิ่งที่ปรับปรุงจากแผนเดิม

1. **แยก `TaxShieldTH.Domain` ให้ปลอด Dependency 100%:** ไม่อ้างอิงแพ็กเกจ `LiteDB` ในโปรเจกต์ `Domain` (ย้ายการ Mapping `BsonId` / `BsonMapper` ไปตั้งค่าแบบ Fluent ใน `TaxShieldTH.Data`) เพื่อให้ชั้น `Services` และ `Tests` เบาและสะอาดที่สุด *(หากต้องการใส่ Custom Attribute หรือ DataAnnotations ให้วางบรรทัดเดียวกับ Property เสมอ)*
2. **รองรับ `DateOnly` และ `TimeOnly` บน LiteDB:** LiteDB 5.x ไม่รู้จัก `DateOnly` และ `TimeOnly` โดยกำเนิด ต้องลงทะเบียน `BsonMapper` แปลงเป็น ISO-8601 String (`yyyy-MM-dd` และ `HH:mm`) เพื่อให้ทำ Range Query และ Sort ตามวันที่ได้ถูกต้องแม่นยำ
3. **ป้องกันข้อมูลซ้ำ (Upsert / Unique Composite Key):** กำหนด Deterministic Key สำหรับ `NavRecord` (`"{FundCode}:{yyyy-MM-dd}"`) และ `MarketIndicator` (`"{Symbol}:{yyyy-MM-dd}"`) เพื่อให้ DataCollector รันซ้ำกี่ครั้งก็ไม่เกิดข้อมูลซ้ำในฐานข้อมูล
4. **เพิ่มฟิลด์สำคัญที่ระบบคำนวณต้องใช้จริง:**
   - `TaxProfile`: เพิ่ม `BirthDate` และ `FirstRmfPurchaseDate` สำหรับคำนวณเงื่อนไขขายคืน RMF (5 ปี + อายุ 55 ปีบริบูรณ์)
   - `FundMaster`: เพิ่ม `SecProjId`, `BenchmarkSymbol`, `HolidayCountries`, และ `LastTaxOrderDateOverride`
   - `FundScore`: เพิ่ม `ScoreBreakdown` รายหมวดคะแนน และธง `IsPartialHistory`
5. **Seed Data พร้อมประวัติ NAV 3 ปีสำหรับ Zero-Key Mode:** นอกจาก Seed `TaxProfile` และ `FundMaster` 6–8 กองทุนแล้ว ให้สร้างชุดข้อมูล `NavRecord` และ `MarketIndicator` ตั้งต้น (จากไฟล์ JSON/CSV หรือ Deterministic Seed Generator ที่สมจริงตามค่า Return/Drawdown ของแต่ละประเภทกองทุน) เพื่อให้ทีม Scoring และ UI ทดสอบหน้าจอได้ทันทีแม้ยังไม่ต่อเน็ต

---

## 2. รายละเอียดงานที่ต้องทำ

### 2.1 ตั้งค่า Solution และ Central Package Management
1. สร้าง `Directory.Build.props` กำหนด `TargetFramework` เป็น `net10.0`, `ImplicitUsings`, `Nullable`
2. สร้าง `Directory.Packages.props` คุมเวอร์ชันแพ็กเกจหลัก (`LiteDB`, `Microsoft.Extensions.Http.Resilience`, `MudBlazor`, `xunit`, ฯลฯ)
3. สร้างโปรเจกต์ครบโครงสร้าง Solution (`Domain`, `Data`, `Services`, `Web`, `Tests`) เพื่อล็อกโครงสร้างตั้งแต่ต้น

### 2.2 สร้าง Enums & Domain Models (`TaxShieldTH.Domain`)
วาง Attribute (เช่น `[Required]`, `[JsonPropertyName(...)]`) ไว้บรรทัดเดียวกับ Property:

- **Enums:**
  - `FundCategory`: `ThaiESG_Bond`, `ThaiESG_Equity`, `RMF_US`, `RMF_Global`
  - `FxPolicyType`: `None`, `Hedged`, `Unhedged`, `Dynamic`
  - `DipActionSignal`: `BuyDip`, `Scheduled`, `Wait`, `MandatoryDeadlineOverride`
  - `TaxLotStatus`: `Planned`, `Executed`
- **Entities / Records:**
  1. `TaxProfile`:
     - `Id` (`int`), `TaxYear` (`int`, ค่าเริ่มต้น `2569`), `NetIncomeBeforeDeduction` (`decimal`, `1_166_098m`), `TargetBudget` (`decimal`, `167_098m`), `BaseBracketCap` (`decimal`, `166_098m`), `BaseBracketRate` (`decimal`, `0.25m`), `OverflowBracketRate` (`decimal`, `0.20m`), `EsgSharePct` (`decimal`, `40m`), `BirthDate` (`DateOnly?`), `FirstRmfPurchaseDate` (`DateOnly?`)
  2. `FundMaster`:
     - `FundCode` (`string`, PK), `SecProjId` (`string?`), `FundNameTh` (`string`), `AmcName` (`string`), `Category` (`FundCategory`), `BenchmarkSymbol` (`string`, เช่น `"SPX"`, `"MSCI_WORLD"`, `"SETESG"`, `"NONE"`), `TerPct` (`decimal`), `MasterFundTerPct` (`decimal`), `FxPolicy` (`FxPolicyType`), `RiskLevel` (`int`), `CutoffTime` (`TimeOnly`), `SettlementDays` (`int`), `HolidayCountries` (`List<string>`), `LastTaxOrderDateOverride` (`DateOnly?`)
  3. `NavRecord`:
     - `Id` (`string`, รูปแบบ `"{FundCode}:{Date:yyyy-MM-dd}"`), `FundCode` (`string`), `Date` (`DateOnly`), `Nav` (`decimal`)
  4. `MarketIndicator`:
     - `Id` (`string`, รูปแบบ `"{Symbol}:{Date:yyyy-MM-dd}"`), `Symbol` (`string`: `SPX`, `MSCI_WORLD`, `SETESG`, `USDTHB`), `Date` (`DateOnly`), `Close` (`decimal`), `Sma20` (`decimal?`), `Sma200` (`decimal?`), `Rsi14` (`decimal?`)
  5. `FundScore`:
     - `FundCode` (`string`, PK), `EvaluatedAt` (`DateTimeOffset`), `DataDaysCount` (`int`), `IsPartialHistory` (`bool`), `AnnualizedReturn3Y` (`decimal`), `Volatility3Y` (`decimal`), `MaxDrawdown3Y` (`decimal`), `SharpeRatio3Y` (`decimal`), `TotalFeeDragPct` (`decimal`), `TaxCushionPct` (`decimal`), `EffectiveCagr5Y` (`decimal`), `FeeScore` (`decimal`), `SafetyOrEfficiencyScore` (`decimal`), `RiskOrFxBonusScore` (`decimal`), `FinalScore` (`decimal`), `FxRecommendation` (`string`), `RationaleSummary` (`string`)
  6. `TaxLot`:
     - `Id` (`Guid`), `TaxYear` (`int`), `FundCode` (`string`), `Category` (`FundCategory`), `TrancheNo` (`int?`), `PurchaseDate` (`DateOnly`), `AmountThb` (`decimal`), `NavAtPurchase` (`decimal?`), `Units` (`decimal?`), `EligibleSellDate` (`DateOnly`), `MaturityRuleNote` (`string`), `Status` (`TaxLotStatus`)

### 2.3 สร้าง Repository & Service Contracts (`TaxShieldTH.Domain/Interfaces`)
กำหนด Interface ให้ชัดเจนเพื่อให้ทีม 02, 03, 04, 05 นำไปเขียนโค้ดต่อได้ทันที:
- `ITaxProfileRepository` (`GetActiveProfileAsync`, `UpsertProfileAsync`)
- `IFundMasterRepository` (`GetAllAsync`, `GetByCodeAsync`, `GetByCategoryAsync`, `UpsertManyAsync`)
- `INavRecordRepository` (`GetRangeAsync(fundCode, from, to)`, `GetLatestDateAsync(fundCode)`, `UpsertBulkAsync`)
- `IMarketIndicatorRepository` (`GetRangeAsync(symbol, from, to)`, `GetLatestAsync(symbol)`, `UpsertBulkAsync`)
- `IFundScoreRepository` (`GetAllAsync`, `GetByFundCodeAsync`, `UpsertManyAsync`)
- `ITaxLotRepository` (`GetAllAsync(taxYear)`, `GetByStatusAsync`, `UpsertAsync`, `DeleteAsync`)

### 2.4 พัฒนา `LiteDbContext` & Repositories (`TaxShieldTH.Data`)
1. ลงทะเบียน `BsonMapper` สำหรับ `DateOnly`, `TimeOnly`, `DateTimeOffset` และตั้งค่า Fluent Entity Id
2. ออกแบบ Thread-safe Access (ใช้ `SemaphoreSlim` หรือ Shared Connection) รองรับการทำงานแบบ Multi-circuit ของ Blazor Server
3. สร้าง Indexes อัตโนมัติตอน Startup:
   - `nav_records`: Index บน `FundCode` และ `Date`
   - `market_indicators`: Index บน `Symbol` และ `Date`
   - `tax_lots`: Index บน `TaxYear`, `Status`, และ `EligibleSellDate`
4. สร้าง `DatabaseSeeder`:
   - `TaxProfile` เริ่มต้น: งบ `167,098` บาท, สัดส่วน Thai ESG `40%` / RMF `60%`
   - `FundMaster` อย่างน้อย **8 กองทุน** ครอบคลุมครบทั้ง 4 หมวด:
     - `ThaiESG_Bond` (2 กอง เช่น `KKP GB THAIESG`, `SCBTMF-THAIESG` หรือตราสารหนี้ ESG)
     - `ThaiESG_Equity` (2 กอง เช่น Passive SET50/SETESG และ Active ESG)
     - `RMF_US` (2 กอง คู่เทียบ Hedged vs Unhedged เช่น `SCBRMS&P500` vs `KKP S&P500 RMF-UH`)
     - `RMF_Global` (2 กอง คู่เทียบ Hedged vs Unhedged เช่น `K-WORLDXRMF` vs `KFGBRANDRMF` / Global Passive)
   - สร้าง Seed ข้อมูล NAV ย้อนหลังและตัวชี้วัดตลาดเบื้องต้นเมื่อ DB ว่างเปล่า

---

## 3. เกณฑ์ตรวจรับผลงาน (Acceptance Criteria)

- [ ] `dotnet build` ผ่านทั้ง Solution โดยไม่มี Error
- [ ] เขียน Unit Test ทดสอบ `LiteDbContext` แบบ In-Memory (`new MemoryStream()`) ยืนยันการบันทึก/อ่าน `DateOnly`, `TimeOnly`, การทำ Upsert ไม่เกิดแถวซ้ำ และการค้นหาด้วยช่วงวันที่ทำงานถูกต้อง 100%
- [ ] Seed Data โหลดเข้า DB สำเร็จและมีข้อมูลครบทั้ง 8 กองทุนพร้อมนำไปคำนวณต่อได้ทันที
