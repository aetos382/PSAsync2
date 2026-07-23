namespace PSAsync2;

/// <summary>
/// <see cref="CmdletOutputExtensions.ShouldContinueAsync(System.Management.Automation.Cmdlet, string, string, ShouldContinueContext, System.Threading.CancellationToken)"/>
/// の呼び出しをまたいで「すべてにはい」「すべていいえ」の状態を保持する入れ物。
/// </summary>
/// <remarks>
/// <para>
/// 同期版 <see cref="System.Management.Automation.Cmdlet.ShouldContinue(string, string, ref bool, ref bool)"/> は
/// <c>ref bool yesToAll</c> / <c>ref bool noToAll</c> で状態を呼び出し側に持たせるが、<c>async</c> メソッドの
/// ラムダは <c>ref</c> 引数を捕捉できない。そこでこの状態を参照型のインスタンスに束ね、
/// ループの外で 1 つ生成して各 <c>ShouldContinueAsync</c> 呼び出しに渡し回すことで、
/// ユーザーの「すべてに適用」選択を複数項目にまたがって引き継ぐ。
/// </para>
/// <para>
/// 状態はメインスレッドの <c>ShouldContinue</c> 呼び出し内で更新され、その完了をワーカーが
/// <c>await</c> して観測するため、追加の同期は要らない (ポンプが単一メインスレッドで直列に実行する)。
/// </para>
/// </remarks>
public sealed class ShouldContinueContext
{
    /// <summary>
    /// ユーザーが「すべてにはい」を選んだ後は <c>true</c>。以降の <c>ShouldContinue</c> は問い合わせずに続行する。
    /// </summary>
    public bool YesToAll { get; set; }

    /// <summary>
    /// ユーザーが「すべていいえ」を選んだ後は <c>true</c>。以降の <c>ShouldContinue</c> は問い合わせずに中止する。
    /// </summary>
    public bool NoToAll { get; set; }
}
