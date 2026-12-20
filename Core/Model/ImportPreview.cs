using ClipCompose.Core.Settings;

namespace ClipCompose.Core.Model;

/// <summary>固定スロットと、入っていた（解除する）テンプレートの名前。</summary>
public sealed record UnpinnedSlot(int Slot, string Name);

/// <summary>
/// 追加インポートの確認に出す内容と、保存する結果の組（仕様書 §17.3）。確認画面はこの値だけを表示し、保存もこの値のライブラリを使う。
/// </summary>
public sealed class ImportPreview
{
    private readonly TemplateLibrary _current;
    private readonly IReadOnlyList<Guid?> _slots;
    private readonly MergeResult? _result;

    private ImportPreview(TemplateLibrary current, IReadOnlyList<Guid?> slots, MergePlan plan, MergeResult? result, IReadOnlyList<UnpinnedSlot> unpins)
    {
        _current = current;
        _slots = slots;
        Plan = plan;
        _result = result;
        Unpins = unpins;
    }

    public MergePlan Plan { get; }

    public bool HasIssues => Plan.Issues.Count > 0;

    public bool HasReplace => Plan.HasReplace;

    /// <summary>適用した結果。競合が残る場合は例外。</summary>
    public MergeResult Result => _result ?? throw new InvalidOperationException("The import still has conflicts.");

    /// <summary>解除する固定。</summary>
    public IReadOnlyList<UnpinnedSlot> Unpins { get; }

    public static ImportPreview Build(TemplateLibrary current, AppSettings settings, TemplateLibrary file, IReadOnlyDictionary<Guid, MergeRequest> requests)
    {
        var slots = Slots(settings);
        var plan = LibraryMerge.Plan(current, file, requests);
        if (plan.Issues.Count > 0) return new(current, slots, plan, null, []);
        var result = LibraryMerge.Apply(current, file, plan);
        var unpins = new List<UnpinnedSlot>();
        foreach (var n in FixedSlotRules.Numbers)
        {
            if (slots[n - 1] is { } id && result.RemovedTemplateIds.Contains(id)) unpins.Add(new(n, current.FindTemplate(id)!.Name));
        }
        return new(current, slots, plan, result, unpins);
    }

    /// <summary>組み立てたときのライブラリ・固定のまま変わっていないか。</summary>
    public bool IsBuiltFrom(TemplateLibrary library, AppSettings settings) =>
        ReferenceEquals(_current, library) && _slots.SequenceEqual(Slots(settings));

    /// <summary>
    /// 利用者が確認した内容と同じ結果になるか。置き換えを含むときは、解除の対象でなくても固定 1〜3 のどれかが違えば「違う」とする。
    /// 取り込みに関係しないカテゴリの変更は「同じ」。
    /// </summary>
    public bool SameOutcome(ImportPreview other)
    {
        if (HasIssues || other.HasIssues || !SameSteps(Plan, other.Plan)) return false;
        if (!HasReplace) return true;
        return _slots.SequenceEqual(other._slots)
            && Plan.Steps.Where(s => s.IsReplace).All(s => _current.TemplatesIn(s.Target!.Id).SequenceEqual(other._current.TemplatesIn(s.Target.Id)));
    }

    /// <summary>行ごとの取り込み元・取り込み方・置き換え先・結果の名前が同じか。</summary>
    public static bool SameSteps(MergePlan a, MergePlan b) => a.Steps.SequenceEqual(b.Steps);

    internal bool IsPinned(int slot, Guid templateId) => _slots[slot - 1] == templateId;

    private static Guid?[] Slots(AppSettings settings) => [.. FixedSlotRules.Numbers.Select(n => settings.Slot(n).TemplateId)];
}
