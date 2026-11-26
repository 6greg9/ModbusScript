using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace ModScript.Ui.Infrastructure;

public sealed class DialogService : IDialogService
{
    private const string Filter = "ModScript (*.mbs)|*.mbs|所有檔案 (*.*)|*.*";

    private static Window? Owner => Application.Current?.MainWindow;

    public string? PickOpenFile()
    {
        var dlg = new OpenFileDialog { Filter = Filter, Title = "開啟 script" };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string? PickSaveFile(string? currentPath)
    {
        var dlg = new SaveFileDialog
        {
            Filter = Filter,
            DefaultExt = ".mbs",
            Title = "另存 script",
            FileName = currentPath is null ? "script.mbs" : Path.GetFileName(currentPath),
            InitialDirectory = currentPath is null ? null : Path.GetDirectoryName(currentPath),
        };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public SaveChoice AskSaveChanges(string documentName)
    {
        var r = MessageBox.Show(Owner!, $"「{documentName}」有未儲存的變更，要儲存嗎？", "ModScript",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => SaveChoice.Save,
            MessageBoxResult.No => SaveChoice.Discard,
            _ => SaveChoice.Cancel,
        };
    }

    public string? PickExportFile(string defaultFileName)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Log (*.log)|*.log|文字檔 (*.txt)|*.txt|所有檔案 (*.*)|*.*",
            DefaultExt = ".log",
            Title = "匯出輸出",
            FileName = defaultFileName,
        };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public void OpenFolder(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });

    public bool Confirm(string message) =>
        MessageBox.Show(Owner!, message, "ModScript", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    public void ShowError(string message) =>
        MessageBox.Show(Owner!, message, "ModScript", MessageBoxButton.OK, MessageBoxImage.Error);
}
