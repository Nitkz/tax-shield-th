namespace TaxShieldTH.Client.Services;

public sealed record SelectedCompareFund(string ProjIdOrCode, string FundCode, string TaxType);

public sealed record MetricCellValue(string FundCode, string DisplayValue);

public sealed class CompareSelectionState
{
    public const int MaxSelected = 4;
    private readonly List<SelectedCompareFund> _selected = [];

    public event Action? OnChanged;

    public IReadOnlyList<SelectedCompareFund> Selected => _selected;

    public bool IsSelected(string projIdOrCode) =>
        _selected.Any(x =>
            x.ProjIdOrCode.Equals(projIdOrCode, StringComparison.OrdinalIgnoreCase) ||
            x.FundCode.Equals(projIdOrCode, StringComparison.OrdinalIgnoreCase));

    public bool Toggle(string projIdOrCode, string fundCode, string taxType)
    {
        var existing = _selected.FirstOrDefault(x =>
            x.ProjIdOrCode.Equals(projIdOrCode, StringComparison.OrdinalIgnoreCase) ||
            x.FundCode.Equals(fundCode, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            _selected.Remove(existing);
            OnChanged?.Invoke();
            return true;
        }

        if (_selected.Count >= MaxSelected)
        {
            return false;
        }

        _selected.Add(new SelectedCompareFund(projIdOrCode, fundCode, taxType));
        OnChanged?.Invoke();
        return true;
    }

    public void Remove(string projIdOrCode)
    {
        var existing = _selected.FirstOrDefault(x =>
            x.ProjIdOrCode.Equals(projIdOrCode, StringComparison.OrdinalIgnoreCase) ||
            x.FundCode.Equals(projIdOrCode, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            _selected.Remove(existing);
            OnChanged?.Invoke();
        }
    }

    public void Clear()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        OnChanged?.Invoke();
    }
}
