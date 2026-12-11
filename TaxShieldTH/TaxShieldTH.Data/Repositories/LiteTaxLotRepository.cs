using LiteDB;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteTaxLotRepository(LiteDbContext context) : ITaxLotRepository
{
    public Task<IReadOnlyList<TaxLot>> GetAllAsync(int? taxYear = null, CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<TaxLot>>(db =>
        {
            var col = db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection);
            var items = taxYear.HasValue
                ? col.Find(Query.EQ(nameof(TaxLot.TaxYear), taxYear.Value))
                : col.FindAll();

            return items
                .OrderBy(x => x.PurchaseDate)
                .ThenBy(x => x.TrancheNo)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct);

    public Task<IReadOnlyList<TaxLot>> GetByStatusAsync(TaxLotStatus status, int? taxYear = null, CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<TaxLot>>(db =>
        {
            var col = db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection);
            var statusQuery = Query.EQ(nameof(TaxLot.Status), status.ToString());
            var query = taxYear.HasValue
                ? Query.And(statusQuery, Query.EQ(nameof(TaxLot.TaxYear), taxYear.Value))
                : statusQuery;

            return col.Find(query)
                .OrderBy(x => x.PurchaseDate)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct);

    public Task<IReadOnlyList<TaxLot>> GetEligibleToSellOnOrBeforeAsync(DateOnly asOfDate, CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<TaxLot>>(db =>
        {
            var col = db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection);
            var query = Query.And(
                Query.EQ(nameof(TaxLot.Status), TaxLotStatus.Executed.ToString()),
                Query.LTE(nameof(TaxLot.EligibleSellDate), LiteDbMapperFactory.ToIsoDate(asOfDate)));

            return col.Find(query)
                .OrderBy(x => x.EligibleSellDate)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct);

    public Task<TaxLot?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        context.ExecuteAsync<TaxLot?>(db =>
            db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection).FindById(id), ct);

    public Task UpsertAsync(TaxLot taxLot, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection);
            var normalized = taxLot.Id == Guid.Empty
                ? taxLot with { Id = Guid.NewGuid(), FundCode = taxLot.FundCode.Trim() }
                : taxLot with { FundCode = taxLot.FundCode.Trim() };
            col.Upsert(normalized);
        }, ct);

    public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
            db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection).Delete(id), ct);
}
