using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Execution;

public sealed class CutoffAndMaturityService(
    IHolidayCalendarService holidayCalendarService,
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    ITaxLotRepository taxLotRepository) : ICutoffAndMaturityService
{
    private static readonly TimeSpan ThailandOffset = TimeSpan.FromHours(7);

    public async Task<FundCutoffSchedule> EvaluateCutoffAsync(
        FundMaster fund,
        int taxYear,
        DateTimeOffset asOfNow,
        CancellationToken ct = default)
    {
        var gregorianYear = taxYear >= 2400 ? taxYear - 543 : taxYear;
        var countries = fund.HolidayCountries is { Count: > 0 } ? fund.HolidayCountries : ["TH"];

        var effectiveCutoffTime = fund.EffectiveCutoffTime;
        DateOnly lastOrderDate;
        string note;

        if (fund.LastTaxOrderDateOverride.HasValue && fund.LastTaxOrderDateOverride.Value.Year == gregorianYear)
        {
            lastOrderDate = fund.LastTaxOrderDateOverride.Value;
            note = $"อ้างอิงวันปิดรับคำสั่งเฉพาะกิจของ บลจ. ({lastOrderDate:yyyy-MM-dd} ก่อน {effectiveCutoffTime:HH:mm} น.)";
        }
        else
        {
            var cursor = new DateOnly(gregorianYear, 12, 31);
            while (!await holidayCalendarService.IsBusinessDayAsync(cursor, countries, ct).ConfigureAwait(false))
            {
                cursor = cursor.AddDays(-1);
            }

            // Foreign Feeder RMFs with T+4 or longer settlement often close 1 business day earlier for same-year allotment
            if (fund.IsForeignRmf && fund.SettlementDays >= 4)
            {
                var earlier = cursor.AddDays(-1);
                while (!await holidayCalendarService.IsBusinessDayAsync(earlier, countries, ct).ConfigureAwait(false))
                {
                    earlier = earlier.AddDays(-1);
                }
                lastOrderDate = earlier;
                note = $"กองทุนต่างประเทศ (T+{fund.SettlementDays}) เผื่อเวลาจัดสรรหน่วยลงทุนก่อนวันหยุดข้ามปี ({string.Join("/", countries)})";
            }
            else
            {
                lastOrderDate = cursor;
                note = $"คำนวณจากวันทำการสุดท้ายของตลาด ({string.Join("/", countries)}) ก่อนเวลา {effectiveCutoffTime:HH:mm} น.";
            }
        }

        var cutoffTimestamp = new DateTimeOffset(lastOrderDate.ToDateTime(effectiveCutoffTime), ThailandOffset);
        var localNow = asOfNow.ToOffset(ThailandOffset);
        var localToday = DateOnly.FromDateTime(localNow.DateTime);
        var localTime = TimeOnly.FromDateTime(localNow.DateTime);

        if (localNow >= cutoffTimestamp)
        {
            return new FundCutoffSchedule(
                fund.FundCode,
                lastOrderDate,
                effectiveCutoffTime,
                cutoffTimestamp,
                RemainingBusinessDays: 0,
                TimeRemaining: TimeSpan.Zero,
                AlertLevel: CutoffAlertLevel.Expired,
                NoteTh: $"หมดเวลาสั่งซื้อสำหรับปีภาษี {taxYear} แล้ว ({lastOrderDate:yyyy-MM-dd} {effectiveCutoffTime:HH:mm} น.)");
        }

        int remainingBizDays = 0;
        for (var d = localToday; d <= lastOrderDate; d = d.AddDays(1))
        {
            if (d == localToday && localTime >= effectiveCutoffTime)
            {
                continue;
            }

            if (await holidayCalendarService.IsBusinessDayAsync(d, countries, ct).ConfigureAwait(false))
            {
                remainingBizDays++;
            }
        }

        var alertLevel = remainingBizDays switch
        {
            0 => CutoffAlertLevel.Expired,
            <= 2 => CutoffAlertLevel.Critical,
            <= 5 => CutoffAlertLevel.Warning,
            _ => CutoffAlertLevel.Normal
        };

        var timeRemaining = cutoffTimestamp - localNow;
        return new FundCutoffSchedule(
            fund.FundCode,
            lastOrderDate,
            effectiveCutoffTime,
            cutoffTimestamp,
            remainingBizDays,
            timeRemaining > TimeSpan.Zero ? timeRemaining : TimeSpan.Zero,
            alertLevel,
            note);
    }

    public MaturityCalculationResult CalculateEligibleSellDate(
        FundCategory category,
        DateOnly purchaseDate,
        TaxProfile profile)
    {
        var isThaiEsg = category is FundCategory.ThaiESG_Bond or FundCategory.ThaiESG_Equity;
        if (isThaiEsg)
        {
            var sellDate = AddFullYearsDayForDaySafe(purchaseDate, 5);
            return new MaturityCalculationResult(
                sellDate,
                $"Thai ESG: ถือครองครบ 5 ปีเต็มวันชนวัน (ขายคืนได้ตั้งแต่วันที่ {sellDate:yyyy-MM-dd})");
        }

        // RMF Rule: >= 5 full years from FIRST RMF purchase date AND investor reaches age 55 full years
        var firstRmfDate = profile.FirstRmfPurchaseDate.HasValue && profile.FirstRmfPurchaseDate.Value < purchaseDate
            ? profile.FirstRmfPurchaseDate.Value
            : purchaseDate;

        var fiveYearFromFirst = AddFullYearsDayForDaySafe(firstRmfDate, 5);
        var minByHolding = fiveYearFromFirst > purchaseDate ? fiveYearFromFirst : purchaseDate;

        if (!profile.BirthDate.HasValue)
        {
            return new MaturityCalculationResult(
                minByHolding,
                $"RMF: ครบ 5 ปีนับจากซื้อครั้งแรกวันที่ {minByHolding:yyyy-MM-dd} (โปรดระบุวันเกิดในโปรไฟล์เพื่อตรวจสอบเงื่อนไขอายุครบ 55 ปีบริบูรณ์)");
        }

        var age55Date = AddFullYearsDayForDaySafe(profile.BirthDate.Value, 55);
        var eligibleDate = age55Date > minByHolding ? age55Date : minByHolding;

        return new MaturityCalculationResult(
            eligibleDate,
            $"RMF: ครบเงื่อนไขถือครอง 5 ปี ({fiveYearFromFirst:yyyy-MM-dd}) และอายุครบ 55 ปีบริบูรณ์ ({age55Date:yyyy-MM-dd})");
    }

    public async Task<TaxLot> RecordExecutionAsync(
        RecordPurchaseRequest request,
        CancellationToken ct = default)
    {
        if (request.AmountThb <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "ยอดเงินซื้อต้องมากกว่า 0 บาท");
        }

        var fund = await fundMasterRepository.GetByCodeAsync(request.FundCode, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"ไม่พบข้อมูลกองทุนรหัส '{request.FundCode}'");

        var profile = await taxProfileRepository.GetActiveProfileAsync(request.TaxYear, ct).ConfigureAwait(false);
        var maturity = CalculateEligibleSellDate(fund.Category, request.PurchaseDate, profile);

        decimal? units = request.NavAtPurchase is > 0m
            ? Math.Round(request.AmountThb / request.NavAtPurchase.Value, 4)
            : null;

        var lot = new TaxLot
        {
            Id = Guid.NewGuid(),
            TaxYear = request.TaxYear,
            FundCode = fund.FundCode,
            Category = fund.Category,
            TrancheNo = request.TrancheNo,
            PurchaseDate = request.PurchaseDate,
            AmountThb = Math.Round(request.AmountThb, 2),
            NavAtPurchase = request.NavAtPurchase.HasValue ? Math.Round(request.NavAtPurchase.Value, 4) : null,
            Units = units,
            EligibleSellDate = maturity.EligibleSellDate,
            MaturityRuleNote = maturity.MaturityRuleNote,
            Status = TaxLotStatus.Executed
        };

        await taxLotRepository.UpsertAsync(lot, ct).ConfigureAwait(false);
        return lot;
    }

    public async Task<TaxLot?> UpdateExecutedLotNavAsync(
        Guid lotId,
        decimal navAtPurchase,
        CancellationToken ct = default)
    {
        if (navAtPurchase <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(navAtPurchase), "ราคา NAV ต้องมากกว่า 0");
        }

        var existing = await taxLotRepository.GetByIdAsync(lotId, ct).ConfigureAwait(false);
        if (existing is null) return null;

        var updated = existing with
        {
            NavAtPurchase = Math.Round(navAtPurchase, 4),
            Units = Math.Round(existing.AmountThb / navAtPurchase, 4)
        };

        await taxLotRepository.UpsertAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    public static DateOnly AddFullYearsDayForDaySafe(DateOnly startDate, int years)
    {
        var targetYear = startDate.Year + years;
        // Safe leap-year rule: if purchased on Feb 29 and targetYear is non-leap, advance to March 1 so full 5*365+leap days have elapsed
        if (startDate.Month == 2 && startDate.Day == 29 && !DateTime.IsLeapYear(targetYear))
        {
            return new DateOnly(targetYear, 3, 1);
        }

        return startDate.AddYears(years);
    }
}
