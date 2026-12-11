# Plan 03: Quantitative & Tax-Shield Scoring Engine

- **อ้างอิง:** `SYSTEM_SPEC.md` (หัวข้อ 5.1, 5.2), โมเดลจาก `01-core-domain-litedb.md`
- **บทบาท:** Quantitative Developer
- **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.Services` (โฟลเดอร์ `Scoring/`), `TaxShieldTH.Tests`

---

## 1. เป้าหมายและสิ่งที่ปรับปรุงจากแผนเดิม

1. **นิยามสูตรคะแนนแบบ Continuous Linear Scaling (0–100) ให้ไม่กำกวม:** แทนที่จะให้คะแนนแบบผ่าน/ตกหยาบๆ กำหนดช่วงคะแนนสูงสุด–ต่ำสุด (Clamped Linear Interpolation) ชัดเจนสำหรับแต่ละหมวดหมู่กองทุน เพื่อให้จัดอันดับเปรียบเทียบกองทุนที่สูสีกันได้อย่างเป็นธรรม
2. **แยกการจำลองพอร์ต 5 ปีแบบ Blended Net-of-Fee:** ใน `TaxShieldCalculator` รองรับอัตราผลตอบแทนคาดหวังแยกกันระหว่างฝั่ง **Thai ESG** (เช่น ตราสารหนี้ 2.5%–3.5% หรือหุ้นไทย 5%–7%) และฝั่ง **Foreign RMF** (เช่น หุ้นโลก/สหรัฐฯ 8%–10%) หักด้วยค่าธรรมเนียมรวมจริง (`TotalFeeDragPct = TerPct + MasterFundTerPct`) พร้อมตารางเปรียบเทียบกับ **"พอร์ตลงทุนปกติที่ไม่ได้ลดหย่อนภาษี"** เพื่อโชว์พลังของ Tax Cushion ให้เห็นชัดเจน
3. **รองรับข้อมูล NAV ไม่ครบ 3 ปีอย่างปลอดภัย (`Partial History Handling`):** กองทุน Thai ESG รุ่นใหม่บางกองมีอายุ 1.5–2.5 ปี ระบบจะคำนวณ Annualized Return, Volatility, Sharpe และ Max Drawdown จากช่วงที่มีจริง (กำหนดขั้นต่ำ `120` วันทำการ) พร้อมบันทึก `IsPartialHistory = true` และแจ้งใน `RationaleSummary` แทนการเกิด Error หรือคืนค่า 0
4. **Pure Deterministic Design:** ทุกคลาสคำนวณเป็น Pure Service รับข้อมูลเข้าทางพารามิเตอร์ ไม่มี Side Effect ไม่ขึ้นกับเวลาเครื่อง (`DateTime.Now`) ทดสอบด้วย xUnit ได้ 100%

---

## 2. รายละเอียดงานที่ต้องทำ

### 2.1 `TaxShieldCalculator` (คำนวณสิทธิประโยชน์ทางภาษีและจำลองพอร์ต 5 ปี)
1. **สูตรภาษีประหยัดได้ (`TaxShieldSummary`):**
   - `BasePortion = Math.Min(budget, profile.BaseBracketCap)` (ค่าเริ่มต้นเพดานขั้น 25% = `166,098` บาท)
   - `OverflowPortion = Math.Max(0m, budget - profile.BaseBracketCap)`
   - `TaxSaved = (BasePortion * profile.BaseBracketRate) + (OverflowPortion * profile.OverflowBracketRate)`
   - `EffectiveCost = budget - TaxSaved`
   - `TaxCushionPct = budget > 0 ? (TaxSaved / budget) * 100m : 0m`
   - **ตรวจสอบเพดานสิทธิ์ตามกฎหมาย (Guardrail Warning):** แจ้งเตือนหากยอดจัดสรร Thai ESG เกิน 300,000 บาท (หรือเกิน 30% ของเงินได้) หรือ RMF เกิน 500,000 บาท
2. **ตารางจำลองมูลค่าพอร์ตรายปี (ปีที่ 0 ถึงปีที่ 5 - `YearlyProjectionRow`):**
   - แบ่งเงินต้นเป็น `EsgBudget = budget * (esgSharePct / 100m)` และ `RmfBudget = budget - EsgBudget`
   - คำนวณมูลค่าทบต้นสุทธิหลังหักค่าธรรมเนียมแต่ละฝั่งในปีที่ `t = 0..5`:
     - `EsgValue(t) = EsgBudget * (1 + esgNetReturn)^t`
     - `RmfValue(t) = RmfBudget * (1 + rmfNetReturn)^t`
     - `TotalPortfolioValue(t) = EsgValue(t) + RmfValue(t)`
   - คำนวณผลตอบแทนทบต้นที่แท้จริงเทียบต้นทุนหลังหักภาษี:
     - `EffectiveCagr5Y = (((double)(TotalPortfolioValue(5) / EffectiveCost))^(1.0 / 5.0) - 1.0) * 100`
     - คำนวณ `NominalCagr5Y` (กรณีไม่คิดส่วนลดภาษี) คู่กันเพื่อใช้แสดงกราฟเปรียบเทียบบนหน้า Simulator

### 2.2 `QuantMetricsCalculator` (คำนวณสถิติความเสี่ยงและผลตอบแทนจาก `NavRecord`)
รับรายการ `IReadOnlyList<NavRecord>` เรียงตามวันที่ย้อนหลังสูงสุด 3 ปี (~756 วันทำการ):
1. **Validation & Partial History:**
   - หากมีข้อมูลน้อยกว่า `30` วันทำการ ให้คืนสถานะ `InsufficientData`
   - หากมีข้อมูลระหว่าง `30` ถึง `700` วันทำการ ให้ตั้งค่า `IsPartialHistory = true` และคำนวณปรับต่อปีตามสัดส่วนวันจริง (`years = tradingDays / 252.0` หรือ `(lastDate.DayNumber - firstDate.DayNumber) / 365.25`)
2. **ตัวชี้วัดหลัก:**
   - `MaxDrawdown3Y` (% ติดลบหรือค่าสัมบูรณ์ระบุหน่วยชัดเจน แนะนำเก็บเป็นค่าบวกของขนาดการย่อตัวสูงสุด เช่น `8.50m` แปลว่าย่อสูงสุด `-8.50%`): คำนวณ Peak-to-Trough สูงสุดตลอดช่วงเวลา
   - `AnnualizedReturn3Y` (% ต่อปี): `((EndNav / StartNav)^(1 / years) - 1) * 100`
   - `Volatility3Y` (% ต่อปี): ส่วนเบี่ยงเบนมาตรฐานของ Daily Return คูณ `Sqrt(252) * 100`
   - `SharpeRatio3Y`: `(AnnualizedReturn3Y - riskFreeRatePct) / Volatility3Y` (ค่าเริ่มต้น `riskFreeRatePct = 2.25m` ปรับค่าได้ และป้องกันกรณี `Volatility3Y == 0`)

### 2.3 `FundScoringEngine` (ให้คะแนน 0–100 แยกตามกลุ่มกองทุน + `FxRecommendation`)

#### กฎที่ 1: กลุ่ม **Thai ESG** (น้ำหนักรวม 100 คะแนน: เน้นรักษาเงินต้น + เก็บส่วนลดภาษี 25%)
1. **Low Fee Score (เต็ม 30 คะแนน):**
   - `ThaiESG_Bond`: ได้เต็ม `30` เมื่อ `TotalFee <= 0.35%`, ลดลงแบบเส้นตรงจนเหลือ `0` เมื่อ `TotalFee >= 1.00%`
   - `ThaiESG_Equity`: ได้เต็ม `30` เมื่อ `TotalFee <= 0.65%`, ลดลงแบบเส้นตรงจนเหลือ `0` เมื่อ `TotalFee >= 1.80%`
2. **Drawdown Safety vs Tax Cushion (เต็ม 40 คะแนน):**
   - คำนวณส่วนต่างความปลอดภัย `SafetyMargin = TaxCushionPct - MaxDrawdown3Y` (เช่น Cushion `24.97%` ลบ MDD `4.0%` = `+20.97%`)
   - ได้เต็ม `40` เมื่อ `SafetyMargin >= 10.0%` (即 Max Drawdown ต่ำกว่า Tax Cushion เกิน 10% ตาม `SYSTEM_SPEC.md`)
   - ลดลงแบบเส้นตรงเหลือ `20` เมื่อ `SafetyMargin == 0%` (จุดคุ้มทุนภาษีพอดี) และลดลงจนเหลือ `0` เมื่อ `SafetyMargin <= -15.0%`
3. **Risk-Adjusted Return / Sharpe Ratio 3Y (เต็ม 30 คะแนน):**
   - แปลง `SharpeRatio3Y` ในช่วง `[-0.5, +1.5]` แบบเส้นตรงเป็นคะแนน `[0, 30]`

#### กฎที่ 2: กลุ่ม **Foreign RMF** (น้ำหนักรวม 100 คะแนน: เน้นเติบโตระยะยาว + ต้นทุนแฝงต่ำ + จังหวะค่าเงิน)
1. **Total Fee Drag Score (เต็ม 35 คะแนน):**
   - ใช้ `TotalFeeDragPct = TerPct + MasterFundTerPct`
   - ได้เต็ม `35` เมื่อ `TotalFeeDragPct <= 0.75%`, ลดลงแบบเส้นตรงจนเหลือ `0` เมื่อ `TotalFeeDragPct >= 2.25%`
2. **Sharpe Ratio & Return Efficiency Score (เต็ม 40 คะแนน):**
   - แปลง `SharpeRatio3Y` ในช่วง `[-0.25, +1.50]` เป็นคะแนน `[0, 40]`
3. **FX Signal Alignment Bonus (เต็ม 25 คะแนน):**
   - คำนวณส่วนต่างค่าเงินบาท `FxDeviationPct = ((UsdThbClose - UsdThbSma200) / UsdThbSma200) * 100`
   - **กรณีบาทอ่อนกว่า SMA200 ชัดเจน (`FxDeviationPct > +1.5%`):** แนะนำ `"Hedged"` → กอง `Hedged` ได้ `25` คะแนน, `Dynamic` ได้ `18` คะแนน, `Unhedged` ได้ `8` คะแนน
   - **กรณีบาทแข็งกว่า SMA200 ชัดเจน (`FxDeviationPct < -1.5%`):** แนะนำ `"Unhedged"` → กอง `Unhedged` ได้ `25` คะแนน, `Dynamic` ได้ `18` คะแนน, `Hedged` ได้ `10` คะแนน
   - **กรณีเคลื่อนไหวใกล้ SMA200 (`-1.5% ถึง +1.5%`):** แนะนำ `"Dynamic / Split 50:50"` → กอง `Dynamic` ได้ `25` คะแนน, `Hedged` และ `Unhedged` ได้ `20` คะแนนเท่ากัน

> **การสร้างคำอธิบาย (`RationaleSummary`):** สร้างข้อความสรุปสั้นๆ อ่านเข้าใจง่ายสำหรับแสดงบน Dashboard เช่น *"ค่าธรรมเนียมรวมต่ำ (0.83%), Sharpe 3 ปีแข็งแกร่ง (1.12), ได้โบนัส FX เนื่องจากบาทอ่อนกว่า SMA200 (+3.15%) จึงเหมาะกับกอง Hedged"*

---

## 3. เกณฑ์ตรวจรับผลงาน (Acceptance Criteria)

- [ ] เขียน xUnit Tests ครอบคลุมทุกกรณีขอบ (Edge Cases):
  - งบประมาณพอดีเพดาน `166,098` บาท (`TaxSaved = 41,524.50`, `TaxCushionPct = 25.00%`)
  - งบประมาณเกินเพดาน เช่น `167,098` บาท และ `200,000` บาท (คิด 25% เฉพาะก้อนแรก + 20% สำหรับส่วนเกิน)
  - กองทุนที่ NAV นิ่งสนิทหรือผันผวนต่ำมาก (ไม่เกิด `DivideByZeroException`)
  - กองทุน Thai ESG ที่ข้อมูล NAV มีเพียง 1.8 ปี (`IsPartialHistory == true` และคำนวณต่อปีตามวันจริงได้ถูกต้อง)
  - ทดสอบคะแนน FX Bonus ทั้ง 3 สภาวะค่าเงินบาท (อ่อนค่า, แข็งค่า, ทรงตัวใกล้ SMA200)
