# Plan P2-03: Tax-Fund Explorer & Head-to-Head Comparator UI (`Thai ESG` & `RMF`)

- **อ้างอิง:** `phase02/phase02.md`, มาตรฐาน Blazor Component Triad (`.razor` + `.razor.cs` + `.razor.css`), `::deep` CSS Isolation และ `gRPC-Web`
- **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.Contracts`, `TaxShieldTH`, `TaxShieldTH.Client`

---

## 1. สัญญา Protobuf ใหม่ (`tax_fund_analyzer.proto`)

เพิ่มบริการ `TaxFundAnalyzerGrpc` สื่อสารผ่าน **gRPC-Web**:
- `SaveSecApiKeys` & `GetTaxCatalogStatus`: บันทึก SEC Subscription Keys ผ่านหน้าเว็บและดูจำนวนกองทุน `Thai ESG` & `RMF` ทั้งหมดในทะเบียน
- `SyncAllThaiTaxFunds`: สั่งกวาดรายชื่อกองทุนลดหย่อนภาษี (`Thai ESG` และ `RMF`) ทั้งหมดจากทุก บลจ. ใน ก.ล.ต.
- `SearchTaxFundCatalog`: ค้นหาและแบ่งหน้า กรองตามคำค้นหา (`Keyword`), บลจ. (`AmcId`), ประเภทสิทธิ์ลดหย่อน (`ทั้งหมด` / `Thai ESG` / `RMF`), และนโยบายสินทรัพย์ (`ตราสารหนี้`, `หุ้นไทย`, `หุ้นสหรัฐฯ`, `หุ้นโลก`, `หุ้นเทค`, `หุ้นเอเชีย`, `กองผสม`, `ทองคำ/REIT`)
- `CompareTaxFunds`: รับรหัสกองทุนลดหย่อนภาษี 2–4 กอง + ช่วงเวลา (`3M`, `6M`, `1Y`, `3Y`) → ทำ On-Demand Deep Sync (หากยังไม่มีข้อมูลเชิงลึก) และคืนค่ากราฟ Normalized Base-100 พร้อมเส้นเกราะภาษี, ตารางเปรียบเทียบ Tax/Risk/Fee 5 ปี, และตาราง Correlation Matrix
- `AddFundToActiveScreener`: นำกองทุน `Thai ESG` หรือ `RMF` ที่สนใจจาก Catalog เข้าสู่ตาราง `FundMaster` ของหน้า **Fund Screener (`/screener`)** และ **December Execution Plan (`/execution`)** ได้ทันที

---

## 2. หน้าจอและ Reusable Components ใหม่ใน `TaxShieldTH.Client`

> **กฎเหล็กตาม `AGENTS.md`:**
> - ทุกหน้าและทุกคอมโพเนนต์ต้องแยก 3 ไฟล์ (`.razor` + `.razor.cs` + `.razor.css`) ห้ามมี `@code` หรือ `<style>` ใน `.razor`
> - หุ้ม MudBlazor root ด้วย HTML `<div class="...-host">` และใช้ `::deep` ใน `.razor.css` เสมอ
> - วาง C# Attributes บนบรรทัดเดียวกับ Property ทุกจุด

### 2.1 Reusable Shared Components เพิ่มเติม (`Components/Shared/`)
1. **`CompareSelectionTray`** (`.razor`, `.cs`, `.css`): แถบลอยด้านล่างแสดงกองทุนลดหย่อนภาษีที่เลือกไว้จับคู่เปรียบเทียบ (2–4 กอง) พร้อมป้ายกำกับ `Thai ESG` / `RMF` และปุ่ม **"เปรียบเทียบเชิงลึก (Compare)"**
2. **`HeadToHeadMetricRow`** (`.razor`, `.cs`, `.css`): แถวตารางเปรียบเทียบที่ไฮไลต์สีเขียวและไอคอนผู้ชนะให้กับกองทุนที่ดีที่สุดในตัวชี้วัดนั้นอัตโนมัติ
3. **`CorrelationHeatmapGrid`** (`.razor`, `.cs`, `.css`): ตารางแสดงค่าสหสัมพันธ์ระหว่าง 2–4 กองทุนลดหย่อนภาษี เพื่อชี้แนะว่าควรเลือกกองชนะกองเดียวหรือถือผสมกัน

### 2.2 หน้าใหม่ที่ 1: All-Thailand Tax-Fund Explorer (`/explorer`)
- **แผงค้นหากองทุนลดหย่อนภาษีทั้งประเทศ:**
  - ช่องค้นหารหัสย่อหรือชื่อกองทุน (เช่น `S&P`, `NASDAQ`, `GOLD`, `INDIA`, `GB`, `THAIESG`, `RMF`)
  - ตัวกรองชิป/Dropdown:
    - **ประเภทสิทธิ์ภาษี:** `ทั้งหมด (Thai ESG + RMF)` | `เฉพาะ Thai ESG (ล็อก 5 ปี)` | `เฉพาะ RMF (เกษียณอายุ 55 ปี)`
    - **บลจ. (AMC):** เลือกกรองเฉพาะ บลจ. ที่เปิดบัญชีไว้แล้วได้
    - **นโยบายสินทรัพย์:** ตราสารหนี้รัฐ, ตราสารหนี้เอกชน, หุ้นไทย, หุ้นสหรัฐฯ, หุ้นโลก, หุ้นเทค, หุ้นเอเชีย, กองผสม, ทองคำ/REIT
  - ปุ่ม **"ซิงก์รายชื่อ Thai ESG & RMF ทั้งประเทศจาก ก.ล.ต."**
- **รายการผลลัพธ์:**
  - ปุ่ม **`+ เทียบกองทุน`** (เพิ่มเข้าถาดเปรียบเทียบ 2–4 กอง)
  - ปุ่ม **`+ เข้าแผนซื้อปี 2569`** (ส่งเข้าตาราง `Fund Screener` และ `December Execution Plan` พร้อมซิงก์ค่าธรรมเนียมและคะแนนทันที)

### 2.3 หน้าใหม่ที่ 2: Tax-Fund Head-to-Head Comparator (`/compare`)
- **แถบเลือกกองทุนลดหย่อนภาษี 2–4 กอง & ช่วงเวลา (`3M` | `6M` | `1Y` | `3Y`)**
- **กราฟปรับฐาน 100 เทียบเส้นต้นทุนหลังหักภาษี (`Normalized Base-100 + Tax Cushion Floor`):** เห็นภาพชัดว่าเงินลงทุน 100 บาทเติบโตเป็นเท่าไร และอยู่ห่างจากจุดคุ้มทุนหลังหักภาษี (เช่น 75 บาท) แค่ไหน
- **ตารางเปรียบเทียบหมัดต่อหมัด 4 มิติ:**
  1. **สิทธิ์ภาษีและระยะเวลาล็อกเงินจริง:** เทียบ `วันขายคืนได้จริง` ตามวันเกิดของผู้ใช้ (`5 ปีวันชนวัน` vs `อายุครบ 55 ปี`)
  2. **ผลตอบแทน & Effective CAGR รวมภาษี:** `3M`, `6M`, `1Y`, `3Y`, `Tax-Adjusted CAGR 5Y`, และ `Final Score`
  3. **ความเสี่ยงเทียบเกราะภาษี:** `Max Drawdown`, `Tax Cushion Safety Margin`, `Recovery Days`, `Volatility`, `Sharpe`, `Sortino`, `Calmar`
  4. **ภาระค่าธรรมเนียมรวม 5 ปีเป็นตัวเงินบาท:** `Front-End`, `Annual TER + Master TER`, `Switching Fee` และ **`ค่าธรรมเนียมรวม 5 ปี (บาท ต่อเงินซื้อลดหย่อน 100,000 บาท)`**
- **ปุ่มส่งผู้ชนะเข้าแผนซื้อ:** กดเลือกกองที่ชนะเข้าสู่หน้า **December Execution Plan** เพื่อแบ่งไม้ซื้อได้ทันที

### 2.4 อัปเดต `DataSyncImportDialog` & `NavMenu`
- เพิ่มแท็บ **"ตั้งค่า SEC Open API Key"** ใน `DataSyncImportDialog` ให้วาง Key บนหน้าเว็บได้ทันที
- เพิ่มเมนู **`Tax-Fund Explorer (ค้นหาทั้งตลาด)`** และ **`Compare Tax Funds (เทียบ 2-4 กอง)`** ใน `NavMenu`
