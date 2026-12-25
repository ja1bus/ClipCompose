using System.Windows.Controls;
using System.Windows.Input;

namespace ClipCompose.Views;

/// <summary>
/// 自分では表示を切り替えず、操作されたことだけを知らせるチェック（仕様書 §17.3）。表示は一方向の結び付けで、指定が変わった後に変わる。
/// クリック・Space・読み上げソフトなどの Toggle はどれも <see cref="OnToggle"/> に届く（Toggle では Click が発生しないため、Click では受けない）。
/// </summary>
public sealed class RenameCheckBox : CheckBox
{
    /// <summary>利用者が切り替えようとした。</summary>
    public event EventHandler? ToggleRequested;

    protected override void OnToggle() => ToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>既定の CheckBox は ＋・− で表示を直接変える（OnToggle を通らない）ため、ここで切り替えの要求に直す。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool? wanted = e.Key switch
        {
            Key.OemPlus or Key.Add => true,
            Key.OemMinus or Key.Subtract => false,
            _ => null,
        };
        if (wanted is null)
        {
            base.OnKeyDown(e);
            return;
        }
        if (IsChecked != wanted) OnToggle();
        e.Handled = true;
    }
}
