using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class DataSyncImportDialog : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;
    [Inject] private DataSyncGrpc.DataSyncGrpcClient DataSyncClient { get; set; } = default!;
    [Inject] private SimulatorGrpc.SimulatorGrpcClient SimulatorClient { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    [Parameter] public string? InitialFundCode { get; set; }

    private string _defaultFundCode = string.Empty;
    private string _csvContent = string.Empty;
    private string? _selectedFileName;
    private ImportNavCsvResponse? _importResult;
    private TaxProfileDto? _profile;
    private bool _isBusy;

    protected override async Task OnInitializedAsync()
    {
        if (!string.IsNullOrWhiteSpace(InitialFundCode))
        {
            _defaultFundCode = InitialFundCode.Trim().ToUpperInvariant();
        }

        try
        {
            var resp = await SimulatorClient.GetProfileAndSimulateAsync(new GetProfileRequest { TaxYear = 2569 });
            _profile = resp.Profile;
        }
        catch (Exception ex)
        {
            Snackbar.Add($"โหลดข้อมูลโปรไฟล์ไม่สำเร็จ: {ex.Message}", Severity.Warning);
        }
    }

    protected async Task OnCsvFileSelectedAsync(InputFileChangeEventArgs e)
    {
        var file = e.File;
        _selectedFileName = file.Name;
        using var stream = file.OpenReadStream(maxAllowedSize: 5 * 1024 * 1024);
        using var reader = new StreamReader(stream);
        _csvContent = await reader.ReadToEndAsync();
    }

    protected async Task ImportCsvAsync()
    {
        _isBusy = true;
        try
        {
            _importResult = await DataSyncClient.ImportNavCsvAsync(new ImportNavCsvRequest
            {
                CsvContent = _csvContent,
                DefaultFundCode = _defaultFundCode ?? string.Empty
            });

            Snackbar.Add($"นำเข้าข้อมูล NAV สำเร็จ {_importResult.RecordsUpserted:N0} รายการ", Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"นำเข้า CSV ล้มเหลว: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected async Task SaveProfileSettingsAsync()
    {
        if (_profile is null) return;
        _isBusy = true;
        try
        {
            await SimulatorClient.SaveProfileAsync(new SaveProfileRequest { Profile = _profile });
            Snackbar.Add("บันทึกข้อมูลผู้เสียภาษีเรียบร้อยแล้ว", Severity.Success);
            MudDialog.Close(DialogResult.Ok(true));
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึกโปรไฟล์ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected void Close() => MudDialog.Close(DialogResult.Ok(_importResult?.RecordsUpserted > 0));
}
