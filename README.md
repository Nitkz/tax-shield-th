# TaxShieldTH — Thailand Mutual Fund & Tax-Shield Analyzer

ระบบวิเคราะห์ คัดเลือก จำลองสิทธิประโยชน์ทางภาษี และวางแผนทยอยซื้อกองทุนรวมลดหย่อนภาษี (**Thai ESG** & **Foreign RMF**) พัฒนาด้วยสถาปัตยกรรม **.NET 10 Modular Monolith + Blazor WebAssembly + MudBlazor + gRPC-Web**

---

## จุดเด่นของระบบ (Key Features)

- **Tax-Shield Simulator:** จำลองงบล้างฐานภาษี 25% / 20%, คำนวณต้นทุนสุทธิจริง (`Effective Cost`), เกราะกันขาดทุน (`Tax Cushion %`) และผลตอบแทนทบต้นแท้จริง 5 ปี (`Effective CAGR 5Y`)
- **Quant & FX-Aware Fund Screener:** จัดอันดับกองทุนด้วยค่าธรรมเนียมรวมจริง (`Feeder TER + Master Fund TER`), `Sharpe Ratio 3Y`, `Max Drawdown` เทียบเกราะภาษี, สัญญาณค่าเงิน `USD/THB` เทียบ `SMA200` และระบบปรับสมดุลกองทุนเปิดใหม่ (**Short-History Penalty Matrix**)
- **December Execution & Dip Radar:** แบ่งไม้ซื้อ 3–4 ไม้หลบวันหยุดธนาคารไทยและตลาดต่างประเทศอัตโนมัติ ตรวจจับจังหวะย่อตัว (`BUY DIP`), กฎบังคับซื้อก่อนเส้นตาย (`MANDATORY OVERRIDE`) และการเกลี่ยงบคงเหลืออัตโนมัติเมื่อซื้อจริง
- **Tax-Lot Vault & Maturity Tracker:** ทะเบียนเก็บประวัติการซื้อ จำนวนหน่วยลงทุน และคำนวณวันขายคืนถูกกฎหมาย (**Thai ESG 5 ปีเต็มวันชนวัน** / **RMF 5 ปี + อายุครบ 55 ปีบริบูรณ์**) พร้อมส่งออกไฟล์ `.MD` และ `.CSV` (UTF-8 BOM สำหรับ Excel)
- **Zero-Key Resilient Data Pipeline:** ทำงานได้ทันทีโดยไม่ต้องมี API Key (ผ่าน Yahoo Finance, Stooq, Frankfurter ECB, Nager.Date, Seed Data & CSV Importer) พร้อมตัวกรองข้อมูลเพี้ยน (**Outlier Spike Filter**) และรองรับการเชื่อมต่อ **SEC / BOT Open API** อัตโนมัติเมื่อใส่ Key

---

## Tech Stack & Solution Structure (`TaxShieldTH/TaxShieldTH.slnx`)

| โปรเจกต์ | หน้าที่รับผิดชอบ |
| :--- | :--- |
| `TaxShieldTH.Domain` | Pure C# Entities, Enums, Value Objects และ Service/Repository Interfaces (Zero NuGet Dependencies) |
| `TaxShieldTH.Contracts` | สัญญา Protobuf (`.proto`) สำหรับการสื่อสารแบบ Strongly-Typed ผ่าน **gRPC-Web** |
| `TaxShieldTH.Data` | LiteDB Storage, Custom `BsonMapper` (`DateOnly`/`TimeOnly`), Async Lock, `IMemoryCache` และ `DatabaseSeeder` |
| `TaxShieldTH.DataCollector` | ระบบดึงข้อมูลตลาด/ค่าเงิน/วันหยุด, `SecFundApiClient`, `CsvNavImportService`, Rate Limiter และ `DataValidationService` |
| `TaxShieldTH.Services` | เครื่องมือคำนวณเชิงปริมาณ (`Scoring`) และระบบวางแผนแบ่งไม้ซื้อ/ติดตามวันครบกำหนด (`Execution`) |
| `TaxShieldTH` | ASP.NET Core Host & gRPC-Web Backend Server |
| `TaxShieldTH.Client` | Blazor Interactive WebAssembly UI + **MudBlazor v9** (แยก `.razor` / `.razor.cs` / `.razor.css` 100%) |
| `TaxShieldTH.Tests` | ชุดทดสอบ xUnit (Repository, Mock HTTP DataCollector, Quant Scoring, Execution, gRPC & Concurrency) |

---

## เริ่มต้นใช้งานด่วน (Quick Start)

```powershell
# 1. รันชุดทดสอบทั้งหมด (34 Tests)
dotnet test "TaxShieldTH/TaxShieldTH.slnx"

# 2. เปิดรันเว็บแอปพลิเคชัน (http://localhost:5211)
dotnet run --project "TaxShieldTH/TaxShieldTH/TaxShieldTH.csproj"
```

หรือเปิดไฟล์ `TaxShieldTH/TaxShieldTH.slnx` ใน **Visual Studio 2026** ตั้ง `TaxShieldTH` เป็น Startup Project แล้วกด **F5**

---

## สารบัญเอกสาร (Documentation)

- **กฎการเขียนโค้ดและบริบทสำหรับ AI Agents:** [AGENTS.md](./AGENTS.md)
- **สถาปัตยกรรมและสเปกระบบ (`docs/architecture/`):**
  - [SYSTEM_SPEC.md](./docs/architecture/SYSTEM_SPEC.md) — สเปกระบบ โมเดลข้อมูล และสูตรคำนวณหลัก
  - [DATA_SOURCES.md](./docs/architecture/DATA_SOURCES.md) — รายละเอียดแหล่งข้อมูล API (ก.ล.ต., ธปท., Yahoo, Frankfurter) และวิธีขอ API Key ฟรี
- **คู่มือการใช้งาน (`docs/guides/`):**
  - [USER_GUIDE.md](./docs/guides/USER_GUIDE.md) — วิธีเปิดรัน ลำดับการใช้งาน 5 ขั้นตอน และรูปแบบไฟล์ CSV
- **แผนงานพัฒนา (`docs/plan/`):**
  - **พัฒนาเสร็จสมบูรณ์แล้ว (Archive - Phase 02):** [phase02.md](./docs/plan/archive/phase02/phase02.md) — ระบบสำรวจกองทุนลดหย่อนภาษีทั้งประเทศไทย (`Thai ESG` & `RMF` ทุก บลจ. ผ่าน SEC API v2) & เปรียบเทียบกองทุนลดหย่อนภาษีจับคู่ชนกัน 2–4 กอง (`/explorer`, `/compare`)
  - **พัฒนาเสร็จสมบูรณ์แล้ว (Archive - Phase 01):** [phase01.md](./docs/plan/archive/phase01/phase01.md)
