using System.Globalization;
using LiteDB;
using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Data.Context;

public static class LiteDbMapperFactory
{
    public static BsonMapper Create()
    {
        var mapper = new BsonMapper
        {
            EnumAsInteger = false,
            EmptyStringToNull = false,
            SerializeNullValues = true
        };

        mapper.RegisterType<DateOnly>(
            serialize: value => new BsonValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            deserialize: bson => DateOnly.ParseExact(bson.AsString, "yyyy-MM-dd", CultureInfo.InvariantCulture));

        mapper.RegisterType<TimeOnly>(
            serialize: value => new BsonValue(value.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
            deserialize: bson => TimeOnly.Parse(bson.AsString, CultureInfo.InvariantCulture));

        mapper.RegisterType<DateTimeOffset>(
            serialize: value => new BsonValue(value.ToString("O", CultureInfo.InvariantCulture)),
            deserialize: bson => DateTimeOffset.Parse(bson.AsString, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        mapper.Entity<TaxProfile>().Id(x => x.Id, autoId: false);

        mapper.Entity<FundMaster>()
            .Id(x => x.FundCode, autoId: false)
            .Ignore(x => x.EffectiveCutoffTime)
            .Ignore(x => x.TotalFeeDragPct)
            .Ignore(x => x.IsThaiEsg)
            .Ignore(x => x.IsForeignRmf);

        mapper.Entity<NavRecord>().Id(x => x.Id, autoId: false);
        mapper.Entity<MarketIndicator>().Id(x => x.Id, autoId: false);
        mapper.Entity<FundScore>().Id(x => x.FundCode, autoId: false);
        mapper.Entity<TaxLot>().Id(x => x.Id, autoId: false);
        mapper.Entity<TaxFundCatalogItem>().Id(x => x.ProjId, autoId: false);

        return mapper;
    }

    public static string ToIsoDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
