# System Specification: Tax-Shield Fund Analyzer & Execution Tool (Tax Year 2569)

## 1. System Overview
เครื่องมือวิเคราะห์ คัดเลือก แบ่งสัดส่วน และวางแผนจังหวะซื้อกองทุนลดหย่อนภาษี (Thai ESG และ Foreign RMF) สำหรับปีภาษี 2569 โดยมีเป้าหมายหลักคือการจัดการงบประมาณแผนที่ 1 (~166,098 บาท หรือเกินได้เล็กน้อย เช่น 167,000–180,000 บาท) เพื่อล้างฐานภาษี 25% ให้คุ้มค่าที่สุดภายใต้ความเสี่ยงที่ควบคุมได้

## 2. Architecture & Tech Stack
- **Architecture:** Modular Monolith (Lightweight, Self-Hosted, Clean Separation)
- **Runtime & Framework:** .NET 10 (C#) + Blazor Interactive WebAssembly (`TaxShieldTH.Client`)
- **Frontend–Backend Transport:** **gRPC-Web** (Contract-First Protobuf `.proto`)
- **UI Component Library:** MudBlazor v9 (Strict `.razor` + `.razor.cs` + `.razor.css` separation & Reusable Shared Components)
- **Database:** LiteDB (Embedded NoSQL Single-File DB + Async Lock + `IMemoryCache`)
- **External Data Sources:**
  1. **SEC Open API** (`Fund Factsheet` & `Fund Daily Info` — ข้อมูลกองทุน, TER, ความเสี่ยง, FX Policy, NAV รายวัน) + **CSV Importer**
  2. **Market & FX Feeds** (`Yahoo Finance` / `Stooq` สำหรับ `^GSPC`, `URTH`, `TDEX.BK`, `Frankfurter ECB` / `BOT API` สำหรับ `USD/THB`, และ `Nager.Date` สำหรับวันหยุดต่างประเทศ)

## 3. Core Projects (`TaxShieldTH.slnx`)
1. **`TaxShieldTH.Domain`:** โครงสร้างข้อมูลกลาง Enums และ Interfaces (Zero NuGet Dependencies)
2. **`TaxShieldTH.Contracts`:** ไฟล์สัญญา Protobuf (`.proto`) สำหรับสร้างโค้ด gRPC-Web ทั้งฝั่ง Server และ Client
3. **`TaxShieldTH.Data`:** การจัดเก็บใน LiteDB, Custom `BsonMapper`, `IMemoryCache` และ `DatabaseSeeder`
4. **`TaxShieldTH.DataCollector`:** ดึงข้อมูลกองทุน ดัชนีตลาด ค่าเงิน วันหยุด พร้อมระบบ Spike Filter, Rate Limiter และ Caching
5. **`TaxShieldTH.Services`:** เครื่องมือคำนวณ `Scoring` (Tax Cushion, Effective CAGR, Sharpe, Short-History Penalty, FX Signal) และ `Execution` (Tranche Splitter, Dip Radar, Cutoff & 5Y/55Y Maturity)
6. **`TaxShieldTH` & `TaxShieldTH.Client`:** ASP.NET Core gRPC-Web Host และหน้าจอ Blazor WASM Dashboard
7. **`TaxShieldTH.Tests`:** ชุดทดสอบ xUnit ครอบคลุม Data, DataCollector, Quant Scoring, Execution, gRPC และ Concurrency

## 4. Data Models (LiteDB Collections)
- `TaxProfile`: `Id`, `TaxYear`, `NetIncomeBeforeAdd` (1,166,098), `TargetBudget` (166,098+), `BaseBracketRate` (0.25), `OverflowBracketRate` (0.20), `EsgSharePct`
- `FundMaster`: `FundCode` (PK), `AmcName`, `Category` (ThaiESG_Bond, ThaiESG_Equity, RMF_Global, RMF_US), `TerPct`, `MasterFundTerPct`, `FxPolicy` (Hedged, Unhedged, Dynamic), `RiskLevel`, `CutoffTime`, `SettlementDays`
- `NavRecord`: `Id`, `FundCode`, `Date`, `Nav`
- `MarketIndicator`: `Symbol` (USDTHB, SPX, SETESG), `Date`, `Close`, `Sma20`, `Sma200`, `Rsi14`
- `FundScore`: `FundCode`, `EvaluatedAt`, `MaxDrawdown3Y`, `SharpeRatio3Y`, `TotalFeeDrag`, `TaxCushionPct`, `EffectiveCagr5Y`, `FinalScore`, `FxRecommendation`
- `TaxLot`: `Id`, `FundCode`, `PurchaseDate`, `AmountThb`, `Units`, `NavAtPurchase`, `EligibleSellDate` (Thai ESG = PurchaseDate + 5 ปีเต็ม), `Status` (Planned, Executed)

## 5. Mathematical & Scoring Rules

### 5.1 Tax-Adjusted Formulas
- `TaxSaved = min(Budget, 166098) * 0.25 + max(0, Budget - 166098) * 0.20`
- `EffectiveCost = Budget - TaxSaved`
- `TaxCushionPct = (TaxSaved / Budget) * 100`
- `EffectiveCagr5Y = ((FutureValue5Y / EffectiveCost) ^ (1/5) - 1) * 100`

### 5.2 Scoring Rules (0–100 Points)
- **Thai ESG (เน้นรักษาเงินต้น + เก็บส่วนลดภาษี 25%):**
  - Low Fee Score (30%): ตราสารหนี้ TER น้อยกว่า 0.5%, หุ้น/ผสม TER น้อยกว่า 1.2%
  - Drawdown Safety vs Tax Cushion (40%): คะแนนเต็มหาก Max Drawdown 3Y ต่ำกว่า Tax Cushion เกิน 10%
  - Risk-Adjusted Return / Sharpe Ratio 3Y (30%)
- **Foreign RMF (เน้นเติบโตระยะยาว + ลดต้นทุนแฝง):**
  - Total Fee Drag (35%): รวมค่าธรรมเนียมกองไทย + Master Fund
  - Sharpe Ratio & Tracking Efficiency (40%)
  - FX Signal Bonus (25%): เทียบ USD/THB ปัจจุบันกับ SMA200 (หากบาทอ่อนกว่า SMA200 มาก ให้แต้มกอง Hedged; หากบาทแข็งกว่า SMA200 ให้แต้มกอง Unhedged)

### 5.3 December Execution Rules
- แบ่งงบเป็น 3–4 ไม้ (Tranches) ภายในเดือนธันวาคม
- สัญญาณเข้าซื้อเพิ่มเติม (Dip Trigger): ดัชนีอ้างอิงต่ำกว่า SMA20 หรือ RSI14 ต่ำกว่า 40
- Hard Deadline Alert: แจ้งเตือนก่อนวันทำการสุดท้ายของแต่ละกองทุน (คำนึงถึงวันหยุดต่างประเทศและ T+2 ถึง T+5)