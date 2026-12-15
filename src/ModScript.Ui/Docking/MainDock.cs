using System.ComponentModel;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using ModScript.Ui.ViewModels;

namespace ModScript.Ui.Docking;

// ───────────── 可停靠的面板（D-054） ─────────────

/// <summary>面板共用的設定：只能在主視窗內拖曳停靠，不能關閉、浮動或釘選（D-054 的範圍）。</summary>
internal interface IPane
{
    MainViewModel Main { get; }
}

internal sealed class EditorDocument : Document, IPane
{
    public EditorDocument(MainViewModel main)
    {
        Main = main;
        Id = "Editor";
        Title = main.DocumentName;
        CanClose = false;
        CanFloat = false;
        CanPin = false;
    }

    public MainViewModel Main { get; }
}

internal sealed class PaneTool : Tool, IPane
{
    public PaneTool(MainViewModel main, string id, string title)
    {
        Main = main;
        Id = id;
        Title = title;
        CanClose = false;
        CanFloat = false;
        CanPin = false;
    }

    public MainViewModel Main { get; }
}

/// <summary>
/// 主視窗的停靠版面：上方是編輯器（佔滿寬度），下方是「輸出 · 封包 · 問題」。
/// 同步 MainViewModel 的 <see cref="MainViewModel.SelectedBottomTab"/>、檔名與問題數到面板。
/// </summary>
internal sealed class MainDockFactory : Factory
{
    private readonly MainViewModel _main;

    public MainDockFactory(MainViewModel main)
    {
        _main = main;
        Editor = new EditorDocument(main);
        Output = new PaneTool(main, "Output", "輸出");
        Packets = new PaneTool(main, "Packets", "封包");
        Problems = new PaneTool(main, "Problems", main.Problems.Header);
    }

    public EditorDocument Editor { get; }
    public PaneTool Output { get; }
    public PaneTool Packets { get; }
    public PaneTool Problems { get; }

    /// <summary>下方分頁的順序，和 MainViewModel 的分頁索引對應。</summary>
    private PaneTool[] BottomTools => [Output, Packets, Problems];

    public override IRootDock CreateLayout()
    {
        var documents = new DocumentDock
        {
            Id = "Documents",
            Proportion = 0.7,
            IsCollapsable = false,
            CanCreateDocument = false,
            ActiveDockable = Editor,
            VisibleDockables = CreateList<IDockable>(Editor),
        };
        var bottom = new ToolDock
        {
            Id = "BottomDock",
            Proportion = 0.3,
            Alignment = Alignment.Bottom,
            ActiveDockable = Output,
            VisibleDockables = CreateList<IDockable>(Output, Packets, Problems),
        };
        var main = new ProportionalDock
        {
            Orientation = Orientation.Vertical,
            VisibleDockables = CreateList<IDockable>(documents, new ProportionalDockSplitter(), bottom),
        };

        var root = CreateRootDock();
        root.Id = "Root";
        root.IsCollapsable = false;
        root.ActiveDockable = main;
        root.DefaultDockable = main;
        root.VisibleDockables = CreateList<IDockable>(main);
        return root;
    }

    /// <summary>開始同步 VM 與面板；回傳停止同步的動作。</summary>
    public IDisposable Bind()
    {
        void OnMainChanged(object? s, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.SelectedBottomTab):
                    if (_main.SelectedBottomTab is var i && i >= 0 && i < BottomTools.Length && BottomTools[i].Owner is not null)
                        SetActiveDockable(BottomTools[i]);
                    break;
                case nameof(MainViewModel.DocumentName):
                    Editor.Title = _main.DocumentName;
                    break;
            }
        }
        void OnProblemsChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProblemsViewModel.Header)) Problems.Title = _main.Problems.Header;
        }
        void OnActiveChanged(object? s, Dock.Model.Core.Events.ActiveDockableChangedEventArgs e)
        {
            var i = Array.IndexOf(BottomTools, e.Dockable as PaneTool);
            if (i >= 0 && _main.SelectedBottomTab != i) _main.SelectedBottomTab = i;
        }

        _main.PropertyChanged += OnMainChanged;
        _main.Problems.PropertyChanged += OnProblemsChanged;
        ActiveDockableChanged += OnActiveChanged;
        return new Unbind(() =>
        {
            _main.PropertyChanged -= OnMainChanged;
            _main.Problems.PropertyChanged -= OnProblemsChanged;
            ActiveDockableChanged -= OnActiveChanged;
        });
    }

    private sealed class Unbind(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

/// <summary>面板 → 畫面。面板的 DataContext 是 MainViewModel，所以面板內的綁定和原本的 MainWindow 相同。</summary>
internal sealed class PaneViewLocator : Avalonia.Controls.Templates.IDataTemplate
{
    public Avalonia.Controls.Control? Build(object? data) => data switch
    {
        EditorDocument d => new Views.Panes.EditorPane { DataContext = d.Main },
        PaneTool { Id: "Output" } t => new Views.Panes.OutputPane { DataContext = t.Main },
        PaneTool { Id: "Packets" } t => new Views.Panes.PacketsPane { DataContext = t.Main },
        PaneTool { Id: "Problems" } t => new Views.Panes.ProblemsPane { DataContext = t.Main },
        _ => null,
    };

    public bool Match(object? data) => data is IPane;
}
