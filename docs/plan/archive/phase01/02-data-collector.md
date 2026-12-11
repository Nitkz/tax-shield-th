# Plan 02: Hybrid Data Collector & Market Feeds

- **อ้างอิง:** `SYSTEM_SPEC.md` (หัวข้อ 2, 3), `DATA_SOURCES.md`, ต้นแบบที่พิสูจน์แล้วใน `poc/DataSourcePoC`
- **บทบาท:** Backend Integration Engineer
- **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.DataCollector`, `TaxShieldTH.Tests`

---

## 1. เป้าหมายและสิ่งที่ปรับปรุงจากแผนเดิม

จากการวิจัยและรัน PoC จริง เราปรับปรุงโมดูล Data Collector ให้แข็งแกร่งขึ้นใน 4 ประเด็นหลัก:
1. **Zero-Key Fallback อัตโนมัติ:** หากผู้ใช้ยังไม่ได้ใส่ `FactsheetSubscriptionKey` / `DailyInfoSubscriptionKey` ของ ก.ล.ต. หรือ `ApiKey` ของ ธปท. ระบบจะไม่พัง แต่สลับไปใช้ **Free Keyless Feeds** (Yahoo Finance + Stooq + Frankfurter ECB + Nager.Date) ร่วมกับ **CSV/JSON Importer** สำหรับข้อมูลกองทุนไทยทันที
2. **ใช้ Ticker ที่ผ่านการพิสูจน์จริงแล้ว:**
   - `SPX` → Yahoo `^GSPC` (สำรอง Stooq `^spx`)
   - `MSCI_WORLD` → Yahoo `URTH` (สำรอง Stooq `urth.us`)
   - `SETESG` → Yahoo **`TDEX.BK`** (สำรอง `BMSCITH.BK` / `thd.us` หรือสลับใช้ NAV กองทุนดัชนี SETESG เมื่อเปิดโหมด SEC API — **ห้ามใช้ `^SET.BK`** เพราะ Yahoo ส่งค่าว่าง)
   - `USDTHB` → **Frankfurter ECB API** (`api.frankfurter.dev`) ดึงกราฟย้อนหลัง + Cross-check กับ Yahoo `THB=X` (และเสริมด้วย **BOT Reference Rate API** เมื่อตั้งค่า Key)
3. **แก้คอขวด SEC Daily NAV API (Incremental Sync + Rate Limiter):** เนื่องจาก Endpoint `/FundDailyInfo/{proj_id}/dailynav/{yyyy-MM-dd}` ดึงได้ทีละวันต่อกองทุน ระบบจะเช็ก `GetLatestDateAsync(fundCode)` ใน LiteDB ก่อนเสมอ แล้วดึงเฉพาะวันทำการที่ขาดหายไปภายใต้ `TokenBucketRateLimiter` (ไม่เกิน 4 req/sec)
4. **เพิ่ม `CsvNavImportService`:** เปิดช่องให้นำเข้าไฟล์ประวัติ NAV รูปแบบ CSV (`Date,Nav` หรือ `FundCode,Date,Nav`) เข้าสู่ LiteDB ได้โดยตรง แก้ปัญหา Cold Start ย้อนหลัง 3 ปีได้ในเสี้ยววินาที

---

## 2. รายละเอียดงานที่ต้องทำ

### 2.1 Configuration Options (`DataSourcesOptions`)
สร้าง Strongly-Typed Options ผูกกับ Section `"DataSources"` ใน `appsettings.json`:
- `UseSeedFallbackWhenNoKey` (`bool`), `CacheRefreshHours` (`int`, ค่าเริ่มต้น `12`)
- `SecApiOptions`: `BaseUrl`, `FactsheetSubscriptionKey`, `DailyInfoSubscriptionKey`, `MaxRequestsPerSecond` (`4`)
- `BotApiOptions`: `BaseUrl`, `ApiKey`
- `MarketDataOptions`: URLs และ Symbol Mapping (`SPX`, `MSCI_WORLD`, `SETESG`, `USDTHB`)

### 2.2 Market & FX Collector (`MarketDataCollector`)
1. ดึงข้อมูลย้อนหลัง 2–5 ปีของ `SPX`, `MSCI_WORLD`, `SETESG`, และ `USDTHB`
2. **Smart Cache Check:** ตรวจสอบวันล่าสุดใน `IMarketIndicatorRepository` หากเป็นข้อมูลของวันทำการล่าสุดแล้ว (หรือเพิ่งซิงก์ภายใน `CacheRefreshHours` ยกเว้นสั่ง `forceRefresh = true`) ให้ข้ามการยิง HTTP
3. **Fallback Chain:** Yahoo Finance v8 Chart JSON → Stooq CSV (สำหรับดัชนี) และ Frankfurter API → Yahoo `THB=X` → BOT API (สำหรับ `USDTHB`)
4. **Technical Indicator Pipeline (`TechnicalIndicatorCalculator`):**
   - คำนวณ `SMA20`, `SMA200` แบบ Rolling Window สำหรับทุกแถวที่มีข้อมูลครบช่วง
   - คำนวณ `RSI14` ด้วยสูตรมาตรฐาน **Wilder's Smoothing**
   - บันทึกผลลัพธ์แบบ Bulk Upsert ลง `IMarketIndicatorRepository`

### 2.3 SEC Fund API & CSV Importer (`SecFundApiClient` & `CsvNavImportService`)
1. `SecFundApiClient`:
   - ตรวจสอบว่ามี Key หรือไม่ (`IsConfigured`)
   - เมธอดซิงก์ข้อมูลพื้นฐานกองทุน (`amc`, `policy`, `fee`, `suitability`, `buy_and_hold_period`) โดยรักษาค่า `MasterFundTerPct` และ `LastTaxOrderDateOverride` ที่ตั้งไว้ในระบบไม่ให้ถูกเขียนทับด้วยค่าว่าง
   - เมธอดซิงก์ `NavRecord` แบบ Incremental เฉพาะวันทำการจันทร์–ศุกร์ตั้งแต่วันถัดจากวันล่าสุดใน DB จนถึงปัจจุบัน พร้อมรองรับ HTTP `204 No Content` (วันหยุดกองทุน) และ Retry Policy เมื่อเจอ `429 Too Many Requests` / `5xx`
2. `CsvNavImportService`:
   - รองรับการอ่าน Stream/String จากไฟล์ CSV เพื่อแปลงเข้า `NavRecord` และทำ Bulk Upsert ลง LiteDB

### 2.4 Holiday Calendar Collector (`HolidayCalendarService`)
1. ดึงวันหยุดราชการ/ตลาดต่างประเทศจาก **Nager.Date API** (`/PublicHolidays/{year}/{countryCode}`) สำหรับ `US` และ `LU` (แคชไว้ในหน่วยความจำ/ไฟล์หรือ LiteDB รายปี)
2. โหลดวันหยุดสถาบันการเงินไทยปี 2569 จาก JSON Seed (และรองรับการอัปเดตจาก BOT `/financial-institutions-holidays` เมื่อมี Key)

### 2.5 Orchestrator (`DataSyncOrchestrator`)
สร้างคลาสกลางสำหรับให้ปุ่ม **"Sync Data"** บนหน้า Blazor UI เรียกใช้งานได้ในบรรทัดเดียว (`SyncAllAsync(bool force = false, CancellationToken ct = default)`) พร้อมคืนค่ารายงานผลการซิงก์ (`DataSyncReport`: สถานะแต่ละแหล่งข้อมูล, จำนวนแถวที่อัปเดต, โหมดที่ทำงานอยู่ `Zero-Key` vs `Live API`, และรายการ Warning ถ้ามี)

---

## 3. เกณฑ์ตรวจรับผลงาน (Acceptance Criteria)

- [ ] มี DI Extension `services.AddDataCollectorServices(configuration)` พร้อมตัวอย่าง `appsettings.json`
- [ ] เขียน Unit Test ด้วย Mock `HttpMessageHandler` ทดสอบ:
  - การแกะ JSON ของ Yahoo Finance, Frankfurter, SEC API (`200 OK` และ `204 No Content`)
  - การสลับไปใช้ Stooq CSV อัตโนมัติเมื่อ Yahoo ตอบกลับ Error
  - ความถูกต้องของ `SMA20`, `SMA200`, และ Wilder's `RSI14`
  - กลไก Cache Skip (ไม่ยิง HTTP ซ้ำถ้ามีข้อมูลวันล่าสุดแล้ว)
  - การนำเข้าข้อมูลผ่าน `CsvNavImportService`
