using System.Reactive.Concurrency;

namespace ModScript.Ui.Infrastructure;

/// <summary>UI 與背景 scheduler（測試可替換）。</summary>
public sealed record AppSchedulers(IScheduler Ui, IScheduler Background);

public enum SaveChoice { Save, Discard, Cancel }

/// <summary>對話框（ViewModel 透過此介面使用桌面對話框）。</summary>
public interface IDialogService
{
    Task<string?> PickOpenFileAsync();
    Task<string?> PickSaveFileAsync(string? currentPath);
    Task<SaveChoice> AskSaveChangesAsync(string documentName);
    Task<bool> ConfirmAsync(string message);
    Task ShowErrorAsync(string message);

    /// <summary>選擇匯出輸出的檔案（.log / .txt）。</summary>
    Task<string?> PickExportFileAsync(string defaultFileName);

    /// <summary>在檔案總管開啟資料夾。</summary>
    Task OpenFolderAsync(string path);
}
