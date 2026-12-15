using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services;

public sealed class CatalogSyncCoordinator(ISecFundApiClient secFundApiClient)
{
    private readonly object _lock = new();
    private bool _isRunning;
    private CatalogSyncProgress _latest = new(0, 0, 0, 0, IsCompleted: true, Succeeded: true, Message: string.Empty);

    public CatalogSyncProgress GetSnapshot()
    {
        lock (_lock)
        {
            return _latest;
        }
    }

    public CatalogSyncProgress StartIfNotRunning()
    {
        lock (_lock)
        {
            if (_isRunning)
            {
                return _latest;
            }

            _isRunning = true;
            _latest = new CatalogSyncProgress(0, 0, 0, 0, IsCompleted: false, Succeeded: true, Message: "กำลังเริ่มเชื่อมต่อ SEC Open Data API...");
        }

        var progress = new Progress<CatalogSyncProgress>(p =>
        {
            lock (_lock)
            {
                _latest = p;
            }
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await secFundApiClient.SyncAllThaiTaxFundsCatalogAsync(progress, CancellationToken.None).ConfigureAwait(false);
                lock (_lock)
                {
                    if (!_latest.IsCompleted)
                    {
                        _latest = _latest with
                        {
                            IsCompleted = true,
                            Succeeded = res.Succeeded,
                            TaxFundsMatched = res.Succeeded ? res.RecordsUpserted : _latest.TaxFundsMatched,
                            Message = res.Message
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _latest = _latest with
                    {
                        IsCompleted = true,
                        Succeeded = false,
                        Message = $"กวาดรายชื่อกองทุนไม่สำเร็จ: {ex.Message}"
                    };
                }
            }
            finally
            {
                lock (_lock)
                {
                    _isRunning = false;
                }
            }
        });

        return GetSnapshot();
    }
}
