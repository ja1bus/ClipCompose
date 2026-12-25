using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Services;

namespace ClipCompose.Views;

/// <summary>置き換え先の一覧の行。<see cref="ToString"/> は読み上げ用。</summary>
public sealed class TargetRow(Category category, int count)
{
    public Category Category { get; } = category;

    public int Count { get; } = count;

    public string Name => Category.Name;

    public string CountText => string.Format(Strings.RowCountFormat, Count.ToString("N0"));

    public override string ToString() => $"{Name}, {CountText}";
}

/// <summary>
/// 追加インポートの置き換え先を、既存のカテゴリから選ぶ画面（仕様書 §17.8）。
/// 初回は未選択で、検索で 1 件になっても自動では選ばない。選んだ後に検索で隠れても指定は保つ。決定したときだけ指定を変える。
/// </summary>
public sealed class TargetSelectWindow : Window
{
    private readonly TemplateLibrary _library;
    private readonly Category _source;
    private readonly List<TargetRow> _rows;
    private readonly TextBox _search;
    private readonly ListBox _list;
    private readonly TextBlock _noMatch;
    private readonly TextBlock _chosen;
    private readonly RenameCheckBox _rename;
    private readonly TextBlock _renameNote;
    private readonly Button _ok;
    private TargetRow? _target;
    private bool _wantRename;
    private bool _filtering;

    private TargetSelectWindow(Window owner, TemplateLibrary library, Category source, int count, ImportChoice choice)
    {
        _library = library;
        _source = source;
        _rows = [.. library.Categories.Select(c => new TargetRow(c, library.CountIn(c.Id)))];
        Owner = owner;
        Title = Strings.TargetTitle;
        FontFamily = UiFont.Family;
        FontSize = 13;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _search = new TextBox { Padding = new Thickness(4, 3, 4, 3), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_search, Strings.SelectSearch);
        var placeholder = new TextBlock
        {
            Text = Strings.SelectSearch,
            Foreground = Brushes.Gray,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var searchPanel = new Grid { Margin = new Thickness(0, 8, 0, 6) };
        searchPanel.Children.Add(_search);
        searchPanel.Children.Add(placeholder);

        var area = DisplayArea.Of(new WindowInteropHelper(owner).Handle);
        _list = new ListBox
        {
            Height = Math.Clamp(area.Work.Height / area.Scale - 360, 120, 240),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = RowTemplate(),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_list, Strings.TargetPrompt);
        _noMatch = new TextBlock
        {
            Text = Strings.SelectNoMatch,
            Foreground = Brushes.Gray,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var listPanel = new Grid();
        listPanel.Children.Add(_list);
        listPanel.Children.Add(_noMatch);

        _chosen = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetLiveSetting(_chosen, AutomationLiveSetting.Polite);
        // 名前の「_」がアクセスキーにならないよう、文字列ではなく TextBlock を入れる。
        var renameText = string.Format(Strings.TargetRenameFormat, source.Name);
        _rename = new RenameCheckBox { Content = new TextBlock { Text = renameText, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(_rename, renameText);
        _renameNote = new TextBlock
        {
            Text = string.Format(Strings.TargetRenameInUseFormat, source.Name),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
            Margin = new Thickness(20, 2, 0, 0),
        };
        _ok = new Button { Content = Strings.ButtonDecide, IsDefault = true, MinWidth = 88, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Strings.ButtonCancel, IsCancel = true, MinWidth = 88, Padding = new Thickness(10, 3, 10, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = string.Format(Strings.TargetSourceFormat, source.Name, count.ToString("N0")), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = Strings.TargetPrompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(searchPanel);
        panel.Children.Add(listPanel);
        panel.Children.Add(_chosen);
        panel.Children.Add(_rename);
        panel.Children.Add(_renameNote);
        panel.Children.Add(buttons);
        Content = panel;

        // 前に決定した指定があれば見せる（そのカテゴリがもう無ければ未選択）。
        _target = choice.LastTarget is { } last ? _rows.FirstOrDefault(r => r.Category.Id == last.Id) : null;
        _wantRename = _target is not null && choice.UseSourceName;
        ApplyFilter();
        UpdateState();

        _search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (_filtering) return; // 絞り込みで選択が外れただけなら、指定は変えない
            _target = _list.SelectedItem as TargetRow;
            UpdateState();
        };
        // どの操作でも希望の値を変え、表示はそこから決める（Click は ＋・− のキーや読み上げソフトの Toggle では発生しない）。
        _rename.ToggleRequested += (_, _) =>
        {
            _wantRename = _rename.IsChecked != true;
            UpdateState();
        };
        _ok.Click += (_, _) =>
        {
            if (_target is not null) DialogResult = true;
        };
        Loaded += (_, _) =>
        {
            if (_target is not null) _list.ScrollIntoView(_target);
            _search.Focus();
        };
    }

    /// <summary>置き換え先を選ぶ。決定したら <paramref name="choice"/> を変えて true、キャンセルなら何も変えずに false。</summary>
    public static bool Ask(Window owner, TemplateLibrary library, Category source, int count, ImportChoice choice)
    {
        var window = new TargetSelectWindow(owner, library, source, count, choice);
        if (window.ShowDialog() != true || window._target is not { } target) return false;
        choice.Decide(new ImportTarget(target.Category.Id, target.Name), window._rename.IsChecked == true);
        return true;
    }

    private void ApplyFilter()
    {
        var terms = TemplateListView.Terms(_search.Text);
        var rows = _rows.Where(r => terms.All(t => r.Name.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        _filtering = true;
        try
        {
            _list.ItemsSource = rows;
            _list.SelectedItem = _target is not null && rows.Contains(_target) ? _target : null;
        }
        finally
        {
            _filtering = false;
        }
        _noMatch.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateState()
    {
        _chosen.Text = _target is null ? Strings.TargetNone : string.Format(Strings.TargetChosenFormat, _target.Name, _target.Count.ToString("N0"));
        _ok.IsEnabled = _target is not null;
        // 置き換え先以外の既存カテゴリが使っている名前には変えられない。
        var inUse = LibraryMerge.NameUser(_library, _target?.Category.Id, _source.Name) is not null;
        _rename.IsEnabled = !inUse && _target?.Name != _source.Name;
        _rename.IsChecked = _rename.IsEnabled && _wantRename;
        _renameNote.Visibility = inUse ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>名前（折り返す）と件数。</summary>
    private static DataTemplate RowTemplate()
    {
        var count = new FrameworkElementFactory(typeof(TextBlock));
        count.SetBinding(TextBlock.TextProperty, new Binding(nameof(TargetRow.CountText)));
        count.SetValue(DockPanel.DockProperty, Dock.Right);
        count.SetValue(TextBlock.ForegroundProperty, Brushes.DimGray);
        count.SetValue(MarginProperty, new Thickness(8, 0, 0, 0));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(TargetRow.Name)));
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        panel.SetValue(MarginProperty, new Thickness(2, 3, 4, 3));
        panel.AppendChild(count);
        panel.AppendChild(name);
        return new DataTemplate(typeof(TargetRow)) { VisualTree = panel };
    }
}
