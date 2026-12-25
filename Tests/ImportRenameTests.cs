using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Core.Settings;
using ClipCompose.Core.Storage;

namespace ClipCompose.Tests;

/// <summary>行での名前の変更（docs/verification.md の 20261224-import-rename-in-row の T-01〜T-03）。旧節の T 番号とは別。</summary>
public sealed class ImportRenameTests
{
    private const string NewName = "アプリ開発 v1.1";
    private readonly ImportData _d = new();

    private ImportTarget TargetX => new(_d.X, "アプリ開発 v1.0");

    private static ImportChoice Decided(ImportTarget target, bool rename = false, Guid? sameName = null)
    {
        var choice = new ImportChoice(sameName);
        choice.Decide(target, rename);
        return choice;
    }

    private static MergePlan PlanOne(TemplateLibrary current, TemplateLibrary file, Guid source, ImportChoice choice) =>
        LibraryMerge.Plan(current, file, new Dictionary<Guid, MergeRequest> { [source] = choice.ToRequest() });

    [Fact] // T-01 (a)
    public void Rename_can_not_be_set_without_a_chosen_target()
    {
        var choice = new ImportChoice(_d.M);
        Assert.False(choice.UseSourceName);
        choice.SetUseSourceName(true);
        Assert.Equal((false, MergeRequest.Add), (choice.UseSourceName, choice.ToRequest()));
        choice.UseSameName();
        choice.SetUseSourceName(true);
        Assert.Equal((false, MergeRequest.Replace(_d.M)), (choice.UseSourceName, choice.ToRequest()));
    }

    [Fact] // T-01 (b)(c)(d)
    public void Rename_alone_is_switched_and_kept_until_decided_again()
    {
        var choice = Decided(TargetX);
        foreach (var value in new[] { true, false, true })
        {
            choice.SetUseSourceName(value);
            Assert.Equal(MergeRequest.Replace(_d.X, value), choice.ToRequest());
            Assert.Equal((ImportKind.Target, TargetX), (choice.Kind, choice.LastTarget));
        }
        choice.UseAdd();
        choice.SetUseSourceName(false); // 新規追加の間は変えない
        Assert.Equal((MergeRequest.Add, TargetX, true), (choice.ToRequest(), choice.LastTarget, choice.UseSourceName));
        choice.UseLastTarget();
        Assert.Equal(MergeRequest.Replace(_d.X, true), choice.ToRequest());
        choice.Decide(new ImportTarget(_d.E, "空"), false);
        Assert.Equal(MergeRequest.Replace(_d.E), choice.ToRequest());
    }

    [Fact] // T-02 (a)〜(e)
    public void Row_state_matches_the_plan()
    {
        Assert.Equal(RenameOption.Hidden, new ImportChoice(null).RenameOption(_d.Current, NewName)); // (a)
        var same = new ImportChoice(_d.M);
        same.UseSameName();
        Assert.Equal(RenameOption.Hidden, same.RenameOption(_d.Current, "メール"));

        var caseOnly = ImportData.Library(("アプリ開発 V1.0", ["t"]));
        AssertRow(_d.File, _d.F1, TargetX, RenameOption.Available, false); // (b)
        AssertRow(_d.File, _d.F2, new(_d.M, "メール"), RenameOption.Hidden, false); // (c)
        AssertRow(caseOnly, caseOnly.Categories[0].Id, TargetX, RenameOption.Available, false); // (d)
        AssertRow(_d.File, _d.F2, TargetX, RenameOption.Blocked, true); // (e)

        void AssertRow(TemplateLibrary file, Guid source, ImportTarget target, RenameOption expected, bool inUse)
        {
            var name = file.FindCategory(source)!.Name;
            Assert.Equal(expected, Decided(target).RenameOption(_d.Current, name));
            Assert.Empty(PlanOne(_d.Current, file, source, Decided(target)).Issues);
            Assert.Equal(inUse, PlanOne(_d.Current, file, source, Decided(target, true)).Issues.Any(i => i.Kind == MergeIssueKind.NameInUse));
            Assert.Equal(inUse, LibraryMerge.NameUser(_d.Current, target.Id, name) is not null);
        }
    }

    [Fact] // T-02 (f)(g)
    public void A_name_taken_later_can_still_be_switched_off()
    {
        var choice = Decided(TargetX, true);
        var taken = _d.Current.AddCategory(NewName).Library!;
        Assert.Equal(RenameOption.Available, choice.RenameOption(taken, NewName));
        Assert.Equal(MergeIssueKind.NameInUse, Assert.Single(PlanOne(taken, _d.File, _d.F1, choice).Issues).Kind);
        choice.SetUseSourceName(false);
        Assert.Equal(RenameOption.Blocked, choice.RenameOption(taken, NewName));
        Assert.Empty(PlanOne(taken, _d.File, _d.F1, choice).Issues);
    }

    [Theory] // T-02 (h)(i)
    [InlineData(false)]
    [InlineData(true)]
    public void Row_state_uses_the_current_data(bool rename)
    {
        var choice = Decided(TargetX, rename);
        var missing = new TemplateLibrary([.. _d.Current.Categories.Where(c => c.Id != _d.X)], [.. _d.Current.Templates.Where(t => t.CategoryId != _d.X)]);
        Assert.Equal(RenameOption.Hidden, choice.RenameOption(missing, NewName));
        Assert.Equal(MergeIssueKind.TargetMissing, Assert.Single(PlanOne(missing, _d.File, _d.F1, choice).Issues).Kind);
        var renamed = new TemplateLibrary([.. _d.Current.Categories.Select(c => c.Id == _d.X ? c with { Name = NewName } : c)], _d.Current.Templates);
        Assert.Equal(RenameOption.Hidden, choice.RenameOption(renamed, NewName));
    }

    [Fact] // T-03
    public void Switching_changes_the_result_the_confirmation_and_the_saved_name()
    {
        using var _ = new UiCultureScope("ja");
        const string kept = "置き換え先:「アプリ開発 v1.0」 → 取り込み後も同じ名前";
        const string changed = "置き換え先:「アプリ開発 v1.0」 → 取り込み後:「アプリ開発 v1.1」";
        var choice = Decided(TargetX);
        foreach (var on in new[] { false, true, false, true })
        {
            choice.SetUseSourceName(on);
            var plan = PlanOne(_d.Current, _d.File, _d.F1, choice);
            Assert.Equal(on ? changed : kept, ImportText.Result(Assert.Single(plan.Steps), choice.Kind));
            var details = ImportText.Details(Preview());
            Assert.Equal(on, details.Contains("取り込み後の名前:「アプリ開発 v1.1」（変更あり）"));
            Assert.Equal(!on, details.Contains("取り込み後の名前:「アプリ開発 v1.0」（変更なし）"));
        }

        using var dir = new TempDirectory();
        var templates = new TemplateStore(dir.Path);
        var settings = new SettingsStore(dir.Path);
        Assert.True(templates.Save(_d.Current).Succeeded);
        Assert.True(settings.Save(_d.Settings).Succeeded);
        var outcome = ImportProcedure.Append(templates, settings, _d.Settings, Preview());
        Assert.True(outcome.Succeeded, outcome.Problem);
        var saved = new TemplateStore(dir.Path).Load().Library;
        Assert.Equal([new(_d.X, NewName), new(_d.M, "メール"), new(_d.E, "空")], saved.Categories);
        var contents = saved.TemplatesIn(_d.X).ToList();
        Assert.Equal(["設計", "要件", "新規"], contents.Select(t => t.Name));
        Assert.Equal([_d.X2, _d.X1], contents.Take(2).Select(t => t.Id));
        Assert.Equal([_d.X1, null, _d.M1], new SettingsStore(dir.Path).Load().Settings.FixedSlots.Select(s => s.TemplateId));

        ImportPreview Preview() => _d.Preview(new Dictionary<Guid, MergeRequest> { [_d.F1] = choice.ToRequest() });
    }

    [Theory] // T-03（別の行の採番）
    [InlineData(false)]
    [InlineData(true)]
    public void Another_row_keeps_its_choice_while_its_number_follows(bool reversed)
    {
        using var _ = new UiCultureScope("ja");
        var current = ImportData.Library(("A", []), ("B", []));
        var file = reversed ? ImportData.Library(("A（取り込み）", []), ("A", [])) : ImportData.Library(("A", []), ("A（取り込み）", []));
        var added = new ImportChoice(current.Categories[0].Id);
        var replaced = Decided(new(current.Categories[1].Id, "B"));
        foreach (var on in new[] { true, false })
        {
            replaced.SetUseSourceName(on);
            var plan = LibraryMerge.Plan(current, file, file.Categories.ToDictionary(c => c.Id, c => (c.Name == "A" ? added : replaced).ToRequest()));
            Assert.Empty(plan.Issues);
            Assert.Equal(on ? "A（取り込み 2）" : "A（取り込み）", plan.Steps.Single(s => !s.IsReplace).ResultName);
            Assert.Equal(MergeRequest.Add, added.ToRequest());
        }
    }
}
