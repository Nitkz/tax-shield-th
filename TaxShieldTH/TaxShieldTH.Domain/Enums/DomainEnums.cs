namespace TaxShieldTH.Domain.Enums;

public enum FundCategory
{
    ThaiESG_Bond = 0,
    ThaiESG_Equity = 1,
    RMF_US = 2,
    RMF_Global = 3
}

public enum FxPolicyType
{
    None = 0,
    Hedged = 1,
    Unhedged = 2,
    Dynamic = 3
}

public enum DipActionSignal
{
    Scheduled = 0,
    BuyDip = 1,
    Wait = 2,
    MandatoryDeadlineOverride = 3
}

public enum CutoffAlertLevel
{
    Normal = 0,
    Warning = 1,
    Critical = 2,
    Expired = 3
}

public enum TaxLotStatus
{
    Planned = 0,
    Executed = 1
}
