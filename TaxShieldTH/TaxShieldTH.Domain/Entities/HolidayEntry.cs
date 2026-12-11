namespace TaxShieldTH.Domain.Entities;

public sealed record HolidayEntry(
    DateOnly Date,
    string CountryCode,
    string Name);
