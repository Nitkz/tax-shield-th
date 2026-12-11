# Plan 05: Blazor Interactive Dashboard & Data Sync UI

- **อ้างอิง:** `SYSTEM_SPEC.md` (หัวข้อ 2, 3), บริการทั้งหมดจากแผน `01`–`04`
- **บทบาท:** Senior Blazor & gRPC-Web Developer
- **โปรเจกต์ที่รับผิดชอบ:**
  - `TaxShieldTH.Contracts` (Protobuf `.proto` Definitions สำหรับสื่อสารผ่าน **gRPC-Web**)
  - `TaxShieldTH` (ASP.NET Core Host & gRPC-Web Backend Services)
  - `TaxShieldTH.Client` (`.NET 10 Blazor Interactive WebAssembly` + `Grpc.Net.Client.Web` + `MudBlazor`)

---

## 1. เป้าหมายและสิ่งที่ปรับปรุงจากแผนเดิม

1. **สื่อสารระหว่าง Blazor WASM Frontend กับ Backend ด้วย `gRPC-Web` 100%:**
   - นิยาม `.proto` Services ใน `TaxShieldTH.Contracts/Protos/` (เช่น `SimulatorGrpc`, `FundScreenerGrpc`, `ExecutionPlanGrpc`, `TaxVaultGrpc`, `DataSyncGrpc`)
   - ฝั่ง `TaxShieldTH` (Server) เปิด `app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true })` และ Map gRPC Services เชื่อมเข้ากับ `Data`, `DataCollector`, และ `Services`
   - ฝั่ง `TaxShieldTH.Client` (WASM) เรียกผ่าน Strongly-Typed gRPC Client บน `GrpcWebHandler(GrpcWebMode.GrpcWeb)` รวดเร็ว ปลอดภัยด้าน Type และไม่ต้องเขียน REST JSON Boilerplate
2. **เพิ่มแถบควบคุมการซิงก์ข้อมูลและนำเข้าไฟล์บนหน้าเว็บ (`Top Sync Bar & Data Drawer`):** ผู้ใช้ไม่จำเป็นต้องเข้าไปแก้ไฟล์หรือรัน CLI เอง บน Top Bar จะแสดงสถานะโหมดข้อมูล (`Zero-Key Mode` หรือ `SEC/BOT Live`), เวลาซิงก์ตลาดล่าสุด, ปุ่มกด **"อัปเดตดัชนี/ค่าเงินล่าสุด"** แบบคลิกเดียว (ผ่าน `DataSyncGrpc`) และปุ่ม **"นำเข้า CSV NAV / แก้ไขข้อมูลกองทุน"**
2. **เชื่อม Workflow ทั้ง 4 หน้าเข้าด้วยกันแบบไร้รอยต่อ:**
   - ปรับงบและสัดส่วนในหน้า **Simulator** → กดบันทึกเข้า `TaxProfile` → ส่งต่อยอดเงินไปคำนวณแบ่งไม้ซื้อในหน้า **Execution Plan** ทันที
   - กด **"ยืนยันการซื้อจริง"** ในหน้า **Execution Plan** → บันทึกเข้า `TaxLot` → หักยอดงบคงเหลือของเดือนธันวาคมอัตโนมัติ และไปปรากฏในหน้า **Tax-Lot Vault** ทันที
3. **ออกแบบเพื่อการอ่านตัวเลขทางการเงิน (Financial Clarity):** ใช้ฟอนต์ตัวเลขความกว้างคงที่ (`tabular-nums`) จัดชิดขวาสำหรับจำนวนเงิน/เปอร์เซ็นต์ ใช้สีสื่อความหมายชัดเจน (เขียว = ปลอดภัย/คุ้มค่าภาษี, น้ำเงิน = ตามแผน, ส้ม = เตือนใกล้ Cutoff, แดง = เส้นตายบังคับซื้อหรือความเสี่ยงเกิน Cushion)
4. **บังคับแยก 3 ไฟล์ (`.razor` + `.razor.cs` + `.razor.css`) และเน้น Reusable Components:**
   - **ห้ามเขียน `@code { ... }` หรือ `<style>` ฝังในไฟล์ `.razor`** ทุกหน้าและทุกคอมโพเนนต์ต้องแยกเป็น `.razor` (Markup), `.razor.cs` (Logic + Single-line C# Attributes), และ `.razor.css` (Scoped CSS)
   - ใช้ชุด **Reusable Shared Components** ใน `TaxShieldTH.Client/Components/Shared/` ร่วมกันทุกหน้า:
     - *สร้างเตรียมไว้แล้ว:* `PageSectionHeader`, `KpiStatCard`, `StatusSignalChip`, `AsyncStateContainer`
     - *สร้างเพิ่มในเฟส UI:* `CushionSafetyBar` (แถบเทียบ Max Drawdown vs Tax Cushion), `ScoreBreakdownList` (แถบคะแนนย่อย 3 หมวด), `CutoffCountdownBadge` (นับถอยหลังวันเวลาปิดรับคำสั่ง), และ `RecordPurchaseDialog` (Dialog บันทึกการซื้อเข้า `TaxLot`)
   ```csharp
   [Inject] private SimulatorGrpc.SimulatorGrpcClient SimulatorClient { get; set; } = default!;
   ```

---

## 2. รายละเอียดหน้าจอและฟีเจอร์ที่ต้องพัฒนา

### 2.0 Main Layout & Global Data Sync Header (`MainLayout.razor`)
- แถบนำทางด้านซ้าย (`MudNavMenu`) ไปยัง 4 หน้าหลัก
- แถบด้านบน (`MudAppBar`) แสดง:
  - ป้ายปีภาษี `ปีภาษี 2569` และป้ายโหมดข้อมูล (`Zero-Key Feed` / `SEC Live`)
  - ปุ่ม **`Sync Market Data`** (เรียก `DataSyncOrchestrator.SyncAllAsync` พร้อม Spinner และ Snackbar แจ้งผลการอัปเดต `SPX`, `MSCI_WORLD`, `SETESG`, `USDTHB` และคำนวณคะแนนกองทุนใหม่ทันที)
  - ปุ่มเปิด Dialog **`Import CSV / ตั้งค่าโปรไฟล์`** (แก้ไขรายได้สุทธิ วันเกิดสำหรับคำนวณ RMF อายุ 55 ปี และอัปโหลดไฟล์ CSV ประวัติ NAV)

---

### 2.1 หน้า 1: Tax-Shield Simulator (`/`)
- **แผงปรับค่าแบบ Real-Time (Interactive Controls):**
  - Slider + Numeric Input ปรับงบประมาณลงทุน (`166,098` – `300,000` บาท, ค่าเริ่มต้น `167,098` บาท)
  - Slider ปรับสัดส่วน `Thai ESG %` เทียบ `Foreign RMF %` (ค่าเริ่มต้น `40% : 60%`)
  - ตัวปรับผลตอบแทนคาดหวังก่อนหักค่าธรรมเนียมแยกฝั่ง (`Expected Return Thai ESG` เช่น `3.0%–6.0%` และ `Expected Return Foreign RMF` เช่น `7.0%–10.0%`)
- **KPI Summary Cards (4 ใบด้านบน):**
  1. **ภาษีที่ประหยัดได้ทันที (`TaxSaved`):** แสดงจำนวนเงินบาท + แยกยอดที่ได้เรท 25% และ 20%
  2. **ต้นทุนเงินสดสุทธิจริง (`EffectiveCost`):** เงินลงทุนหักภาษีที่ได้คืน
  3. **เกราะป้องกันการขาดทุน (`TaxCushionPct`):** เช่น `24.97%`
  4. **ผลตอบแทนทบต้นแท้จริง 5 ปี (`EffectiveCagr5Y`):** เทียบกับ `NominalCagr5Y` ปกติ
- **กราฟและตารางจำลอง 5 ปี (Year 0–5):**
  - กราฟเส้น/แท่ง (`MudChart`) เปรียบเทียบ **มูลค่าพอร์ตรวมรายปี** เทียบกับ **เส้นต้นทุนจริงหลังหักภาษี (`EffectiveCost`)**
  - ตารางแจกแจงมูลค่าแยกฝั่ง Thai ESG, Foreign RMF และกำไรสุทธิรวมสิทธิประโยชน์ภาษีรายปี
  - ปุ่ม **"บันทึกแผนงบประมาณนี้"** ลง `TaxProfile`

---

### 2.2 หน้า 2: Fund Screener & Ranking (`/screener`)
- **แถบสถานะค่าเงินด้านบน (`FX Macro Banner`):** แสดงเรท `USD/THB` ล่าสุดเทียบกับ `SMA200` (% อ่อนค่า/แข็งค่า) พร้อมป้ายคำแนะนำกลยุทธ์ค่าเงินปัจจุบัน (`Recommend HEDGED` / `UNHEDGED` / `DYNAMIC`)
- **ตารางเปรียบเทียบกองทุน (`MudTabs`: แท็บ `Thai ESG` และแท็บ `Foreign RMF`):**
  - แสดงคอลัมน์: `FundCode` (พร้อมชื่อ บลจ. และป้ายเตือน `Partial History <3Y` ถ้ามี), `Category`, `FxPolicy`, `TotalFeeDragPct` (แยกรายละเอียด TER กองไทย + Master Fund ใน Tooltip), `MaxDrawdown3Y` เทียบกับ `TaxCushionPct`, `SharpeRatio3Y`, และ **`FinalScore` (0–100)**
  - คลิกที่แถวกองทุนเพื่อเปิด **Score Breakdown Dialog/Drawer**: แสดงกราฟแท่งย่อยที่มาของคะแนนทั้ง 3 หมวด + `RationaleSummary` + กราฟเส้น NAV ย้อนหลังของกองทุนนั้น + ปุ่มแก้ไข `MasterFundTerPct` หรือวัน Cutoff พิเศษ

---

### 2.3 หน้า 3: December Execution Plan (`/execution`)
- **แผงสัญญาณตลาดรายวัน (`Daily Dip Radar`):** การ์ดย่อย 4 ใบแสดง `Close`, `SMA20`, `SMA200`, `RSI14` และป้ายสัญญาณของ `SPX`, `MSCI_WORLD`, `SETESG (TDEX.BK)`, และ `USDTHB`
- **แถบความคืบหน้างบเดือนธันวาคม:** แสดงงบเป้าหมายรวม, ยอดที่ซื้อจริงแล้ว (`Executed`), และงบคงเหลือที่ต้องทยอยซื้อก่อนสิ้นปี
- **ตารางแผนการแบ่งไม้ซื้อ 3–4 ไม้ (`Tranche Schedule Table`):**
  - แสดงวันที่เป้าหมายที่หลบวันหยุดแล้ว, ชื่อกองทุน, จำนวนเงินแนะนำต่อไม้, ป้ายสัญญาณ (`BUY DIP`, `SCHEDULED`, `WAIT`, หรือ **`MANDATORY OVERRIDE`** สีแดงเมื่อใกล้เส้นตาย), และตัวนับถอยหลังสู่วัน `LastTaxEligibleOrderDate` + `CutoffTime`
  - ปุ่ม **"ยืนยันการซื้อจริง (Record Buy)"** ในแต่ละรายการ: เปิด Dialog ให้กรอกวันที่ซื้อจริง ยอดเงินบาท และราคา NAV ตอนจัดสรร (ถ้าทราบแล้ว หรือเว้นไว้กรอกภายหลัง T+2 ได้) → บันทึกเข้า `TaxLot` และคำนวณตารางไม้ที่เหลือใหม่ทันที
  - ปุ่มดาวน์โหลดแผนการซื้อเป็นไฟล์ **Markdown (`.md`)** และ **CSV (`.csv`)**

---

### 2.4 หน้า 4: Tax-Lot Vault & Maturity Calendar (`/vault`)
- **KPI สรุปพอร์ตลดหย่อนสะสม:** ยอดซื้อสะสมปี 2569, สิทธิ์ลดหย่อนภาษีที่ล็อกได้สำเร็จแล้ว (บาท), และวันที่ปลดล็อกขายคืนได้เร็วที่สุด
- **ตารางทะเบียนรายการซื้อจริง (`Executed Tax-Lots`):**
  - แสดง `PurchaseDate`, `FundCode`, `Category`, `AmountThb`, `NavAtPurchase`, `Units`, **`EligibleSellDate`** (แยกป้ายกฎชัดเจน: `5 ปีวันชนวัน` สำหรับ Thai ESG และ `5 ปี + อายุ 55 ปี` สำหรับ RMF), จำนวนวันที่เหลือก่อนขายคืนได้ และปุ่มแก้ไขราคา NAV/หน่วยลงทุนย้อนหลังเมื่อได้รับใบยืนยันจัดสรรจาก บลจ.
- **ปฏิทิน/ไทม์ไลน์ครบกำหนดขายคืนรายปี** และปุ่ม **Export CSV** สำหรับเก็บเป็นหลักฐานยื่นภาษี

---

## 3. เกณฑ์ตรวจรับผลงาน (Acceptance Criteria)

- [ ] โปรเจกต์ `TaxShieldTH.Web` คอมไพล์และรันขึ้นหน้าเว็บสำเร็จด้วย `dotnet run` โดยไม่ต้องตั้งค่า API Key ใดๆ ก่อน
- [ ] ทุกหน้ามี Loading Skeleton / Progress State และ Error Boundary / Snackbar รองรับกรณีอินเทอร์เน็ตขัดข้องตอนกดซิงก์ข้อมูล
- [ ] ทุกหน้าและทุกคอมโพเนนต์ใน `TaxShieldTH.Client` แยกไฟล์ `.razor`, `.razor.cs`, และ `.razor.css` ครบทุกตัว และเรียกใช้ Reusable Shared Components ร่วมกันโดยไม่เขียนโค้ด UI ซ้ำซ้อน
- [ ] C# Attributes ทั้งหมดใน Code-behind และ ViewModels วางอยู่บรรทัดเดียวกับ Property ตรงตามมาตรฐานโค้ดของโปรเจกต์
- [ ] ทดสอบ Flow ครบวงจร: ปรับงบใน Simulator → ดูอันดับกองทุนใน Screener → กดซิงก์สัญญาณตลาดและยืนยันซื้อจริง 1 ไม้ใน Execution Plan → ตรวจสอบรายการและวันครบกำหนด 5 ปีวันชนวันใน Tax-Lot Vault
