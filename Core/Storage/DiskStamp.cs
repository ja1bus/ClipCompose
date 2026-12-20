using System.Security.Cryptography;
using ClipCompose.Core.Localization;

namespace ClipCompose.Core.Storage;

/// <summary>保存先のファイルと、アプリが最後に読み書きした内容との比較の結果。</summary>
public enum DiskState
{
    Same,

    /// <summary>内容が違う（整形・改行だけの違いを含む）。初回に無かったファイルが現れた場合も含む。</summary>
    Changed,

    /// <summary>あったファイルが無くなっている。</summary>
    Missing,

    /// <summary>開けない（ロック・アクセス権）ため分からない。「無い」とは扱わない。</summary>
    Unreadable,
}

/// <summary>照合の結果と表示用の理由（フルパスを含む。<see cref="DiskState.Same"/> なら空文字）。</summary>
public readonly record struct DiskCheck(DiskState State, string Problem)
{
    public static readonly DiskCheck Same = new(DiskState.Same, "");

    public bool IsSame => State == DiskState.Same;
}

/// <summary>最後に読み書きした内容（BOM を除いたバイト列）の長さと SHA-256、または「ファイルなし」。</summary>
public sealed record DiskStamp(bool Exists, long Length, string Hash)
{
    public static readonly DiskStamp None = new(false, 0, "");

    public static DiskStamp From(byte[] bytes) => new(true, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
}

/// <summary>
/// 保存先のファイル 1 つの照合と、外部の変更を上書きしないための書き込みの保護（仕様書 §17.4）。
/// 保護は、追加インポートの間（<see cref="Protecting"/>）と、外部の変更・消失を見つけた後（<see cref="ChangeDetected"/>）に働く。
/// 後者は、再起動するか、照合で一致に戻るまで続く。ふだんの保存では照合しない。
/// </summary>
public sealed class DiskBaseline(string path)
{
    /// <summary>基準。まだ読み書きしていない・読み込みに失敗したときは null（一致とは扱わない）。</summary>
    private DiskStamp? _stamp;

    public bool Protecting { get; set; }

    public bool ChangeDetected { get; private set; }

    /// <summary>最後に読み書きしたとき、ファイルがあったか。</summary>
    public bool Exists => _stamp is { Exists: true };

    /// <summary>読み込み・保存に成功した内容を基準にする。</summary>
    public void Accept(DiskStamp stamp)
    {
        _stamp = stamp;
        ChangeDetected = false;
    }

    public void Clear() => _stamp = null;

    /// <summary>いまのファイルを基準と比べる。</summary>
    public DiskCheck Check() => Compare(path);

    /// <summary>退避した写しを基準と比べる（理由には元のファイルのパスを出す）。</summary>
    public DiskCheck CheckCopy(string copy) => Compare(copy);

    /// <summary>保護が働いている間だけ照合し、書いてよいかを返す。</summary>
    public StoreResult BeforeWrite()
    {
        if (!Protecting && !ChangeDetected) return StoreResult.Ok;
        var check = Check();
        return check.IsSame ? StoreResult.Ok : new(false, check.Problem);
    }

    private DiskCheck Compare(string target)
    {
        DiskStamp actual;
        try
        {
            actual = DiskStamp.From(SafeFile.ReadLimited(target));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // File.Exists はアクセスできないときも false になるため、開いた結果で「無い」と判断する。
            actual = DiskStamp.None;
        }
        catch (FileTooLargeException)
        {
            return Changed();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(DiskState.Unreadable, string.Format(Strings.DiskUnreadableFormat, path, ex.Message));
        }
        if (actual == _stamp)
        {
            ChangeDetected = false;
            return DiskCheck.Same;
        }
        if (actual.Exists || _stamp is null) return Changed();
        ChangeDetected = true;
        return new(DiskState.Missing, string.Format(Strings.DiskMissingFormat, path));
    }

    private DiskCheck Changed()
    {
        ChangeDetected = true;
        return new(DiskState.Changed, string.Format(Strings.DiskChangedFormat, path));
    }
}
