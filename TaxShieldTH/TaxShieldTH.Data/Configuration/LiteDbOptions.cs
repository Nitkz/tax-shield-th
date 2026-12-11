namespace TaxShieldTH.Data.Configuration;

public sealed class LiteDbOptions
{
    public const string SectionName = "LiteDb";

    public string DatabasePath { get; set; } = "App_Data/taxshield.db";
    public bool SeedOnStartup { get; set; } = true;
}
