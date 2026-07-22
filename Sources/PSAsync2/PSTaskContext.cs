using System;
using System.Diagnostics.CodeAnalysis;
using System.Management.Automation;
using System.Runtime.CompilerServices;
using System.Threading;

#if NET9_0_OR_GREATER
using Lock = System.Threading.Lock;
#else
using Lock = System.Object;
#endif

namespace PSAsync2;

/// <summary>
/// cmdlet インスタンスの寿命に紐づくコンテキスト。
/// <see cref="ConditionalWeakTable{TKey, TValue}"/> で cmdlet に外付けされ、cmdlet 寿命の
/// キャンセル源 (<see cref="CancellationTokenSource"/>) を保持する。
/// </summary>
/// <remarks>
/// <para>
/// <c>StopProcessing</c> はインスタンスメソッドで <c>this</c> (cmdlet) を持つため、CWT のキーを
/// cmdlet インスタンスにすれば、<see cref="GetOrCreate(Cmdlet)"/> でワーカースレッドからでも
/// キャンセル源に到達できる。<c>ThreadStatic</c> / <c>AsyncLocal</c> は別スレッドから見えないため
/// この役割を担えない。
/// </para>
/// <para>
/// CWT は基底クラスも宣言フィールドも要求しない外付けの紐づけであり、キー (cmdlet) が GC されれば
/// エントリも自動的に消える。よって cmdlet 寿命に自動追従し、明示的な <see cref="Dispose"/> を
/// 義務付けなくてもリークしない (<see cref="CancellationTokenSource"/> はファイナライザを持つ)。
/// </para>
/// <para>
/// PowerShell では <c>StopProcessing</c> がワーカースレッドで呼ばれ、その完了を待たずに
/// メインスレッドで <c>Dispose</c> が呼ばれうる。<see cref="CancellationTokenSource"/> の
/// <c>Dispose</c> は他の操作と並行してはならない契約のため、<see cref="Cancel"/> と
/// <see cref="Dispose"/> をロックで直列化し、<see cref="Dispose"/> は進行中の
/// <see cref="Cancel"/> の完了を待ってから破棄する。
/// </para>
/// </remarks>
internal sealed class PSTaskContext :
    IDisposable
{
    private static readonly ConditionalWeakTable<Cmdlet, PSTaskContext> Table = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    private bool _disposed;

    /// <summary>
    /// cmdlet 寿命のキャンセルトークン。各レコードの実行トークンはこれを結合元にする。
    /// <see cref="CancellationTokenSource.Token"/> をそのまま返すため、クロススレッドでの
    /// 可視性はトークンソース自身が保証する。
    /// </summary>
    public CancellationToken Token => this._cts.Token;

    /// <summary>
    /// <paramref name="cmdlet"/> に紐づくコンテキストを取得する。存在しなければ生成して紐づける。
    /// 任意のスレッドから安全に呼び出せる。
    /// </summary>
    public static PSTaskContext GetOrCreate(
        Cmdlet cmdlet)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return Table.GetValue(cmdlet, static _ => new PSTaskContext());
    }

    /// <summary>
    /// <paramref name="cmdlet"/> に紐づくコンテキストが既にあれば取得する。無ければ生成しない。
    /// <c>StopProcessing</c> のように「まだ一度も実行していない cmdlet を無駄に紐づけたくない」
    /// 用途で使う。
    /// </summary>
    public static bool TryGet(
        Cmdlet cmdlet,
        [NotNullWhen(true)] out PSTaskContext? context)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return Table.TryGetValue(cmdlet, out context);
    }

    /// <summary>
    /// cmdlet の処理全体をキャンセルする。<c>StopProcessing</c> から任意のスレッドで呼び出せる。
    /// 既に <see cref="Dispose"/> 済みの場合は何もしない。
    /// </summary>
    public void Cancel()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._cts.Cancel();
        }
    }

    /// <summary>
    /// ハンドルを破棄する。進行中の <see cref="Cancel"/> (StopProcessing) があれば、
    /// その完了を待ってから <see cref="CancellationTokenSource"/> を破棄する。
    /// </summary>
    public void Dispose()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            this._cts.Dispose();
        }
    }
}
