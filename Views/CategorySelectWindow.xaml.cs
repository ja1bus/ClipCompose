using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Services;

namespace ClipCompose.Views;

/// <summary>取り込み方のプルダウンの項目。<see cref="Kind"/> が null の項目は、置き換え先を選ぶ画面を開く操作。</summary>
public sealed class ImportModeItem(ImportKind? kind, string text) : INotifyPropertyChanged
{
    private string _text = text;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ImportKind? Kind { get; } = kind;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            PropertyChanged?.Invoke(this, new(nameof(Text)));
        }
    }

    public override string ToString() => Text;
}

/// <summary>カテゴリ選択画面の 1 行。チェック・取り込み方はカテゴリ ID ごとに持つ（行の表示部品には持たせない）。</summary>
public sealed class CategoryChoice : INotifyPropertyChanged
{
    private readonly ImportModeItem _add;
    private readonly ImportModeItem _sameName = new(ImportKind.SameName, Strings.SelectModeReplace);
    private readonly ImportModeItem _target = new(ImportKind.Target, Strings.SelectModeTarget);
    private readonly ImportModeItem _choose = new(null, Strings.SelectModeChoose);
    private bool _isChecked = true;
    private bool _refreshing;
    private bool _choosePending;
    private string _resultText = "";
    private string _issueText = "";
    private RenameOption _rename = RenameOption.Hidden;

    /// <param name="import">追加インポートの指定（エクスポートなら null）。</param>
    public CategoryChoice(Category category, int count, ImportChoice? import = null)
    {
        Category = category;
        Count = count;
        Import = import;
        _add = new(ImportKind.Add, import?.SameNameId is null ? Strings.SelectModeNew : Strings.SelectModeAdd);
        Modes = [_add];
        if (import?.SameNameId is not null) Modes.Add(_sameName);
        Modes.Add(_choose);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>プルダウンで［置き換え先を選ぶ…］が選ばれた。</summary>
    public event Action<CategoryChoice>? ChooseRequested;

    public Category Category { get; }

    public string Name => Category.Name;

    public int Count { get; }

    public string CountText => string.Format(Strings.RowCountFormat, Count.ToString("N0"));

    public ImportChoice? Import { get; }

    public bool ShowDetail => Import is not null && IsChecked;

    /// <summary>追加インポートでは、末尾だけ違う長い名前も区別できるよう折り返す。</summary>
    public TextWrapping NameWrapping => Import is null ? TextWrapping.NoWrap : TextWrapping.Wrap;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            Changed();
            Changed(nameof(ShowDetail));
        }
    }

    /// <summary>
    /// プルダウンの項目。一覧ごと差し替えると、選ばれていた［置き換え先を選ぶ…］が部品の側で選ばれたまま残るため、同じ一覧の項目だけを増減する。
    /// </summary>
    public ObservableCollection<ImportModeItem> Modes { get; }

    /// <summary>プルダウンの選択。部品の入れ替えなどで来る null・表示し直す間に書き戻された値は、利用者の操作ではないので無視する。</summary>
    public ImportModeItem? SelectedMode
    {
        // 選択の変更の途中で元の値を返すと、部品の SelectedItem と実際の選択位置が食い違う。画面を開く直前の RefreshModes まで操作の項目を返す。
        get => _choosePending ? _choose : Import?.Kind switch
        {
            ImportKind.SameName => _sameName,
            ImportKind.Target => _target,
            _ => _add,
        };
        set
        {
            if (_refreshing || value is null || Import is null || value == SelectedMode) return;
            switch (value.Kind)
            {
                case null:
                    _choosePending = true;
                    ChooseRequested?.Invoke(this);
                    return;
                case ImportKind.SameName:
                    Import.UseSameName();
                    break;
                case ImportKind.Target:
                    Import.UseLastTarget();
                    break;
                default:
                    Import.UseAdd();
                    break;
            }
            RefreshModes();
        }
    }

    public string ModeName => string.Format(Strings.SelectModeNameFormat, Name);

    public string SwitchToAddName => string.Format(Strings.ButtonSwitchToAddNameFormat, Name);

    public string ChooseAgainName => string.Format(Strings.ButtonChooseAgainNameFormat, Name);

    public string ResultText
    {
        get => _resultText;
        set
        {
            if (_resultText == value) return;
            _resultText = value;
            Changed();
            Changed(nameof(DetailText));
        }
    }

    /// <summary>競合の理由（無ければ空文字）。</summary>
    public string IssueText
    {
        get => _issueText;
        set
        {
            if (_issueText == value) return;
            _issueText = value;
            Changed();
            Changed(nameof(HasIssue));
            Changed(nameof(DetailText));
        }
    }

    public bool HasIssue => IssueText.Length > 0;

    public string RenameText => string.Format(Strings.TargetRenameFormat, Name);

    /// <summary>名前を取り込み元の名前に変えるか（指定は <see cref="Import"/> が持つ。変えるのは <see cref="ToggleRename"/>）。</summary>
    public bool RenameChecked => Import?.UseSourceName == true;

    public bool ShowRename => _rename != RenameOption.Hidden;

    public bool CanRename => _rename == RenameOption.Available;

    /// <summary>名前を変えられない理由（無ければ空文字）。</summary>
    public string RenameNote => _rename == RenameOption.Blocked ? string.Format(Strings.TargetRenameInUseFormat, Name) : "";

    public bool HasRenameNote => RenameNote.Length > 0;

    /// <summary>読み上げ用の、結果・名前を変えられない理由・競合の理由（無効のチェックには Tab で届かないため、ここにも入れる）。</summary>
    public string DetailText => string.Join(" ", new[] { ResultText, RenameNote, IssueText }.Where(s => s.Length > 0));

    /// <summary>名前の変更だけを切り替える。変えられない状態・行の選択を外して隠れている間は、何もせずに false。</summary>
    public bool ToggleRename()
    {
        if (Import is null || !ShowDetail || !CanRename) return false;
        Import.SetUseSourceName(!Import.UseSourceName);
        Changed(nameof(Import));
        return true;
    }

    /// <summary>選んだ行（ファイルのカテゴリ ID）ごとの指定。</summary>
    public static Dictionary<Guid, MergeRequest> Requests(IReadOnlyList<CategoryChoice> choices) =>
        choices.Where(c => c.IsChecked).ToDictionary(c => c.Category.Id, c => c.Import!.ToRequest());

    /// <summary>全体を計画し直し、各行に取り込んだ後の名前・取り込み方・名前の変更・競合を表示する。</summary>
    public static MergePlan ShowPlan(TemplateLibrary current, TemplateLibrary file, IReadOnlyList<CategoryChoice> all)
    {
        var plan = LibraryMerge.Plan(current, file, Requests(all));
        var steps = plan.Steps.ToDictionary(p => p.Source.Id);
        var issues = plan.Issues.ToLookup(i => i.Source.Id);
        foreach (var choice in all)
        {
            choice.ResultText = steps.TryGetValue(choice.Category.Id, out var step) ? ImportText.Result(step, choice.Import!.Kind) : "";
            choice.IssueText = string.Join(Environment.NewLine, issues[choice.Category.Id].Select(ImportText.Issue));
            choice.ShowRenameOption(choice.Import!.RenameOption(current, choice.Name));
        }
        return plan;
    }

    private void ShowRenameOption(RenameOption option)
    {
        _rename = option;
        Changed(nameof(RenameChecked));
        Changed(nameof(ShowRename));
        Changed(nameof(CanRename));
        Changed(nameof(RenameNote));
        Changed(nameof(HasRenameNote));
        Changed(nameof(DetailText));
    }

    /// <summary>指定を変えた後に、項目・選択を表示し直す。</summary>
    public void RefreshModes()
    {
        _choosePending = false;
        _refreshing = true;
        try
        {
            // 置き換え先を決めた行だけ、今の状態を示す項目を出す（同じ［置き換え先を選ぶ…］をもう一度選べるように）。
            var target = Import?.Kind == ImportKind.Target;
            // 項目は差し替えず、文字だけを変える（差し替えると選択がずれる）。
            _choose.Text = target ? Strings.ButtonChooseAgain : Strings.SelectModeChoose;
            if (target && !Modes.Contains(_target)) Modes.Insert(Modes.Count - 1, _target);
            Changed(nameof(SelectedMode));
            if (!target) Modes.Remove(_target);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>読み上げ用の名前。</summary>
    public override string ToString() =>
        string.Join(", ", new[] { Name, CountText, IsChecked ? Strings.SelectChecked : Strings.SelectUnchecked, ShowDetail ? DetailText : null }
            .Where(s => !string.IsNullOrEmpty(s)));

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>追加インポートの選択画面から呼ぶ処理。</summary>
/// <param name="Refresh">全体を計画し直し、各行の結果・競合を更新する。</param>
/// <param name="ChooseTarget">置き換え先を選ぶ画面を開く（決定したら true）。</param>
/// <param name="Confirm">確認・保存する（この画面を閉じてよければ true）。</param>
public sealed record ImportFlow(Action<IReadOnlyList<CategoryChoice>> Refresh, Func<Window, CategoryChoice, bool> ChooseTarget, Func<Window, bool> Confirm);

/// <summary>
/// エクスポート・追加インポートで、カテゴリをチェックで選ぶ画面（仕様書 §11・§17.7）。初期状態はすべて選択。
/// - 検索は一覧を絞るだけで、隠れた行のチェックは変えない。一括の選択・解除は表示中の行だけに働く。
/// - 選んだカテゴリの中のテンプレートはすべて対象（個別には選ばない）。0 カテゴリでは先へ進めない。
/// - 追加インポートでは行ごとに取り込み方を選ぶ。競合が残る間は先へ進めない。確認・保存が終わるまで閉じない。
/// </summary>
public partial class CategorySelectWindow : Window
{
    private readonly List<CategoryChoice> _choices;
    private readonly ICollectionView _view;
    private readonly ImportFlow? _flow;
    private bool _updating;
    private bool _choosing;

    private CategorySelectWindow(Window owner, string prompt, string note, string okText, List<CategoryChoice> choices, ImportFlow? flow)
    {
        InitializeComponent();
        Owner = owner;
        PromptText.Text = prompt;
        NoteText.Text = note;
        OkButton.Content = okText;
        _choices = choices;
        _flow = flow;
        foreach (var choice in choices)
        {
            choice.PropertyChanged += OnChoiceChanged;
            // プルダウンが閉じ終わってから開く。
            choice.ChooseRequested += c => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ChooseTarget(c));
        }
        _view = CollectionViewSource.GetDefaultView(choices);
        _view.Filter = o => o is CategoryChoice c && Visible(c);
        if (flow is not null)
        {
            // 項目の数が違うプルダウンを使い回さない（選択が別の行へ書き戻されないように）。行が高いので画素単位でスクロールする。
            VirtualizingPanel.SetVirtualizationMode(List, VirtualizationMode.Standard);
            VirtualizingPanel.SetScrollUnit(List, ScrollUnit.Pixel);
            SourceInitialized += (_, _) => FitToMonitor();
        }
        List.ItemsSource = _view;
        if (choices.Count > 0) List.SelectedIndex = 0;
        RefreshAll();
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>エクスポート。OK なら選んだ行（チェックの付いたもの）、キャンセルなら null。</summary>
    public static IReadOnlyList<CategoryChoice>? Ask(Window owner, string prompt, string note, string okText, List<CategoryChoice> choices)
    {
        var window = new CategorySelectWindow(owner, prompt, note, okText, choices, null);
        return window.ShowDialog() == true ? [.. choices.Where(c => c.IsChecked)] : null;
    }

    /// <summary>追加インポート。確認・保存は <paramref name="flow"/> で行い、終わるかキャンセルするまで戻らない。</summary>
    public static void AskImport(Window owner, List<CategoryChoice> choices, ImportFlow flow) =>
        new CategorySelectWindow(owner, Strings.ImportSelectPrompt, Strings.ImportSelectNote, Strings.ImportSelectOk, choices, flow).ShowDialog();

    private string[] Terms => TemplateListView.Terms(SearchBox.Text);

    private bool Visible(CategoryChoice choice) => Terms.All(t => choice.Name.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>一覧の高さを、画面のあるモニターの作業領域に収まるようにする。</summary>
    private void FitToMonitor()
    {
        var area = DisplayArea.Of(new WindowInteropHelper(Owner).Handle);
        // 一覧以外（見出し・検索・案内・競合・ボタン・枠）のおよその高さ。
        const double others = 330;
        List.Height = Math.Clamp(area.Work.Height / area.Scale - others, 160, 360);
    }

    private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_updating || e.PropertyName is not (nameof(CategoryChoice.IsChecked) or nameof(CategoryChoice.SelectedMode) or nameof(CategoryChoice.Import))) return;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _flow?.Refresh(_choices);
        UpdateSummary();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _view is null) return;
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _view.Refresh();
        if (List.SelectedItem is null && !_view.IsEmpty) List.SelectedIndex = 0;
        UpdateSummary();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => SetVisible(true);

    private void OnSelectNone(object sender, RoutedEventArgs e) => SetVisible(false);

    private void SetVisible(bool value)
    {
        _updating = true;
        try
        {
            foreach (var choice in _choices.Where(Visible)) choice.IsChecked = value;
        }
        finally
        {
            _updating = false;
        }
        RefreshAll();
    }

    // ---- キーボード ----

    /// <summary>
    /// 行にフォーカスがあるときの Space でチェックを切り替える（行の中のボタン・プルダウンの Space は奪わない）。
    /// 追加インポートでは、Tab で行 → プルダウン → 名前の変更 → 競合のボタン → 一覧の次の部品の順に動かす（既定の一覧は行の中の部品に入らない）。
    /// </summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not (ListBoxItem or ListBox)) return;
            if (((e.OriginalSource as ListBoxItem)?.DataContext ?? List.SelectedItem) is not CategoryChoice choice) return;
            choice.IsChecked = !choice.IsChecked;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Tab || _flow is null || (Keyboard.Modifiers & ~ModifierKeys.Shift) != 0) return;
        if (e.OriginalSource is not UIElement source || source is ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
        if (RowOf(source) is not { } row) return;
        var back = Keyboard.Modifiers == ModifierKeys.Shift;
        var parts = Parts(row);
        var index = parts.IndexOf(source);
        if (index < 0)
        {
            if (back || parts.Count == 0) return; // 行から前へは既定の動き（一覧の前の部品へ）
            parts[0].Focus();
        }
        else if (back)
        {
            if (index == 0) row.Focus();
            else parts[index - 1].Focus();
        }
        else if (index + 1 < parts.Count)
        {
            parts[index + 1].Focus();
        }
        else
        {
            return; // 最後の部品からは既定の動き（一覧の次の部品へ）
        }
        e.Handled = true;
    }

    /// <summary>閉じたプルダウンでは、キーで取り込み方を変えない（↑↓ は一覧を開くだけ。決めるのは Enter かクリック）。</summary>
    private void OnModeKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } box || Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Up or Key.Down:
                box.IsDropDownOpen = true;
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown:
                e.Handled = true;
                break;
        }
    }

    /// <summary>閉じたプルダウンの上のホイールは、取り込み方を変えずに一覧のスクロールに回す。</summary>
    private void OnModeWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } box || VisualTreeHelper.GetParent(box) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = box });
    }

    private static ListBoxItem? RowOf(DependencyObject? element)
    {
        while (element is not null and not ListBoxItem) element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as ListBoxItem;
    }

    /// <summary>行の中の、いま操作できる部品（プルダウン・名前の変更・競合のボタン）。行の選択のチェックは Focusable でないので入らない。</summary>
    private static List<UIElement> Parts(DependencyObject root)
    {
        var parts = new List<UIElement>();
        Collect(root);
        return parts;

        void Collect(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is not (ComboBox or CheckBox or Button)) Collect(child);
                else if (child is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } part) parts.Add(part);
            }
        }
    }

    // ---- 取り込み方 ----

    /// <summary>行での名前の変更。上の行の高さが変わっても、操作した行を画面の同じ位置に保つ（仕様書 §17.5）。</summary>
    private void OnRenameToggle(object? sender, EventArgs e)
    {
        if (sender is not RenameCheckBox { DataContext: CategoryChoice choice } box || RowOf(box) is not { } row) return;
        var top = TopOf(row);
        var focused = box.IsKeyboardFocused;
        if (!choice.ToggleRename()) return;
        // 名前が使用中のまま OFF に戻すと無効になり、フォーカスを持てない。
        if (focused && !choice.CanRename) FocusRow(choice);
        KeepRowAt(choice, top);
    }

    private double TopOf(ListBoxItem row) => row.TranslatePoint(default, List).Y;

    private void KeepRowAt(CategoryChoice choice, double top)
    {
        if (ScrollerOf(List) is not { } scroller) return;
        // 画面外の行の高さは見積もりのため、直した後にもう一度ずれることがある。
        for (var i = 0; i < 3; i++)
        {
            List.UpdateLayout();
            if (List.ItemContainerGenerator.ContainerFromItem(choice) is not ListBoxItem row) return;
            var moved = TopOf(row) - top;
            if (Math.Abs(moved) < 0.5) return;
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + moved);
        }
        List.UpdateLayout();
    }

    private static ScrollViewer? ScrollerOf(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? ScrollerOf(child)) is { } found) return found;
        }
        return null;
    }

    private void OnSwitchToAdd(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CategoryChoice { Import: { } import } choice) return;
        import.UseAdd();
        choice.RefreshModes();
        FocusRow(choice);
    }

    private void OnChooseAgain(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CategoryChoice choice) ChooseTarget(choice);
    }

    private void ChooseTarget(CategoryChoice choice)
    {
        if (_flow is null || !IsVisible || _choosing) return;
        _choosing = true;
        try
        {
            // 操作の項目が選ばれたままに見えないよう、今の取り込み方の表示に戻してから開く。
            choice.RefreshModes();
            if (_flow.ChooseTarget(this, choice)) choice.RefreshModes();
        }
        finally
        {
            _choosing = false;
        }
        if (IsVisible) FocusRow(choice);
    }

    /// <summary>行のプルダウンへフォーカスを戻す。</summary>
    private void FocusRow(CategoryChoice choice)
    {
        List.SelectedItem = choice;
        List.ScrollIntoView(choice);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(choice) is not ListBoxItem row) return;
        (Parts(row).FirstOrDefault() ?? row).Focus();
    }

    private void UpdateSummary()
    {
        var chosen = _choices.Where(c => c.IsChecked).ToList();
        var hidden = chosen.Count(c => !Visible(c));
        var text = string.Format(Strings.SelectSummaryFormat, chosen.Count.ToString("N0"), chosen.Sum(c => c.Count).ToString("N0"));
        if (hidden > 0) text += " " + string.Format(Strings.SelectHiddenFormat, hidden.ToString("N0"));
        SummaryText.Text = text;
        var conflicts = chosen.Where(c => c.HasIssue).Select(c => (c.Name, !Visible(c))).ToList();
        ConflictText.Text = ImportText.ConflictSummary(conflicts);
        ConflictText.Visibility = conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OkButton.IsEnabled = chosen.Count > 0 && conflicts.Count == 0;
        if (_flow is not null) OkButton.Content = chosen.Any(c => c.Import!.Kind != ImportKind.Add) ? Strings.ImportSelectReview : Strings.ImportSelectOk;
        NoMatch.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!_choices.Any(c => c.IsChecked)) return;
        if (_flow is null)
        {
            DialogResult = true;
            return;
        }
        var close = _flow.Confirm(this);
        if (!IsVisible) return; // アプリの終了で閉じられた
        if (close) DialogResult = true;
        else RefreshAll();
    }
}
