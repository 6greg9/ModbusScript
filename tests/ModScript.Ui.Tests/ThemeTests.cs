using System.ComponentModel;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using ModScript.Ui.Core.Services;
using ModScript.Ui.Editor;
using ModScript.Ui.Infrastructure;
using static ModScript.Ui.Tests.TestSupport;

namespace ModScript.Ui.Tests;

public class ThemeTests
{
    private static string UiSourceDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "ModScript.Ui"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "src", "ModScript.Ui");
        }
    }

    private static ResourceDictionary LoadColors(string name) =>
        (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri($"avares://ModScript.Ui/Themes/{name}"));

    [Fact]
    public Task ColorDictionaries_HaveSameKeys_AndCoverEveryDynamicResource() => OnDispatcher(_ =>
    {
        var light = LoadColors("Colors.Light.axaml");
        var dark = LoadColors("Colors.Dark.axaml");
        var lightKeys = light.Keys.Cast<string>().Order().ToList();
        var darkKeys = dark.Keys.Cast<string>().Order().ToList();
        Assert.Equal(lightKeys, darkKeys);
        Assert.All(lightKeys, k => Assert.IsAssignableFrom<ISolidColorBrush>(light[k]));

        // Theme.axaml、MainWindow.axaml 與各面板用到的每個 DynamicResource 都要在色彩字典裡
        var used = new[] { "Themes/Theme.axaml", "Views/MainWindow.axaml" }
            .Concat(Directory.GetFiles(Path.Combine(UiSourceDir, "Views", "Panes"), "*.axaml").Select(f => Path.GetRelativePath(UiSourceDir, f)))
            .SelectMany(f => Regex.Matches(File.ReadAllText(Path.Combine(UiSourceDir, f)), @"\{DynamicResource ([A-Za-z0-9_]+)\}").Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(lightKeys));
        return Task.CompletedTask;
    });

    [Fact]
    public Task DarkColors_AreActuallyDark() => OnDispatcher(_ =>
    {
        static double Luma(ResourceDictionary d, string key)
        {
            var c = Assert.IsAssignableFrom<ISolidColorBrush>(d[key]).Color;
            return 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
        }
        var light = LoadColors("Colors.Light.axaml");
        var dark = LoadColors("Colors.Dark.axaml");
        foreach (var key in new[] { "WindowBack", "PanelBack", "ToolbarBack" })
        {
            Assert.True(Luma(light, key) > 200, key);
            Assert.True(Luma(dark, key) < 50, key);
        }
        Assert.True(Luma(dark, "Text") - Luma(dark, "PanelBack") > 150, "深色主題文字對比不足");
        return Task.CompletedTask;
    });

    [Fact]
    public Task SyntaxHighlighting_LoadsForBothThemes_WithDifferentColors() => OnDispatcher(_ =>
    {
        var light = ScriptEditor.LoadHighlighting(EditorPalette.Light);
        var dark = ScriptEditor.LoadHighlighting(EditorPalette.Dark);
        foreach (var name in EditorPalette.Light.Syntax.Keys)
        {
            var l = light.GetNamedColor(name).Foreground.GetColor(null);
            var d = dark.GetNamedColor(name).Foreground.GetColor(null);
            Assert.NotNull(l);
            Assert.NotEqual(l, d);
        }
        Assert.Equal(EditorPalette.Light.Syntax.Keys.Order(), EditorPalette.Dark.Syntax.Keys.Order());
        return Task.CompletedTask;
    });

    [Fact]
    public Task ThemeService_SetMode_PersistsAndNotifies() => OnDispatcher(_ =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"modscript-theme-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettingsService(path);
            using var svc = new ThemeService(settings, Application.Current!);
            int changed = 0;
            svc.Changed += (_, _) => changed++;

            Assert.Equal(AppThemeMode.System, svc.Mode);
            Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);

            svc.SetMode(AppThemeMode.Dark);
            Assert.True(svc.IsDark);
            svc.SetMode(AppThemeMode.Dark);          // 相同模式不重複通知
            Assert.Equal(1, changed);
            Assert.Equal(ThemeVariant.Dark, Application.Current.RequestedThemeVariant);
            Assert.Equal(AppThemeMode.Dark, new AppSettingsService(path).Current.Theme);
        }
        finally { File.Delete(path); }
        return Task.CompletedTask;
    });

    [Fact]
    public void AppSettings_RoundTrip_AndCorruptFileFallsBack()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"modscript-settings-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "sub", "settings.json");
        try
        {
            var s = new AppSettingsService(path);
            Assert.Equal(AppThemeMode.System, s.Current.Theme);   // 檔案不存在 → 預設
            s.Update(x => x with { Theme = AppThemeMode.Light });
            Assert.Contains("\"Light\"", File.ReadAllText(path));
            Assert.Equal(AppThemeMode.Light, new AppSettingsService(path).Current.Theme);

            File.WriteAllText(path, "{ not json");
            Assert.Equal(AppThemeMode.System, new AppSettingsService(path).Current.Theme);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public Task ViewModel_CyclesTheme() => OnDispatcher(s =>
    {
        var f = VmFixture.Create(s);
        var vm = f.Vm;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(("跟隨系統", false), (vm.ThemeLabel, vm.IsDarkTheme));
        vm.CycleThemeCommand.Execute(null);
        Assert.Equal((AppThemeMode.Light, "淺色", false), (vm.ThemeMode, vm.ThemeLabel, vm.IsDarkTheme));
        vm.CycleThemeCommand.Execute(null);
        Assert.Equal((AppThemeMode.Dark, "深色", true), (vm.ThemeMode, vm.ThemeLabel, vm.IsDarkTheme));
        vm.CycleThemeCommand.Execute(null);
        Assert.Equal(AppThemeMode.System, vm.ThemeMode);
        Assert.Contains(string.Empty, changed);    // 通知所有繫結（IsDarkTheme、ThemeLabel）
        return Task.CompletedTask;
    });
}
