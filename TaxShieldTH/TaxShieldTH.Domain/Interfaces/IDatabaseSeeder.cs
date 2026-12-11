namespace TaxShieldTH.Domain.Interfaces;

public interface IDatabaseSeeder
{
    Task SeedAsync(CancellationToken ct = default);
}
