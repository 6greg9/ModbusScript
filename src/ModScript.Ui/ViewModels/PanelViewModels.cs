using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModScript.Language;
using ModScript.Ui.Core.Models;

namespace ModScript.Ui.ViewModels;

/// <summary>封包面板：依行號分組、wait 收合（資料邏輯在 Core 的 PacketLog）。</summary>
public sealed partial class PacketsViewModel : ObservableObject
{
    private readonly EditorViewModel _editor;

    public PacketsViewModel(EditorViewModel editor, int capacity = PacketLog.DefaultCapacity)
    {
        _editor = editor;
        Log = new PacketLog(capacity);
    }

    public PacketLog Log { get; }
    public ObservableCollection<PacketGroup> Groups => Log.Groups;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private string _summary = "";

    public void Refresh() =>
        Summary = Log.TotalTransactions == Log.Count
            ? $"{Log.Count} 筆交易"
            : $"保留 {Log.Count} 筆 / 共 {Log.TotalTransactions} 筆";

    [RelayCommand]
    public void Clear()
    {
        Log.Clear();
        Refresh();
    }

    [RelayCommand]
    private void GoTo(PacketGroup? group)
    {
        if (group is not null) _editor.Reveal(group.Line);
    }

    [RelayCommand]
    private static void ToggleExpand(PacketGroup? group)
    {
        if (group is { IsWait: true }) group.IsExpanded = !group.IsExpanded;
    }
}

/// <summary>輸出面板：log 與執行訊息。</summary>
public sealed partial class OutputViewModel : ObservableObject
{
    private readonly EditorViewModel _editor;

    public OutputViewModel(EditorViewModel editor, int capacity = OutputLog.DefaultCapacity)
    {
        _editor = editor;
        Log = new OutputLog(capacity);
    }

    public OutputLog Log { get; }
    public ObservableCollection<OutputEntry> Entries => Log.Entries;

    [RelayCommand]
    private void Clear() => Log.Clear();

    [RelayCommand]
    private void GoTo(OutputEntry? entry)
    {
        if (entry?.Line is { } l) _editor.Reveal(l);
    }
}

public sealed record ProblemItem(Severity Severity, string Code, string Message, int Line, int Column)
{
    public string Location => $"{Line}:{Column}";
    public bool IsError => Severity == Severity.Error;

    /// <summary>複製用的文字，和 CLI 的診斷同一種寫法：(行,欄): error MS1101: 訊息。</summary>
    public string ToText() => $"({Line},{Column}): {(IsError ? "error" : Severity == Severity.Warning ? "warning" : "info")} {Code}: {Message}";

    public static string ToText(IEnumerable<ProblemItem> items) => string.Concat(items.Select(i => i.ToText() + "\r\n"));
}

/// <summary>問題面板：靜態檢查結果。</summary>
public sealed partial class ProblemsViewModel : ObservableObject
{
    private readonly EditorViewModel _editor;

    public ProblemsViewModel(EditorViewModel editor) => _editor = editor;

    public ObservableCollection<ProblemItem> Items { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private int _errorCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private int _warningCount;

    public string Header => ErrorCount + WarningCount == 0 ? "問題" : $"問題 ({ErrorCount} 錯誤, {WarningCount} 警告)";

    public void Update(IReadOnlyList<Diagnostic> diagnostics)
    {
        Items.Clear();
        foreach (var d in diagnostics)
            Items.Add(new ProblemItem(d.Severity, d.Code, d.Message, d.Span.StartLine, d.Span.StartCol));
        ErrorCount = diagnostics.Count(d => d.IsError);
        WarningCount = diagnostics.Count(d => d.Severity == Severity.Warning);
    }

    [RelayCommand]
    private void GoTo(ProblemItem? item)
    {
        if (item is not null) _editor.Reveal(item.Line);
    }
}
