using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ClipCompose.Core.Execution;
using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Core.Settings;
using ClipCompose.Core.Storage;

namespace ClipCompose.Tests;

/// <summary>取り込み方だけを渡す従来の書き方（置き換えは、画面と同じく同名カテゴリの ID を入れる）。</summary>
internal static class MergeTestExtensions
{
    public static MergePlan PlanByName(TemplateLibrary current, TemplateLibrary file, IReadOnlyDictionary<Guid, MergeMode> modes) =>
        LibraryMerge.Plan(current, file, modes.ToDictionary(p => p.Key, p => p.Value == MergeMode.AddAsNew
            ? MergeRequest.Add
            : MergeRequest.Replace(LibraryMerge.SameName(current, file.FindCategory(p.Key)!.Name)!.Id)));
}

/// <summary>試験表（docs/verification.md の 20261220-import-replace-target）の Q1・Q2。</summary>
internal sealed class ImportData
{
    public ImportData()
    {
        Current = new TemplateLibrary(
            [new(X, "アプリ開発 v1.0"), new(M, "メール"), new(E, "空")],
            [
                new(X1, X, "要件", "BODY-x1"), new(X2, X, "設計", "BODY-x2"), new(X3, X, "独自メモ", "BODY-x3"),
                new(M1, M, "お礼", "BODY-m1"), new(M2, M, "返信", "BODY-m2"),
            ]);
        File = new TemplateLibrary(
            [new(F1, "アプリ開発 v1.1"), new(F2, "メール"), new(F3, "翻訳"), new(F4, "空の新版")],
            [
                new(Guid.NewGuid(), F1, "設計", "BODY-f1a"), new(Guid.NewGuid(), F1, "要件", "BODY-f1b"), new(Guid.NewGuid(), F1, "新規", "BODY-f1c"),
                new(Guid.NewGuid(), F2, "返信", "BODY-f2a"), new(Guid.NewGuid(), F3, "英訳", "BODY-f3a"),
            ]);
        Settings = TestSettings.Slots(X1, X3, M1);
        Settings.CollapsedCategoryIds = [X];
    }

    public Guid X { get; } = Guid.NewGuid();
    public Guid M { get; } = Guid.NewGuid();
    public Guid E { get; } = Guid.NewGuid();
    public Guid X1 { get; } = Guid.NewGuid();
    public Guid X2 { get; } = Guid.NewGuid();
    public Guid X3 { get; } = Guid.NewGuid();
    public Guid M1 { get; } = Guid.NewGuid();
    public Guid M2 { get; } = Guid.NewGuid();
    public Guid F1 { get; } = Guid.NewGuid();
    public Guid F2 { get; } = Guid.NewGuid();
    public Guid F3 { get; } = Guid.NewGuid();
    public Guid F4 { get; } = Guid.NewGuid();

    public TemplateLibrary Current { get; }
    public TemplateLibrary File { get; }
    public AppSettings Settings { get; }

    /// <summary>T-06 (a): F1 を X へ（名前も変更）、F2 を同名の置き換え、F3 を新規追加。</summary>
    public Dictionary<Guid, MergeRequest> Mixed => new()
    {
        [F1] = MergeRequest.Replace(X, true), [F2] = MergeRequest.Replace(M), [F3] = MergeRequest.Add,
    };

    public Dictionary<Guid, MergeRequest> AddOnly => new() { [F3] = MergeRequest.Add };

    public ImportPreview Preview(IReadOnlyDictionary<Guid, MergeRequest> requests) => ImportPreview.Build(Current, Settings, File, requests);

    public static TemplateLibrary Library(params (string Category, string[] Templates)[] categories)
    {
        var library = TemplateLibrary.Empty;
        foreach (var (name, templates) in categories)
        {
            var c = library.AddCategory(name);
            library = c.Library!;
            foreach (var t in templates) library = library.AddTemplate(c.Id, t, "body " + t).Library!;
        }
        return library;
    }
}

/// <summary>置き換え先の指定・競合・確認の内容（T-01〜T-10、T-19）。</summary>
public sealed class ImportPlanTests
{
    private readonly ImportData _d = new();

    private static string[] Names(TemplateLibrary l, Guid category) => [.. l.TemplatesIn(category).Select(t => t.Name)];

    [Fact] // T-01
    public void Replacing_another_category_keeps_its_identity_and_takes_the_contents()
    {
        var plan = LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X) });
        Assert.Empty(plan.Issues);
        var result = LibraryMerge.Apply(_d.Current, _d.File, plan);
        Assert.Equal(_d.Current.Categories, result.Library.Categories);
        var contents = result.Library.TemplatesIn(_d.X).ToList();
        Assert.Equal(["設計", "要件", "新規"], contents.Select(t => t.Name));
        Assert.Equal(["BODY-f1a", "BODY-f1b", "BODY-f1c"], contents.Select(t => t.Body));
        Assert.Equal([_d.X2, _d.X1], contents.Take(2).Select(t => t.Id));
        Assert.DoesNotContain(contents[2].Id, _d.Current.Templates.Concat(_d.File.Templates).Select(t => t.Id));
        Assert.Equal([_d.X3], result.RemovedTemplateIds);
        Assert.Equal(_d.Current.TemplatesIn(_d.M), result.Library.TemplatesIn(_d.M));
        Assert.Empty(result.Library.TemplatesIn(_d.E));
        Assert.Equal([new UnpinnedSlot(2, "独自メモ")], _d.Preview(new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X) }).Unpins);
    }

    [Fact] // T-02 (a)
    public void Renaming_keeps_the_id_and_position()
    {
        var plan = LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X, true) });
        var library = LibraryMerge.Apply(_d.Current, _d.File, plan).Library;
        Assert.Equal(new Category(_d.X, "アプリ開発 v1.1"), library.Categories[0]);
        Assert.Equal(["設計", "要件", "新規"], Names(library, _d.X));
    }

    [Fact] // T-02 (b)(d)
    public void Case_only_rename_is_allowed_and_names_without_versions_work()
    {
        var current = ImportData.Library(("abc", ["t"]), ("開発用プロンプト", ["u"]));
        var file = ImportData.Library(("ABC", ["t"]), ("アプリ開発 v1.1", ["u"]));
        var plan = LibraryMerge.Plan(current, file, new Dictionary<Guid, MergeRequest>
        {
            [file.Categories[0].Id] = MergeRequest.Replace(current.Categories[0].Id, true),
            [file.Categories[1].Id] = MergeRequest.Replace(current.Categories[1].Id),
        });
        Assert.Empty(plan.Issues);
        Assert.Equal(["ABC", "開発用プロンプト"], LibraryMerge.Apply(current, file, plan).Library.Categories.Select(c => c.Name));
    }

    [Fact] // T-02 (c)
    public void Longest_name_is_kept_as_is()
    {
        var name = string.Concat(Enumerable.Repeat("😀", 10)) + new string('長', 40);
        var file = ImportData.Library((name, ["t"]));
        var plan = LibraryMerge.Plan(_d.Current, file, new Dictionary<Guid, MergeRequest> { [file.Categories[0].Id] = MergeRequest.Replace(_d.X, true) });
        var library = LibraryMerge.Apply(_d.Current, file, plan).Library;
        var read = TemplateFileFormat.Parse(TemplateFileFormat.Serialize(library));
        Assert.True(read.Succeeded, read.Problem);
        Assert.Equal(name, read.Library!.Categories[0].Name);
    }

    [Fact] // T-03（既定値。従来の追加の結果は LibraryOperationsTests で確かめる）
    public void Every_row_starts_as_add_new()
    {
        Assert.Equal(MergeRequest.Add, new ImportChoice(null).ToRequest());
        Assert.Equal(MergeRequest.Add, new ImportChoice(_d.M).ToRequest());
    }

    [Fact] // T-04
    public void Same_name_and_another_target_are_both_available()
    {
        var choice = new ImportChoice(LibraryMerge.SameName(_d.Current, "メール")!.Id);
        choice.UseSameName();
        var same = LibraryMerge.Apply(_d.Current, _d.File, LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F2] = choice.ToRequest() })).Library;
        Assert.Equal(["返信"], Names(same, _d.M));
        Assert.Equal(_d.Current.TemplatesIn(_d.X), same.TemplatesIn(_d.X));

        choice.Decide(new ImportTarget(_d.X, "アプリ開発 v1.0"), false);
        var other = LibraryMerge.Apply(_d.Current, _d.File, LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F2] = choice.ToRequest() })).Library;
        Assert.Equal(["返信"], Names(other, _d.X));
        Assert.Equal("アプリ開発 v1.0", other.FindCategory(_d.X)!.Name);
        Assert.Equal(_d.Current.TemplatesIn(_d.M), other.TemplatesIn(_d.M));
    }

    [Fact] // T-05 (a)(b)(d)
    public void Missing_target_is_a_conflict_and_never_becomes_something_else()
    {
        // 「アプリ開発 v1.1」と同じ名前の別カテゴリがあっても、そちらへ切り替えない。
        var current = _d.Current.AddCategory("アプリ開発 v1.1").Library!;
        foreach (var library in new[] { _d.Current, current })
        {
            var plan = LibraryMerge.Plan(library, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(Guid.NewGuid()) });
            Assert.Equal(MergeIssueKind.TargetMissing, Assert.Single(plan.Issues).Kind);
            var step = Assert.Single(plan.Steps);
            Assert.True(step.IsReplace);
            Assert.Null(step.Target);
            Assert.Throws<InvalidOperationException>(() => LibraryMerge.Apply(library, _d.File, plan));
        }
    }

    [Fact] // T-05 (c)
    public void File_ids_never_point_at_existing_categories()
    {
        var file = new TemplateLibrary([new(_d.X, "別物")], [new(_d.X1, _d.X, "要件", "file")]);
        var plan = LibraryMerge.Plan(_d.Current, file, new Dictionary<Guid, MergeRequest> { [_d.X] = MergeRequest.Add });
        var library = LibraryMerge.Apply(_d.Current, file, plan).Library;
        Assert.Equal(_d.Current.TemplatesIn(_d.X), library.TemplatesIn(_d.X));
        Assert.Equal(4, library.Categories.Count);
        Assert.NotEqual(_d.X, library.Categories[3].Id);
    }

    [Theory] // T-05 (e)
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_target_can_be_changed_to_add_explicitly(bool otherReplace)
    {
        var choice = new ImportChoice(null);
        choice.Decide(new ImportTarget(Guid.NewGuid(), "消えた"), false);
        var requests = new Dictionary<Guid, MergeRequest> { [_d.F1] = choice.ToRequest(), [_d.F2] = otherReplace ? MergeRequest.Replace(_d.M) : MergeRequest.Add };
        Assert.True(_d.Preview(requests).HasIssues);
        var before = requests[_d.F2];
        choice.UseAdd();
        requests[_d.F1] = choice.ToRequest();
        var preview = _d.Preview(requests);
        Assert.False(preview.HasIssues);
        Assert.Equal("アプリ開発 v1.1", preview.Plan.Steps[0].ResultName);
        Assert.Equal(before, requests[_d.F2]);
        Assert.Equal(otherReplace, preview.HasReplace); // 確認が要るのは置き換えが残る場合だけ
    }

    [Theory] // T-05 (e)（同じ名前の別カテゴリがあるときの採番。コードレビュー R4）
    [InlineData(true)]
    [InlineData(false)]
    public void Changing_a_missing_target_to_add_numbers_a_used_name(bool otherReplace)
    {
        using var _ = new UiCultureScope("ja");
        var current = _d.Current.AddCategory("アプリ開発 v1.1").Library!;
        var sameName = current.Categories[3];
        var choice = new ImportChoice(sameName.Id);
        choice.Decide(new ImportTarget(Guid.NewGuid(), "消えた"), false);
        var other = new ImportChoice(_d.M);
        if (otherReplace) other.UseSameName();
        Dictionary<Guid, MergeRequest> Requests() => new() { [_d.F1] = choice.ToRequest(), [_d.F2] = other.ToRequest() };
        var issue = Assert.Single(LibraryMerge.Plan(current, _d.File, Requests()).Issues);
        Assert.Equal((_d.F1, MergeIssueKind.TargetMissing), (issue.Source.Id, issue.Kind));

        choice.UseAdd();
        var preview = ImportPreview.Build(current, _d.Settings, _d.File, Requests());
        Assert.False(preview.HasIssues);
        Assert.Equal(otherReplace, preview.HasReplace);
        var library = preview.Result.Library;
        string[] expected = ["アプリ開発 v1.0", "メール", "空", "アプリ開発 v1.1", "アプリ開発 v1.1（取り込み）"];
        Assert.Equal(otherReplace ? expected : [.. expected, "メール（取り込み）"], library.Categories.Select(c => c.Name));
        Assert.Equal(sameName, library.Categories[3]); // 同名の既存カテゴリは変わらない
        Assert.Empty(library.TemplatesIn(sameName.Id));
        Assert.Equal(["設計", "要件", "新規"], Names(library, library.Categories[4].Id));
        Assert.Equal(otherReplace ? ["返信"] : ["お礼", "返信"], Names(library, _d.M)); // 別の行の指定は変わらない
    }

    [Fact] // T-05 (f)
    public async Task A_run_in_progress_keeps_its_text_and_the_next_one_uses_the_new_text()
    {
        var clipboard = new FakeClipboard { Text = "clip", ReadGate = new TaskCompletionSource() };
        var runner = new ComposeRunner(clipboard, new FakePaste());
        var library = _d.Current.UpdateTemplate(_d.X1, _d.X, "要件", "old {{clipboard}}").Library!;
        var running = runner.RunAsync(FixedTemplate.Resolve(_d.Settings, 1, library).Template!, null);
        Assert.Equal(1, clipboard.ReadCount); // 実行が始まって、読み取りを待っている

        var preview = ImportPreview.Build(library, _d.Settings, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X) });
        library = preview.Result.Library;
        clipboard.ReadGate.SetResult();
        Assert.Equal(RunStatus.Copied, (await running).Status);
        await runner.RunAsync(FixedTemplate.Resolve(_d.Settings, 1, library).Template!, null);
        Assert.Equal(["old clip", "BODY-f1b"], clipboard.Writes.Select(w => w.Text));
    }

    [Fact] // T-06 (a)
    public void Add_same_name_and_other_name_are_applied_together()
    {
        var preview = _d.Preview(_d.Mixed);
        var library = preview.Result.Library;
        Assert.Equal(["アプリ開発 v1.1", "メール", "空", "翻訳"], library.Categories.Select(c => c.Name));
        Assert.Equal(["設計", "要件", "新規"], Names(library, _d.X));
        Assert.Equal(["返信"], Names(library, _d.M));
        Assert.Equal(["英訳"], Names(library, library.Categories[3].Id));
    }

    [Theory] // T-06 (b)
    [InlineData(false)]
    [InlineData(true)]
    public void Added_names_avoid_renamed_results_in_either_order(bool reversed)
    {
        using var _ = new UiCultureScope("ja");
        var current = ImportData.Library(("A", []), ("B", []));
        var file = reversed ? ImportData.Library(("A（取り込み）", []), ("A", [])) : ImportData.Library(("A", []), ("A（取り込み）", []));
        var plan = LibraryMerge.Plan(current, file, file.Categories.ToDictionary(c => c.Id,
            c => c.Name == "A" ? MergeRequest.Add : MergeRequest.Replace(current.Categories[1].Id, true)));
        Assert.Empty(plan.Issues);
        Assert.Equal(["A", "A（取り込み）", "A（取り込み 2）"], LibraryMerge.Apply(current, file, plan).Library.Categories.Select(c => c.Name));
    }

    [Fact] // T-06 (c)
    public void A_name_that_will_be_freed_is_still_taken_for_added_categories()
    {
        using var _ = new UiCultureScope("ja");
        var file = ImportData.Library(("アプリ開発 v1.1", ["a"]), ("アプリ開発 v1.0", ["b"]));
        var plan = LibraryMerge.Plan(_d.Current, file, new Dictionary<Guid, MergeRequest>
        {
            [file.Categories[0].Id] = MergeRequest.Replace(_d.X, true), [file.Categories[1].Id] = MergeRequest.Add,
        });
        Assert.Empty(plan.Issues);
        Assert.Equal("アプリ開発 v1.0（取り込み）", plan.Steps[1].ResultName);
    }

    private void AssertIssues(TemplateLibrary current, TemplateLibrary file, Dictionary<Guid, MergeRequest> requests, params (Guid Row, MergeIssueKind Kind, string Other)[] expected)
    {
        var plan = LibraryMerge.Plan(current, file, requests);
        Assert.Equal(expected, plan.Issues.Select(i => (i.Source.Id, i.Kind, Assert.Single(i.Others))));
        Assert.Throws<InvalidOperationException>(() => LibraryMerge.Apply(current, file, plan));
        foreach (var (_, _, other) in expected) Assert.Contains(plan.Issues, i => ImportText.Issue(i).Contains(other));
    }

    [Fact] // T-07 (a)(b)(f)
    public void Two_rows_cannot_replace_the_same_category()
    {
        AssertIssues(_d.Current, _d.File, new() { [_d.F1] = MergeRequest.Replace(_d.X), [_d.F3] = MergeRequest.Replace(_d.X), [_d.F4] = MergeRequest.Add },
            (_d.F1, MergeIssueKind.TargetShared, "翻訳"), (_d.F3, MergeIssueKind.TargetShared, "アプリ開発 v1.1"));
        AssertIssues(_d.Current, _d.File, new() { [_d.F2] = MergeRequest.Replace(_d.M), [_d.F1] = MergeRequest.Replace(_d.M), [_d.F4] = MergeRequest.Add },
            (_d.F1, MergeIssueKind.TargetShared, "メール"), (_d.F2, MergeIssueKind.TargetShared, "アプリ開発 v1.1"));
        var plan = LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest>
        {
            [_d.F1] = MergeRequest.Replace(_d.X), [_d.F3] = MergeRequest.Replace(_d.X), [_d.F4] = MergeRequest.Add,
        });
        var normal = plan.Steps.Single(s => s.Source.Id == _d.F4);
        Assert.Equal((MergeMode.AddAsNew, "空の新版"), (normal.Mode, normal.ResultName));
    }

    [Fact] // T-07 (c)(d)(f)
    public void A_name_used_by_another_category_is_refused_even_if_it_will_be_freed()
    {
        AssertIssues(_d.Current, _d.File, new() { [_d.F2] = MergeRequest.Replace(_d.X, true), [_d.F4] = MergeRequest.Add }, (_d.F2, MergeIssueKind.NameInUse, "メール"));
        var current = ImportData.Library(("A", []), ("B", []));
        var file = ImportData.Library(("B", []), ("C", []), ("D", []));
        AssertIssues(current, file, new()
        {
            [file.Categories[0].Id] = MergeRequest.Replace(current.Categories[0].Id, true),
            [file.Categories[1].Id] = MergeRequest.Replace(current.Categories[1].Id, true),
            [file.Categories[2].Id] = MergeRequest.Add,
        }, (file.Categories[0].Id, MergeIssueKind.NameInUse, "B"));
    }

    [Fact] // T-07 (e)
    public void Equal_result_names_are_refused()
    {
        var file = new TemplateLibrary([new(_d.F1, "同じ"), new(_d.F2, "同じ")], []); // 検証を通らない作り方
        AssertIssues(_d.Current, file, new() { [_d.F1] = MergeRequest.Replace(_d.X, true), [_d.F2] = MergeRequest.Replace(_d.M, true) },
            (_d.F1, MergeIssueKind.NameShared, "同じ"), (_d.F2, MergeIssueKind.NameShared, "同じ"));
    }

    [Fact] // T-08
    public void Choices_are_kept_until_decided_again()
    {
        var choice = new ImportChoice(_d.M);
        choice.UseSameName();
        Assert.Equal(MergeRequest.Replace(_d.M), choice.ToRequest()); // (a) キャンセルでは Decide を呼ばないので、そのまま
        choice.UseLastTarget(); // まだ決めていない
        Assert.Equal(ImportKind.SameName, choice.Kind);

        choice.Decide(new ImportTarget(_d.X, "アプリ開発 v1.0"), true); // (b)
        choice.UseAdd();
        Assert.Equal(MergeRequest.Add, choice.ToRequest());
        Assert.Equal((_d.X, true), (choice.LastTarget!.Id, choice.UseSourceName));
        choice.UseLastTarget();
        Assert.Equal(MergeRequest.Replace(_d.X, true), choice.ToRequest());

        // (c) チェックを外した行は渡さない。戻すと元の指定で競合が戻る。
        var both = new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X), [_d.F3] = MergeRequest.Replace(_d.X) };
        Assert.Equal(2, LibraryMerge.Plan(_d.Current, _d.File, both).Issues.Count);
        var one = LibraryMerge.Plan(_d.Current, _d.File, new Dictionary<Guid, MergeRequest> { [_d.F1] = both[_d.F1] });
        Assert.Empty(one.Issues);
        Assert.Equal(_d.F1, Assert.Single(one.Steps).Source.Id);
    }

    [Fact] // T-09 (a)
    public void Confirmation_lists_names_counts_deletions_and_pins()
    {
        using var _ = new UiCultureScope("ja");
        var preview = _d.Preview(_d.Mixed);
        var (x, m) = (preview.Result.Deltas[0], preview.Result.Deltas[1]);
        Assert.Equal((3, 3, 2, 1), (x.Before, x.After, x.Updated, x.Added));
        Assert.Equal(["独自メモ"], x.Removed.Select(t => t.Name));
        Assert.Equal((2, 1, 1, 0), (m.Before, m.After, m.Updated, m.Added));
        Assert.Equal(["お礼"], m.Removed.Select(t => t.Name));
        Assert.Equal([new UnpinnedSlot(2, "独自メモ"), new UnpinnedSlot(3, "お礼")], preview.Unpins);
        Assert.Equal("カテゴリ 2 件を置き換えます。 カテゴリ 1 件を新規追加します。 テンプレート 2 件を削除します。 固定 2 件を解除します。", ImportText.Summary(preview));
        Assert.Equal("""
            取り込み元:「アプリ開発 v1.1」
            置き換え先:「アプリ開発 v1.0」
            取り込み後の名前:「アプリ開発 v1.1」（変更あり）
            テンプレート: 3 件 → 3 件（同名を更新 2 件、新規 1 件、削除 1 件）
            解除される固定: 固定 2「独自メモ」
            削除されるテンプレート（1 件）:
              - 独自メモ

            取り込み元:「メール」
            置き換え先:「メール」
            取り込み後の名前:「メール」（変更なし）
            テンプレート: 2 件 → 1 件（同名を更新 1 件、削除 1 件）
            解除される固定: 固定 3「お礼」
            削除されるテンプレート（1 件）:
              - お礼

            新規追加するカテゴリ:
              - 「翻訳」（1 件）
            """.ReplaceLineEndings(), ImportText.Details(preview));
        Assert.DoesNotContain("BODY", ImportText.Details(preview) + ImportText.Summary(preview));
    }

    [Fact] // T-09 (b)
    public void Empty_source_says_everything_is_deleted()
    {
        using var _ = new UiCultureScope("ja");
        var preview = _d.Preview(new Dictionary<Guid, MergeRequest> { [_d.F4] = MergeRequest.Replace(_d.X) });
        Assert.Equal(3, preview.Result.RemovedTemplateIds.Count);
        Assert.Contains("中のテンプレートはすべて削除されます。", ImportText.Details(preview));
        Assert.Contains("3 件 → 0 件（削除 3 件）", ImportText.Details(preview));
    }

    [Fact] // T-09 (c)
    public void All_deleted_names_are_listed()
    {
        var category = Guid.NewGuid();
        var current = new TemplateLibrary([new(category, "多い")], [.. Enumerable.Range(0, 1000).Select(i => new Template(Guid.NewGuid(), category, $"name-{i:0000}", "x"))]);
        var preview = ImportPreview.Build(current, new AppSettings(), _d.File, new Dictionary<Guid, MergeRequest> { [_d.F4] = MergeRequest.Replace(category) });
        var lines = ImportText.Details(preview).Split(Environment.NewLine).Select(l => l.Trim()).ToHashSet();
        Assert.All(current.Templates, t => Assert.Contains("- " + t.Name, lines));
    }

    [Theory] // T-09 (d)
    [InlineData("ja", 0)]
    [InlineData("ja", 1)]
    [InlineData("ja", 2)]
    [InlineData("en", 0)]
    [InlineData("en", 1)]
    [InlineData("en", 2)]
    public void Summary_leaves_out_zero_counts(string language, int lost)
    {
        using var _ = new UiCultureScope(language);
        string[] names = ["keep", .. Enumerable.Range(0, lost).Select(i => $"gone{i}")];
        var current = ImportData.Library(("C", names));
        var file = ImportData.Library(("C", ["keep"]));
        var pins = current.Templates.Skip(1).Select(t => (Guid?)t.Id).Concat([null, null, null]).Take(3).ToArray();
        var preview = ImportPreview.Build(current, TestSettings.Slots(pins[0], pins[1], pins[2]), file,
            new Dictionary<Guid, MergeRequest> { [file.Categories[0].Id] = MergeRequest.Replace(current.Categories[0].Id) });
        var expected = (language, lost) switch
        {
            ("ja", 0) => "カテゴリ 1 件を置き換えます。",
            ("ja", _) => $"カテゴリ 1 件を置き換えます。 テンプレート {lost} 件を削除します。 固定 {lost} 件を解除します。",
            (_, 0) => "Categories to replace: 1.",
            _ => $"Categories to replace: 1. Templates to delete: {lost}. Pins to remove: {lost}.",
        };
        Assert.Equal(expected, ImportText.Summary(preview));
        Assert.Equal(lost > 0, ImportText.Details(preview).Contains("gone0"));
    }

    [Fact]
    public void Conflict_summary_lists_three_rows_and_marks_hidden_ones()
    {
        using var _ = new UiCultureScope("ja");
        Assert.Equal("", ImportText.ConflictSummary([]));
        Assert.Equal("次のカテゴリの取り込み方を直してください: 「A」、「B」（検索で隠れています）", ImportText.ConflictSummary([("A", false), ("B", true)]));
        Assert.EndsWith("「C」 ほか 2 件", ImportText.ConflictSummary([("A", false), ("B", false), ("C", false), ("D", false), ("E", true)]));
    }

    private ImportPreview Rebuild(TemplateLibrary library, AppSettings settings, Dictionary<Guid, MergeRequest>? requests = null) =>
        ImportPreview.Build(library, settings, _d.File, requests ?? _d.Mixed);

    [Fact] // T-10 (a)(c)
    public void Lost_target_after_the_confirmation_is_a_conflict()
    {
        var shown = _d.Preview(_d.Mixed);
        var deleted = _d.Current.DeleteCategoryWithTemplates(_d.X).Library!;
        foreach (var library in new[] { deleted, deleted.AddCategory("アプリ開発 v1.0").Library! })
        {
            var latest = Rebuild(library, _d.Settings);
            Assert.True(latest.HasIssues);
            Assert.False(latest.SameOutcome(shown));
        }
    }

    [Fact] // T-10 (b)(d)(e)(f)(h)
    public void Changes_that_affect_the_result_need_another_confirmation()
    {
        var shown = _d.Preview(_d.Mixed);
        Assert.False(Rebuild(_d.Current.RenameCategory(_d.X, "改名").Library!, _d.Settings).SameOutcome(shown));
        Assert.False(Rebuild(_d.Current.UpdateTemplate(_d.X3, _d.X, "独自メモ", "changed").Library!, _d.Settings).SameOutcome(shown));
        Assert.False(Rebuild(_d.Current.AddTemplate(_d.X, "追加", "x").Library!, _d.Settings).SameOutcome(shown));
        Assert.False(Rebuild(_d.Current.DeleteTemplate(_d.X2).Library!, _d.Settings).SameOutcome(shown));

        var moved = FixedSlotRules.WithPin(_d.Settings, 1, _d.X3); // 固定2 から 1 へ移る
        var latest = Rebuild(_d.Current, moved, new() { [_d.F1] = MergeRequest.Replace(_d.X) });
        Assert.False(latest.SameOutcome(_d.Preview(new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X) })));
        Assert.Equal([new UnpinnedSlot(1, "独自メモ")], latest.Unpins);

        // 解除の対象でない固定の変更でも、確認し直す。
        Assert.False(Rebuild(_d.Current, FixedSlotRules.WithPin(_d.Settings, 1, _d.M2)).SameOutcome(shown));
    }

    [Fact] // T-10 (g)(i)(j)
    public void Unrelated_changes_are_kept_without_asking_again()
    {
        var shown = _d.Preview(_d.Mixed);
        Assert.True(shown.IsBuiltFrom(_d.Current, _d.Settings.Clone()));
        var edited = _d.Current.AddTemplate(_d.E, "途中で追加", "x").Library!.MoveCategory(_d.M, -1).Library!;
        Assert.False(shown.IsBuiltFrom(edited, _d.Settings));
        var latest = Rebuild(edited, _d.Settings);
        Assert.True(latest.SameOutcome(shown));
        Assert.Equal(["メール", "アプリ開発 v1.1", "空", "翻訳"], latest.Result.Library.Categories.Select(c => c.Name));
        Assert.Equal(["途中で追加"], Names(latest.Result.Library, _d.E));
        Assert.True(Rebuild(_d.Current, _d.Settings).SameOutcome(shown));
        Assert.True(Rebuild(_d.Current, FixedSlotRules.WithPin(_d.Settings, 1, _d.M2), _d.AddOnly).SameOutcome(_d.Preview(_d.AddOnly)));
    }

    [Fact] // T-19
    public void Large_imports_are_planned_within_a_second()
    {
        var category = Guid.NewGuid();
        var source = Guid.NewGuid();
        var current = new TemplateLibrary([new(category, "大")], [.. Enumerable.Range(0, 10_000).Select(i => new Template(Guid.NewGuid(), category, $"t{i}", "x"))]);
        var file = new TemplateLibrary([new(source, "大")], [.. Enumerable.Range(5_000, 10_000).Select(i => new Template(Guid.NewGuid(), source, $"T{i}", "y"))]);
        var watch = Stopwatch.StartNew();
        var preview = ImportPreview.Build(current, new AppSettings(), file, new Dictionary<Guid, MergeRequest> { [source] = MergeRequest.Replace(category) });
        var text = ImportText.Details(preview);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
        var delta = Assert.Single(preview.Result.Deltas);
        Assert.Equal((5_000, 5_000, 5_000), (delta.Updated, delta.Added, delta.Removed.Count));
        Assert.NotEmpty(text);

        var many = new TemplateLibrary([.. Enumerable.Range(0, 100).Select(i => new Category(Guid.NewGuid(), $"C{i}"))], []);
        var incoming = new TemplateLibrary([.. Enumerable.Range(0, 100).Select(i => new Category(Guid.NewGuid(), $"N{i}"))], []);
        watch.Restart();
        var plan = LibraryMerge.Plan(many, incoming, incoming.Categories.Select((c, i) => (c, i)).ToDictionary(p => p.c.Id, p => MergeRequest.Replace(many.Categories[p.i].Id, true)));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
        Assert.Empty(plan.Issues);
        Assert.Equal(100, plan.Steps.Count);
    }

    [Fact] // T-21（移動先に同名がある場合）
    public void Moving_onto_the_same_name_is_refused_and_changes_nothing()
    {
        var library = _d.Current.AddTemplate(_d.X, "お礼", "other").Library!;
        var before = TemplateFileFormat.Serialize(library);
        var edit = library.UpdateTemplate(_d.M1, _d.X, "お礼", "BODY-m1");
        Assert.Equal(LibraryError.NameDuplicate, edit.Error);
        Assert.Null(edit.Library);
        Assert.Equal(before, TemplateFileFormat.Serialize(library));
    }
}

/// <summary>保存の手順・外部の変更の照合（T-11〜T-18）。個人のデータではなく一時フォルダーで行う。</summary>
public sealed class ImportSaveTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly ImportData _d = new();
    private readonly TemplateStore _templates;
    private readonly SettingsStore _settings;
    private Action _onStamp = () => { };

    public ImportSaveTests()
    {
        _templates = NewTemplates();
        _settings = new SettingsStore(_dir.Path);
        Assert.True(_templates.Save(_d.Current).Succeeded);
        Assert.True(_settings.Save(_d.Settings).Succeeded);
    }

    public void Dispose() => _dir.Dispose();

    /// <summary>退避の名前を決める時刻の取得（固定の解除の後・写しを作る前）で <see cref="_onStamp"/> を呼ぶ。</summary>
    private TemplateStore NewTemplates() => new(_dir.Path, () =>
    {
        _onStamp();
        return new DateTime(2026, 12, 20, 9, 0, 0);
    });

    private string[] Copies => Directory.GetFiles(_dir.Path, "templates.before-*");

    private byte[] TemplateBytes => Read(_templates.FilePath);

    private byte[] SettingsBytes => Read(_settings.FilePath);

    private static byte[] Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>読めるが置き換えられない状態で開く。</summary>
    private static FileStream NoReplace(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private ImportOutcome Append(IReadOnlyDictionary<Guid, MergeRequest> requests) => ImportProcedure.Append(_templates, _settings, _d.Settings, _d.Preview(requests));

    private static Guid?[] Pins(AppSettings s) => [s.Slot(1).TemplateId, s.Slot(2).TemplateId, s.Slot(3).TemplateId];

    [Fact] // T-11
    public void Saves_everything_at_once_after_one_copy()
    {
        var before = TemplateBytes;
        var preview = _d.Preview(_d.Mixed);
        var outcome = ImportProcedure.Append(_templates, _settings, _d.Settings, preview);
        Assert.True(outcome.Succeeded, outcome.Problem);
        Assert.Equal(before, File.ReadAllBytes(Assert.Single(Copies)));
        Assert.Contains("\"schemaVersion\": 1", Encoding.UTF8.GetString(TemplateBytes));
        var saved = new TemplateStore(_dir.Path).Load().Library;
        Assert.Equal(preview.Result.Library.Categories, saved.Categories);
        Assert.Equal(preview.Result.Library.TemplatesInDisplayOrder(), saved.TemplatesInDisplayOrder());

        var settings = new SettingsStore(_dir.Path).Load().Settings;
        Assert.Equal([_d.X1, null, null], Pins(settings));
        Assert.Equal(Pins(outcome.Settings), Pins(settings));
        Assert.Equal(_d.Settings.FixedSlots.Select(s => (s.Hotkey, s.AutoPaste)), settings.FixedSlots.Select(s => (s.Hotkey, s.AutoPaste)));
        Assert.Equal([_d.X], settings.CollapsedCategoryIds);
        // 固定のテンプレート以外は、保存前の設定と同じ内容。
        foreach (var n in FixedSlotRules.Numbers) settings.Slot(n).TemplateId = _d.Settings.Slot(n).TemplateId;
        using var other = new TempDirectory();
        var expected = new SettingsStore(other.Path);
        Assert.True(expected.Save(settings).Succeeded);
        Assert.Equal(File.ReadAllBytes(expected.FilePath), File.ReadAllBytes(_settings.FilePath + ".bak"));
    }

    /// <summary>保存するバイト数がちょうど <paramref name="size"/> になる、x3 を消す結合結果を作る本文の長さを求める。</summary>
    private ImportPreview PreviewOfSize(long size)
    {
        // 上限を超える検証は取り込み元の本文で調整する（本文の規則は読み込みで調べるもので、ここでは通さない）。
        TemplateLibrary File(int extra) => new([new(_d.F1, "大きい")], [new(Guid.Parse("11111111-1111-1111-1111-111111111111"), _d.F1, "大", new string('a', 1 + extra))]);
        var requests = new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X) };
        var small = TemplateFileFormat.Serialize(ImportPreview.Build(_d.Current, _d.Settings, File(0), requests).Result.Library).LongLength;
        var preview = ImportPreview.Build(_d.Current, _d.Settings, File((int)(size - small)), requests);
        Assert.Equal(size, TemplateFileFormat.Serialize(preview.Result.Library).LongLength);
        return preview;
    }

    [Fact] // T-12（ちょうど）
    public void Exactly_the_size_limit_is_saved()
    {
        var outcome = ImportProcedure.Append(_templates, _settings, _d.Settings, PreviewOfSize(SafeFile.MaxBytes));
        Assert.True(outcome.Succeeded, outcome.Problem);
        Assert.Equal(SafeFile.MaxBytes, new FileInfo(_templates.FilePath).Length);
    }

    [Theory] // T-12（超過。全件置換・以前の状態に戻す・カテゴリの削除も）
    [InlineData("append")]
    [InlineData("before-import")]
    [InlineData("before-restore")]
    [InlineData("before-delete")]
    public void Over_the_size_limit_nothing_is_written(string procedure)
    {
        var preview = PreviewOfSize(SafeFile.MaxBytes + 1);
        Assert.True(_settings.Save(_d.Settings).Succeeded); // .bak を作っておく
        var (templates, settings, written) = (TemplateBytes, SettingsBytes, File.GetLastWriteTimeUtc(_settings.FilePath));
        var backup = File.GetLastWriteTimeUtc(_settings.FilePath + ".bak");
        var library = preview.Result.Library;
        var outcome = procedure switch
        {
            "append" => ImportProcedure.Append(_templates, _settings, _d.Settings, preview),
            "before-delete" => ImportProcedure.SaveRemoving(_templates, _settings, _d.Settings, library, preview.Result.RemovedTemplateIds, procedure),
            _ => ImportProcedure.Replace(_templates, _settings, _d.Settings, library, procedure),
        };
        Assert.False(outcome.Succeeded);
        Assert.Contains(_templates.FilePath, outcome.Problem);
        Assert.Contains("20 MiB", outcome.Problem);
        if (procedure == "append") Assert.Equal(ImportFailure.TooLarge, outcome.Failure);
        Assert.Equal(Pins(_d.Settings), Pins(outcome.Settings));
        Assert.Equal(templates, TemplateBytes);
        Assert.Equal(settings, SettingsBytes);
        Assert.Equal(written, File.GetLastWriteTimeUtc(_settings.FilePath));
        Assert.Equal(backup, File.GetLastWriteTimeUtc(_settings.FilePath + ".bak"));
        Assert.Empty(Copies);
    }

    [Fact] // T-13
    public void Failure_to_unpin_changes_nothing()
    {
        var (templates, settings) = (TemplateBytes, SettingsBytes);
        using (NoReplace(_settings.FilePath))
        {
            var outcome = Append(_d.Mixed);
            Assert.Equal((false, ImportFailure.Unpin), (outcome.Succeeded, outcome.Failure));
            Assert.Equal(Pins(_d.Settings), Pins(outcome.Settings));
        }
        Assert.Equal(templates, TemplateBytes);
        Assert.Equal(settings, SettingsBytes);
        Assert.Empty(Copies);
    }

    [Fact] // T-14 (a)(c)
    public void Failure_to_replace_puts_the_pins_back_and_can_be_retried()
    {
        var before = TemplateBytes;
        using (NoReplace(_templates.FilePath))
        {
            var outcome = Append(_d.Mixed);
            Assert.Equal((false, ImportFailure.Save, false), (outcome.Succeeded, outcome.Failure, outcome.MustStop));
            Assert.Contains(_templates.FilePath, outcome.Problem);
            Assert.Equal(Pins(_d.Settings), Pins(outcome.Settings));
            Assert.Null(outcome.StillUnpinned);
        }
        Assert.Equal(before, TemplateBytes);
        Assert.Equal(Pins(_d.Settings), Pins(new SettingsStore(_dir.Path).Load().Settings));

        var kept = Copies;
        var retried = Append(_d.Mixed);
        Assert.True(retried.Succeeded, retried.Problem);
        Assert.Equal(kept.Length + 1, Copies.Length);
        Assert.All(kept, c => Assert.Contains(c, Copies));
        Assert.Equal([_d.X1, null, null], Pins(new SettingsStore(_dir.Path).Load().Settings));
        Assert.Equal("アプリ開発 v1.1", _templates.Load().Library.Categories[0].Name);
    }

    [Fact] // T-14 (b)
    public void Failure_to_copy_puts_the_pins_back()
    {
        var before = TemplateBytes;
        FileStream? locked = null;
        _onStamp = () => locked = new FileStream(_templates.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var outcome = Append(_d.Mixed);
        locked!.Dispose();
        Assert.False(outcome.Succeeded);
        Assert.Equal(before, TemplateBytes);
        Assert.Equal(Pins(_d.Settings), Pins(new SettingsStore(_dir.Path).Load().Settings));
        Assert.Empty(Copies);
    }

    [Fact] // T-15
    public void Failure_to_put_the_pins_back_is_reported()
    {
        using var _ = new UiCultureScope("ja");
        var before = TemplateBytes;
        var reached = false;
        ImportOutcome outcome;
        FileStream? settingsLock = null;
        using (NoReplace(_templates.FilePath))
        {
            _onStamp = () =>
            {
                Assert.Equal([_d.X1, null, null], Pins(new SettingsStore(_dir.Path).Load().Settings)); // 解除は済んでいる
                settingsLock = NoReplace(_settings.FilePath);
                reached = true;
            };
            outcome = Append(_d.Mixed);
            settingsLock!.Dispose();
        }
        Assert.True(reached);
        Assert.Single(Copies); // 退避まで進んで、置き換えで失敗した
        Assert.False(outcome.Succeeded);
        Assert.Equal(before, TemplateBytes);
        Assert.Equal([_d.X1, null, null], Pins(outcome.Settings));
        Assert.Equal(Pins(outcome.Settings), Pins(new SettingsStore(_dir.Path).Load().Settings));
        Assert.Equal([2, 3], outcome.StillUnpinned!.Select(s => s.Slot));
        Assert.Contains("テンプレートは変更していません", outcome.Problem);
        Assert.Contains("固定 2「独自メモ」、固定 3「お礼」", outcome.Problem);
        Assert.Contains(_templates.FilePath, outcome.Problem);
        Assert.Contains(_settings.FilePath, outcome.Problem);
        Assert.DoesNotContain("取り込みました", outcome.Problem);
        Assert.DoesNotContain("BODY", outcome.Problem);
    }

    private static byte[] OtherContents() => TemplateFileFormat.Serialize(ImportData.Library(("外部", ["外部"])));

    [Theory] // T-16 (a)(b)(d)
    [InlineData("other")]
    [InlineData("newline")]
    [InlineData("broken")]
    public void External_change_is_never_overwritten(string kind)
    {
        var outside = kind switch
        {
            "other" => OtherContents(),
            "newline" => [.. TemplateBytes, (byte)'\n'],
            _ => Encoding.UTF8.GetBytes("{ broken"),
        };
        File.WriteAllBytes(_templates.FilePath, outside);
        var settings = SettingsBytes;
        var outcome = Append(_d.AddOnly);
        Assert.Equal((false, ImportFailure.Changed, true), (outcome.Succeeded, outcome.Failure, outcome.MustStop));
        Assert.Contains(_templates.FilePath, outcome.Problem);
        Assert.DoesNotContain("BODY", outcome.Problem);
        Assert.Equal(outside, TemplateBytes);
        Assert.Equal(settings, SettingsBytes);
        Assert.Empty(Copies);
    }

    [Fact] // T-16 (c)
    public void Missing_file_is_not_recreated()
    {
        File.Delete(_templates.FilePath);
        var outcome = Append(_d.AddOnly);
        Assert.Equal((false, ImportFailure.Missing, true), (outcome.Succeeded, outcome.Failure, outcome.MustStop));
        Assert.Contains(_templates.FilePath, outcome.Problem);
        Assert.False(File.Exists(_templates.FilePath));
    }

    [Fact] // T-16 (e)
    public void Locked_file_is_unknown_and_can_be_retried()
    {
        using (new FileStream(_templates.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var outcome = Append(_d.AddOnly);
            Assert.Equal((false, ImportFailure.Unreadable, false), (outcome.Succeeded, outcome.Failure, outcome.MustStop));
            Assert.Contains(_templates.FilePath, outcome.Problem);
        }
        Assert.True(Append(_d.AddOnly).Succeeded);
    }

    [Theory] // T-16 (f)(i)
    [InlineData(true)]
    [InlineData(false)]
    public void First_save_creates_the_file_only_if_it_did_not_appear(bool appears)
    {
        using var dir = new TempDirectory();
        var templates = new TemplateStore(dir.Path);
        var settings = new SettingsStore(dir.Path);
        Assert.Equal(LoadKind.Missing, templates.Load().Kind);
        settings.Load();
        if (appears) File.WriteAllBytes(templates.FilePath, OtherContents());
        var preview = ImportPreview.Build(TemplateLibrary.Empty, new AppSettings(), _d.File, _d.AddOnly);
        var outcome = ImportProcedure.Append(templates, settings, new AppSettings(), preview);
        Assert.Equal(!appears, outcome.Succeeded);
        if (appears)
        {
            Assert.Equal(ImportFailure.Changed, outcome.Failure);
            Assert.Contains("外部", Encoding.UTF8.GetString(File.ReadAllBytes(templates.FilePath)));
        }
        else
        {
            Assert.Equal(["翻訳"], new TemplateStore(dir.Path).Load().Library.Categories.Select(c => c.Name));
        }
        Assert.Empty(Directory.GetFiles(dir.Path, "templates.before-*"));
    }

    [Fact] // T-16 (g)
    public void Own_saves_are_not_external_changes()
    {
        Assert.True(_templates.Save(_d.Current.AddCategory("自分で追加").Library!).Succeeded);
        Assert.True(Append(_d.AddOnly).Succeeded);
    }

    [Fact] // T-16 (h)
    public void Change_during_the_procedure_is_found_in_the_copy()
    {
        var outside = OtherContents();
        _onStamp = () => File.WriteAllBytes(_templates.FilePath, outside);
        var outcome = Append(_d.Mixed);
        Assert.Equal((false, ImportFailure.Changed), (outcome.Succeeded, outcome.Failure));
        Assert.Equal(outside, TemplateBytes);
        Assert.Equal(Pins(_d.Settings), Pins(outcome.Settings));
        Assert.Equal(Pins(_d.Settings), Pins(new SettingsStore(_dir.Path).Load().Settings));
    }

    [Fact] // T-16 (j)
    public void File_lost_before_the_copy_is_not_recreated()
    {
        _onStamp = () => File.Delete(_templates.FilePath);
        var outcome = Append(_d.Mixed);
        Assert.Equal((false, ImportFailure.Missing), (outcome.Succeeded, outcome.Failure));
        Assert.False(File.Exists(_templates.FilePath));
        Assert.Equal(Pins(_d.Settings), Pins(new SettingsStore(_dir.Path).Load().Settings));
    }

    [Fact] // T-16 (k)（写しの照合の後・置き換えの前）
    public void File_lost_after_the_copy_is_not_recreated()
    {
        var bytes = TemplateFileFormat.Serialize(_d.Preview(_d.AddOnly).Result.Library);
        var check = _templates.SaveChecked(bytes, "before-import", () =>
        {
            Assert.Single(Copies);
            File.Delete(_templates.FilePath);
            return DiskCheck.Same;
        }, out var result);
        Assert.Equal((DiskState.Missing, false), (check.State, result.Succeeded));
        Assert.Contains(_templates.FilePath, result.Problem);
        Assert.False(File.Exists(_templates.FilePath));
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.tmp"));
    }

    [Fact] // T-16 (l)
    public void File_that_appears_during_the_first_save_is_kept()
    {
        using var dir = new TempDirectory();
        var templates = new TemplateStore(dir.Path);
        templates.Load();
        var outside = OtherContents();
        var check = templates.SaveChecked(TemplateFileFormat.Serialize(_d.Current), "before-import", () =>
        {
            File.WriteAllBytes(templates.FilePath, outside);
            return DiskCheck.Same;
        }, out var result);
        Assert.Equal((DiskState.Changed, false), (check.State, result.Succeeded));
        Assert.Equal(outside, File.ReadAllBytes(templates.FilePath));
    }

    [Fact] // T-16 (m)
    public void Denied_access_is_unknown_and_not_missing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = new FileInfo(_templates.FilePath);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var security = file.GetAccessControl();
        security.AddAccessRule(rule);
        file.SetAccessControl(security);
        try
        {
            Assert.Equal(DiskState.Unreadable, _templates.Disk.Check().State);
            Assert.Equal(ImportFailure.Unreadable, Append(_d.AddOnly).Failure);
        }
        finally
        {
            security.RemoveAccessRule(rule);
            file.SetAccessControl(security);
        }
        Assert.True(_templates.Disk.Check().IsSame);
    }

    [Theory] // 起動前から読めないファイルを「ファイルなし」と扱わない（コードレビュー R2）
    [InlineData(true)]
    [InlineData(false)]
    public void Denied_access_at_startup_is_a_failure_and_not_a_first_run(bool templatesFile)
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = templatesFile ? _templates.FilePath : _settings.FilePath;
        var (templateBytes, settingsBytes) = (TemplateBytes, SettingsBytes);
        var templates = new TemplateStore(_dir.Path);
        var settings = new SettingsStore(_dir.Path);
        var user = WindowsIdentity.GetCurrent().User!;
        var file = new FileInfo(path);
        var folder = new DirectoryInfo(_dir.Path);
        // 属性は親フォルダーの一覧からも読めるため、両方を拒否して File.Exists が false になる状態にする。
        var fileRule = new FileSystemAccessRule(user, FileSystemRights.ReadData | FileSystemRights.ReadAttributes, AccessControlType.Deny);
        var folderRule = new FileSystemAccessRule(user, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var fileSecurity = file.GetAccessControl();
        var folderSecurity = folder.GetAccessControl();
        fileSecurity.AddAccessRule(fileRule);
        folderSecurity.AddAccessRule(folderRule);
        try
        {
            file.SetAccessControl(fileSecurity);
            folder.SetAccessControl(folderSecurity);
            Assert.False(File.Exists(path)); // 前提
            LoadKind kind;
            string problem;
            if (templatesFile) (kind, _, problem) = templates.Load();
            else (kind, _, problem, _) = settings.Load();
            Assert.Equal(LoadKind.Failed, kind);
            Assert.Contains(path, problem);
            Assert.True(templatesFile ? templates.SaveBlocked : settings.SaveBlocked);
            Assert.False((templatesFile ? templates.Save(_d.Current) : settings.Save(_d.Settings)).Succeeded);
        }
        finally
        {
            folderSecurity.RemoveAccessRule(folderRule);
            folder.SetAccessControl(folderSecurity);
            fileSecurity.RemoveAccessRule(fileRule);
            file.SetAccessControl(fileSecurity);
        }
        Assert.Equal(templateBytes, TemplateBytes);
        Assert.Equal(settingsBytes, SettingsBytes);

        if (!templatesFile)
        {
            // 設定を読めないままなら、置き換えを含む取り込みは断り、新規追加だけはできる。
            Assert.Equal(LoadKind.Loaded, templates.Load().Kind);
            Assert.Equal(ImportFailure.SettingsBlocked, ImportProcedure.Append(templates, settings, new AppSettings(), _d.Preview(_d.Mixed)).Failure);
            Assert.Equal(templateBytes, TemplateBytes);
            Assert.True(ImportProcedure.Append(templates, settings, new AppSettings(), _d.Preview(_d.AddOnly)).Succeeded);
            Assert.Equal(settingsBytes, SettingsBytes);
        }
        // 読めるようになれば、通常どおり読み込める。
        Assert.Equal((LoadKind.Loaded, LoadKind.Loaded), (templates.Load().Kind, settings.Load().Kind));
    }

    [Theory] // 実際に無いときは、フォルダーごと無い場合も初回として始める（R2 の回帰）
    [InlineData(true)]
    [InlineData(false)]
    public void Really_missing_files_are_a_first_run(bool folderExists)
    {
        using var dir = new TempDirectory();
        var path = folderExists ? dir.Path : Path.Combine(dir.Path, "none");
        var templates = new TemplateStore(path);
        var settings = new SettingsStore(path);
        Assert.Equal((LoadKind.Missing, LoadKind.Missing), (templates.Load().Kind, settings.Load().Kind));
        Assert.True(templates.Save(_d.Current).Succeeded);
        Assert.True(settings.Save(_d.Settings).Succeeded);
        Assert.Equal((LoadKind.Loaded, LoadKind.Loaded), (new TemplateStore(path).Load().Kind, new SettingsStore(path).Load().Kind));
    }

    [Theory] // T-16 (n)(o)
    [InlineData(false)]
    [InlineData(true)]
    public void Other_saves_do_not_overwrite_external_changes_until_resolved(bool missing)
    {
        var original = TemplateBytes;
        var outside = OtherContents();
        if (missing) File.Delete(_templates.FilePath);
        else File.WriteAllBytes(_templates.FilePath, outside);

        _templates.Disk.Protecting = true;
        AssertRefused();
        _templates.Disk.Protecting = false;
        AssertRefused(); // 見つけた後は、取り込みが終わっても続ける

        File.WriteAllBytes(_templates.FilePath, original);
        Assert.True(_templates.Save(_d.Current).Succeeded);
        Assert.False(_templates.Disk.ChangeDetected);

        void AssertRefused()
        {
            foreach (var result in new[] { _templates.Save(_d.Current), _templates.SaveAfterCopy(_d.Current, "before-delete") })
            {
                Assert.False(result.Succeeded);
                Assert.Contains(_templates.FilePath, result.Problem);
            }
            Assert.Empty(Copies);
            if (missing) Assert.False(File.Exists(_templates.FilePath));
            else Assert.Equal(outside, TemplateBytes);
        }
    }

    [Fact] // T-16 (n)(o) のロック
    public void Lock_stops_only_that_save()
    {
        _templates.Disk.Protecting = true;
        using (new FileStream(_templates.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(_templates.Save(_d.Current).Succeeded);
        _templates.Disk.Protecting = false;
        Assert.False(_templates.Disk.ChangeDetected);
        Assert.True(_templates.Save(_d.Current).Succeeded);
    }

    [Fact] // T-16 (p)
    public void Ordinary_saves_do_not_check()
    {
        File.WriteAllBytes(_templates.FilePath, OtherContents());
        Assert.True(_templates.Save(_d.Current).Succeeded);
    }

    private void AssertSettingsCase(bool replaceAllowed, ImportFailure failure = ImportFailure.None)
    {
        var (templates, settings) = (TemplateBytes, File.Exists(_settings.FilePath) ? SettingsBytes : null);
        var outcome = Append(_d.Mixed);
        Assert.Equal((replaceAllowed, failure), (outcome.Succeeded, outcome.Failure));
        if (replaceAllowed) return;
        Assert.Contains(_settings.FilePath, outcome.Problem);
        Assert.Equal(templates, TemplateBytes);
        Assert.Equal(settings, File.Exists(_settings.FilePath) ? SettingsBytes : null);
        Assert.Empty(Copies);

        // 新規追加だけなら取り込める。settings.json は書かない。
        Assert.True(Append(_d.AddOnly).Succeeded);
        Assert.Equal(settings, File.Exists(_settings.FilePath) ? SettingsBytes : null);
    }

    private void WriteSettingsOutside(AppSettings settings)
    {
        using var dir = new TempDirectory();
        var store = new SettingsStore(dir.Path);
        Assert.True(store.Save(settings).Succeeded);
        File.Copy(store.FilePath, _settings.FilePath, overwrite: true);
    }

    [Fact] // T-17 (a)
    public void Settings_changed_outside_stop_replacing()
    {
        WriteSettingsOutside(FixedSlotRules.WithPin(_d.Settings, 1, _d.M2));
        AssertSettingsCase(false, ImportFailure.Changed);
    }

    [Fact] // T-17 (b)
    public void Missing_settings_stop_replacing()
    {
        File.Delete(_settings.FilePath);
        AssertSettingsCase(false, ImportFailure.Missing);
    }

    [Fact] // T-17 (c)(d)
    public void Own_settings_saves_and_failures_are_not_external_changes()
    {
        var updated = _d.Settings.Clone();
        updated.PickerPreview = true;
        Assert.True(_settings.Save(updated).Succeeded);
        updated.PickerLeft = 5;
        using (NoReplace(_settings.FilePath)) Assert.False(_settings.Save(updated).Succeeded);
        AssertSettingsCase(true);
    }

    [Theory] // T-17 (e)(f)
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":2,"language":"fr","normalHotkey":"bad"}""")]
    public void Migrated_or_corrected_settings_are_not_external_changes(string json)
    {
        File.WriteAllText(_settings.FilePath, json);
        Assert.Equal(LoadKind.Loaded, _settings.Load().Kind);
        AssertSettingsCase(true);
    }

    [Fact] // T-17 (g)
    public void Unreadable_settings_stop_replacing_but_not_adding()
    {
        File.WriteAllText(_settings.FilePath, "{ broken");
        Assert.Equal(LoadKind.Failed, _settings.Load().Kind);
        AssertSettingsCase(false, ImportFailure.SettingsBlocked);
    }

    [Theory] // T-17 (h)(i)
    [InlineData(false)]
    [InlineData(true)]
    public void Settings_changed_after_unpinning_are_not_overwritten(bool templatesAlsoFail)
    {
        using var _ = new UiCultureScope("ja");
        var before = TemplateBytes;
        byte[]? outside = null;
        _onStamp = () =>
        {
            // 新しい内容の一時ファイルを書き終えた後に変わっても見つける（コードレビュー R1）。
            Assert.Equal(TemplateFileFormat.Serialize(_d.Preview(_d.Mixed).Result.Library).Length, Read(_templates.FilePath + ".tmp").Length);
            WriteSettingsOutside(FixedSlotRules.WithPin(_d.Settings, 1, _d.M2));
            outside = SettingsBytes;
        };
        ImportOutcome outcome;
        using (templatesAlsoFail ? NoReplace(_templates.FilePath) : null) outcome = Append(_d.Mixed);
        Assert.Equal((false, ImportFailure.Changed, true), (outcome.Succeeded, outcome.Failure, outcome.MustStop));
        Assert.Single(Copies);
        Assert.Equal(before, TemplateBytes);
        Assert.Equal(outside, SettingsBytes);
        Assert.Equal([_d.X1, null, null], Pins(outcome.Settings));
        foreach (var part in new[] { "固定 2「独自メモ」、固定 3「お礼」", "状態を確認", "再起動", _settings.FilePath }) Assert.Contains(part, outcome.Problem);
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.tmp"));
    }

    [Theory] // T-17 (h)（置き換え・初回の作成とも、一時ファイルを書き終えてから照合する。コードレビュー R1）
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_are_checked_after_the_new_contents_are_on_disk(bool replace)
    {
        using var dir = new TempDirectory();
        var templates = replace ? _templates : new TemplateStore(dir.Path);
        if (!replace) templates.Load();
        var before = replace ? TemplateBytes : null;
        var bytes = TemplateFileFormat.Serialize(_d.Preview(_d.Mixed).Result.Library);
        var written = false;
        var check = templates.SaveChecked(bytes, "before-import", () =>
        {
            written = File.Exists(templates.FilePath + ".tmp") && File.ReadAllBytes(templates.FilePath + ".tmp").SequenceEqual(bytes);
            return new DiskCheck(DiskState.Changed, "outside");
        }, out var result);
        Assert.True(written);
        Assert.Equal((DiskState.Changed, false, "outside"), (check.State, result.Succeeded, result.Problem));
        Assert.Equal(before, File.Exists(templates.FilePath) ? File.ReadAllBytes(templates.FilePath) : null);
        Assert.Empty(Directory.GetFiles(templates.Directory, "*.tmp"));
    }

    [Fact] // T-17 (j)
    public void Other_settings_saves_do_not_overwrite_external_changes()
    {
        WriteSettingsOutside(FixedSlotRules.WithPin(_d.Settings, 1, _d.M2));
        var outside = SettingsBytes;
        _settings.Disk.Protecting = true;
        Assert.False(_settings.Save(_d.Settings).Succeeded);
        _settings.Disk.Protecting = false;
        Assert.False(_settings.Save(_d.Settings).Succeeded);
        Assert.Equal(outside, SettingsBytes);
    }

    [Theory] // T-18 (a)
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Exported_files_are_used_as_they_are(bool bom, bool partial)
    {
        var path = _dir.File("export.json");
        Assert.True(_templates.Export(path, partial ? _d.File.Subset([_d.F1]) : _d.File).Succeeded);
        if (bom) File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. File.ReadAllBytes(path)]);
        var read = _templates.ReadImport(path);
        Assert.True(read.Succeeded, read.Problem);
        var requests = new Dictionary<Guid, MergeRequest> { [_d.F1] = MergeRequest.Replace(_d.X, true) };
        if (!partial) requests[_d.F3] = MergeRequest.Add;
        var outcome = ImportProcedure.Append(_templates, _settings, _d.Settings, ImportPreview.Build(_d.Current, _d.Settings, read.Library!, requests));
        Assert.True(outcome.Succeeded, outcome.Problem);
        Assert.Equal(["設計", "要件", "新規"], _templates.Load().Library.TemplatesIn(_d.X).Select(t => t.Name));
    }

    [Theory] // T-18 (b)
    [InlineData("name")]
    [InlineData("id")]
    [InlineData("body")]
    public void A_problem_in_any_category_refuses_the_whole_file(string problem)
    {
        var templates = _d.File.Templates.ToList();
        var categories = _d.File.Categories.ToList();
        switch (problem)
        {
            case "name": categories[3] = categories[3] with { Name = " " }; break;
            case "id": templates[4] = templates[4] with { Id = templates[0].Id }; break;
            default: templates[4] = templates[4] with { Body = " " }; break;
        }
        var path = _dir.File("bad.json");
        File.WriteAllBytes(path, TemplateFileFormat.Serialize(new TemplateLibrary(categories, templates)));
        var before = TemplateBytes;
        var read = _templates.ReadImport(path);
        Assert.False(read.Succeeded);
        Assert.Contains(path, read.Problem);
        Assert.Matches(problem == "name" ? "4" : "5", read.Problem.Replace(path, ""));
        Assert.Equal(before, TemplateBytes);
    }
}
