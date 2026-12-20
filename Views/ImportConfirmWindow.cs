using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Services;

namespace ClipCompose.Views;

public enum ImportConfirmAnswer
{
    /// <summary>取り込みをやめる（Esc・× も同じ）。</summary>
    Cancel,

    /// <summary>指定を残して選択画面に戻る。</summary>
    Back,

    Run,
}

/// <summary>
/// 置き換えを含む追加インポートの最終確認（仕様書 §17.9）。既定のボタンは置かず、初期のフォーカスは［戻る］（Enter の連打で保存しない）。
/// </summary>
public sealed class ImportConfirmWindow : Window
{
    private ImportConfirmAnswer _answer = ImportConfirmAnswer.Cancel;

    private ImportConfirmWindow(Window owner, ImportPreview preview, string notice)
    {
        Owner = owner;
        Title = Strings.ImportConfirmTitle;
        FontFamily = UiFont.Family;
        FontSize = 13;
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(16) };
        if (notice.Length > 0)
            panel.Children.Add(new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var summary = new TextBlock { Text = ImportText.Summary(preview), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        // 消えるもの（テンプレート・固定）があれば赤字にする。
        if (preview.Result.RemovedTemplateIds.Count > 0 || preview.Unpins.Count > 0) summary.Foreground = Brushes.Firebrick;
        panel.Children.Add(summary);

        var area = DisplayArea.Of(new WindowInteropHelper(owner).Handle);
        var details = new TextBox
        {
            Text = ImportText.Details(preview),
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 10, 0, 0),
            MinHeight = 120,
            MaxHeight = Math.Clamp(area.Work.Height / area.Scale - 260, 160, 420),
        };
        AutomationProperties.SetName(details, Strings.ImportConfirmTitle);
        panel.Children.Add(details);
        panel.Children.Add(new TextBlock { Text = Strings.ImportConfirmNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

        var back = NewButton(Strings.ButtonBack, ImportConfirmAnswer.Back);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(NewButton(Strings.ButtonImportRun, ImportConfirmAnswer.Run));
        buttons.Children.Add(back);
        buttons.Children.Add(new Button { Content = Strings.ButtonCancel, IsCancel = true, MinWidth = 88, Padding = new Thickness(10, 3, 10, 3) });
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => back.Focus();
    }

    /// <param name="notice">データが変わって確認し直すときの案内（初回は空文字）。</param>
    public static ImportConfirmAnswer Ask(Window owner, ImportPreview preview, string notice)
    {
        var window = new ImportConfirmWindow(owner, preview, notice);
        return window.ShowDialog() == true ? window._answer : ImportConfirmAnswer.Cancel;
    }

    private Button NewButton(string text, ImportConfirmAnswer answer)
    {
        var button = new Button { Content = text, MinWidth = 88, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) =>
        {
            _answer = answer;
            DialogResult = true;
        };
        return button;
    }
}
