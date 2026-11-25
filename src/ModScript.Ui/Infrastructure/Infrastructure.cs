using System.Reactive.Concurrency;

namespace ModScript.Ui.Infrastructure;

/// <summary>UI 與背景 scheduler（測試可替換）。</summary>
public sealed record AppSchedulers(IScheduler Ui, IScheduler Background);

public enum SaveChoice { Save, Discard, Cancel }

/// <summary>對話框（ViewModel 不直接碰 WPF 視窗）。</summary>
public interface IDialogService
{
    string? PickOpenFile();
    string? PickSaveFile(string? currentPath);
    SaveChoice AskSaveChanges(string documentName);
    bool Confirm(string message);
    void ShowError(string message);
}
