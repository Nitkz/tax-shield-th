# Plan P2-01: SEC Tax-Deductible Fund Catalog (`Thai ESG` & `RMF`) & On-Demand Sync

- **อ้างอิง:** `docs/architecture/DATA_SOURCES.md`, `phase02/phase02.md`
- **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.Domain`, `TaxShieldTH.Data`, `TaxShieldTH.DataCollector`, `TaxShieldTH.Tests`

---

## 1. ขยายโมเดลข้อมูลรองรับกองทุนลดหย่อนภาษีทุกนโยบายสินทรัพย์ (`TaxShieldTH.Domain`)

1. **เพิ่ม Enum ประเภทกองทุนลดหย่อนภาษี (`TaxFundType`):**
   - `ThaiESG` (ลดหย่อนสูงสุด 30% ของเงินได้ ไม่เกิน 300,000 บาท — ถือครอง 5 ปีเต็มวันชนวัน)
   - `RMF` (ลดหย่อนสูงสุด 30% ของเงินได้ ไม่เกิน 500,000 บาท เมื่อรวมกองทุนเกษียณ — ถือครอง >= 5 ปี และขายได้เมื่ออายุครบ 55 ปีบริบูรณ์)
2. **เพิ่ม Enum หมวดนโยบายสินทรัพย์ย่อยสำหรับกองลดหย่อนภาษี (`TaxFundAssetPolicy`):**
   - `SovereignAndGovBond` (พันธบัตรรัฐ / ตราสารหนี้ภาครัฐความยั่งยืน)
   - `CorporateAndFixedIncome` (ตลาดเงิน / ตราสารหนี้เอกชนและตราสารหนี้ต่างประเทศ RMF)
   - `ThaiEquityPassive` (ดัชนี SET50 ESG / SETESG)
   - `ThaiEquityActive` (หุ้นไทย ESG / หุ้นไทย RMF บริหารเชิงรุก)
   - `UsEquity` (หุ้นสหรัฐฯ S&P 500 / Nasdaq RMF)
   - `GlobalEquity` (หุ้นโลก MSCI World / ACWI RMF)
   - `TechAndThematic` (หุ้นเทคโนโลยี / AI / Semiconductor / Healthcare RMF)
   - `RegionalAsiaEquity` (หุ้นจีน / เวียดนาม / อินเดีย / ญี่ปุ่น / ยุโรป RMF)
   - `MixedAllocation` (กองทุนผสม หุ้น+ตราสารหนี้ Thai ESG / RMF)
   - `GoldAndAlternative` (ทองคำ RMF / REIT & Infrastructure RMF)
3. **สร้าง Entity `TaxFundCatalogItem` (ทะเบียนกองทุนลดหย่อนภาษีทั้งประเทศ ~400–450 กอง):**
   - `ProjId` (`string`, PK จาก ก.ล.ต. เช่น `M0412_2563`)
   - `FundCode` (`string`, ชื่อย่อกองทุน `proj_abbr_name`)
   - `FundNameTh` (`string`), `FundNameEn` (`string`)
   - `AmcUniqueId` (`string`), `AmcNameTh` (`string`)
   - `TaxType` (`TaxFundType`: `ThaiESG` หรือ `RMF`)
   - `AssetPolicy` (`TaxFundAssetPolicy`)
   - `RegisDate` (`DateOnly?`)
   - `IsInActiveScreener` (`bool` — ระบุว่าถูกดึงเข้าตาราง `FundMaster` หลักหรือยัง)
   - `IsDeepSynced` (`bool`), `LastDeepSyncedAt` (`DateTimeOffset?`)
4. **ขยายฟิลด์ค่าธรรมเนียมและข้อมูลกองทุนหลักบน `FundMaster`:**
   - `TaxType` (`TaxFundType`), `AssetPolicy` (`TaxFundAssetPolicy`)
   - `FrontEndFeeActualPct` (`decimal`, ค่าธรรมเนียมขาซื้อจริง — กองลดหย่อนภาษีส่วนใหญ่ `0.00%` แต่บางกองเก็บ `0.50%–1.50%` ต้องนำมาหักคะแนน!)
   - `SwitchingOutFeeActualPct` (`decimal`, ค่าธรรมเนียมสับเปลี่ยนออกข้าม บลจ.)
   - `FeederMasterFundName` (`string?`, ชื่อกองทุนหลักต่างประเทศ เช่น `iShares Core S&P 500 ETF (IVV)`)

---

## 2. กฎการคัดกรองเฉพาะกองทุนลดหย่อนภาษีจาก SEC Open API (`SecFundApiClient`)

### 2.1 `SyncAllThaiTaxFundsCatalogAsync` (Stage 1 - ~7 วินาที)
1. เรียก `GET /FundFactsheet/fund/amc` ดึงรายชื่อ บลจ. ทั้งหมดในไทย (~25 แห่ง)
2. วนลูปเรียก `GET /FundFactsheet/fund/amc/{unique_id}` ภายใต้ `TokenBucketRateLimiter` (4 req/s)
3. **Strict Tax-Deductible Filter (`TaxFundClassifier`):**
   - กรองเฉพาะ `fund_status == "RG"` (กองทุนที่ยังเปิดดำเนินการอยู่)
   - **ตรวจจับ `ThaiESG`:** รหัสย่อหรือชื่อกองทุนมีคำว่า `THAIESG`, `Thai ESG`, `ไทยเพื่อความยั่งยืน` *(หมายเหตุ: กรองแยกกอง ESG ทั่วไปที่ไม่ได้ขึ้นทะเบียนเป็นกองลดหย่อน `ThaiESG` ออกอย่างชัดเจน)*
   - **ตรวจจับ `RMF`:** รหัสย่อลงท้าย/มีคำว่า `RMF` หรือชื่อไทยมีคำว่า `เพื่อการเลี้ยงชีพ`
   - **ตัดทิ้งอัตโนมัติ:** กองทุนรวมทั่วไปทั้งหมด รวมถึงกอง `LTF` และ `SSF` เดิมที่ไม่สามารถใช้สิทธิ์ซื้อลดหย่อนใหม่ในปีภาษี 2569 ได้
4. จำแนก `TaxFundAssetPolicy` อัตโนมัติจากชื่อโครงการ/รหัสย่อ และทำ Bulk Upsert ลงตาราง `tax_fund_catalog` ใน LiteDB (สร้าง Index บน `FundCode`, `AmcUniqueId`, `TaxType`, `AssetPolicy`)
5. **No Mockup Seed (Real Data Only):**
   - **ห้าม Seed กองทุนจำลองอัตโนมัติ:** ฐานข้อมูลเริ่มต้นจะว่างเปล่า (`0` กองทุน) จนกว่าผู้ใช้จะนำเข้าข้อมูลจริงเอง
   - หากยังไม่ได้ใส่ SEC Open API Key ผู้ใช้สามารถเพิ่มกองทุนจริงผ่าน **Quick Add + นำเข้า CSV ประวัติ NAV** หรือกรอก **SEC Key** (สมัครฟรีที่ `api-portal.sec.or.th`) ผ่านหน้าเว็บเพื่อดึง Catalog และ NAV จริงจาก ก.ล.ต.

### 2.2 `DeepSyncTaxFundAsync(string fundCodeOrProjId)` (Stage 2 - On-Demand)
- เมื่อผู้ใช้เลือกกองทุนลดหย่อนภาษีจาก Explorer มาเปรียบเทียบหรือกดเพิ่มเข้า Screener:
  1. ดึง Factsheet เชิงลึก (`/policy`, `/fee` แยก TER รายปี + Front-end/Switching Fee, `/suitability`)
  2. ซิงก์ `NavRecord` แบบ Incremental เฉพาะช่วงวันที่ยังไม่มีใน LiteDB (ทำงานร่วมกับ `DataValidationService` กรอง Spike > 15% + Forward Fill)
  3. บันทึกและคำนวณคะแนนผ่าน `FundScoringEngine` เก็บเข้า LiteDB ถาวร

### 2.3 Runtime SEC API Key Configuration
- รองรับการกรอก `FactsheetSubscriptionKey` และ `DailyInfoSubscriptionKey` ผ่านหน้าเว็บ (เก็บลง Local Settings ใน LiteDB/ไฟล์ Local ที่อยู่ใน `.gitignore`) เพื่อให้เปิดใช้งานการกวาดกองทุน `Thai ESG` & `RMF` ทั้งประเทศได้ทันทีโดยไม่ต้อง Restart Server
