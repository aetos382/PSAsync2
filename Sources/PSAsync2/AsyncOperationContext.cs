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
/// 実行主体 (<see cref="Cmdlet"/> または <see cref="System.Management.Automation.Provider.CmdletProvider"/>) の
/// インスタンス寿命に紐づくコンテキスト。<see cref="ConditionalWeakTable{TKey, TValue}"/> で実行主体に外付けされ、
/// その寿命のキャンセル源 (<see cref="CancellationTokenSource"/>) を保持する。
/// </summary>
/// <remarks>
/// <para>
/// <c>StopProcessing</c> はインスタンスメソッドで <c>this</c> (実行主体) を持つため、CWT のキーを
/// 実行主体インスタンスにすれば、<see cref="GetOrCreate(object)"/> でワーカースレッドからでも
/// キャンセル源に到達できる。<c>ThreadStatic</c> / <c>AsyncLocal</c> は別スレッドから見えないため
/// この役割を担えない。
/// </para>
/// <para>
/// キーは <see cref="object"/> にしてある。<see cref="ConditionalWeakTable{TKey, TValue}"/> の制約は
/// <c>where TKey : class</c> のみで、<see cref="Cmdlet"/> を継承しない <c>CmdletProvider</c> も同じ CWT に
/// 載せられる。型安全は公開 API 側 (<see cref="AsyncMethodRunner"/> / <see cref="CmdletExtensions"/>) の
/// 型付きオーバーロードで保つ。
/// </para>
/// <para>
/// CWT は基底クラスも宣言フィールドも要求しない外付けの紐づけであり、キー (cmdlet) が GC されれば
/// エントリも自動的に消える。よって cmdlet 寿命に自動追従し、明示的な <see cref="Dispose"/> を
/// 義務付けなくてもリークしない (<see cref="CancellationTokenSource"/> はファイナライザを持つ)。
/// </para>
/// <para>
/// 破棄は<b>任意</b>である。エンジンが cmdlet を破棄する瞬間を外付けの
/// コンテキストから捕捉する汎用的な手段は無く (CWT はキー回収を通知しない)、通常の実行経路では
/// <see cref="Dispose"/> をどこからも呼ばない。呼ばなくても上記のとおりリークしないが、呼べば
/// <see cref="CancellationTokenSource"/> と (net10.0 では) <c>PipelineStopToken</c> への登録を
/// GC を待たずに即座に解放できる。明示破棄は <see cref="DisposeFor(object)"/> を入口とし、
/// これは CWT からエントリを外してから <see cref="Dispose"/> を呼ぶ。呼び出しは cmdlet 自身の
/// <c>Dispose</c> を持つ利用者や基底クラス (<see cref="AsyncCmdlet"/> / <see cref="AsyncPSCmdlet"/>)、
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
    private static readonly ConditionalWeakTable<object, AsyncOperationContext> Table = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    private readonly CancellationTokenRegistration _stopTokenRegistration;
    private bool _disposed;

    /// <summary>
    /// 現在このコンテキストで実行中のポンプ。フェーズ (<c>ProcessRecord</c> など) 1 回ごとに
    /// <see cref="AttachPump"/> で設定され、終了時に <see cref="DetachPump"/> で解除される。
    /// ワーカースレッドは <see cref="PSTaskPump.Current"/> (ThreadStatic) を辿れないため、
    /// ここからポンプを引いて <see cref="PSTaskPump.PostAsync"/> でメインスレッドへ処理を渡す。
    /// </summary>
    private PSTaskPump? _currentPump;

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
    /// <paramref name="owner"/> に紐づくコンテキストを取得する。存在しなければ生成して紐づける。
    /// 任意のスレッドから安全に呼び出せる。
    /// </summary>
    /// <param name="owner">
    /// 実行主体。<see cref="Cmdlet"/> か <see cref="System.Management.Automation.Provider.CmdletProvider"/> を想定する。
    /// </param>
    public static AsyncOperationContext GetOrCreate(
        object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        return Table.GetValue(owner, Create);
    }

    /// <summary>
    /// <see cref="GetOrCreate(object)"/> 用のファクトリ。実行主体から停止源を取り出してコンテキストを生成する。
    /// </summary>
    /// <remarks>
    /// <see cref="ConditionalWeakTable{TKey, TValue}.GetValue"/> はキーごとにこのファクトリをロック下で
    /// 高々一度しか呼ばないため、吸収 (コンストラクタでの <c>Register</c>) も実行主体の寿命で一度きりになる。
    /// PS 7.6+ (net10.0) の <see cref="Cmdlet"/> ではエンジン所有の <c>PipelineStopToken</c> を渡す。よって
    /// エンジンのパイプライン停止が <see cref="Token"/> に反映され、ワーカースレッドから <see cref="Token"/> を
    /// 辿るだけで停止を観測できる。それ以外 (古い環境の cmdlet、および <c>PipelineStopToken</c> を持たない
    /// <c>CmdletProvider</c>) には停止源が無いため <c>default</c> を渡し、停止は <c>StopProcessing</c> →
    /// <c>StopAsyncMethods</c> → <see cref="Cancel"/> が担う。
    /// </remarks>
    private static AsyncOperationContext Create(
        object owner)
    {
#if NET
        // PS 7.6+ の Cmdlet ではエンジン所有の PipelineStopToken を停止源として吸収する。
        // CmdletProvider には PipelineStopToken が無いため、この経路には乗らない。
        if (owner is Cmdlet cmdlet)
        {
            return new AsyncOperationContext(cmdlet.PipelineStopToken);
        }
#endif
        // 停止源を辿れない環境。停止は StopProcessing → StopAsyncMethods → Cancel が担う。
        return new AsyncOperationContext();
    }

    /// <summary>
    /// フェーズ 1 回分のポンプをこのコンテキストに結び付ける。ワーカースレッドから
    /// <see cref="TryGetActivePump"/> でこのポンプを引けるようにするため、<c>RunCore</c> がポンプを
    /// 設置した直後に呼ぶ。
    /// </summary>
    /// <param name="pump">結び付けるポンプ。</param>
    public void AttachPump(
        PSTaskPump pump)
    {
        lock (this._gate)
        {
            this._currentPump = pump;
        }
    }

    /// <summary>
    /// <see cref="AttachPump"/> で結び付けたポンプを解除する。<paramref name="pump"/> が現在結び付いている
    /// ものと一致するときだけ解除し、次フェーズが既に別のポンプを結び付けていれば何もしない。
    /// </summary>
    /// <param name="pump">解除対象のポンプ。</param>
    public void DetachPump(
        PSTaskPump pump)
    {
        lock (this._gate)
        {
            if (this._currentPump == pump)
            {
                this._currentPump = null;
            }
        }
    }

    /// <summary>
    /// 現在このコンテキストに結び付いているポンプを取得する。ワーカースレッドから
    /// メインスレッドへ処理を渡す出力 API が使う。フェーズ外 (結び付いていない) なら <c>false</c>。
    /// </summary>
    public bool TryGetActivePump(
        [MaybeNullWhen(false)] out PSTaskPump pump)
    {
        lock (this._gate)
        {
            pump = this._currentPump;
            return pump is not null;
        }
    }

    /// <summary>
    /// <paramref name="owner"/> に紐づくコンテキストがあれば CWT から外して破棄する。無ければ何もしない。
    /// 明示破棄の escape hatch の入口 (クラスの説明を参照)。任意のスレッドから安全に呼べる。
    /// </summary>
    /// <remarks>
    /// <see cref="Dispose"/> は <see cref="_cts"/> を破棄するため、破棄後に同じ <paramref name="owner"/> で
    /// <see cref="GetOrCreate(object)"/> が呼ばれても破棄済みのコンテキストを返してはならない。よって
    /// <see cref="Dispose"/> の前に必ず <see cref="ConditionalWeakTable{TKey, TValue}.Remove(TKey)"/> でエントリを外し、
    /// 以降の <see cref="GetOrCreate(object)"/> が新しいコンテキストを生成するようにする。二重呼び出しは、
    /// エントリが既に無いか <see cref="Dispose"/> が冪等なため無害。
    /// </remarks>
    /// <param name="owner">破棄対象の実行主体。</param>
    public static void DisposeFor(
        object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        if (Table.TryGetValue(owner, out var context))
        {
            Table.Remove(owner);
            context.Dispose();
        }
    }

    /// <summary>
    /// <paramref name="owner"/> に紐づくコンテキストが既にあれば取得する。無ければ生成しない。
    /// <c>StopProcessing</c> のように「まだ一度も実行していない実行主体を無駄に紐づけたくない」
    /// 用途で使う。
    /// </summary>
    public static bool TryGet(
        object owner,
        [MaybeNullWhen(false)] out AsyncOperationContext context)
    {
        ArgumentNullException.ThrowIfNull(owner);

        return Table.TryGetValue(owner, out context);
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
