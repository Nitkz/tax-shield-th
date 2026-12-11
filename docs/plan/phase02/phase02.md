# Phase 02 Master Plan: All-Thailand Tax-Deductible Fund Explorer & Comparator (`Thai ESG` & `RMF`)

ต่อยอดจากระบบ `TaxShieldTH` (Phase 01) เพื่อขยายฐานข้อมูลจาก 8 กองทุนตั้งต้น สู่ **ระบบสำรวจและวิเคราะห์เปรียบเทียบ "กองทุนลดหย่อนภาษีทั้งหมดในประเทศไทย" (`Thai ESG` และ `RMF` ทุก บลจ. รวม ~400–450 กองทุน)** โดยเชื่อมต่อกับ **SEC Open API** เต็มรูปแบบ รองรับการนำเข้า CSV และระบบจับคู่เปรียบเทียบเชิงลึก **2–4 กองทุน (Tax-Fund Head-to-Head Comparator)**

> **ขอบเขตชัดเจน (Tax-Deductible Only):** ระบบจะคัดกรองและวิเคราะห์**เฉพาะกองทุนที่ได้สิทธิ์ลดหย่อนภาษีปีปัจจุบัน (`Thai ESG` และ `RMF`)** เท่านั้น ไม่นำกองทุนรวมทั่วไปที่ไม่มีสิทธิ์ลดหย่อนภาษีเข้ามาปะปน เพื่อให้การทำฐานข้อมูลเร็วขึ้นเกือบ 7 เท่า และทุกตัวชี้วัดผูกกับเกราะภาษี (`Tax Cushion`) และเงื่อนไขการถือครอง (`5 ปีวันชนวัน` vs `อายุ 55 ปี`) ได้ 100%

---

## 1. สารบัญแผนงานย่อย (Phase 02 Modular Plans)

| ลำดับ | ไฟล์แผนงาน | โมดูลที่รับผิดชอบ | เป้าหมายหลัก |
| :---: | :--- | :--- | :--- |
| **P2-01** | [01-sec-market-catalog-sync.md](./01-sec-market-catalog-sync.md) | `TaxShieldTH.Domain`<br>`TaxShieldTH.Data`<br>`TaxShieldTH.DataCollector` | กวาดรายชื่อกองทุนจากทุก บลจ. ใน ก.ล.ต. แล้วกรองเฉพาะ **`Thai ESG` และ `RMF` ที่ยังเปิดขายอยู่ (~400–450 กอง)** + ระบบ On-Demand Factsheet & NAV Sync + ตั้งค่า SEC Key ผ่านหน้าเว็บ |
| **P2-02** | [02-general-fund-comparison-engine.md](./02-general-fund-comparison-engine.md) | `TaxShieldTH.Services` | เครื่องมือคำนวณเปรียบเทียบกองทุนลดหย่อนภาษี 2–4 กอง (Normalized Base-100, Tax-Adjusted Effective CAGR, Tax Cushion Safety Margin, Sharpe/Sortino/Calmar, 5-Year Fee Drag และ Correlation) |
| **P2-03** | [03-explorer-comparator-ui.md](./03-explorer-comparator-ui.md) | `TaxShieldTH.Contracts`<br>`TaxShieldTH`<br>`TaxShieldTH.Client` | หน้าจอ **Tax-Fund Explorer (`/explorer`)** ค้นหากองทุน `Thai ESG` & `RMF` ทั้งประเทศ, ถาดเลือกจับคู่เปรียบเทียบ, และหน้า **Head-to-Head Comparator (`/compare`)** แยก `.razor`/`.cs`/`.css` 100% |

---

## 2. สถาปัตยกรรมดึงข้อมูลกองทุนลดหย่อนภาษีทั้งประเทศ (2-Stage Tax-Fund Sync)

การจำกัดขอบเขตเฉพาะกองทุนลดหย่อนภาษี (`Thai ESG` + `RMF`) ลดจำนวนกองทุนจาก ~3,000 กอง เหลือเพียง **~400–450 กองทุนที่มีคุณภาพและตรงเป้าหมาย** ทำให้ซิงก์เร็วและแม่นยำมาก:

```mermaid
flowchart LR
    SEC["SEC Open API<br/>(api.sec.or.th)"]
    S1["Stage 1: Tax-Fund Sweep (~7s)<br/>กวาด 25 บลจ. -> กรองเฉพาะ Thai ESG & RMF<br/>(~450 กองทุน) ลง LiteDB (tax_fund_catalog)"]
    UI["Tax-Fund Explorer (/explorer)<br/>ค้นหาตาม บลจ. / นโยบายสินทรัพย์<br/>(ตราสารหนี้, หุ้นไทย, US, โลก, เทค, ทอง, REIT)"]
    S2["Stage 2: On-Demand Deep Sync<br/>เมื่อเลือกเทียบ 2-4 กอง หรือเพิ่มเข้า Screener<br/>ดึง Fee + FX + Risk + NAV ย้อนหลัง<br/>แล้ว Cache ลง LiteDB ถาวร"]
    CMP["Tax-Fund Comparator (/compare)<br/>กราฟ Base-100 + Tax Cushion Safety<br/>เทียบเงื่อนไขล็อกเงิน 5 ปี vs อายุ 55 ปี"]

    SEC --> S1 --> UI --> S2 --> CMP
```

### ข้อได้เปรียบของการโฟกัสเฉพาะกองทุนลดหย่อนภาษี
1. **กวาดครบทุกกองลดหย่อนในไทยภายใน ~7 วินาที:** ดึงรายชื่อทุก บลจ. แล้วกรองเฉพาะ `ThaiESG` และ `RMF` ที่สถานะ `"RG"` (เปิดขายปกติ) ตัดกองทุนทั่วไปและกองเก่าที่ปิดขายแล้ว (เช่น LTF/SSF ที่หมดสิทธิซื้อลดหย่อนปี 2569) ออกอัตโนมัติ
2. **ครอบคลุมทุกสินทรัพย์ภายใต้ร่ม RMF & Thai ESG:** แม้จะจำกัดเฉพาะกองลดหย่อนภาษี แต่นักลงทุนยังกระจายสินทรัพย์ได้ครบทั้ง **พันธบัตร/ตราสารหนี้, หุ้นไทย ESG, หุ้นสหรัฐฯ (S&P500/Nasdaq), หุ้นโลก, หุ้นเทค/AI, หุ้นเอเชีย (จีน/เวียดนาม/อินเดีย/ญี่ปุ่น), กองทุนผสม, ทองคำ RMF และ REIT RMF**
3. **เชื่อมเข้าแผนซื้อเดือนธันวาคมไร้รอยต่อ:** กองทุนที่ชนะการเปรียบเทียบในหน้า `/compare` สามารถกดปุ่มเดียวส่งเข้า **Tax-Shield Screener (`/screener`)** และ **December Execution Plan (`/execution`)** เพื่อแบ่งไม้ซื้อจริงและบันทึกเข้า `Tax-Lot Vault` ได้ทันที
