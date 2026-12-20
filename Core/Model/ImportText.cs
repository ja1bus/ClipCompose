using System.Text;
using ClipCompose.Core.Localization;

namespace ClipCompose.Core.Model;

/// <summary>追加インポートの表示の文章（仕様書 §17.7〜17.9）。名前・件数だけを使い、本文は入れない。</summary>
public static class ImportText
{
    /// <summary>競合の一覧に名前を出す件数。</summary>
    private const int MaxListedConflicts = 3;

    /// <summary>選択画面の行の結果。<paramref name="kind"/> は行の取り込み方。</summary>
    public static string Result(MergeStep step, ImportKind kind)
    {
        if (!step.IsReplace)
            return string.Format(step.ResultName == step.Source.Name ? Strings.ImportResultAddFormat : Strings.ImportResultRenamedFormat, step.ResultName);
        if (step.Target is not { } target) return "";
        if (kind == ImportKind.SameName) return string.Format(Strings.ImportResultReplaceFormat, target.Name);
        return step.ResultName == target.Name
            ? string.Format(Strings.ImportResultTargetFormat, target.Name)
            : string.Format(Strings.ImportResultTargetRenamedFormat, target.Name, step.ResultName);
    }

    public static string Issue(MergeIssue issue) => issue.Kind switch
    {
        MergeIssueKind.TargetMissing => Strings.ImportIssueTargetMissing,
        MergeIssueKind.TargetShared => string.Format(Strings.ImportIssueTargetSharedFormat, Quoted(issue.Others)),
        MergeIssueKind.NameInUse => string.Format(Strings.ImportIssueNameInUseFormat, issue.Source.Name, Quoted(issue.Others)),
        _ => string.Format(Strings.ImportIssueNameSharedFormat, Quoted(issue.Others)),
    };

    /// <summary>一覧の下に出す、競合のある行の名前（3 件まで）。検索で隠れている行にはその旨を添える。</summary>
    public static string ConflictSummary(IReadOnlyList<(string Name, bool Hidden)> rows)
    {
        if (rows.Count == 0) return "";
        var names = rows.Take(MaxListedConflicts).Select(r => string.Format(r.Hidden ? Strings.QuotedHiddenFormat : Strings.QuotedFormat, r.Name));
        var text = string.Format(Strings.ImportConflictsFormat, string.Join(Strings.ListSeparator, names));
        return rows.Count > MaxListedConflicts ? text + " " + string.Format(Strings.ImportConflictsMoreFormat, rows.Count - MaxListedConflicts) : text;
    }

    /// <summary>最終確認の要約。0 件の項目は出さない。</summary>
    public static string Summary(ImportPreview preview)
    {
        var steps = preview.Plan.Steps;
        var replaced = steps.Count(s => s.IsReplace);
        var parts = new List<string>();
        Add(Strings.ImportSummaryReplaceFormat, replaced);
        Add(Strings.ImportSummaryAddFormat, steps.Count - replaced);
        Add(Strings.ImportSummaryDeleteFormat, preview.Result.RemovedTemplateIds.Count);
        Add(Strings.ImportSummaryUnpinFormat, preview.Unpins.Count);
        return string.Join(" ", parts);

        void Add(string format, int count)
        {
            if (count > 0) parts.Add(string.Format(format, count.ToString("N0")));
        }
    }

    /// <summary>最終確認の内訳。削除するテンプレートは省略せず、全件を 1 行に 1 件ずつ書く。</summary>
    public static string Details(ImportPreview preview)
    {
        var text = new StringBuilder();
        foreach (var delta in preview.Result.Deltas)
        {
            if (text.Length > 0) text.AppendLine();
            var step = delta.Step;
            var target = step.Target!;
            text.AppendLine(string.Format(Strings.ImportDetailSourceFormat, step.Source.Name));
            text.AppendLine(string.Format(Strings.ImportDetailTargetFormat, target.Name));
            text.AppendLine(string.Format(step.ResultName == target.Name ? Strings.ImportDetailNameKeptFormat : Strings.ImportDetailNameChangedFormat, step.ResultName));
            text.AppendLine(string.Format(Strings.ImportDetailCountFormat, delta.Before.ToString("N0"), delta.After.ToString("N0")) + Breakdown(delta));
            if (delta.After == 0 && delta.Before > 0) text.AppendLine(Strings.ImportDetailAllDeleted);
            var slots = preview.Unpins.Where(u => delta.Removed.Any(t => preview.IsPinned(u.Slot, t.Id))).ToList();
            if (slots.Count > 0) text.AppendLine(string.Format(Strings.ImportDetailUnpinFormat, SlotList(slots)));
            if (delta.Removed.Count == 0) continue;
            text.AppendLine(string.Format(Strings.ImportDetailDeletedFormat, delta.Removed.Count.ToString("N0")));
            foreach (var t in delta.Removed) text.Append("  - ").AppendLine(t.Name);
        }
        var added = preview.Plan.Steps.Where(s => !s.IsReplace).ToList();
        if (added.Count > 0)
        {
            if (text.Length > 0) text.AppendLine();
            text.AppendLine(Strings.ImportDetailAddedHeader);
            foreach (var step in added)
                text.Append("  - ").AppendLine(string.Format(Strings.ImportDetailAddedFormat, step.ResultName, step.TemplateCount.ToString("N0")));
        }
        return text.ToString().TrimEnd();
    }

    /// <summary>「固定 2「独自メモ」、固定 3「お礼」」。</summary>
    public static string SlotList(IEnumerable<UnpinnedSlot> slots) =>
        string.Join(Strings.ListSeparator, slots.Select(s => string.Format(Strings.ImportSlotFormat, s.Slot, s.Name)));

    private static string Breakdown(MergeDelta delta)
    {
        var parts = new List<string>();
        if (delta.Updated > 0) parts.Add(string.Format(Strings.ImportDetailUpdatedFormat, delta.Updated.ToString("N0")));
        if (delta.Added > 0) parts.Add(string.Format(Strings.ImportDetailNewFormat, delta.Added.ToString("N0")));
        if (delta.Removed.Count > 0) parts.Add(string.Format(Strings.ImportDetailRemovedFormat, delta.Removed.Count.ToString("N0")));
        return parts.Count == 0 ? "" : string.Format(Strings.ImportDetailBreakdownFormat, string.Join(Strings.ListSeparator, parts));
    }

    private static string Quoted(IEnumerable<string> names) => string.Join(Strings.ListSeparator, names.Select(n => string.Format(Strings.QuotedFormat, n)));
}
