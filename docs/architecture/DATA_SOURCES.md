# Data Sources & Integration Architecture (`TaxShieldTH`)

เอกสารฉบับนี้อ้างอิงจาก `SYSTEM_SPEC.md` และ `plan/phase01.md` เพื่อกำหนดแหล่งข้อมูลจริง โครงสร้าง Endpoint ข้อจำกัดทางเทคนิค และกลยุทธ์ **Zero-Key Fallback** (ทำงานได้ทันทีแม้ยังไม่มี API Key ของ ก.ล.ต. และ ธปท.)

---

## 1. ภาพรวมกลยุทธ์การดึงข้อมูล (Hybrid Provider Strategy)

เนื่องจากแหล่งข้อมูลทางการของไทย (SEC / BOT) ต้องลงทะเบียนขอ API Key แยกแต่ละบริการ และมีข้อจำกัดเรื่อง Rate Limit ระบบจึงออกแบบผ่าน Interface (`IFundDataProvider`, `IMarketDataProvider`, `IHolidayProvider`) แบ่งเป็น 2 โหมดอัตโนมัติ:

1. **Zero-Key Mode (ค่าเริ่มต้นเมื่อยังไม่มี API Key):**
   - **ข้อมูลกองทุน (`FundMaster`, `NavRecord`):** โหลดจากชุดข้อมูลตั้งต้น (`Seed JSON/CSV`) และรองรับการอัปโหลดไฟล์ CSV/JSON เพิ่มเติมผ่านระบบ Bootstrap Import
   - **ดัชนีตลาด (`SPX`, `MSCI World`, `SETESG Proxy`):** ดึงตรงจาก **Yahoo Finance v8 Chart API** (สำรองด้วย **Stooq CSV**) ฟรี ไม่ต้องใช้ API Key
   - **อัตราแลกเปลี่ยน (`USDTHB`):** ดึงย้อนหลังและรายวันจาก **Frankfurter API (ECB)** หรือ **Yahoo Finance (`THB=X`)** ฟรี ไม่ต้องใช้ API Key
   - **วันหยุดทำการ:** ใช้ปฏิทินวันหยุดไทยใน `holidays-th.json` ร่วมกับ **Nager.Date Public Holiday API** สำหรับวันหยุดสหรัฐฯ/ยุโรป
2. **Authenticated Live Mode (เมื่อตั้งค่า Subscription Key ใน `appsettings.json` หรือ User Secrets):**
   - เปิดใช้งาน `SecFundApiClient` ดึงข้อมูลกองทุนและอัปเดต NAV รายวันอัตโนมัติแบบ Incremental Sync จาก ก.ล.ต.
   - เปิดใช้งาน `BotApiClient` ดึงค่าเงินอ้างอิงประจำวันและวันหยุดสถาบันการเงินไทยอย่างเป็นทางการจาก ธปท.

---

## 2. รายละเอียดแหล่งข้อมูลแยกตามโมเดล

### 2.1 ข้อมูลกองทุนรวมไทย (`FundMaster` & `NavRecord`)

| ข้อมูลในระบบ | แหล่งข้อมูลทางการ (Live Mode) | Endpoint หลัก | แหล่งข้อมูลสำรอง (Zero-Key Mode) | หมายเหตุ & ข้อจำกัด |
| :--- | :--- | :--- | :--- | :--- |
| รหัส บลจ. และรหัสโครงการ (`proj_id`) | **SEC Fund Factsheet API** | `GET https://api.sec.or.th/FundFactsheet/fund/amc`<br>`GET https://api.sec.or.th/FundFactsheet/fund/amc/{unique_id}` | `seed/funds-master.json` | ต้องแปลง `FundCode` (เช่น ชื่อย่อกองทุน/Share Class) ให้เป็น `proj_id` (เช่น `M0000_2566`) ก่อนเรียก Endpoint อื่น |
| นโยบายลงทุน, ความเสี่ยง (`RiskLevel`), นโยบายค่าเงิน (`FxPolicy`) | **SEC Fund Factsheet API** | `GET https://api.sec.or.th/FundFactsheet/fund/{proj_id}/policy`<br>`GET https://api.sec.or.th/FundFactsheet/fund/{proj_id}/suitability` | `seed/funds-master.json` | Header: `Ocp-Apim-Subscription-Key: {FactsheetKey}` |
| ค่าธรรมเนียมกองไทย (`TerPct`) | **SEC Fund Factsheet API** | `GET https://api.sec.or.th/FundFactsheet/fund/{proj_id}/fee` | `seed/funds-master.json` | ใช้ค่า Actual Total Fee (% ต่อปีของ NAV) |
| ค่าธรรมเนียมกองทุนหลักต่างประเทศ (`MasterFundTerPct`) | **Config / Seed Override** | ไม่มีฟิลด์ตรงใน SEC API (มักอยู่ในหมายเหตุ PDF Factsheet) | `seed/funds-master.json` | ต้องเปิดให้กำหนดใน `FundMaster` โดยตรง (เช่น `IVV = 0.03%`, `URTH = 0.24%`) |
| เวลาปิดรับคำสั่งซื้อ (`CutoffTime`) & วันรับเงิน/จัดสรร (`SettlementDays`) | **SEC Fund Factsheet API** + Override Config | `GET https://api.sec.or.th/FundFactsheet/fund/{proj_id}/buy_and_hold_period` | `seed/funds-master.json` | ช่วงปลายเดือน ธ.ค. บาง บลจ. อาจปรับเวลา Cutoff เฉพาะกิจ จึงควรให้ Local Config Override ค่า API ได้ |
| ราคา NAV รายวัน (`NavRecord`) | **SEC Fund Daily Info API** | `GET https://api.sec.or.th/FundDailyInfo/{proj_id}/dailynav/{yyyy-MM-dd}` | `seed/nav-history/*.csv` + CSV Importer | **สำคัญ:** ดึงได้ทีละ 1 วันต่อ 1 กองทุน และจำกัด ~5 req/sec ห้ามยิงย้อนหลัง 3 ปีรวดเดียวทุกครั้ง ต้องทำ **LiteDB Incremental Sync** เท่านั้น |

> **ข้อควรระวังสำหรับกองทุน Thai ESG:**
> กองทุน Thai ESG ชุดแรกจัดตั้งเมื่อเดือน **ธันวาคม 2566** (มีประวัติ ~3 ปีในเดือนธันวาคม 2569) และกองทุน Thai ESG กลุ่มตราสารหนี้ความยั่งยืนรุ่นใหม่จัดตั้งช่วง **ครึ่งหลังปี 2567** (~2 ปี) ดังนั้น `QuantMetricsCalculator` ต้องรองรับการคำนวณจากจำนวนวันทำการที่มีอยู่จริง (พร้อมติด Flag แจ้งเตือนเมื่อข้อมูลน้อยกว่า 3 ปีเต็ม)

---

### 2.2 ดัชนีตลาดอ้างอิงและอัตราแลกเปลี่ยน (`MarketIndicator`)

ใช้สำหรับคำนวณ `SMA20`, `SMA200`, และ `RSI14` ย้อนหลังอย่างน้อย 250–300 วันทำการ เพื่อประเมินสัญญาณเข้าซื้อ (`DipSignalEvaluator`) และคำแนะนำค่าเงิน (`FxRecommendation`)

| Symbol ในระบบ | แหล่งข้อมูลหลัก (Zero-Key ใช้ได้ทันที) | Ticker / URL รูปแบบการดึง | แหล่งข้อมูลทางเลือก / สำรอง | เหตุผลการเลือกใช้ |
| :--- | :--- | :--- | :--- | :--- |
| **`SPX`**<br>(S&P 500) | **Yahoo Finance Chart API** | Ticker: `^GSPC`<br>`https://query1.finance.yahoo.com/v8/finance/chart/%5EGSPC?interval=1d&range=5y` | **Stooq CSV:** `https://stooq.com/q/d/l/?s=^spx&i=d` | ดึง OHLC รายวันย้อนหลัง 5 ปีได้ใน 1 HTTP Request ไม่ต้องใช้ API Key |
| **`MSCI_WORLD`**<br>(MSCI World) | **Yahoo Finance Chart API** (ผ่าน ETF Proxy) | Ticker: `URTH` (iShares MSCI World ETF)<br>`.../v8/finance/chart/URTH?interval=1d&range=5y` | **Stooq CSV:** `https://stooq.com/q/d/l/?s=urth.us&i=d` | ดัชนีดิบของ MSCI ไม่เปิดฟรีสาธารณะ `URTH` มีทิศทางราคาสำหรับคำนวณ `SMA20`/`SMA200`/`RSI14` สอดคล้องกับดัชนีอ้างอิง |
| **`SETESG`**<br>(หุ้นไทยยั่งยืน) | **Tier 1 (แนะนำเริ่มต้น - ทดสอบจริงผ่านแล้ว): Yahoo Finance ETF `TDEX.BK`** (ThaiDEX SET50 ETF หรือ `BMSCITH.BK`)<br>**Tier 2 (เมื่อมี SEC Key):** NAV กองทุนดัชนี Passive SETESG | Tier 1: `.../v8/finance/chart/TDEX.BK?interval=1d&range=5y`<br>Tier 2: ใช้ `NavRecord` ของกอง Passive SETESG ในระบบ | สำรองด้วย `BMSCITH.BK` หรือนำเข้าไฟล์ CSV ดัชนี `SETESG` จากหน้าเว็บตลาดหลักทรัพย์ฯ (SET) | จากผลทดสอบ PoC จริง: Yahoo ปิดข้อมูลดัชนีดิบ `^SET.BK` และไม่มี `SETESG` แต่เปิดให้ดึง ETF หุ้นใหญ่ไทย **`TDEX.BK`** (สกุลเงินบาท วันทำการตรงตลาดหุ้นไทย 100%, Correlation > 0.95 กับ SETESG) ได้ครบถ้วนโดยไม่ต้องใช้ Key |
| **`USDTHB`**<br>(ค่าเงินบาท/ดอลลาร์) | **Frankfurter API (ECB)** หรือ **Yahoo Finance** | Frankfurter: `https://api.frankfurter.dev/v1/{start_date}..?base=USD&symbols=THB`<br>Yahoo: Ticker `THB=X` | **BOT Open API (ทางการ):**<br>`GET https://gateway.api.bot.or.th/Stat-ReferenceRate/v2` | ใช้ Frankfurter / Yahoo ดึงกราฟย้อนหลัง 2 ปีเพื่อหา `SMA200` ได้ใน 1 Request และเสริมด้วยเรทอ้างอิงประจำวันจาก ธปท. เมื่อใส่ BOT Key |

---

### 2.3 ปฏิทินวันหยุดทำการ (`HolidayCalendar`)

ใช้ใน `TranchePlannerService` และ `CutoffAndMaturityService` เพื่อเลี่ยงวันหยุดธนาคารไทย วันหยุดตลาดสหรัฐฯ/ยุโรป และวันหยุดเฉพาะของกองทุนต่างประเทศในช่วงเดือนธันวาคม

| ประเภทวันหยุด | แหล่งข้อมูลหลัก | Endpoint / ไฟล์ข้อมูล | หมายเหตุการใช้งาน |
| :--- | :--- | :--- | :--- |
| **วันหยุดสถาบันการเงินไทย** | **JSON Static Seed** + **BOT Open API** (เมื่อมี Key) | `seed/holidays-th-2026.json`<br>BOT API: `GET https://gateway.api.bot.or.th/financial-institutions-holidays` | เดือน ธ.ค. ไทยมีวันหยุดสำคัญ (เช่น 5 ธ.ค., 10 ธ.ค., 31 ธ.ค.) เก็บเป็น JSON ประจำปีไว้เป็น Fallback เสมอ |
| **วันหยุดตลาดต่างประเทศ (US / EU)** | **Nager.Date Public API** (ฟรี ไม่ใช้ Key) + กฎตลาดหลักทรัพย์ | `GET https://date.nager.at/api/v3/PublicHolidays/{Year}/US`<br>(รวมถึง `LU`, `IE`, `GB` ตามประเทศกองทุนหลัก) | กองทุน RMF ต่างประเทศมักติดวันหยุด Christmas Eve / Christmas / Boxing Day (24–26 ธ.ค.) ทำให้คำสั่งซื้อปลายปีถูกเลื่อนไปปีถัดไปได้หากไม่เผื่อ T+x |
| **วันหยุดซื้อขายเฉพาะกองทุน (Feeder Fund Holiday)** | **Local Config Override** | `seed/fund-december-cutoffs.json` | ระบุ `LastTaxEligibleOrderDate` ของปีภาษี 2569 รายกองทุนให้แก้ไขได้จากประกาศจริงของ บลจ. |

---

## 3. ขั้นตอนการสมัครขอ API Key ฟรี (สำหรับเปิดโหมด Live ในภายหลัง)

เมื่อต้องการเชื่อมต่อข้อมูลตรงจากหน่วยงานรัฐ สามารถสมัครฟรีและนำ Key มาใส่ใน `appsettings.Development.json` หรือ `.NET User Secrets`:

### 3.1 สำนักงาน ก.ล.ต. (SEC Open API)
1. สมัครสมาชิกและเข้าสู่ระบบที่ https://secopendata.sec.or.th/sec-open-apis (พอร์ทัล SEC Open Data เวอร์ชันใหม่ แทน `api-portal.sec.or.th` เดิม)
2. ไปที่เมนู **Products** แล้วกด Subscribe **2 รายการแยกกัน**:
   - **Fund Factsheet API** → นำ Primary Key มาใส่ใน `DataSources:SecApi:FactsheetSubscriptionKey`
   - **Fund Daily Info API** → นำ Primary Key มาใส่ใน `DataSources:SecApi:DailyInfoSubscriptionKey`
3. แนบใน HTTP Request Header ชื่อ `Ocp-Apim-Subscription-Key`

### 3.2 ธนาคารแห่งประเทศไทย (BOT Open API)
1. สมัครสมาชิกที่ https://portal.api.bot.or.th
2. สร้าง Application และกด Subscribe บริการ:
   - **Weighted-average Interbank Exchange Rate - THB / USD** (`/Stat-ReferenceRate/v2`)
   - **Financial Institutions' Holidays** (`/financial-institutions-holidays`)
3. นำ API Key (Client ID / Token ตามที่ระบุใน Portal) มาใส่ใน `DataSources:BotApi:ApiKey` (ส่งผ่าน Header `Authorization`)

---

## 4. โครงสร้าง `appsettings.json` ที่แนะนำสำหรับ DataCollector

```json
{
  "DataSources": {
    "UseSeedFallbackWhenNoKey": true,
    "CacheRefreshHours": 12,
    "SecApi": {
      "PortalUrl": "https://secopendata.sec.or.th/sec-open-apis",
      "BaseUrl": "https://api.sec.or.th",
      "FactsheetSubscriptionKey": "",
      "DailyInfoSubscriptionKey": "",
      "MaxRequestsPerSecond": 4
    },
    "BotApi": {
      "BaseUrl": "https://gateway.api.bot.or.th",
      "ApiKey": ""
    },
    "MarketData": {
      "YahooChartBaseUrl": "https://query1.finance.yahoo.com/v8/finance/chart",
      "FrankfurterBaseUrl": "https://api.frankfurter.dev/v1",
      "NagerHolidayBaseUrl": "https://date.nager.at/api/v3",
      "Symbols": {
        "SPX": "^GSPC",
        "MSCI_WORLD": "URTH",
        "SETESG": "TDEX.BK",
        "USDTHB": "THB=X"
      }
    }
  }
}
```
