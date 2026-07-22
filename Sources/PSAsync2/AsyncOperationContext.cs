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
/// <see cref="Dispose"/> は<b>任意</b>である。エンジンが cmdlet を破棄する瞬間を外付けの
/// コンテキストから捕捉する汎用的な手段は無く (CWT はキー回収を通知しない)、ライブラリ本体は
/// <see cref="Dispose"/> をどこからも呼ばない。呼ばなくても上記のとおりリークしないが、呼べば
/// <see cref="CancellationTokenSource"/> と (net10.0 では) <c>PipelineStopToken</c> への登録を
/// GC を待たずに即座に解放できる。呼び出しは cmdlet 自身の <c>Dispose</c> を持つ利用者や基底クラス、
/// あるいは Analyzer 支援 (design.md の §5 層3) 経由で行われることを想定した escape hatch である。
/// </para>
/// <para>
/// PowerShell では <c>StopProcessing</c> がワーカースレッドで呼ばれ、その完了を待たずに
/// メインスレッドで <c>Dispose</c> が呼ばれうる。<see cref="CancellationTokenSource"/> の
/// <c>Dispose</c> は他の操作と並行してはならない契約のため、<see cref="Cancel"/> と
/// <see cref="Dispose"/> をロックで直列化し、<see cref="Dispose"/> は進行中の
/// <see cref="Cancel"/> の完了を待ってから破棄する。
/// </para>
/// </remarks>
internal sealed class AsyncOperationContext :
    IDisposable
{
    private static readonly ConditionalWeakTable<Cmdlet, AsyncOperationContext> Table = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    private readonly CancellationTokenRegistration _stopTokenRegistration;
    private bool _disposed;

    /// <summary>
    /// コンテキストを生成し、<paramref name="stopToken"/> を停止源として一度だけ吸収する。
    /// </summary>
    /// <remarks>
    /// キャンセル不能なトークン (<c>CanBeCanceled == false</c>、既定値含む) は登録しない。停止トークンを
    /// 持たない環境では <paramref name="stopToken"/> に <c>default</c> を渡せばよく、その場合
    /// <see cref="_stopTokenRegistration"/> は <c>default</c> (<c>Dispose</c> は no-op) のままになる。
    /// 既にキャンセル済みのトークンなら <c>Register</c> 内で <see cref="Cancel"/> が同期的に発火するが、
    /// <see cref="_cts"/> / <see cref="_gate"/> はフィールド初期化子で先に初期化済みのため安全。
    /// </remarks>
    /// <param name="stopToken">cmdlet 寿命の停止トークン。</param>
    private AsyncOperationContext(
        CancellationToken stopToken = default)
    {
        if (stopToken.CanBeCanceled)
        {
            this._stopTokenRegistration = stopToken.Register(this.Cancel);
        }
    }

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
    public static AsyncOperationContext GetOrCreate(
        Cmdlet cmdlet)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return Table.GetValue(cmdlet, Create);
    }

    /// <summary>
    /// <see cref="GetOrCreate(Cmdlet)"/> 用のファクトリ。cmdlet から停止源を取り出してコンテキストを生成する。
    /// </summary>
    /// <remarks>
    /// <see cref="ConditionalWeakTable{TKey, TValue}.GetValue"/> はキーごとにこのファクトリをロック下で
    /// 高々一度しか呼ばないため、吸収 (コンストラクタでの <c>Register</c>) も cmdlet 寿命で一度きりになる。
    /// PS 7.6+ (net10.0) ではエンジン所有の <c>PipelineStopToken</c> を渡す。よってエンジンのパイプライン停止が
    /// <see cref="Token"/> に反映され、ワーカースレッドから <see cref="Token"/> を辿るだけで停止を観測できる。
    /// 古い環境には <c>PipelineStopToken</c> が無いため <c>default</c> を渡し、停止は <c>StopProcessing</c> →
    /// <see cref="AsyncMethodRunner.StopAsyncMethods(Cmdlet)"/> → <see cref="Cancel"/> が担う。
    /// </remarks>
    private static AsyncOperationContext Create(
        Cmdlet cmdlet)
    {
#if NET
        // PS 7.6+ ではエンジン所有の PipelineStopToken を停止源として吸収する。
        return new AsyncOperationContext(cmdlet.PipelineStopToken);
#else
        // 古い環境には PipelineStopToken が無い。停止は StopProcessing → StopAsyncMethods → Cancel が担う。
        return new AsyncOperationContext();
#endif
    }

    /// <summary>
    /// <paramref name="cmdlet"/> に紐づくコンテキストが既にあれば取得する。無ければ生成しない。
    /// <c>StopProcessing</c> のように「まだ一度も実行していない cmdlet を無駄に紐づけたくない」
    /// 用途で使う。
    /// </summary>
    public static bool TryGet(
        Cmdlet cmdlet,
        [NotNullWhen(true)] out AsyncOperationContext? context)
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
    /// <remarks>
    /// この呼び出しは任意 (クラスの説明を参照)。ライブラリ本体はこれを呼ばず、呼ばれなくても
    /// CWT の弱参照キーと <see cref="CancellationTokenSource"/> のファイナライザでリークしない。
    /// 呼べば GC を待たずに即座に解放できる。冪等で、二度目以降は何もしない。
    /// </remarks>
    public void Dispose()
    {
        CancellationTokenRegistration registration;

        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            registration = this._stopTokenRegistration;
            this._cts.Dispose();
        }

        // 登録解除はロックの外で行う。CancellationTokenRegistration.Dispose は進行中の
        // コールバック (= Cancel、ロックを取る) の完了を待つため、ロックを保持したまま呼ぶと
        // 「Dispose がロックを持ちコールバック完了を待つ / コールバックはロック取得を待つ」で
        // デッドロックする。_disposed = true 済みなので、以降コールバックが走っても Cancel は空振りする。
        // 古い環境では registration は default (no-op) なので無害。
        registration.Dispose();
    }
}
