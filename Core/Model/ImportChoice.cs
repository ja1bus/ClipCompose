namespace ClipCompose.Core.Model;

/// <summary>追加インポートの 1 行の取り込み方。</summary>
public enum ImportKind
{
    /// <summary>新しいカテゴリとして追加する（初期値）。</summary>
    Add,

    /// <summary>同名の既存カテゴリの中身を置き換える。</summary>
    SameName,

    /// <summary>利用者が選んだ既存カテゴリを置き換える。</summary>
    Target,
}

/// <summary>選択画面の行に出す、名前の変更のチェックの状態。</summary>
public enum RenameOption
{
    /// <summary>出さない（置き換え先を選んでいない・無くなった・名前が完全に同じ）。</summary>
    Hidden,

    /// <summary>取り込み元の名前を、置き換え先以外の既存カテゴリが使っている。無効で表示する。</summary>
    Blocked,

    Available,
}

/// <summary>利用者が決定した置き換え先。<see cref="Name"/> は決定したときの名前。</summary>
public sealed record ImportTarget(Guid Id, string Name);

/// <summary>
/// 追加インポートの 1 行の指定（仕様書 §17.2）。画面の部品には持たせない。
/// 置き換え先は、画面で決定したとき（<see cref="Decide"/>）だけ変わる。名前の変更だけは、行でも切り替えられる（<see cref="SetUseSourceName"/>）。ほかの取り込み方へ変えても、最後に決定した置き換え先を残す。
/// </summary>
/// <param name="sameNameId">同名の既存カテゴリの ID（無ければ null）。</param>
public sealed class ImportChoice(Guid? sameNameId)
{
    public ImportKind Kind { get; private set; }

    public Guid? SameNameId { get; } = sameNameId;

    public ImportTarget? LastTarget { get; private set; }

    /// <summary>置き換え先の名前を、取り込み元の名前に変えるか。</summary>
    public bool UseSourceName { get; private set; }

    public void UseAdd() => Kind = ImportKind.Add;

    /// <summary>同名の既存カテゴリが無ければ何もしない。</summary>
    public void UseSameName()
    {
        if (SameNameId is not null) Kind = ImportKind.SameName;
    }

    /// <summary>最後に決定した置き換え先に戻す。まだ決めていなければ何もしない。</summary>
    public void UseLastTarget()
    {
        if (LastTarget is not null) Kind = ImportKind.Target;
    }

    public void Decide(ImportTarget target, bool useSourceName)
    {
        LastTarget = target;
        UseSourceName = useSourceName;
        Kind = ImportKind.Target;
    }

    /// <summary>名前の変更だけを切り替える。選んだカテゴリの置き換えでなければ何もしない。</summary>
    public void SetUseSourceName(bool value)
    {
        if (Kind == ImportKind.Target) UseSourceName = value;
    }

    /// <summary>行での名前の変更のチェックの状態。名前は決定したときではなく、今のデータのもので比べる。</summary>
    public RenameOption RenameOption(TemplateLibrary current, string sourceName)
    {
        if (Kind != ImportKind.Target || current.FindCategory(LastTarget!.Id) is not { } target || target.Name == sourceName) return Model.RenameOption.Hidden;
        // すでに ON なら、OFF に戻して競合を解消できるように有効のままにする。
        return !UseSourceName && LibraryMerge.NameUser(current, target.Id, sourceName) is not null ? Model.RenameOption.Blocked : Model.RenameOption.Available;
    }

    public MergeRequest ToRequest() => Kind switch
    {
        ImportKind.SameName => MergeRequest.Replace(SameNameId!.Value),
        ImportKind.Target => MergeRequest.Replace(LastTarget!.Id, UseSourceName),
        _ => MergeRequest.Add,
    };
}
