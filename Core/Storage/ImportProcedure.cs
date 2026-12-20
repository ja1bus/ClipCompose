using ClipCompose.Core.Localization;
using ClipCompose.Core.Model;
using ClipCompose.Core.Settings;

namespace ClipCompose.Core.Storage;

/// <summary>追加インポートが失敗した段階・理由。</summary>
public enum ImportFailure
{
    None,
    TooLarge,

    /// <summary>templates.json の保存が止まっている。</summary>
    SaveBlocked,

    /// <summary>settings.json の保存が止まっていて、解除すべき固定が分からない。</summary>
    SettingsBlocked,

    /// <summary>保存先のファイルが外部で変更された。</summary>
    Changed,

    /// <summary>保存先のファイルが無くなった。</summary>
    Missing,

    /// <summary>保存先のファイルを照合できない（一時的なロックなど）。</summary>
    Unreadable,

    Unpin,
    Save,
}

/// <summary>
/// インポートの結果と、その後に使う設定（固定の解除を反映したもの、または元のまま）。
/// <see cref="Failure"/> と <see cref="StillUnpinned"/>（元に戻せなかった固定）は追加インポートだけが使う。
/// </summary>
public sealed record ImportOutcome(bool Succeeded, string Problem, AppSettings Settings, ImportFailure Failure = ImportFailure.None,
    IReadOnlyList<UnpinnedSlot>? StillUnpinned = null)
{
    /// <summary>このまま取り込みを続けられない失敗（再起動・ファイルの復旧が要る）。</summary>
    public bool MustStop => Failure is ImportFailure.Changed or ImportFailure.Missing;
}

/// <summary>
/// 現在のデータを退避してから全体を保存する手順（全件置換・追加インポート・中身のあるカテゴリの削除。仕様書 §11）。
/// 固定のテンプレートが無くなる（または置き換わる）場合は、先にそのスロットの固定の解除を保存してから保存する（1.3.0〜はスロット単位）。
/// - 固定の解除を保存できなければ、テンプレートを保存せずに中止する（現在のデータを変えない）。
/// - テンプレートの保存に失敗したら、固定を元に戻す。
/// 保存できない大きさ・保存の停止は、固定を解除する前に調べる。
/// こうすることで「置き換わったのに固定が残る」（同じ ID のテンプレートを固定ホットキーで実行できる）状態を作らない。
/// </summary>
public static class ImportProcedure
{
    /// <summary>
    /// 全件置換（<paramref name="label"/> は退避の名前。全件置換 "before-import"、以前の状態に戻す "before-restore"）。
    /// 置換後はすべてのスロットの固定を解除する（同じ ID が含まれていても）。
    /// </summary>
    public static ImportOutcome Replace(TemplateStore templates, SettingsStore settingsStore, AppSettings current, TemplateLibrary imported,
        string label = "before-import")
    {
        var (unpinned, changed) = FixedSlotRules.WithoutAll(current);
        return Save(templates, settingsStore, current, imported, label, changed ? unpinned : null);
    }

    /// <summary>
    /// カテゴリの削除。<paramref name="removedTemplateIds"/> のテンプレートが入っているスロットだけ固定を解除する。
    /// </summary>
    public static ImportOutcome SaveRemoving(TemplateStore templates, SettingsStore settingsStore, AppSettings current, TemplateLibrary library,
        IReadOnlySet<Guid> removedTemplateIds, string label)
    {
        var (unpinned, changed) = FixedSlotRules.WithoutTemplates(current, removedTemplateIds);
        return Save(templates, settingsStore, current, library, label, changed ? unpinned : null);
    }

    /// <param name="unpinned">固定を解除した設定（解除が要らなければ null）。</param>
    private static ImportOutcome Save(TemplateStore templates, SettingsStore settingsStore, AppSettings current, TemplateLibrary library, string label,
        AppSettings? unpinned)
    {
        var ready = templates.Prepare(library, out var bytes);
        if (ready.Succeeded) ready = templates.Disk.BeforeWrite();
        if (!ready.Succeeded) return new(false, ready.Problem, current);

        if (unpinned is not null)
        {
            var saved = settingsStore.Save(unpinned);
            if (!saved.Succeeded) return new(false, string.Format(Strings.ImportUnpinFailedFormat, saved.Problem), current);
        }

        var replaced = templates.SaveAfterCopy(bytes, label);
        if (replaced.Succeeded) return new(true, "", unpinned ?? current);
        if (unpinned is null) return new(false, replaced.Problem, current);

        // テンプレートは元のまま。固定も元に戻す（戻せなければ解除したままで、その旨も伝える）。
        var restored = settingsStore.Save(current);
        return restored.Succeeded
            ? new(false, replaced.Problem, current)
            : new(false, replaced.Problem + Environment.NewLine + Environment.NewLine + restored.Problem, unpinned);
    }

    /// <summary>
    /// 追加インポート（仕様書 §17.5）。確認した内容（<paramref name="preview"/>）をそのまま保存する。
    /// 保存先のファイルがアプリの外で変わっていれば、テンプレートも固定も書かない。
    /// </summary>
    public static ImportOutcome Append(TemplateStore templates, SettingsStore settingsStore, AppSettings current, ImportPreview preview)
    {
        var result = preview.Result;
        var ready = templates.Prepare(result.Library, out var bytes);
        if (!ready.Succeeded) return new(false, ready.Problem, current, templates.SaveBlocked ? ImportFailure.SaveBlocked : ImportFailure.TooLarge);
        if (preview.HasReplace && settingsStore.SaveBlocked)
            return new(false, string.Format(Strings.ImportSettingsBlockedFormat, settingsStore.FilePath), current, ImportFailure.SettingsBlocked);

        var check = templates.Disk.Check();
        if (check.IsSame && preview.HasReplace) check = settingsStore.Disk.Check();
        if (!check.IsSame) return new(false, check.Problem, current, FailureOf(check));

        var (unpinned, changed) = FixedSlotRules.WithoutTemplates(current, result.RemovedTemplateIds);
        if (changed)
        {
            var saved = settingsStore.Save(unpinned);
            if (!saved.Succeeded)
            {
                var now = settingsStore.Disk.Check();
                return new(false, string.Format(Strings.ImportUnpinFailedFormat, saved.Problem), current,
                    now.State is DiskState.Changed or DiskState.Missing ? FailureOf(now) : ImportFailure.Unpin);
            }
        }

        check = templates.SaveChecked(bytes, "before-import", changed ? settingsStore.Disk.Check : null, out var written);
        if (written.Succeeded) return new(true, "", changed ? unpinned : current);
        var failure = check.IsSame ? ImportFailure.Save : FailureOf(check);
        if (!changed) return new(false, written.Problem, current, failure);

        // テンプレートは元のまま。設定が外部で変わっていなければ、固定を元に戻す。
        var settingsCheck = settingsStore.Disk.Check();
        if (!settingsCheck.IsSame)
        {
            var reasons = written.Problem == settingsCheck.Problem ? settingsCheck.Problem : Paragraphs(written.Problem, settingsCheck.Problem);
            return new(false, Paragraphs(string.Format(Strings.ImportPinsUnknownFormat, ImportText.SlotList(preview.Unpins)), reasons), unpinned,
                FailureOf(settingsCheck), preview.Unpins);
        }
        var restored = settingsStore.Save(current);
        return restored.Succeeded
            ? new(false, written.Problem, current, failure)
            : new(false, Paragraphs(string.Format(Strings.ImportPinsLostFormat, ImportText.SlotList(preview.Unpins)), written.Problem, restored.Problem),
                unpinned, failure, preview.Unpins);
    }

    private static ImportFailure FailureOf(DiskCheck check) => check.State switch
    {
        DiskState.Changed => ImportFailure.Changed,
        DiskState.Missing => ImportFailure.Missing,
        _ => ImportFailure.Unreadable,
    };

    private static string Paragraphs(params string[] texts) => string.Join(Environment.NewLine + Environment.NewLine, texts);
}
