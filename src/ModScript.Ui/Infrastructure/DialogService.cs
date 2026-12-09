using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;

namespace ModScript.Ui.Infrastructure;

public sealed class DialogService(Func<Window?> getOwner) : IDialogService
{
    private static readonly FilePickerFileType ScriptFiles = new("ModScript (*.mbs)") { Patterns = ["*.mbs"] };
    private static readonly FilePickerFileType LogFiles = new("Log (*.log)") { Patterns = ["*.log"] };
    private static readonly FilePickerFileType TextFiles = new("文字檔 (*.txt)") { Patterns = ["*.txt"] };

    private Window Owner => getOwner() ?? throw new InvalidOperationException("找不到主視窗");

    public async Task<string?> PickOpenFileAsync()
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "開啟 script",
            FileTypeFilter = [ScriptFiles, FilePickerFileTypes.All],
        });
        using var file = files.FirstOrDefault();
        return GetLocalPath(file);
    }

    public async Task<string?> PickSaveFileAsync(string? currentPath)
    {
        var storage = Owner.StorageProvider;
        using var start = Path.GetDirectoryName(currentPath) is { } directory
            ? await storage.TryGetFolderFromPathAsync(directory)
            : null;
        return await PickSaveAsync(new FilePickerSaveOptions
        {
            Title = "另存 script",
            DefaultExtension = "mbs",
            SuggestedFileName = currentPath is null ? "script.mbs" : Path.GetFileName(currentPath),
            SuggestedStartLocation = start,
            FileTypeChoices = [ScriptFiles, FilePickerFileTypes.All],
            ShowOverwritePrompt = true,
        });
    }

    public Task<string?> PickExportFileAsync(string defaultFileName) => PickSaveAsync(new FilePickerSaveOptions
    {
        Title = "匯出輸出",
        DefaultExtension = "log",
        SuggestedFileName = defaultFileName,
        FileTypeChoices = [LogFiles, TextFiles, FilePickerFileTypes.All],
        ShowOverwritePrompt = true,
    });

    private async Task<string?> PickSaveAsync(FilePickerSaveOptions options)
    {
        using var file = await Owner.StorageProvider.SaveFilePickerAsync(options);
        return GetLocalPath(file);
    }

    private static string? GetLocalPath(IStorageFile? file) =>
        file is null ? null : file.TryGetLocalPath() ?? throw new IOException("無法取得本機檔案路徑");

    public Task<SaveChoice> AskSaveChangesAsync(string documentName) =>
        ShowAsync($"「{documentName}」有未儲存的變更，要儲存嗎？", SaveChoice.Cancel,
            ("儲存", SaveChoice.Save), ("不儲存", SaveChoice.Discard), ("取消", SaveChoice.Cancel));

    public Task<bool> ConfirmAsync(string message) =>
        ShowAsync(message, false, ("確定", true), ("取消", false));

    public Task ShowErrorAsync(string message) => ShowAsync(message, false, ("確定", true));

    public async Task OpenFolderAsync(string path)
    {
        if (!await Owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path)))
            throw new IOException("無法啟動檔案管理員");
    }

    private async Task<T> ShowAsync<T>(string message, T cancelValue, params (string Label, T Value)[] choices)
    {
        var dialog = new Window
        {
            Title = "ModScript",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog[!Window.BackgroundProperty] = new DynamicResourceExtension("WindowBack");
        var text = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var result = cancelValue;
        foreach (var (label, value) in choices)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 72,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            button.Click += (_, _) =>
            {
                result = value;
                dialog.Close();
            };
            buttons.Children.Add(button);
        }
        if (choices.Length > 1)
            ((Button)buttons.Children[^1]).IsCancel = true;
        else
            ((Button)buttons.Children[0]).IsDefault = true;

        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 18, Children = { text, buttons } };
        await dialog.ShowDialog(Owner);
        return result;
    }
}
