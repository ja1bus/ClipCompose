using ClipCompose.Core.Localization;

namespace ClipCompose.Core.Model;

/// <summary>追加インポートでの、カテゴリの取り込み方。</summary>
public enum MergeMode
{
    /// <summary>新しいカテゴリとして既存の後ろに追加する（同名があれば「（取り込み）」を付ける）。</summary>
    AddAsNew,

    /// <summary>既存カテゴリの中身を、ファイルの内容に置き換える（カテゴリの ID・位置は変えない。名前は指定したときだけ変える）。</summary>
    ReplaceContents,
}

/// <summary>
/// 1 カテゴリの取り込み方の指定。<see cref="TargetId"/> は**現在のライブラリの**カテゴリの ID（ファイル内の ID ではない。追加なら null）。
/// </summary>
public sealed record MergeRequest(MergeMode Mode, Guid? TargetId, bool UseSourceName)
{
    public static readonly MergeRequest Add = new(MergeMode.AddAsNew, null, false);

    public static MergeRequest Replace(Guid targetId, bool useSourceName = false) => new(MergeMode.ReplaceContents, targetId, useSourceName);
}

/// <summary>
/// 取り込む 1 カテゴリの結果。<see cref="Target"/> は置き換える既存カテゴリ（追加と、置き換え先が無くなった場合は null）。
/// <see cref="Source"/> の ID はファイル内の行のキーで、現在のライブラリの ID とは比べない。
/// </summary>
public sealed record MergeStep(Category Source, int TemplateCount, MergeMode Mode, Category? Target, string ResultName)
{
    public bool IsReplace => Mode == MergeMode.ReplaceContents;
}

public enum MergeIssueKind
{
    /// <summary>置き換え先のカテゴリが無い。</summary>
    TargetMissing,

    /// <summary>ほかの行も同じカテゴリを置き換え先にしている。</summary>
    TargetShared,

    /// <summary>変更後の名前を、置き換え先以外の既存カテゴリが使っている。</summary>
    NameInUse,

    /// <summary>ほかの行と変更後の名前が同じ。</summary>
    NameShared,
}

/// <summary>取り込みを止める競合。<see cref="Others"/> は相手の行（ファイルのカテゴリ）または既存カテゴリの名前。</summary>
public sealed record MergeIssue(Category Source, MergeIssueKind Kind, IReadOnlyList<string> Others);

/// <summary>取り込みの計画。<see cref="Issues"/> が空でなければ適用できない。</summary>
public sealed record MergePlan(IReadOnlyList<MergeStep> Steps, IReadOnlyList<MergeIssue> Issues)
{
    public bool HasReplace => Steps.Any(s => s.IsReplace);
}

/// <summary>置き換える 1 カテゴリの差分。<see cref="Updated"/> は同名で ID を引き継ぐ件数。</summary>
public sealed record MergeDelta(MergeStep Step, int Before, int After, int Updated, int Added, IReadOnlyList<Template> Removed);

/// <summary>結合後のライブラリと、消えたテンプレートの ID（固定の解除の判断に使う）。</summary>
public sealed record MergeResult(TemplateLibrary Library, IReadOnlyList<MergeStep> Steps, IReadOnlySet<Guid> RemovedTemplateIds, IReadOnlyList<MergeDelta> Deltas);

/// <summary>
/// 追加インポート（仕様書 §11・§17.2）。既存のカテゴリ・テンプレートは残し、ファイルから選んだカテゴリだけを取り込む。
/// - 追加するカテゴリとテンプレートには、すべて新しい ID を付ける（ファイルの ID で既存のものや固定の参照先を上書きしない）。
/// - 置き換えは、ID で指した既存カテゴリの中身をファイルの内容にする。同じ名前のテンプレートは同じものとして既存の ID を引き継ぐ
///   （固定を保つため）。ファイルに無いテンプレートは消える。
/// - 置き換え先が無くなっても、追加や同名の別カテゴリへ変えない（競合として止める）。
/// - 既存のカテゴリへテンプレートを混ぜる方式は取らない（古い内容と新しい内容が混ざるため）。
/// </summary>
public static class LibraryMerge
{
    /// <summary>
    /// 選んだカテゴリ（ファイルのカテゴリ ID → 指定）ごとの結果名と競合。ファイルのカテゴリの順に並べる。
    /// 置き換えの結果名を先に予約してから、追加の名前を決める（行の前後で結果が変わらないように）。
    /// </summary>
    public static MergePlan Plan(TemplateLibrary current, TemplateLibrary file, IReadOnlyDictionary<Guid, MergeRequest> selection)
    {
        var rows = new List<(Category Source, MergeRequest Request, Category? Target)>();
        foreach (var source in file.Categories)
        {
            if (!selection.TryGetValue(source.Id, out var request)) continue;
            rows.Add((source, request, request.TargetId is { } id ? current.FindCategory(id) : null));
        }

        var replaces = rows.Where(r => r.Request.Mode == MergeMode.ReplaceContents).ToList();
        var issues = new List<MergeIssue>();
        foreach (var row in replaces)
        {
            if (row.Target is not { } target)
            {
                issues.Add(new(row.Source, MergeIssueKind.TargetMissing, []));
                continue;
            }
            var sharing = replaces.Where(r => r.Source.Id != row.Source.Id && r.Target?.Id == target.Id).Select(r => r.Source.Name).ToList();
            if (sharing.Count > 0) issues.Add(new(row.Source, MergeIssueKind.TargetShared, sharing));
            if (!row.Request.UseSourceName) continue;
            // 同時に改名・置き換えで空く予定の名前も、使用中として扱う。
            if (NameUser(current, target.Id, row.Source.Name) is { } user) issues.Add(new(row.Source, MergeIssueKind.NameInUse, [user.Name]));
            // 検証済みのファイルでは名前が一意なので通常は起きない。保存前の最後の守り。
            var same = replaces.Where(r => r.Source.Id != row.Source.Id && r.Target is not null && r.Request.UseSourceName
                && TemplateRules.SameName(r.Source.Name, row.Source.Name)).Select(r => r.Source.Name).ToList();
            if (same.Count > 0) issues.Add(new(row.Source, MergeIssueKind.NameShared, same));
        }

        var blocked = issues.Select(i => i.Source.Id).ToHashSet();
        var taken = new HashSet<string>(current.Categories.Select(c => c.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        foreach (var row in replaces.Where(r => !blocked.Contains(r.Source.Id))) taken.Add(ReplacedName(row.Source, row.Request, row.Target!).Trim());

        var steps = new List<MergeStep>();
        foreach (var (source, request, target) in rows)
        {
            var count = file.CountIn(source.Id);
            if (request.Mode == MergeMode.ReplaceContents)
            {
                steps.Add(new(source, count, MergeMode.ReplaceContents, target, target is null ? "" : ReplacedName(source, request, target)));
                continue;
            }
            var name = taken.Contains(source.Name.Trim())
                ? UniqueName.Make(source.Name, TemplateRules.CategoryNameMax, Strings.ImportSuffix, Strings.ImportSuffixNumberedFormat,
                    candidate => taken.Contains(candidate.Trim()))
                : source.Name;
            taken.Add(name.Trim());
            steps.Add(new(source, count, MergeMode.AddAsNew, null, name));
        }
        return new(steps, issues);
    }

    private static string ReplacedName(Category source, MergeRequest request, Category target) => request.UseSourceName ? source.Name : target.Name;

    /// <summary>同じ名前（大小文字を区別しない）の既存カテゴリ。</summary>
    public static Category? SameName(TemplateLibrary current, string name) =>
        current.Categories.FirstOrDefault(c => TemplateRules.SameName(c.Name, name));

    /// <summary>置き換え先（未選択なら null）以外で、その名前を使っている既存カテゴリ。</summary>
    public static Category? NameUser(TemplateLibrary current, Guid? targetId, string name) =>
        current.Categories.FirstOrDefault(c => c.Id != targetId && TemplateRules.SameName(c.Name, name));

    /// <summary>結合後のライブラリを作る（保存はしない）。競合が残る計画は例外にする。<paramref name="newId"/> はテスト用。</summary>
    public static MergeResult Apply(TemplateLibrary current, TemplateLibrary file, MergePlan plan, Func<Guid>? newId = null)
    {
        if (plan.Issues.Count > 0) throw new InvalidOperationException("The merge plan still has conflicts.");
        newId ??= Guid.NewGuid;
        var categories = current.Categories.ToList();
        var templates = current.Templates.ToList();
        var removedIds = new HashSet<Guid>();
        var deltas = new List<MergeDelta>();
        foreach (var step in plan.Steps)
        {
            var incoming = file.TemplatesIn(step.Source.Id).ToList();
            if (!step.IsReplace)
            {
                var category = new Category(newId(), step.ResultName);
                categories.Add(category);
                templates.AddRange(incoming.Select(t => t with { Id = newId(), CategoryId = category.Id }));
                continue;
            }
            var index = categories.FindIndex(c => c.Id == step.Target!.Id);
            if (index < 0) throw new InvalidOperationException("The category to replace does not exist.");
            var target = categories[index];
            categories[index] = target with { Name = step.ResultName };

            var old = current.TemplatesIn(target.Id).ToList();
            var byName = new Dictionary<string, Template>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in old) byName.TryAdd(o.Name.Trim(), o);
            var kept = new HashSet<Guid>();
            templates.RemoveAll(t => t.CategoryId == target.Id);
            foreach (var t in incoming)
            {
                var reuse = byName.GetValueOrDefault(t.Name.Trim());
                if (reuse is not null) kept.Add(reuse.Id);
                templates.Add(t with { Id = reuse?.Id ?? newId(), CategoryId = target.Id });
            }
            var removed = old.Where(o => !kept.Contains(o.Id)).ToList();
            removedIds.UnionWith(removed.Select(o => o.Id));
            deltas.Add(new(step, old.Count, incoming.Count, kept.Count, incoming.Count - kept.Count, removed));
        }
        return new(new TemplateLibrary(categories, templates), plan.Steps, removedIds, deltas);
    }
}
