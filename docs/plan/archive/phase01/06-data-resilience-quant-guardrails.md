# **Plan 06: Data Resilience, Fallback Pipelines & Quant Safety Guardrails**

* **อ้างอิง:** `SYSTEM_SPEC.md`, `DATA_SOURCES.md`, `02-data-collector.md`, `03-quant-scoring-engine.md`, `04-december-execution-tracker.md`  
* **บทบาท:** Lead Data Architect & Principal Quant Developer  
* **โปรเจกต์ที่รับผิดชอบ:** `TaxShieldTH.Services`, `TaxShieldTH.Data`, `TaxShieldTH.Web`

---

# **1\. เป้าหมายและวัตถุประสงค์ (Scope & Objectives)**

เอกสารนี้จัดทำข้อกำหนดทางเทคนิค (Technical Specification) และอัลกอริทึมเพื่อเสริมความทนทานของข้อมูล (Data Resilience) และกำหนดขอบเขตความปลอดภัยทางควอนต์ (Quant Guardrails) ให้แก่ระบบ TaxShieldTH โดยมุ่งแก้จุดอ่อน 4 ประการหลักของระบบ:

1. **ความเปราะบางของ Free Data Feeds:** เพิ่มระบบ Multi-Tier Fallback, Outlier Detection Filter, Token Bucket Rate Limiter และ UI Cooldown Period เพื่อป้องกันปัญหาข้อมูลขาดหาย API ปิดให้บริการ หรือถูกบล็อก HTTP Requests  
2. **ความลำเอียงของข้อมูลประวัติสั้น (Short-History Bias ใน Thai ESG):** เนื่องจากกองทุน Thai ESG บางกองเปิดจัดตั้งใหม่ช่วงปลายปี 2566–2567 จึงมีประวัติราคาไม่ครบ 3 ปี ระบบจะเพิ่ม **Penalty Factor Matrix** เพื่อปรับลดน้ำหนักคะแนนตามจำนวนวันทำการจริง ป้องกันไม่ให้กองทุนใหม่ได้คะแนนสูงเกินจริงจากความผันผวนย้อนหลังช่วงสั้น  
3. **ความเสี่ยงข้อผิดพลาดของแผนซื้อขายตามจริง (Dynamic Re-balancing Risk):** เมื่อผู้ใช้เข้าซื้อจริงด้วยยอดเงินที่คลาดเคลื่อนจากแผน (Over/Under Execution) ระบบต้องมีอัลกอริทึมในการคำนวณเกลี่ยงบคงเหลือที่ทนทาน (Robust Dynamic Tranche Re-balancing) โดยไม่กระทบต่อเป้าหมายสิทธิ์ลดหย่อนและไม่หลุดวัน Cutoff  
4. **การล็อคของฐานข้อมูล LiteDB บน Blazor Server:** บังคับใช้ Singleton Context พร้อม Async Lock (`SemaphoreSlim`) ควบคู่กับ `IMemoryCache` เพื่อรองรับ Multi-thread/Multi-circuit Access ของ Blazor InteractiveServer โดยไม่เกิด File Lock Exceptions

---

# **2\. รายละเอียดสเปกและการแก้ปัญหา (Detailed Specification)**

## **2.1 Data Resilience & Fallback Engine (`DataCollector`)**

### **A. Multi-Tier Data Retrieval Pipeline**

กำหนดลำดับชั้นการดึงข้อมูลเพื่อการันตีว่าระบบจะมีข้อมูลใช้งาน 100% เสมอ:

| Tier Level | Provider / Source | สภาวะการทำงาน | การจัดการเมื่อล้มเหลว (Fallback Action) |
| :---- | :---- | :---- | :---- |
| **Tier 1 (Primary)** | Live SEC API / Yahoo Finance API | ดึงข้อมูลปกติเมื่อเปิด Authenticated Mode หรือ Zero-Key Mode | หากเกิด Timeout (\>10s), HTTP 429/5xx ให้สลับไปใช้ Tier 2 ทันที |
| **Tier 2 (Secondary)** | Stooq CSV / Frankfurter ECB API | ใช้เมื่อ Tier 1 ล้มเหลว หรือถูก Rate Limit | หากล้มเหลวหรือไม่พบ Symbol ให้สลับไป Tier 3 |
| **Tier 3 (Static Fallback)** | Local Static Seed JSON / Historical CSV | ใช้เมื่อไม่มีการเชื่อมต่ออินเทอร์เน็ต หรือ Tier 1–2 ล้มเหลวทั้งหมด | แสดงสถานะ `Offline / Seed Mode` บน Top Sync Bar |
| **Tier 4 (Manual Override)** | UI Drag-and-Drop CSV Import | ผู้ใช้นำเข้าไฟล์ NAV/Price CSV ผ่านหน้าเว็บด้วยตนเอง | Bulk Upsert ลง LiteDB พร้อมทำความสะอาดข้อมูลทันที |

### **B. Outlier & Illiquidity Data Filter**

สร้าง `DataValidationService` สำหรับตรวจกรองข้อมูลผิดปกติก่อนบันทึกลง LiteDB:

1. **Spike Filter (ตรวจจับราคาแกว่งผิดปกติ):**  
   * คำนวณอัตราการเปลี่ยนแปลงของราคาปิดวันปัจจุบัน (\$Close\_t\$) เทียบกับวันทำการก่อนหน้า (\$Close\_{t-1}\$):  
     \$\$\\Delta P \= \\left\| \\frac{Close\_t \- Close\_{t-1}}{Close\_{t-1}} \\right\|\$\$  
   * หาก \$\\Delta P \> 0.10\$ (10%) สำหรับดัชนี/อัตราแลกเปลี่ยน หรือ \$\\Delta P \> 0.15\$ (15%) สำหรับ NAV กองทุนรวม ให้ถือว่าเป็น **Bad Data / Outlier**  
   * **Action:** ระบบจะไม่บันทึกจุดข้อมูลดังกล่าวลง LiteDB, บันทึก Warning Log และใช้ราคา \$Close\_{t-1}\$ เติมค่าชั่วคราว (Forward Fill)  
2. **Proxy Illiquidity Handler (`TDEX.BK` / SETESG):**  
   * หากราคาปิดไม่มีการเปลี่ยนแปลงติดต่อกันเกิน 3 วันทำการ (\$\\Delta P \= 0\$) หรือ ปริมาณการซื้อขายเป็น 0 ให้ระบบทำการ Carry-Forward ราคาปิดวันทำการล่าสุด พร้อมติดป้ายเตือน `LowLiquidityWarning` บน UI Screener

### **C. Rate Limiting & UI Cooldown System**

1. **HttpClient Rate Limiter:** กำหนด `TokenBucketRateLimiter` ควบคุมความถี่ HTTP Request:  
   * **Free Feeds (Yahoo / Frankfurter / Stooq):** สูงสุดไม่เกิน **2 Requests/Second**  
   * **SEC Daily Info API:** สูงสุดไม่เกิน **4 Requests/Second** เพื่อป้องกันการถูกบล็อก IP  
2. **UI Sync Cooldown:**  
   * เมื่อผู้ใช้กดปุ่ม **"Sync Data"** บน Top Sync Bar ปุ่มจะเปลี่ยนสถานะเป็น Disabled พร้อมแสดงเวลาถอยหลัง **3 นาที (180 วินาที)**  
   * ระบบจะอ่านข้อมูลจาก `IMemoryCache` ก่อนเสมอ หากอายุข้อมูลยังไม่ครบกำหนด `CacheRefreshHours` (ค่าเริ่มต้น 12 ชั่วโมง) ระบบจะไม่ยิง HTTP Request ซ้ำ เว้นแต่ผู้ใช้จะเปิดโหมด `Force Refresh`

### **D. Broker-Specific Cutoff & Holiday Override System**

ลำดับการประยุกต์ใช้วันสั่งซื้อวันสุดท้ายของปีภาษี (`LastTaxEligibleOrderDate`):

```
Priority 1: FundMaster.LastTaxOrderDateOverride (ตั้งค่าโดยผู้ใช้จากประกาศจริง บลจ.)
   └── Priority 2: FundMaster.CutoffTimeOverride (เวลาปิดรับคำสั่งเฉพาะกิจ)
        └── Priority 3: Auto-Calculated (คำนวณถอยหลังจากวันสิ้นปี หักวันหยุดไทย/ต่างประเทศ)
```

**Hard Safety Buffer Guardrail:** สำหรับกองทุน RMF ต่างประเทศ ระบบจะบังคับติดป้ายเตือน **`MandatoryDeadlineOverride`** สีแดงล่วงหน้า 3 วันทำการ ก่อนวันทำการสุดท้ายเสมอ โดยไม่สนใจค่า RSI เพื่อป้องกันความเสี่ยงคำสั่งซื้อถูกเลื่อนจัดสรรไปปีถัดไป

---

## **2.2 Quant Engine Guardrails & Short History Mitigation (`Scoring`)**

### **A. Short-History Penalty Matrix (แก้ปัญหา Thai ESG ข้อมูลประวัติสั้น)**

ปรับสูตรคำนวณคะแนนรวม (\$FinalScore\$) โดยนำคะแนนดิบ (\$FinalScore\_{raw}\$) มาคูณด้วย Penalty Multiplier (\$\\mu\$) ตามจำนวนวันทำการที่มีจริงใน LiteDB (\$N\_{days}\$):

\$\$FinalScore\_{adjusted} \= FinalScore\_{raw} \\times \\mu(N\_{days})\$\$

ตารางกำหนดค่า Penalty Multiplier (\$\\mu\$) ตามจำนวนวันทำการ:

| จำนวนวันทำการ (\$N\_{days}\$) | ระยะเวลาประมาณการ | Penalty Multiplier (\$\\mu\$) | สถานะที่แสดงบน UI |
| :---- | :---- | :---- | :---- |
| \$N\_{days} \\ge 700\$ | \$\\ge 2.8\$ ปีขึ้นไป | **1.00 (100%)** | `Full History (3Y)` |
| \$378 \\le N\_{days} \< 700\$ | \$1.5 \- 2.8\$ ปี | **0.90 (90%)** | `Partial History (< 3Y)` |
| \$120 \\le N\_{days} \< 378\$ | \$0.5 \- 1.5\$ ปี | **0.80 (80%)** | `Short History (< 1.5Y)` |
| \$N\_{days} \< 120\$ | \$\< 0.5\$ ปี (น้อยกว่า 6 เดือน) | **0.00 (0%)** | `Insufficient Data` |

### **B. Robust Dynamic Tranche Re-balancing Algorithm**

เมื่อผู้ใช้บันทึกรายการซื้อจริง (`Executed`) ใน `TaxLotVault` ระบบจะคำนวณงบประมาณและปรับแผนไม้ซื้อที่เหลืออยู่ให้อัตโนมัติผ่านเมธอด `RebalanceRemainingTranches`:

1. **คำนวณงบคงเหลือ (\$RemainingBudget\$):**  
   \$\$RemainingBudget \= TargetBudget \- \\sum Amount\_{Executed}\$\$  
2. **ปรับสัดส่วนไม้ซื้อที่เหลือ (\$UnexecutedTranches\$):**  
   * หาก \$RemainingBudget \\le 0\$ ให้ยกเลิกไม้ซื้อที่เหลือทั้งหมด และตั้งสถานะเป็น `Completed`  
   * หากซื้อจริงมากกว่าแผนในไม้ก่อนหน้า (\$Over-executed\$) ให้กระจายส่วนต่างลบไปยังไม้ที่เหลือตามสัดส่วน  
   * หากซื้อจริงน้อยกว่าแผน (\$Under-executed\$) ให้ดึงงบส่วนขาดไปรวมเข้ากับไม้ถัดไปที่มีสัญญาณ `BUY DIP` หรือกระจายเฉลี่ยในไม้ที่เหลือ

### **C. Compliance & Age Verification Disclaimers**

1. **RMF Age 55 Validation Flag:** หาก `TaxProfile.BirthDate` ยังไม่ถูกระบุ ระบบจะแสดงตัวนับวันครบกำหนดขายคืนขั้นต่ำ 5 ปีเต็มวันชนวัน พร้อมแสดงป้ายเตือน *"ต้องมีอายุครบ 55 ปีบริบูรณ์เพิ่มเติมตามกฎหมายสรรพากร"*  
2. **Multi-AMC Disclaimer:** แสดงข้อความกำกับ *"วันครบกำหนดขายคืนคำนวณแยกระดับ Tax-Lot ตามวันที่ซื้อจริงของแต่ละ บลจ."* ในหน้า Tax-Lot Vault

---

## **2.3 LiteDB Thread-Safety & Concurrency (`Data`)**

### **A. Singleton Context with Async Lock Architecture**

เพื่อแก้ปัญหา `LiteException: Database lock timeout` เมื่อใช้งานบน Blazor Server (InteractiveServer Mode):

```
public sealed class LiteDbContext : IDisposable
{
    private readonly LiteDatabase _db;
    private readonly SemaphoreSlim _asyncLock = new(1, 1);

    public async Task<T> ExecuteWriteAsync<T>(Func<LiteDatabase, T> writeOperation)
    {
        await _asyncLock.WaitAsync();
        try
        {
            return writeOperation(_db);
        }
        finally
        {
            _asyncLock.Release();
        }
    }
}
```

### **B. In-Memory Cache Layer for Read Operations**

ลงทะเบียน `IMemoryCache` คุมการอ่านข้อมูลที่ไม่เปลี่ยนแปลงบ่อย (`FundMaster`, `TaxProfile`) เพื่อให้หน้า UI สามารถ Render ได้รวดเร็วโดยไม่ต้องรอ Read Lock จาก LiteDB:

```
[UI Request (Read)] ──> IMemoryCache (Hit) ──> Return Fast Response
                          └──> (Miss) ──> Read LiteDB ──> Update Cache
```

---

# **3\. เกณฑ์ตรวจรับผลงานเพิ่มเติม (Acceptance Criteria)**

1. **Data Resilience Test:**  
   * ทดสอบจำลอง Network Disruption หรือ HTTP Status 500 จาก Yahoo/SEC API แล้วระบบสามารถ Fallback ไปดึงข้อมูลจาก Stooq หรือ Seed Data ได้โดยไม่พัง  
   * ทดสอบป้อนข้อมูล NAV ที่มีค่าแกว่ง \$+20%\$ ในวันเดียว ระบบสามารถตรวจจับและติดป้าย Outlier พร้อมทำ Forward Fill ได้ถูกต้อง  
2. **Penalty Factor Test:**  
   * เขียน Unit Test ยืนยันว่ากองทุนที่มีประวัติ NAV เพียง 200 วันทำการ จะถูกคูณ Penalty Factor \$0.80\$ ทำให้คะแนนดิบ 80.0 ลดลงเหลือ 64.0 คะแนน  
3. **Dynamic Re-balancing Test:**  
   * ทดสอบจำลองการบันทึกการซื้อจริงเกินงบในไม้ที่ 1 (\$+10,000\$ บาท) ระบบสามารถลดงบประมาณในไม้ที่ 2 และ 3 ลงให้อัตโนมัติ โดยรวมยอดสิ้นปีไม่เกิน `TargetBudget`  
4. **LiteDB Concurrency Test:**  
   * ทดสอบรัน Concurrent Write Operations 50 Tasks พร้อมกันผ่าน `ExecuteWriteAsync` ยืนยันว่าไม่มีการโยน `LiteException` หรือ File Lock Timeout

