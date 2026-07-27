# PSAsync2 設計文書

PowerShell の cmdlet で `async`/`await` を自然に使えるようにするライブラリ。
本書は「なぜこの設計に至ったか」を、過去作 6 世代の教訓と対比しながら記録する。

- 前半（[1](#1-背景と目標)〜[5](#5-キャンセルの現状)）は **実装済みの確定事項**。
- 後半（[6](#6-過去作-6-世代の実装比較)〜[8](#8-これからの設計)）は **過去作の分析と、これから決める設計**。

---

## 1. 背景と目標

PowerShell の `Cmdlet` は `BeginProcessing` / `ProcessRecord` / `EndProcessing` という
同期メソッドで駆動される。ここで `async`/`await` を使いたいが、素朴に `.Wait()` /
`.Result` でブロックすると次の問題が起きる:

- `WriteObject` などの出力 API は **`ProcessRecord` を呼んだスレッド**からしか安全に呼べない。
  `await` の継続がスレッドプールに逃げると、そこからの `WriteObject` は壊れる。
- `SynchronizationContext` をグローバルに差し替えると、cmdlet 内で呼ぶ他の
  ライブラリの挙動まで巻き込む副作用がある。

作者はこの課題に対し過去 6 回ライブラリを書いており（[§6](#6-過去作-6-世代の実装比較)）、
PSAsync2 はその集大成として次を狙う。

1. **`SynchronizationContext` をグローバル差し替えせずに継続をメインスレッドで動かす** — 最重要。
2. **`Write*` の元スレッド保証** — 1 の帰結として `WriteObject` 等が常に `ProcessRecord` スレッドで走る。
3. **カスタム `PSTask` 型で `await` を制約** — 標準 `Task` ではなく `PSTask` を await 単位にする。
4. **ボイラープレートの自動生成** — `[AsyncCmdlet]` マーカー属性を付けた `partial` cmdlet に、Source Generator が
   `ProcessRecord` から `RunAsyncMethod` を呼び出すコードを生成する（[§9](#9-roslyn-コンポーネントの構成)、実装済み）。
5. **キャンセル / StopProcessing 連携** — `CancellationToken` の伝播。
6. **独自基底クラスの継承を強いない** — `AsyncCmdlet` のような基底を必須にしない。`RunAsyncMethod` は静的メソッド。

---

## 2. 全体像

```
ProcessRecord (メインスレッド, PowerShell が呼ぶ)
   │
   └─ AsyncMethodRunner.RunAsyncMethod(this, method, userToken)
         │  var context = AsyncOperationContext.GetOrCreate(this)  ← cmdlet 寿命のキャンセル源 (CWT[cmdlet])
         │  using var linked = CreateLinkedTokenSource(context.Token, userToken)  ← 寿命トークンと外部トークンを結合
         │  using PSTaskPump.Install()      ← このスレッドを「ポンプスレッド」として登録 (ThreadStatic)
         │
         ├─ var task = method(linked.Token); ← async PSTask メソッドを起動
         │      └ コンパイラが PSTaskMethodBuilder を通す
         │           └ await のたびに継続(MoveNext)を PSTaskContinuation.Wrap で包み、
         │             awaiter に渡す。継続は「ポンプへ Post する」形になる。
         │
         ├─ pump.Run(() => state.IsCompleted, linked.Token)
         │      └ メインスレッドで BlockingCollection をブロッキング消費 = メッセージポンプ
         │        ワーカースレッドから Post された継続を、メインスレッド上で順に実行する。
         │
         └─ task.GetAwaiter().GetResult()   ← 例外を呼び出し元スレッドへ再送出
```

要点は **「継続をメインスレッドに戻す仕組み」と「継続を実行するスレッド」を分けた**こと。
過去作は前者を `SynchronizationContext` に担わせていたが、PSAsync2 はビルダー側
（`PSTaskContinuation.Wrap`）で「継続をポンプへ Post する」ことで実現し、
`SynchronizationContext` を一切差し替えない。

---

## 3. コアの構成要素

### PSTaskPump （[PSTaskPump.cs](../Sources/PSAsync2/PSTaskPump.cs)）

メインスレッド上で継続を実行するメッセージポンプ。

- `[field: ThreadStatic] Current` — 現在のスレッドで実行中のポンプ。await の継続はここへ積まれる。
- `Install()` — 現在のスレッドをポンプスレッドとして登録。ネスト実行は例外で拒否。
- `Post(Action)` — 継続をキュー（`BlockingCollection<Action>`）へ積む。**任意のスレッドから安全**。
  破棄後に遅れて届いた継続は握り潰す（キャンセル後のバックグラウンド処理対策）。
- `PostAsync(Action, ct)` / `PostAsync<T>(Func<T>, ct)` — Post したアクションがメインで実行し終わるのを待てる
  `Task` / `Task<T>` を返す（`Action` 版は `VoidResult` を返す `Func` として `PostAsync<T>` に集約）
  ([§8.4](#84-ワーカースレッド直からの出力-apiwriteprogressasync-等実装済み))。投入済み未実行の作業を追跡し、
  ポンプ破棄・キャンセル時に `OperationCanceledException` で叩き起こしてワーカーの hang を防ぐ。戻り値版は
  `ShouldProcessAsync` / `ShouldContinueAsync` のようにメインスレッドで判定した結果をワーカーへ返す用途に使う。
- `Run(isCompleted, ct)` — `isCompleted()` が真になるまでキューを消費し続ける。
  `ct` がシグナルされると `Take(ct)` が中断され、残キューを可能な限り捌いてから
  `OperationCanceledException` を送出する。

### PSTaskMethodBuilder （[PSTaskMethodBuilder.cs](../Sources/PSAsync2/PSTaskMethodBuilder.cs)）

`[AsyncMethodBuilder]` で `PSTask` に紐づくコンパイラ用ビルダー。
`AwaitOnCompleted` / `AwaitUnsafeOnCompleted` が肝で、`MoveNext` を
`PSTaskContinuation.Wrap(PSTaskPump.Current, moveNext)` で包んで awaiter に渡す。
これにより、標準 `Task` をスレッドプールで待っても継続はメインスレッドに戻る。

### PSTaskContinuation （[PSTaskContinuation.cs](../Sources/PSAsync2/PSTaskContinuation.cs)）

継続を「① await 時点の `ExecutionContext` の下で」「② ポンプへ Post する」形に包む。
① は `AsyncLocal` の流れと分離を標準ビルダー同様に保証するため。継続は常に単一の
ポンプスレッドで走るので、EC をキャプチャ・復元しないと値がスレッドに残留してしまう。

### PSTask / PSTaskState / PSTaskAwaiter

- **PSTask** （[PSTask.cs](../Sources/PSAsync2/PSTask.cs)） — `readonly struct`。内部に `PSTaskState<VoidResult>` 参照を持つ。値を返す `PSTask<T>` も対で存在。
- **PSTaskState\<T\>** （[PSTaskState.cs](../Sources/PSAsync2/PSTaskState.cs)） — task / awaiter / builder が共有する完了状態。継続を保持し完了時に発火。例外は `ExceptionDispatchInfo` でスタックトレースを保ったまま再送出。void 版は `VoidResult` を `T` に据えてジェネリック実装を共有する。
- **PSTaskAwaiter** （[PSTaskAwaiter.cs](../Sources/PSAsync2/PSTaskAwaiter.cs)） — `ICriticalNotifyCompletion` 実装。`OnCompleted` を state に委譲。

### AsyncMethodRunner （[AsyncMethodRunner.cs](../Sources/PSAsync2/AsyncMethodRunner.cs)）

エントリポイント。公開入口は `RunAsyncMethod(Cmdlet cmdlet, Func<CancellationToken, PSTask> method, CancellationToken userToken = default)`。
cmdlet 寿命のコンテキスト（[§5](#5-キャンセルの現状) / [§8.1](#81-cwt-ベースのコンテキスト層を導入する実装済み)）を取得し、その寿命トークンと `userToken` を結合したトークンで
ポンプを Install → `method` を起動 → 未完了ならポンプを回す → 最後に `GetResult()` で例外を再送出する。
`StopAsyncMethods(Cmdlet)` は古い環境の `StopProcessing` からキャンセルを発火させる連携点。
生トークンを直接受ける `RunAsyncMethod(method, token)` は `internal`（cmdlet を持たないポンプ機構単体テスト用。[§5](#5-キャンセルの現状) の囲み参照）。

> **設計上の注意**（過去のバグ）: 同期完了の判定は `state.IsCompleted` で行う。
> `State` は必ずビルダー経由で生成され非 null になるため null チェックは不要。
> また、完了済みでも `GetResult()` を必ず通すこと。キャンセルや例外で「同期的に完了」した
> ケースで `GetResult()` を飛ばすと例外を握り潰してしまう（過去に混入し修正済み）。

### AsyncOperationContext （[AsyncOperationContext.cs](../Sources/PSAsync2/AsyncOperationContext.cs)）

cmdlet インスタンス寿命のコンテキスト。`ConditionalWeakTable<Cmdlet, AsyncOperationContext>` で cmdlet に外付けされ、
cmdlet 寿命のキャンセル源（`CancellationTokenSource`）を保持する。`GetOrCreate(cmdlet)` で全スレッドから取得でき、
`StopProcessing` がワーカースレッドから `Cancel()` を呼べる。PS 7.6+（net10.0）ではコンテキスト生成時に
エンジン所有の `PipelineStopToken` を停止源として吸収する（詳細は [§5](#5-キャンセルの現状)）。

### CmdletExtensions （[CmdletExtensions.cs](../Sources/PSAsync2/CmdletExtensions.cs)）

`Cmdlet.GetCancellationToken()` 拡張メソッド。あらゆる停止源（PS 7.6+ の `PipelineStopToken` と `StopAsyncMethods`）が
流れ込む cmdlet 寿命の統合トークンを返す。拡張プロパティ（C# 14 の `extension` 構文）は呼び出し側にも `LangVersion 14` を
要求するため、あえて従来型の拡張メソッドにしてある。

あわせて `AsyncMethodRunner` の static メソッドへ転送するだけの糖衣拡張メソッドを提供する
（`Cmdlet` / `CmdletProvider` × 戻り値なし / あり の `RunAsyncMethod`、および `StopAsyncMethods`）。
`AsyncMethodRunner.RunAsyncMethod(this, this.ProcessRecordAsync)` を `this.RunAsyncMethod(this.ProcessRecordAsync)` と
書けるようにするためのもので、実装本体は static 側に残す（目標 6 のため static 直呼びの道も維持）。

> **不採用: フェーズ専用メソッド（`RunProcessRecord` 等）。**
> Cmdlet のフェーズが 3 つに固定であることを名前で表そうとしたが、デリゲートを受け取る以上
> `RunProcessRecord(this.BeginProcessingAsync)` が通ってしまい、名前でフェーズを主張しながら実際には
> 何も束縛しない「嘘の型安全」になる。フェーズを確実に束縛したい需要は `AsyncCmdlet` 継承が満たすため、
> フェーズ専用の糖衣は増やさない。

> **不採用: state 引数版 `RunAsyncMethod<TState>(TState state, Func<TState, CancellationToken, PSTask> method, …)`。**
> クロージャのアロケーションを 1 個削れるが、1 レコード = 1 ポンプの経路では async ステートマシン・
> `PSTask`・リンク CTS・ポンプ設置のほうが桁違いに大きく、削減効果は誤差。加えて
> `this.RunAsyncMethod((path, self: this), static (s, ct) => s.self.GetItemAsync(s.path, ct))` は
> せっかく糖衣で得た可読性を打ち消し、API 本数も倍増する。ホットループを回すライブラリではないため追わない。

### AsyncCmdlet / AsyncPSCmdlet （[AsyncCmdlet.cs](../Sources/PSAsync2/AsyncCmdlet.cs) / [AsyncPSCmdlet.cs](../Sources/PSAsync2/AsyncPSCmdlet.cs)）

`RunAsyncMethod(this, …)` の呼び出しと古い環境の `StopProcessing` 連携を肩代わりする**オプションの**基底クラス（詳細は [§8.5](#85-実装の着手順案)）。
利用者は `BeginProcessingAsync` / `ProcessRecordAsync` / `EndProcessingAsync`（`async PSTask`）をオーバーライドするだけでよい。
利用は必須ではなく、静的 `RunAsyncMethod` を直接呼ぶ道（目標 6）はそのまま残る。

---

## 4. 際立った設計特性

### ConfigureAwait(false) 耐性

継続をメインスレッドへ戻すのは awaiter の context キャプチャ**ではなく**、ビルダー側で
`MoveNext` を `pump.Post` にラップしていることによる。したがってユーザーが
`ConfigureAwait(false)` を付けても継続はメインスレッドに戻る。
`SynchronizationContext` 方式に対する明確な優位点で、E2E・ユニットの両方で実証済み。

> **設計判断: 標準 `Task` + 独自 `SynchronizationContext`（+ .NET 11 Runtime Async）を採らない理由。**
>
> 「カスタム `PSTask` ビルダーをやめ、標準 `Task`/`ValueTask` + 独自 `SynchronizationContext` にすれば、
> .NET 11 の Runtime Async の恩恵に乗れるのでは」という検討をしたが、**採らない**。判断の根拠は以下。
>
> 1. **Runtime Async はカスタムビルダーを壊さないが、乗り換え動機にもならない。** runtime-async 仕様が
>    最適化するのは戻り値型が `Task` / `ValueTask` / `Task<T>` / `ValueTask<T>` の 4 型に限られ、
>    `[AsyncMethodBuilder]` を付けたカスタム task-like 型（`PSTask`）は**従来どおりコンパイラ生成の
>    ステートマシン + ビルダー経路で共存し続ける**（壊れない）。引き換えに得られるのは
>    「ランタイム最適化（アロケーション削減等）の恩恵を受けられない」ことだけで、I/O バウンドが主で
>    ホット継続ループを持たない cmdlet 用途では実質的な損失にならない。
> 2. **`SynchronizationContext` 方式の弱点は Runtime Async 後も残る。** 継続の戻し先は awaiter の
>    コンテキストキャプチャ依存のままで、runtime-async は SyncContext キャプチャの意味論を変えない。
>    よって「Runtime Async を見越す」ことは乗り換えの根拠にならない。
> 3. **壊れるのは利用者自身のコードの `ConfigureAwait(false)` だけ。** 利用者が呼ぶサードパーティ
>    ライブラリ**内部**の `ConfigureAwait(false)` は、利用者側 await の戻り先に影響しない（安全）。
>    破れるのは利用者が自コードに書いた `ConfigureAwait(false)` のみ。ここは Analyzer で
>    「利用者ソースの `.ConfigureAwait(false)` を禁止」すれば ConfigureAwait 起因の穴はほぼ塞げる——
>    **その限りでは正しい**。それでも下記の理由で PSTask を採る。
>    - **fail-safe か fail-open か。** PSTask はビルダーが `MoveNext` を必ず `pump.Post` するため、
>      メインスレッド復帰が**設計として成立**する（利用者が何をしても壊れない）。SyncContext + Analyzer は
>      「利用者が規約を守れば正しい」で、守り損ねると**静かにワーカースレッドへ落ちる**。失敗モードが
>      「`WriteObject` 例外」または最悪データ競合という最も診断しづらい種類のバグになる。
>    - **`ConfigureAwait` 以外の文脈喪失経路を Analyzer は取りこぼす。** SyncContext をキャプチャしない
>      独自 awaitable の await（`.ConfigureAwait` 呼び出しが存在しないので検出不能）、`Task.Run` /
>      `ContinueWith(scheduler)` / `TaskCompletionSource` の継続、`await foreach` / `await using` の
>      ConfigureAwait 版など、経路は `ConfigureAwait(false)` 一つではない。全経路をモデル化する Analyzer は
>      「1 メソッド呼び出しを禁止する」より遥かに大きく脆い。PSTask はこれら**すべて**に対して継続復帰が効く
>      （await 後の再開が常にポンプ経由だから）。
>    - **無規約の設計思想（目標 6）に逆行する。** 「基底クラス継承すら強いない」を掲げながら
>      「`ConfigureAwait(false)` を書くな」という必須規約を全利用者に課すのは逆行。PSTask なら
>      利用者は自コードの CPU バウンド区間で `ConfigureAwait(false)` を**自由に使っても正しい**。
>    - **Analyzer は warning ゆえ suppress 可能**で、保証の代替としては fail-open が二重になる。
>
> 結論として、**Analyzer は「メインスレッド保証の代替」ではなく `CA2007` の `DiagnosticSuppressor` として
> 役割を変えて残す**のが筋（[§9.3](#93-diagnosticsuppressorca1849--ca2007-の抑制)）。PSTask の世界では
> `ConfigureAwait` は不要（付けても無害）なので、「ConfigureAwait を禁止する Analyzer」ではなく
> 「ConfigureAwait を気にしなくてよいと教える Suppressor」が正しい立場になる。

### 行儀の悪いコードからのメインスレッド解放

ポンプの `Take(ct)` がキャンセルで中断されるため、`CancellationToken` を無視して
待ち続けるユーザーコードでも、メインスレッドは解放できる。

### StopProcessing / Dispose レース対策

PowerShell は `StopProcessing` をワーカースレッドで呼び、その完了を待たずメインスレッドで
`Dispose` を呼びうる。`CancellationTokenSource` は「Dispose を他操作と並行させない」契約のため、
[AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs) は `Cancel()` / `Dispose()` を
ロックで直列化し、`Dispose` は進行中の `Cancel`（= StopProcessing 本体）の完了を待つ。

---

## 5. キャンセルの現状

StopProcessing 連携は利用者に「IDisposable 実装」も「StopProcessing オーバーライド」も
なるべく義務付けない方針で、環境ごとに 4 層で対応する。

| 層 | 対象 | 方法 | 状態 |
|---|---|---|---|
| 1 | PS 7.6+（`PipelineStopToken` あり / net10.0） | `RunAsyncMethod(this, method)` だけ。ライブラリが `PipelineStopToken` をコンテキストへ自動吸収する。基底も IDisposable も StopProcessing も不要 | **実証済み**（[PipelineStopTokenTests](../Tests/PSAsync2.Tests/PipelineStopTokenTests.cs)） |
| 2 | 任意の基底クラス | `AsyncCmdlet` / `AsyncPSCmdlet` をオプション提供 | **実装済み**（[AsyncCmdlet](../Sources/PSAsync2/AsyncCmdlet.cs) / [AsyncPSCmdlet](../Sources/PSAsync2/AsyncPSCmdlet.cs)） |
| 3 | 古い環境で継承しない人 | Analyzer + CodeFix で `StopProcessing`→`StopAsyncMethods(this)` のオーバーライドを促し・自動生成する（[§9](#9-roslyn-コンポーネントの構成)） | **実装済み**（PSA1001/1002/1003 ＋ [StopProcessingCodeFixProvider](../Analyzers/PSAsync2.CodeFixes/StopProcessingCodeFixProvider.cs)） |
| 4 | 古い環境で継承する人 | `StopProcessing` から `AsyncMethodRunner.StopAsyncMethods(this)` を呼ぶ | 実装済み（[AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs)） |

**cmdlet 寿命のキャンセル源はライブラリが `AsyncOperationContext`（CWT[cmdlet]）として自動的に所有する。**
`RunAsyncMethod(this, method, userToken)` は cmdlet をキーにコンテキストを取得（無ければ生成）し、
その寿命トークンと `userToken` を `CreateLinkedTokenSource` で結合したトークンを `method` に渡す。
`StopProcessing` から `StopAsyncMethods(this)` を呼べば、一度の `Cancel()` が進行中レコードと
以降の全レコードに波及する。利用者は寿命トークンを自分で作って持ち回る必要がなく、
per-call 寿命のトークンを誤って渡す余地もない（§5 の弱点の解消）。`CancellationTokenSource` は
ファイナライザを持ち、CWT のキー（cmdlet）が GC されればエントリも消えるため、
`Dispose` は必須ではなく IDisposable の実装は義務付けない。

**PS 7.6+ ではエンジン所有の `PipelineStopToken` をコンテキストへ吸収する。** net10.0 では
`AsyncOperationContext` の生成時（`GetOrCreate` のファクトリ）に `cmdlet.PipelineStopToken` をコンストラクタで受け取り、
その `Register` でコンテキストの CTS に結び付ける。`ConditionalWeakTable.GetValue` はキーごとにファクトリを
高々一度しか呼ばないため、吸収も cmdlet 寿命で一度きりになる。よって停止はコンテキストの**寿命トークン**（`Token`）に
反映され、`StopProcessing` のオーバーライドも `PipelineStopToken` の明示的な受け渡しも不要になる
（利用者コードは古い環境と同じ 1 行）。これはワーカースレッドが `AsyncOperationContext` を辿って `Token` を見る
§8.4 の前提でもある。停止トークン側に積むコールバックは cmdlet 寿命で 1 つに保たれ、その登録は `Dispose`（任意）で
解除できる（`Dispose` はロック外で `CancellationTokenRegistration.Dispose` を呼び、進行中の停止コールバックとの
デッドロックを避ける）。キャンセル不能なトークン（旧環境の `default` 含む）は登録しない。`userToken` は純粋な
外部トークン（タイムアウト等）に戻った。

**明示破棄は任意の escape hatch として公開する。** 破棄しなくてもリークしない（弱参照キーの CWT と
`CancellationTokenSource` のファイナライザ）が、GC を待たず即座に解放したい利用者向けに入口を用意する。
公開面は `AsyncOperationContext` 型を晒さず、`CmdletExtensions.DisposeAsyncOperations(this Cmdlet)` /
`(this CmdletProvider)` の拡張メソッドとする。内部では `AsyncOperationContext.DisposeFor(owner)` が
**CWT からエントリを外してから `Dispose()` を呼ぶ**。この順序が要点で、`Dispose()` は CTS を破棄するため、
先にテーブルから外さないと破棄後の `GetOrCreate` が破棄済みコンテキストを返してしまう。外す実装により、
破棄後に同じ owner で非同期メソッドを起動すると新しいコンテキストが生成される。冪等で、未実行 owner や
二度目の呼び出しは無害。

- **Cmdlet**: 基底クラス `AsyncCmdlet` / `AsyncPSCmdlet` が `IDisposable` を実装し、エンジンがパイプライン完了時に
  自動で呼ぶ `Dispose()` から `DisposeAsyncOperations()` を実行する（[dispose パターン](https://learn.microsoft.com/dotnet/standard/garbage-collection/implementing-dispose)の
  `Dispose(bool)` を派生クラスの拡張点として残す）。よって基底クラス利用者は明示呼び出し不要。継承しない利用者は
  自身の `Dispose` から拡張メソッドを呼べる。
- **CmdletProvider**: エンジンは Provider の `IDisposable` を**見ない**（`CmdletProvider` 基底が `IDisposable` を実装せず、
  自動 `Dispose()` 呼び出しもない）。実装しても呼ばれず誤解を招くだけなので `IDisposable` は実装しない。
  プロバイダー削除時にエンジンが呼ぶ破棄フックは `Stop()`（`StopProcessing` とは別物）であり、そこから
  `DisposeAsyncOperations()` を呼ぶのが正着（サンプル [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs) 参照）。
- 層 3 の Analyzer 支援では、この明示破棄の呼び出し（`Dispose` / `Stop` からの呼び出し）**まだ診断していない**。
  破棄しなくても弱参照キーの CWT と CTS のファイナライザでリークしない（[§5](#5-キャンセルの現状) 冒頭）ため、
  停止処理の欠落（PSA1001〜1003、正しさに直結）ほど緊急度が高くなく、当面は診断化を見送っている。

> **生トークン版 `RunAsyncMethod(method, token)` は `internal`。**
> 当初これを「手動で寿命管理する利用者向けの escape hatch」として公開していたが、生トークンを
> 直接渡せること自体が §5 の per-call 誤用を招く。現実的な用途は cmdlet を持たないポンプ機構単体の
> テストに限られるため公開 API から外した。かつて別クラスだった `CmdletCancellation`（Cancel/Dispose
> 直列化ロジック）は独立させる価値が薄れたため `AsyncOperationContext` に畳み込み、クラスごと削除した。
> `Cmdlet` を持たない実行主体（`CmdletProvider` 等）は、`StopProcessing` をオーバーライドできる
> （`protected internal virtual` は別アセンブリの派生でも `protected` として override 可能）ので、
> object キー化した CWT に載せて `StopAsyncMethods` を呼ぶ経路で対応できる（→ [§8.3](#83-生トークンの内部化とcmdletprovider-対応object-キー化)）。

### かつての弱点と、その解消（[§8.1](#81-cwt-ベースのコンテキスト層を導入する実装済み) を実装済み）

生トークン版 `RunAsyncMethod(method, CancellationToken)` は、第 2 引数が生の
`CancellationToken` で「cmdlet 寿命なのか per-call 寿命なのか」を **型として区別できない**。
利用者が `ProcessRecord` 内で `new CancellationTokenSource().Token` を渡すと、レコードと
レコードの隙間に来た `StopProcessing` を取りこぼす（Cancel すべき CTS がもう捨てられている
／まだ作られていない）。

これは `RunAsyncMethod(this, method, userToken)` オーバーロードと `AsyncOperationContext`（CWT[cmdlet]）で
解消した。**寿命トークンの所有をライブラリに移した**ため、利用者は寿命を選ぶツマミに触れない。
生トークン版は公開 API から外して `internal` に格下げした（[§8.3](#83-生トークンの内部化とcmdletprovider-対応object-キー化)）。次章はこの実装の記録である。

---

## 6. 過去作 6 世代の実装比較

作者が過去に書いた 6 つの実装を調査した（→ メモ `psasync2-prior-works`）。
全作に共通する骨格は **「パイプライン実行中だけ生きるコンテキスト型に CTS とキューを持たせ、
そのコンテキストを cmdlet インスタンスに紐づける」**である。

| 作 | コンテキスト型 | 紐づけ | CTS 所有 | StopProcessing→Cancel | ユーザートークン結合 | 継続戻し | 利用方式 |
|---|---|---|---|---|---|---|---|
| PSAsync | `AsyncCmdletContext` | static Dictionary | Context | 拡張が `TryGetContext`→Cancel | `CreateLinkedTokenSource` | 独自 SyncContext + ポンプ | 基底 + `IAsyncCmdlet`(DIM) |
| Aerie.PowerShell.Async | `AsyncCmdletContext`(cmdlet寿命)＋`AsyncCmdletScope`(メソッド1回) の **2層** | **ConditionalWeakTable** | Context | StopProcessing→拡張→Cancel | 別トークンを渡した時だけ Link | 独自 SyncContext + ポンプ | 基底 + IF + 拡張 |
| PowerShellAsync | `AsyncMethodContext` | **ConditionalWeakTable** | Context（プール） | StopProcessing→`CancelPipeline`→Cancel | `UnsafeRegister` で手動 | 独自 SyncContext + ポンプ | 基底クラス |
| PowerShell.Async | `AsyncMethodContext` | **ConditionalWeakTable** | — 未実装(WIP) | 未実装 | — | 独自 SyncContext + ポンプ | **`[AsyncCmdlet]` 属性 + Source Generator** |
| PowerShell.StorageDevice/PSAsync | `AsyncMethodContext`（`object` 汎用・Provider 共用） | static ConcurrentDictionary | Context | **Analyzer が `CancelAsyncOperations()` 手書きを強制** | `CreateLinkedTokenSource` | 独自ポンプ（SyncContext なし） | 基底 + 拡張 |
| PSNuGet/PSAsync | `AsyncCmdletContext<TCmdlet>` | static Dictionary | Context | 拡張 `CancelAsyncOperation`→Cancel | 結合せず二重ガード | カスタム SyncContext + ポンプ | 拡張メソッドのみ |

### ここから読み取れる 3 つの進化

1. **紐づけ方式は `static Dictionary` → `ConcurrentDictionary` → `ConditionalWeakTable` と進化した。**
   static Dictionary は `Dispose` 漏れがそのままリークになる。後発作は CWT の
   **弱参照キー**でこれを解消した。→ 現代的な最終解は **CWT**。

2. **ユーザートークンの結合は揺れている。** `CreateLinkedTokenSource` 派（PSAsync/Aerie/StorageDevice）が
   多数だが、手動 Register 派・二重ガード派もある。結合すべきという方向は一貫。

3. **利用方式は「基底クラス」から「属性 + Source Generator」へ向かっていた。**
   PowerShell.Async は基底クラスを捨て `[AsyncCmdlet]` 属性 + generator に移行しかけていた
   （未完）。PSAsync2 の目標 4・6 はこの延長線上にある。

### PSAsync2 が 6 作すべてと違う唯一の点

過去 6 作は **例外なく独自 `SynchronizationContext` + `BlockingCollection` ポンプ**で
継続を戻している。PSAsync2 だけが `SynchronizationContext` を差し替えず、
ThreadStatic ポンプ + カスタム `PSTask` ビルダーで継続を戻す。これが唯一の新規性であり、
`ConfigureAwait(false)` 耐性（[§4](#4-際立った設計特性)）はこの方式の直接の果実である。

---

## 7. 現状の到達点

PSAsync2 は「継続を戻す機構」（ポンプ）で過去作を超え、かつて欠けていた
**「キャンセル源を所有するコンテキスト層」も [§8.1](#81-cwt-ベースのコンテキスト層を導入する実装済み) で実装した**。
これで過去作の到達点にも並んだ。

- **実行機構（ポンプ）** = ThreadStatic、メインスレッドのみ、メソッド 1 回の寿命。✅ 新規性。
- **キャンセル源** = `AsyncOperationContext`（CWT[cmdlet]）を **ライブラリが所有**。利用者はトークンを触らない。✅ 実装済み。

過去作の教訓を一言でまとめると:

> **コンテキストを CWT で cmdlet に紐づけ、そこに CTS を持たせ、StopProcessing から辿って
> Cancel し、レコード実行時にユーザートークンと `CreateLinkedTokenSource` で結合する。**

この教訓を PSAsync2 の新規性（ThreadStatic ポンプ）を維持したまま取り込んだのが次章である。

---

## 8. これからの設計

### 8.1 CWT ベースのコンテキスト層を導入する（**実装済み**）

過去作の `AsyncMethodContext` に相当するものを、PSAsync2 の新規性（ThreadStatic ポンプ）を
維持したまま導入する。**役割を 2 層に分ける**（Aerie の Context/Scope 分離が下敷き）:

> **実装状況**: [AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs)（CWT[cmdlet]）と
> [RunAsyncMethod(Cmdlet, …)](../Sources/PSAsync2/AsyncMethodRunner.cs) オーバーロード、
> `StopAsyncMethods(this)` を実装済み（[AsyncOperationContextTests](../Tests/PSAsync2.Tests/AsyncOperationContextTests.cs)）。
> §8.2 のリンク結合も同オーバーロード内で完結している。§8.3〜8.5 も実装済み（[§8.5](#85-実装の着手順案) の全ステップが完了）。

- **ポンプ**（実行機構）— 現状どおり ThreadStatic、メインスレッドのみ、メソッド 1 回ごと。
- **コンテキスト**（キャンセル源＋寿命）— **CWT[cmdlet]** に載せ、cmdlet 寿命。全スレッドから辿れる。

なぜ CWT でなければならないか:

- `StopProcessing` は**インスタンスメソッドなので `this`（cmdlet）を持つ**。CWT のキーを
  cmdlet インスタンスにすれば、`table.TryGetValue(this, out ctx)` でワーカースレッドからでも
  キャンセル源に到達できる。ThreadStatic / AsyncLocal は「別スレッドから見えない」ため
  StopProcessing から辿れず、この役割を担えない（ambient 一般の性質）。
- CWT は**基底クラスも宣言フィールドも要求しない**外付けの紐づけなので、目標 6（基底を強いない）と
  「IDisposable 義務付けない」の両方に合致する。キーが GC されればエントリも消え、cmdlet 寿命に自動追従。

> **ThreadStatic は捨てない。** ビルダー（`Create` は static、`AwaitOnCompleted` は
> `TStateMachine` がジェネリックで `this` を取り出せない）が継続の宛先ポンプを知る手段は
> ambient しかなく、CWT はビルダーから引けない。よって「ポンプの露出 = ThreadStatic」と
> 「キャンセル源の保持 = CWT」は**置き換えではなく役割分担**になる。

### 8.2 トークンの役割を分離する

現状 1 本に潰れている `CancellationToken` を、本来の 4 役割に分ける:

1. **StopProcessing 由来の寿命トークン** — コンテキストが所有（新環境は `PipelineStopToken` をコンテキスト生成時にコンストラクタで受け取り自前 CTS に吸収し、旧環境は `StopAsyncMethods`→`Cancel` で発火）。**実装済み**。
2. **利用者が `RunAsyncMethod` に渡す外部トークン** — タイムアウト等、任意。
3. **`ProcessRecordAsync` の引数に現れるトークン** — 1 と 2 の `CreateLinkedTokenSource` 結合。
4. **ポンプの `Take(ct)` を中断するトークン** — 3 と同じ（どちらの理由で止まってもメインスレッドを解放したい）。

結合は `RunAsyncMethod` 内で行うのが自然（スコープが 1 レコードに閉じ `using` で畳める）:

```csharp
using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, userToken);
var task = method(linked.Token);
if (!task.State.IsCompleted)
    pump.Run(() => task.State.IsCompleted, linked.Token);
task.GetAwaiter().GetResult();
```

> **落とし穴**: `CreateLinkedTokenSource` は寿命トークン側にコールバックを登録するので、
> リンク CTS を **per-record で Dispose しないと**、cmdlet 寿命の CTS にレコード分の
> リスナーが積もる。現状は生トークン素通しでこの責務が無いが、結合を入れた瞬間に発生する。

`lifetimeToken` をどこから得るかが鍵で、これは 8.1 のコンテキストが所有して初めて成立する。
`RunAsyncMethod` に渡す `method` は `this.ProcessRecordAsync` なら `method.Target` が
cmdlet インスタンスなので、これを CWT キーにして「無ければ生成・あれば取得」すれば、
**利用者がキャンセル源を明示的に渡さなくても**ライブラリが寿命トークンを所有できる。

> 注意: `method.Target` は static メソッドやキャプチャ無しラムダでは cmdlet にならない。
> 汎用 API としては脆いので、この経路は**基底クラス / Source Generator が
> 「キーは確実に cmdlet」を保証する**前提で堅くする。

### 8.3 生トークンの内部化と、`CmdletProvider` 対応（object キー化）

[§5](#5-キャンセルの現状) の弱点（生 `CancellationToken` を晒すと per-call 誤用が可能）は、
型では防げない（トークンの寿命を型に載せられない）。正解は
**利用者にトークンを渡させない = 寿命管理をフレームワークが所有する**こと。

**生トークン版の内部化（実装済み）** — 生トークンを直接渡せる入口は per-call 誤用を招くだけで、
現実的な用途は cmdlet を持たないポンプ機構単体テストに限られる。そこで
`RunAsyncMethod(method, token)` を `internal` にし、公開 API から外した
（[§5](#5-キャンセルの現状) の囲み参照）。「利用者にトークンを渡させない」を最も強く実現するのは
API 表面から生トークンを消すことそのものなので、基底クラス / Source Generator の完成を待たず先行して行った。

**object キー化と `CmdletProvider`（実装済み）** — 現状 CWT[cmdlet] のキーは `Cmdlet` だが、
`ConditionalWeakTable` の制約は `where TKey : class` のみで、キーを `object` にできる（過去作
PowerShell.StorageDevice が「Provider 共用のため `object` 汎用」にした前例あり → [§6](#6-過去作-6-世代の実装比較)）。
`Cmdlet` を継承しない実行主体である `CmdletProvider` も、`StopProcessing()` を持ち
**オーバーライド可能**（`protected internal virtual` は別アセンブリの派生クラスでも `protected` として
override できる。C# の `protected internal` = protected **OR** internal）。よって
`StopProcessing` override → `StopAsyncMethods(this)` の経路が Provider でも成立する。
方針は **内部 CWT を `object` キーにしつつ、公開 API は型付きオーバーロード
（`RunAsyncMethod(Cmdlet, …)` と `RunAsyncMethod(CmdletProvider, …)`）で型安全を維持**する。
ただし Provider には `PipelineStopToken` が無い（`Stopping` プロパティのポーリングのみ）ため、
Cmdlet の層 1 のような「無設定キャンセル連携」は使えず、Provider では StopProcessing override が必須になる。

> **実装状況**: [AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs) の内部 CWT を `object` キーにし、
> [AsyncMethodRunner](../Sources/PSAsync2/AsyncMethodRunner.cs) に `RunAsyncMethod(CmdletProvider, …)` /
> `StopAsyncMethods(CmdletProvider)`、[CmdletExtensions](../Sources/PSAsync2/CmdletExtensions.cs) に
> `CmdletProvider.GetCancellationToken()` を追加して型安全を保った（共通ロジックは `object` を受ける private ヘルパーに集約）。
> `Create` ファクトリは `owner is Cmdlet` のときだけ `PipelineStopToken` を吸収し、`CmdletProvider` はこの経路に乗らない。
> サンプルは [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs)（`ItemCmdletProvider.GetItem` から非同期メソッドを呼び出し
> `StopProcessing`→`StopAsyncMethods(this)` を必須のオーバーライドとして明示）、検証は [CmdletProviderTests](../Tests/PSAsync2.Tests/CmdletProviderTests.cs)。

- **目標 2: 基底クラス `AsyncCmdlet` / `AsyncPSCmdlet`** — 内部で 8.1 のコンテキストを持ち、
  利用者は `ProcessRecordAsync` を書くだけ。トークンを一切触らないので per-call 誤用が**表現不能**になる。
- **目標 4: Source Generator** — `ProcessRecord` から `RunAsyncMethod` を呼び出すコードを生成する際に、
  cmdlet 寿命トークンを自動結線する。同じく利用者は寿命を選ばない。

### 8.4 ワーカースレッド直からの出力 API（`WriteProgressAsync` 等）（**実装済み**）

> **実装状況**: [PSTaskPump.PostAsync](../Sources/PSAsync2/PSTaskPump.cs) と
> [PumpWorkItem](../Sources/PSAsync2/PumpWorkItem.cs)、[CmdletOutputExtensions](../Sources/PSAsync2/CmdletOutputExtensions.cs)
> （`WriteObjectAsync` / `WriteProgressAsync` / `WriteWarningAsync` / `WriteVerboseAsync` /
> `WriteDebugAsync` / `WriteErrorAsync` / `WriteInformationAsync`、および結果を返す
> `ShouldProcessAsync` / `ShouldContinueAsync`）を実装済み。ポンプは
> [AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs) の `AttachPump` /
> `DetachPump` / `TryGetActivePump` でフェーズ 1 回ごとにコンテキストへ結び付き、ワーカーは
> `TryGet(owner)` → `TryGetActivePump` でポンプを引く。`ShouldProcessAsync` / `ShouldContinueAsync` は
> メインスレッドでユーザー確認の結果を得てワーカーへ返す必要があるため、戻り値版 `PostAsync<T>` に乗る。
> `out ShouldProcessReason` は `async` ラムダで捕捉できないため結果を [ShouldProcessResult](../Sources/PSAsync2/ShouldProcessResult.cs)
> に束ね（`bool` へ暗黙変換）、`ref bool yesToAll/noToAll` は複数呼び出しをまたいで保持する
> [ShouldContinueContext](../Sources/PSAsync2/ShouldContinueContext.cs) に置き換える。サンプルは
> [TestParallelProgressCmdlet](../Sources/PSAsync2.SampleModule/TestParallelProgressCmdlet.cs)、
> 検証は [PSTaskPumpPostAsyncTests](../Tests/PSAsync2.Tests/PSTaskPumpPostAsyncTests.cs)（ポンプ単体）と
> [WorkerOutputTests](../Tests/PSAsync2.Tests/WorkerOutputTests.cs)（E2E, 並行 fan-out ＋ ShouldProcess/Continue）。

`await` の継続経由でメインスレッドに戻ってから同期 `WriteObject` を呼ぶ「素朴なケース」は、
[§4 の元スレッド保証](#4-際立った設計特性)でそのまま安全に動く。ここに Async 版の出力 API は要らない。

問題は **`await` の継続ではなく、ワーカースレッドの真っ只中から出力したいケース**。典型は
「複数ワーカーを立てて並行に進捗を実況する」で、過去作にも実サンプルがあった:

- Aerie の `TestParallelProgressCommand` — `Task.Run` で N スレッド起動し、各ワーカーが
  `await this.WriteProgressAsync(record)` を連打（activityId 別に複数の進捗バーが同時に伸びる）。
- PSAsync の `TestAsyncProgress` — 親子 `ProgressRecord` を並行ワーカーから `ConfigureAwait(false)` 付きで出力。

`WriteProgress` は「処理の途中で高頻度に出す実況」なので、await で一旦メインへ戻る書き方が馴染まず、
**ワーカー直から安全に出せる出力 API が事実上必須**になる。需要は太くはないが、正当性は高い
（並行 fan-out ＋ ストリーム出力は async cmdlet の花形）。

これを今の設計に載せるには、**3 つの不足**を埋める必要がある。単独機能では作れず、
[§8.1 の CWT コンテキスト層](#81-cwt-ベースのコンテキスト層を導入する実装済み)と不可分である点に注意。

1. **`Post` の完了を待てない。** 投げっぱなしの [`PSTaskPump.Post`](../Sources/PSAsync2/PSTaskPump.cs)（`void`）に
   加え、「Post したアクションがメインで実行し終わるのを待てる `Task` を返す」`PostAsync` を新設した。
   完了通知はワーカーからの `await` をまたぐクロススレッド境界を持つため、ポンプスレッド専用の
   `PSTaskState` ではなくスレッドセーフな `TaskCompletionSource<VoidResult>` を [PumpWorkItem](../Sources/PSAsync2/PumpWorkItem.cs)
   に持たせた（非ジェネリック `TaskCompletionSource` は net481/netstandard2.0 に無いため `VoidResult` を据える）。
   過去作の `AwaitableAction`（TCS で往復完了を橋渡し）に相当する層。

2. **ワーカーからポンプが見えない。** ワーカースレッドでは `PSTaskPump.Current`（ThreadStatic）は **null**。
   そこで `RunCore` がフェーズの間だけ [AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs) に
   ポンプを `AttachPump` し（`finally` で `DetachPump`）、出力 API は `AsyncOperationContext.TryGet(owner)` →
   `TryGetActivePump` でポンプを引く。§8.1 の CWT[cmdlet] コンテキストが前提。

3. **キャンセル時にワーカーが hang する。** `PostAsync` には「完了を待っている人」がいるため、
   破棄後に握り潰すと `Task` が永遠に完了せずワーカー（`Task.WhenAll`）が hang する。そこで
   ポンプは投入済み未実行の `PumpWorkItem` を `_pending` で追跡し、`Dispose` 時に残った作業を
   `TrySetCanceled` で叩き起こす。破棄後に届いた `PostAsync` も即キャンセルし、各作業は自身の
   `CancellationToken`（利用者トークン）でも待機を解除できる。

> まとめ: **ワーカー直出力は「行けるが CWT コンテキスト層と同時にしか作れない」。**
> かつ、投げっぱなし `Post` には無い 2 つの契約（完了待ち・キャンセル時の hang 回避）を
> 追加した。着手順は **コンテキスト層 → 出力 Async API** で固定され、その順で実装済み。

### 8.5 実装の着手順（案）

1. ~~CWT ベースのコンテキスト型を新設し、`CmdletCancellation` の役割（cmdlet 寿命の CTS）を吸収する。~~
   **完了**。`AsyncOperationContext` が CWT[cmdlet] で cmdlet 寿命の CTS を所有し、Cancel/Dispose の直列化
   (StopProcessing/Dispose レース対策) も内包する。旧 `CmdletCancellation` クラスは畳み込んで削除した。
2. ~~`RunAsyncMethod` にリンク結合（8.2）を入れる。~~ **完了**。`RunAsyncMethod(Cmdlet, method, userToken)` が
   寿命トークンと `userToken` を `CreateLinkedTokenSource` で結合し、per-record で `using` 破棄する。
   なお `method.Target` 経由ではなく **`Cmdlet` を明示引数で受ける**形にしたため、static メソッドや
   キャプチャ無しラムダでキーを取り違える脆さ（§8.2 の注意）を構造的に回避している。
   加えて net10.0 では `cmdlet.PipelineStopToken` を `AsyncOperationContext` の生成時にコンストラクタで受け取り CTS に
   **吸収**するようにした（§8.2-1）。停止が寿命トークン `Token` に反映されるので、利用者は `PipelineStopToken` を
   明示的に渡さず `RunAsyncMethod(this, method)` の 1 行で済み、§8.4 のワーカー直出力の前提も満たす。
3. ~~基底クラス（8.3）で `RunAsyncMethod(this, …)` の `this` 受け渡しを隠蔽し、生トークン版を封じる。~~
   **完了**。`AsyncCmdlet` / `AsyncPSCmdlet` をオプション基底クラスとして追加した。利用者は
   `BeginProcessingAsync` / `ProcessRecordAsync` / `EndProcessingAsync`（いずれも `async PSTask`）を
   オーバーライドするだけで、`RunAsyncMethod(this, …)` の呼び出しも古い環境での `StopProcessing` →
   `StopAsyncMethods(this)` のオーバーライドも基底クラスが肩代わりする。トークンは一切露出しないので per-call 誤用が
   **表現不能**になる。オーバーライドされていないフェーズにはポンプを立てない（型ごとに override 有無を
   [AsyncCmdletOverrides](../Sources/PSAsync2/AsyncCmdletOverrides.cs) がリフレクションで一度だけ判定・キャッシュ）。
   `sealed override` にした同期フェーズは基底が握るため、`StopProcessing` の override は net10.0 では
   利用者に開放（PipelineStopToken 自動吸収で不要）、古い環境では基底が担う（`#if !NET10_0_OR_GREATER`）。
   基底クラスの利用は**必須ではなく**、静的 `RunAsyncMethod` を直接呼ぶ道（目標 6）はそのまま残る。
4. ~~`CmdletProvider` 対応（§8.3 の object キー化）。~~ **完了**。内部 CWT を `object` キーにし、
   `RunAsyncMethod(CmdletProvider, …)` / `StopAsyncMethods(CmdletProvider)` / `CmdletProvider.GetCancellationToken()`
   を型付きオーバーロードで追加した（共通実装は `object` を受ける private ヘルパーに集約）。`Create` ファクトリは
   `owner is Cmdlet` のときだけ `PipelineStopToken` を吸収し、Provider はこの経路に乗らないため
   `StopProcessing`→`StopAsyncMethods(this)` の override が必須になる。サンプルは
   [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs)、検証は
   [CmdletProviderTests](../Tests/PSAsync2.Tests/CmdletProviderTests.cs)。
5. ~~戻り値ありフックを回す `RunAsyncMethod<T>`。~~ **完了**。`ItemExists` / `IsValidPath` のように
   `bool` を返す Provider フックを非同期化する前提として、`PSTask<T>` を回して結果を返す
   `RunAsyncMethod<T>(Cmdlet, …)` / `RunAsyncMethod<T>(CmdletProvider, …)` を追加した
   （[AsyncMethodRunner](../Sources/PSAsync2/AsyncMethodRunner.cs)）。寿命所有・リンク結合・キャンセル連携は
   void 版と同一で、`RunCore<T>` が `GetAwaiter().GetResult()` の戻り値をそのまま返す。これは
   Provider 用オプション基底クラス（`AsyncItemCmdletProvider` 等、未着手）の前提になる。
6. ~~`Post` の完了待ち版（`PostAsync`）とキャンセル時の hang 回避を実装し、その上に
   `WriteProgressAsync` などワーカー直出力 API を載せる（8.4）。~~ **完了**。
   [PSTaskPump.PostAsync](../Sources/PSAsync2/PSTaskPump.cs) / [PumpWorkItem](../Sources/PSAsync2/PumpWorkItem.cs) と
   [CmdletOutputExtensions](../Sources/PSAsync2/CmdletOutputExtensions.cs) を追加し、
   [AsyncOperationContext](../Sources/PSAsync2/AsyncOperationContext.cs) にフェーズ寿命のポンプ結び付け
   （`AttachPump` / `DetachPump` / `TryGetActivePump`）を持たせた（詳細は §8.4）。
7. ~~Roslyn コンポーネント（目標 4・層 3）を整備する。~~ **完了**（構成は [§9](#9-roslyn-コンポーネントの構成)）。
   `[AsyncCmdlet]` マーカー属性を入口に [AsyncCmdletGenerator](../Analyzers/PSAsync2.Analyzers/AsyncCmdletGenerator.cs) が同期側のコードを生成し、
   [AsyncCmdletAnalyzer](../Analyzers/PSAsync2.Analyzers/AsyncCmdletAnalyzer.cs)（PSA1001〜1006）＋
   [StopProcessingCodeFixProvider](../Analyzers/PSAsync2.CodeFixes/StopProcessingCodeFixProvider.cs) で層 3 を支援し、
   [AsyncMethodDiagnosticSuppressor](../Analyzers/PSAsync2.Analyzers/AsyncMethodDiagnosticSuppressor.cs) が `CA1849` / `CA2007` を
   `PSTask` 文脈で抑制する。

Aerie.PowerShell.Async の **Context（cmdlet 寿命）/ Scope（メソッド 1 回）2 層構造**が、
PSAsync2 の「CTS = cmdlet 寿命 / ポンプ = メソッド 1 回」の分離と綺麗に対応するため、
コンテキスト層の設計は Aerie を下敷きにするのが筋が良い。

---

## 9. Roslyn コンポーネントの構成

目標 4（同期側コードの自動生成）と [§5](#5-キャンセルの現状) の層 3（継承しない人の支援）を、Roslyn の
コンパイラ拡張で実現する。成果物は 4 つ（Source Generator / Analyzer / CodeFixProvider /
DiagnosticSuppressor）で、いずれも**実装済み**。この節はその構成と、なぜこの分割・判定にしたかを記録する。

### 9.1 ホスティングの制約と 2 分割

4 つの成果物は動く場所と必要な参照が違う。

| 成果物 | 種別 | 実行タイミング | 追加参照 |
|---|---|---|---|
| Source Generator | `IIncrementalGenerator` | コンパイル時（csc / IDE） | なし |
| Analyzer | `DiagnosticAnalyzer` | コンパイル時（csc / IDE） | なし |
| DiagnosticSuppressor | `DiagnosticSuppressor` | コンパイル時（csc / IDE） | なし |
| CodeFixProvider | `CodeFixProvider` | **IDE のみ** | **`Microsoft.CodeAnalysis.CSharp.Workspaces`** |

肝は **Generator / Analyzer / Suppressor は Workspaces を参照してはいけない**こと（`RS1038`：
コンパイラ拡張が Workspaces を参照すると警告）。一方 CodeFixProvider は Workspaces 必須。
したがって **CodeFix だけを別アセンブリに隔離**し、残り 3 種は Workspaces 非依存の 1 アセンブリに
同居させる。同居によって `[AsyncCmdlet]` 判定・型検出のヘルパーや `DiagnosticDescriptor` / ID 定義を
共有できる。

```
Analyzers/
  PSAsync2.Analyzers/        (netstandard2.0, IsRoslynComponent)
    ├ AsyncCmdletGenerator             Source Generator（[AsyncCmdlet] を入口）
    ├ AsyncCmdletAnalyzer               DiagnosticAnalyzer（PSA1001〜1006）
    ├ AsyncMethodDiagnosticSuppressor   DiagnosticSuppressor（CA1849 / CA2007）
    ├ DiagnosticIds / DiagnosticDescriptors   共有の ID・記述子
    ├ WellKnownTypeNames / AsyncFunctionContext   名前定数・async 文脈判定
    └ CmdletSymbols                     属性・型判定ヘルパー（共有）
  PSAsync2.CodeFixes/         (netstandard2.0, + Workspaces)
    └ StopProcessingCodeFixProvider     CodeFixProvider  → refs PSAsync2.Analyzers
```

両アセンブリはメインの `PSAsync2` NuGet に `analyzers/dotnet/cs` として同梱する（ツールはライブラリ
利用と不可分なので別パッケージにしない）。`PSAsync2.SampleModule` は既に Generator を
`OutputItemType=Analyzer` / `ReferenceOutputAssembly=false` で参照しており、同じ形を pack にも適用する。

### 9.2 マーカー属性 `[AsyncCmdlet]`

Cmdlet が非同期を使う経路は 3 つある：①基底クラス継承（`AsyncCmdlet` / `AsyncPSCmdlet`、型で判定可能）、
②静的 `RunAsyncMethod(this, …)` 直呼び（目標 6、**型シグネチャに痕跡が残らない**）、③`PSTask` を返す
メソッドを書く（戻り値型で判定可能）。経路②を構文検索だけで拾うのは脆い。

そこで **`[AsyncCmdlet]` マーカー属性を Source Generator の起動条件**にする。過去作 `PowerShell.Async` が
基底クラスを捨て「属性 + Generator」へ移行しかけていた（[§6](#6-過去作-6-世代の実装比較)）方向の延長で、
基底継承の代替がまさに属性 + `partial` 生成にあたる。位置づけは：

- **Generator は属性必須。** `[AsyncCmdlet] partial class` に対して同期フェーズ→`RunAsyncMethod(this, …)` の
  呼び出しを生成する。属性は利用者が明示的に書くため、埋め込み属性ではなく `PSAsync2` 本体の**公開型**として
  置く（IntelliSense に出る必要がある）。
- **属性なしの直呼びは残す（目標 6）。** `[AsyncCmdlet]` を付けず `ProcessRecord` 内で
  `RunAsyncMethod(this, X)` を直接呼ぶルートは従来どおり動作し、Generator は関与しない。
- **Suppressor は属性非依存。** `PSTask` を返す文脈で判定するため、直呼びの利用者も CA 抑制の恩恵を受ける。

実装で確定した Generator の振る舞い（[AsyncCmdletGenerator](../Analyzers/PSAsync2.Analyzers/AsyncCmdletGenerator.cs)）：

- **フェーズごとに独立して判定する。** トリガは「利用者が `{Phase}Async`（`CancellationToken` を 1 つ受け `PSTask` 返し）を
  書いているか」で、書いたフェーズにだけ同期側のオーバーライドを生成する。「`BeginProcessingAsync` を書いたら `CompletedTask` を返す形にでも
  必ず全フェーズ非同期にせよ」という**望ましいスタイルの押し付けをしない**（目標 6）。同期処理だけ必要なフェーズは利用者が
  同期 `{Phase}()` を自分でオーバーライドすればよく、そのフェーズは生成をスキップする（`partial` の重複定義 CS0111 回避 ＋
  カスタム同期実装の尊重）。この「スキップで `{Phase}Async` が死ぬ」唯一の実害ケースだけを PSA1006 が拾う（[§9.4](#94-analyzer--codefix層-3-支援)）。
- **フェーズのトリガは `PSTask` 返しに限る。`PSTask<T>` 返しは受け付けない。** cmdlet の同期フェーズは `void` で
  **戻り値の行き先が構造的に存在しない**。`PSTask<T>` を受け付けると生成コードが `RunAsyncMethod<T>` に束縛され、
  式本体の `void` メソッドに値を返す呼び出しを置くのは合法なのでコンパイルは通るが、**戻り値が黙って捨てられる**。
  「利用者が承知の上で選ぶ余地のある書き方」ではなく単に認識しないシグネチャなので、`Task` 返しと同じ扱いにして
  生成対象から外し、PSA1009 で報告する（[§9.4](#94-analyzer--codefix層-3-支援)）。
  実装上は `CmdletSymbols.IsPSTaskVoidType`（`PSAsync2.PSTask` のみに一致）をフェーズ判定に使い、`PSTask<T>` にも
  一致する `IsPSTaskType` と**使い分ける**。後者を残すのは、プロバイダーのフック（`ItemExists` / `IsValidPath` など）では
  `PSTask<T>` が正当な戻り値型であり、PSA1004 とサプレッサ（[§9.3](#93-diagnosticsuppressorca1849--ca2007-の抑制)）も
  両方を対象にする必要があるため。
- **旧環境では `StopProcessing` のオーバーライドも生成する。** `PipelineStopToken` を持たず（機能検出、[§9.4](#94-analyzer--codefix層-3-支援)）、
  利用者が `StopProcessing` を手書きしていないときだけ `StopProcessing`→`StopAsyncMethods(this)` を足す。新環境は自動吸収で不要。
- **Cmdlet のフェーズは 3 つのみ。`CmdletProvider` はフックの呼び出しを生成せず `StopProcessing` だけ生成する。**
  Provider のフック（`GetItem` 等、種類が多くシグネチャも一様でない）は呼び出し位置が Cmdlet の 3 フェーズのように固定でなく、
  生成する側が「どのフックを非同期化したいか」を推測することになるため**やらない**。ここは利用者が明示的に
  `RunAsyncMethod` を直呼びする（サンプル [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs)）。
  一方 `StopProcessing`→`StopAsyncMethods(this)` はシグネチャが一意で、`CmdletProvider` は `PipelineStopToken` も
  その自動吸収の経路も持たないため**全環境で必須**（cmdlet と違い環境で分岐しない）。よって `[AsyncCmdletProvider]` 付き
  `partial` プロバイダー（手書き `StopProcessing` 無し）にはこのオーバーライドを生成する。Provider インスタンスは操作ごとに使い捨てられ
  `StopProcessing` は 1 操作につき高々一度なので、Cmdlet と同じ寿命モデルで扱ってよい。
- **Generator が `StopProcessing` を生成する型では、対応する欠落診断（PSA1001 / PSA1003）を Analyzer 側で抑制する。**
  生成物は手書き断片ではなく別ファイル（`*.g.cs`）に出るため、Analyzer が手書き断片だけを見ると「オーバーライドが無い」と誤判定して
  Generator と二重発火する。マーカー属性付き `partial` かつ手書き `StopProcessing` 無し（＝ Generator が生成する条件）なら
  診断を出さない（[AsyncCmdletAnalyzer](../Analyzers/PSAsync2.Analyzers/AsyncCmdletAnalyzer.cs) の `GeneratesStopProcessing`）。
  この相互作用はサンプル [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs) のドッグフーディングで発見した。
- **入れ子型には外側の型ごと `partial` の入れ物を生成する。** PowerShell の型探索（`InitialSessionState`）は
  アセンブリの公開型を走査するとき**入れ子型も候補に含める**ので、`Outer.MyCmdlet` は正当な cmdlet 宣言である。
  ところが生成側が `namespace` + `partial class {TypeName}` しか出さないと、対象の型を外側の型の中に置けず
  生成ファイルがコンパイルできない。よって外側の型を外側から順に `partial` の入れ物として書き出す。このとき
  ①**`partial` は入れ子の全段に必要**（欠けていれば CS0260）なので、外側を遡って全段が `partial` であることを
  確かめてから生成する（1 段でも欠けていれば黙って何も生成しない）、②**入れ物のキーワードは元の宣言と一致させる**
  （`class` / `struct` / `record` / `record struct` / `interface`。不一致は CS0261。入れ子型を持てるのは class だけではない）、
  ③修飾子・アクセシビリティ・基底型は `partial` 宣言では再記述不要なので入れ物には書かない、の 3 点が制約になる。
  併せて**ヒント名に名前空間と外側の型をすべて連ねる**（含めないと `A.C` と `B.C` で衝突して Generator が例外を投げる）。
- **ジェネリック型は生成対象から外す。** `InitialSessionState` はインスタンス化できる型しか cmdlet / プロバイダーとして
  受け付けないため、開いたジェネリック型（対象自身が、あるいは外側のいずれかがジェネリック）は cmdlet になれない。
  生成しても実行時に到達しないので生成しない（型引数を書き出す必要も消える）。
- **生成モデルに `ImmutableArray<T>` を直接持たせない。** 上記の「外側の型の列」のようにモデルが配列を含むと、
  `ImmutableArray<T>` の等価性が**内部配列の参照**で決まるためインクリメンタル生成のキャッシュが毎編集でミスする。
  要素の値で比較する `EquatableArray<T>`（[EquatableArray.cs](../Analyzers/PSAsync2.Analyzers/EquatableArray.cs)）でラップする。
- **`AsyncMethodRunner.RunAsyncMethod` は `internal`、公開入口は `CmdletExtensions`。** 生成コードも利用者コードも
  `global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, …)` の糖衣拡張を通す。static 本体と拡張の両方を public にする必要はなく、
  入口を 1 つに絞る（実装本体は static 側に残るので目標 6 の直呼びの道は拡張メソッド経由で維持される）。

#### 9.2.1 なぜ Generator / 基底クラス / Analyzer+CodeFix が併存するのか（Generator を消せない理由）

「Analyzer + CodeFix があれば Generator は要らないのでは」「魔法派は `AsyncCmdlet` 派生で足りるのでは」は自然な疑問だが、
**3 つの支援は別々の利用者層を受け持っており、どれか 1 つに畳めない**。畳もうとすると、埋められない層がそのつど落ちる。

| 利用者層 | 主たる支援 | 他方式で代替できない理由 |
|---|---|---|
| 基底で足りる Cmdlet | `AsyncCmdlet` / `AsyncPSCmdlet` 継承（[§5](#5-キャンセルの現状) 層 2） | — |
| 基底が使えない Cmdlet／**全 Provider** | `[AsyncCmdlet]` / `[AsyncCmdletProvider]` + Generator | C# は**単一継承**。既に別の基底（自作基底・`PSCmdlet` 以外の SDK 基底）を継承した cmdlet は継承スロットが埋まり `AsyncCmdlet` を挟めない。Provider は `ItemCmdletProvider` / `NavigationCmdletProvider` … の階層から派生するため各段用の非同期基底を用意できず、**継承では魔法を一切提供できない**。属性 + `partial` の Generator だけが基底を問わず効く。 |
| 何も付けず直呼びする人（目標 6） | Analyzer + CodeFix（`StopProcessing` の欠落を警告・生成） | CodeFix の出力は**発火時点の凍結コピー**で、フェーズを足すたび手で再発火せねばならず（腐る）、IDE でしか走らない（CI/ヘッドレスでコードが入らないまま warning 止まりで出荷し得る）。Generator は毎コンパイルで**フェーズ追加・シグネチャ変更に黙って追従**する。 |

要点：

- **`AsyncCmdlet` 派生では魔法派を畳めない。** 単一継承の制約で「基底が埋まった Cmdlet」と「全 Provider」が落ちる。Generator は
  この**基底継承の穴**を埋める役割で、そこは属性 + `partial` でしか届かない。
- **同期フェーズを埋める CodeFix を新設しても Generator は消せない。** 技術的には「同期側が無いフェーズを検出する診断 + 一行挿入 CodeFix」は作れるが、
  それは①凍結して腐る（追従しない）②適用するまで全 `[AsyncCmdlet]` に警告が出続けるノイズ③ヘッドレスで動かない、の 3 点で
  Generator と等価にならない。加えて同期側のコードを**利用者ファイルに実体化**するため、「`*Async` だけ書けば同期側は書かず見ずに済む」という
  過去 6 作との差別化（目標 4）が壊れる。CodeFix は明示派（目標 6）の利便性を上げる補助であって、魔法派の置き換えではない。
- **重なるのは `StopProcessing` の一点だけ。** ここだけは Generator（魔法派向けに生成）と Analyzer+CodeFix（直呼び派向けに促す）が
  同じ対象に触れ得るので、§9.2 の `GeneratesStopProcessing` 抑制で二重発火を防ぐ。同期フェーズを埋める CodeFix は存在しないため、
  この重なりはフェーズ側には無い。

### 9.3 DiagnosticSuppressor（`CA1849` / `CA2007` の抑制）

PSAsync2 の設計思想と .NET の CA ルールが正面衝突する 2 点を、`PSTask` 文脈に限って抑制する。

- **CA2007（`ConfigureAwait` を付けろ）** — PSAsync2 は継続をメインスレッドへ戻すのを awaiter の
  コンテキストキャプチャではなくビルダー側で行うため、`ConfigureAwait(false)` を付けても継続はメインに戻る
  （[§4](#4-際立った設計特性)）。`ConfigureAwait` の有無は無意味なので、`PSTask` / `PSTask<T>` の await に対して抑制。
- **CA1849（async 内で同期 API を呼ぶな）** — `WriteObject` などの同期 Cmdlet API はメインスレッドで
  呼ぶのが**正しい**（[§4 の元スレッド保証](#4-際立った設計特性)）。`Cmdlet` の同期出力メンバ呼び出しに対して抑制。

`DiagnosticSuppressor` は報告済み診断の span を構文・シンボルで検査し、`PSTask` 文脈と判定できたものにだけ
`SuppressionDescriptor` を返す。

### 9.4 Analyzer + CodeFix（層 3 支援）

主軸は [§5](#5-キャンセルの現状) 層 3 の「古い環境で継承しない人の `StopProcessing` オーバーライド支援」と、
`[AsyncCmdlet]` の使い方の検証。確定した診断（[DiagnosticDescriptors](../Analyzers/PSAsync2.Analyzers/DiagnosticDescriptors.cs)）：

| ID | 重大度 | 検出 | CodeFix |
|---|---|---|---|
| PSA1001 | Warning | `PipelineStopToken` を持たない環境で `RunAsyncMethod(this, …)` を呼ぶ cmdlet が `StopProcessing` override も基底継承もしていない | `StopProcessing`→`StopAsyncMethods(this)` を生成 |
| PSA1002 | Warning | `StopProcessing` はあるが本体で `StopAsyncMethods(this)` を呼んでいない | 本体先頭に呼び出しを差し込む |
| PSA1003 | Warning | `CmdletProvider` で `RunAsyncMethod` を呼ぶが `StopProcessing` 未 override（Provider は `PipelineStopToken` を持たないため必須） | PSA1001 と同じ生成 |
| PSA1004 | Info | `PSTask` を返す async 関数内の await に冗長な `ConfigureAwait` を付けている | なし（削除で足り停止処理と無関係） |
| PSA1005 | Info | `AsyncCmdlet` / `AsyncPSCmdlet` を継承しているのに `*Async` を 1 つも override していない | なし（雛形の意図が一意でない） |
| PSA1006 | Warning | `[AsyncCmdlet]` 型で `{Phase}Async` と手書き同期 `{Phase}()` が両方あり、同期側が `RunAsyncMethod` を呼ばず `{Phase}Async` が死んでいる | なし（下記） |
| PSA1007 | Warning | マーカー属性付きの型（または入れ子の外側の型）が `partial` でない | `partial` を付ける（段ごとに 1 件） |
| PSA1008 | Warning | マーカー属性付きの型（または入れ子の外側の型）がジェネリック | なし（下記） |
| PSA1009 | Warning | `[AsyncCmdlet]` 型に `{Phase}Async` という名前のメソッドがあるが、有効なシグネチャ（`CancellationToken` を 1 つ受け `PSTask` 返し）のオーバーロードが 1 つも無い | なし（下記） |
| PSA1010 | Warning | `[AsyncCmdlet]` が付いているが、有効な `{Phase}Async` の宣言が 1 つも無い（＝この属性は何も生成していない） | マーカー属性を削除する |
| PSA1011 | Warning | マーカー属性が `Cmdlet` / `CmdletProvider` 派生でない型に付いている | マーカー属性を削除する |
| PSA1012 | **Hidden** | `[AsyncCmdlet]` 型のあるフェーズについて、`{Phase}Async` という名前のメソッドが 1 つも無く、かつ同期 `{Phase}()` も手書きされていない | `PSTask {Phase}Async(ct)` の雛形を追加する |

#### PSA1007〜1012: Generator の無言スキップを Analyzer で表面化する

Generator は生成条件を満たさない型に対して**黙って何も生成しない**（[§9.2](#92-マーカー属性-asynccmdlet)）。
つまり `[AsyncCmdlet]` を付けたのに警告もエラーも出ないまま「`ProcessRecordAsync` が呼ばれず cmdlet が何もしない」状態が
出荷され得る。PSA1007〜1012 はこの無言スキップの各条件を理由別の診断に起こしたもの。

- **診断は「マーカー属性が付いている型」に閉じる。** `PSTask ProcessRecordAsync(ct)` を書いたのに属性を付け忘れた型も
  同種の害を持つが、これを診断するには「利用者は 3 流儀（属性 / 基底クラス / 直呼び）のどれかを選ぼうとしていた」という
  **意図の推測**が要る。Roslyn の Generator は「属性が無ければ何もしない」のが通例で、推測を持ち込むほど外れたときの
  ノイズが増える。PSA1007〜1012 は「属性を付けた＝生成させる意図を明示した」ことだけを土台にし、
  推測ではなく**表明された意図と実際の挙動の食い違い**を指摘するに留める。
- **`{Phase}Async` は `[AsyncCmdlet]` 型において予約名である。** この属性を付けた型では
  `BeginProcessingAsync` / `ProcessRecordAsync` / `EndProcessingAsync` の 3 つの名前は PSAsync2 の規約領域であり、
  `PSTask {Phase}Async(CancellationToken)` 以外の形を許さない。属性なしの型でこの名前をどう使おうと干渉しない
  （前項の線引きの内側）。ここから 2 つの帰結が出る:
  - **PSA1009 に逃げ道を設けない。** 「同期フェーズを手書きしているなら `Task {Phase}Async` を自前で回す流儀も成立する」
    という考えは採らない。予約するなら、呼び出しが利用者の手中にあっても名前は使わせない（`ProcessRecordCore` 等に
    改名すれば通る）。判定を「有効なシグネチャか」ではなく「そもそも名前を使っているか」に置くので回避手段が機械的。
  - **PSA1009 と PSA1012 は名前の有無で排他に分かれる。** 名前があれば PSA1009（シグネチャを正せ）の担当、
    無ければ PSA1012（雛形を足すか？）の担当。両方が同じフェーズに出ることはなく、
    「PSA1012 の CodeFix を適用したら CS0111 になる」経路が構造的に存在しなくなる。
- **PSA1009 は他の規則では埋まらない穴を埋める。** 有効なフェーズが 1 つでもある型では PSA1010 は出ず、PSA1012 は Hidden で
  見えず、PSA1006 は「有効な `{Phase}Async` + 手書き同期」の話なので範囲外。つまり「`PSTask BeginProcessingAsync(ct)` は
  正しいが `Task ProcessRecordAsync(ct)` と書き間違えた」型では、PSA1009 が無いと後者が完全に無言で死ぬ。
  報告位置がメソッド識別子なので、属性位置の PSA1010 と違って「`Task` を `PSTask` に直す」場所を直接指せる。
- **PSA1010 は Warning。** 属性を付けた利用者は生成させる意図を表明しているのに、有効な `{Phase}Async` が 1 つも無ければ
  何も生成されない。書いたつもりの非同期処理が動かない（あるいは属性が完全に無意味）なので、
  PSA1005（無意味な基底継承 = Info）と違って黙って流すべきでない。
- **PSA1009 と PSA1010 が同時に出るのは意図どおり。** PSA1010 の判定は「**有効な**宣言が 1 つも無いか」（型単位）で、
  名前の有無で見る PSA1009（フェーズ単位）とは粒度が違う。`Task ProcessRecordAsync(ct)` だけがある型では両方出て、
  メソッド位置で「シグネチャを正す」／属性位置で「属性を外す」の 2 つの出口が見える。片方に丸めると利用者が
  選べるはずの解決策が隠れる。同様に、複数の理由が同時に成立したら（非 `partial` かつ有効フェーズ皆無 → PSA1007 と PSA1010）
  それぞれ独立に直す必要があるので全部報告する。
- **PSA1007 / PSA1008 は cmdlet とプロバイダーの両方に効き、PSA1009 / PSA1010 / PSA1012 は cmdlet 限定。**
  前者はどちらの Generator も通る生成可否の条件だが、後者はプロバイダーには `{Phase}Async` に相当する規約が存在しない
  （フックの呼び出しを生成しないため、[§9.2](#92-マーカー属性-asynccmdlet)）。
- **重大度は Warning に留め Error にしない。** 規約違反ではあるがコンパイルを止めるほどではない
  （別用途でこの名前を使っていた既存コードに属性を後から付けたとき、まず警告で気づける方がよい）。

##### CodeFix のマナー: 適用したらそれで完結する修正だけを出す

CodeFix を出す基準はこれ一本にする。**適用後にビルドが通り、意味論も変わらず、その診断が消えている**ことを
すべて満たす修正だけを提供し、満たさないものは診断のメッセージと説明で案内して直すのは利用者に委ねる。
結果として CodeFix は 3 本（PSA1007 / PSA1010+PSA1011 / PSA1012）になる。

- **PSA1008 に「型引数を削る」は出さない。** `T` の参照がクラス中で壊れる。利用者の意図は「`T` を具体型にする」等で、
  何を書くべきかは利用者しか知らない。**「属性を外す」も出さない** — 機械的に消して差し支えないのは PSA1010 / PSA1011 と
  同じだが、PSA1008 でそれを先に見せると「ジェネリックのまま非同期化を諦める」方向へ誤誘導する。
- **PSA1009 に「シグネチャを正す」は出さない。** 戻り値の置換だけでも非 `async` の `Task` 返しでは本体が CS0029 で落ち、
  余分な引数を削れば確実に本体が壊れる。形が一意に定まるケースだけ出すと「出るときと出ないときがある」不透明さが残る。
  .NET 自身も、シグネチャを変える [CA1068](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca1068)
  を **Fix is breaking** と表明した上で自動修正を持たず、手動での直し方だけを案内している。
- **「エラーになっても必ず見えるからよい」は採らない。** CodeFix は電球から確認なしに一発で適用される操作で、
  そこで壊れた状態が返ると、利用者は自分のコードのどこがなぜ壊れたのかを追う作業を押し付けられる。
  診断のまま残して「何が正しい形か」を読ませる方が結局早く正しく直る。

##### PSA1007 の CodeFix は 1 件 1 宣言（入れ子の上位まで一括では直さない）

入れ子で外側も内側も非 `partial` なら PSA1007 は**段ごとに 1 件ずつ**出る。1 件の修正で祖先まで直す作りにすると
2 件の診断が同じ外側の型を書き換えることになり、FixAll（`BatchFixer`）で編集が重なる。1 件 1 宣言なら編集が交わらず、
外側の分は自分の診断として残るので取りこぼしも起きない（電球を 2 回押す、あるいは FixAll 一回で両方直る）。

なお**「外側も `partial`」は C# 一般の規則ではなく PSAsync2 固有の要件**である。C# としては
`class Outer { partial class Inner { } }` は合法で外側に `partial` は要らない。制約が生じるのは Generator が `Inner` を
別ファイルで再オープンする際に外側も `partial class Outer` として書き出すからで（[§9.2](#92-マーカー属性-asynccmdlet)）、
利用者側の非 `partial` な `Outer` があると CS0260 になる。しかも生成可否の判定が先に諦めるので CS0260 すら出ず
**完全に無言**になる。よって外側の段も PSAsync2 の守備範囲で、診断しなければ入れ子のケースが丸ごと無診断になる。

##### PSA1012 を Hidden にし、`CodeRefactoringProvider` ではなく診断 + CodeFix にした理由

「このフェーズを非同期にしていない」のは仕様上そのフェーズが不要なだけである場合が大半で、警告として見せれば
ほぼ全部がノイズになる。一方「`[AsyncCmdlet]` 型に `{Phase}Async` の雛形を足す」は機械的に正しく書ける定型作業で
IDE から呼べると有用。Roslyn はこの用途を正式に扱え、**`silent`（= `DiagnosticSeverity.Hidden`）の規則に CodeFix が
登録されていれば、診断が利用者に見えなくても電球の候補として提示される**（`none` にすると提示されない。
[Customize Roslyn analyzer rules](https://learn.microsoft.com/visualstudio/code-quality/use-roslyn-analyzers#silent-vs-none-severity)）。
`CodeRefactoringProvider` より優れる点は 3 つ: ①`.editorconfig` の `dotnet_diagnostic.PSA1012.severity` で
`suggestion` / `warning` に**引き上げられる**（「全フェーズ書く」規約のチームは昇格できる）、②FixAll が効く、
③診断 ID があるので、なぜ出たのかを設計文書とリリース追跡から辿れる。

対象はフェーズごとの 3 分岐で切り、**PSA1009 と排他**にする:

1. **同期 `{Phase}()` を手書きしている** → 利用者はそのフェーズを非同期にしない意図を表明済み。**対象外**
   （Generator もこのフェーズは生成しない。雛形を勧めるのは押し付けになる）
2. **`{Phase}Async` という名前が 1 つも無く、同期側も無い** → PSA1012 を報告し、雛形の CodeFix を出す
3. **`{Phase}Async` という名前がある（シグネチャが不正でも）** → **PSA1012 は出さない。PSA1009 の管轄**
   （直すべきメソッドが既にある状態で雛形追加を勧めるのは筋が違う）

雛形に **`async` は付けない**。本体が `throw new NotImplementedException();` だけなので `await` が無く、付けると
[IDE0390](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/style-rules/ide0390-ide0391)（メソッドは同期可能です）が
その場で立つ——IDE の波線だけでなく、`EnforceCodeStyleInBuild` を有効にしていれば**ビルド警告としても出る**。
CodeFix は電球から確認なしに一発で適用される操作なので、適用した直後に利用者が書いていないコードで診断が生えるのは避ける。
`await` を書く段で利用者が `async` を足せば IDE0390 は消える（逆に `async` のまま放置すると、IDE0390 の修正候補が
`async` の削除を勧めてくる）。Roslyn 自身の「メソッドの生成」も非 `async` の `throw new NotImplementedException();` を出す。

**この選択は利用者から見た振る舞いには影響しない。** `async` の有無で投げた例外の扱いは変わらず、どちらも
`RunAsyncMethod` の呼び出し元（= 生成された同期フェーズ）へ、同期フェーズで直接投げたのと同じようにラップされず伝播する
（非 `async` は `PSTask` の生成前に抜け、`async` は `PSTaskState` が `ExceptionDispatchInfo` で捕捉して
`GetResult` で再送出する）。この等価性は `AsyncMethodRunnerTests` の 3 件（`await` 後 / `await` 前 / 非 `async`）で
固定しているので、雛形の形は IDE0390 だけを見て決められる。

**挿入位置はフェーズの実行順（`BeginProcessing` → `ProcessRecord` → `EndProcessing`）に合わせる。**
既にあるフェーズのメソッドのうち**自分より後のフェーズ**の先頭の直前へ入れ、無ければ末尾へ足す。3 フェーズが
欠けている型で電球を 3 回押しても（あるいは FixAll 一回でも）、結果は実行順に並ぶ。同期版も並び順の目印にする——
手書きの `ProcessRecord()` がある型に `BeginProcessingAsync` を足すなら、その手前が自然な位置になる。
一方**フェーズと無関係なメンバは目印にしない**（目印にすると雛形がヘルパーメソッドの手前に割り込んで、
利用者が決めた並びを乱す）。

**PSA1006 は Generator の裏返しで、「非同期メソッドが死ぬ唯一のケース」だけを突く。** Generator は
「`{Phase}Async` があり、かつ手書き同期 `{Phase}()` が無い」フェーズにだけ同期側のオーバーライドを生成する（[§9.2](#92-マーカー属性-asynccmdlet)）。
利用者が同期 `{Phase}()` を自分でオーバーライドしていると Generator はそのフェーズをスキップする——`partial` メソッドの
重複定義（CS0111）を避けるためと、「そのフェーズは同期処理だけでよい」というカスタム実装を尊重するため（目標 6 の無規約）。
問題はこのスキップで `{Phase}Async` が呼ばれなくなり得ることだが、**手書き同期側が自分で `RunAsyncMethod(this.{Phase}Async)` を
呼び出していれば正しく動く**ので、そのときは黙る。診断を出すのは「`{Phase}Async` があり、手書き同期 `{Phase}()` もあり、
その同期側が `RunAsyncMethod` を呼んでいない（＝ `{Phase}Async` が完全に死んでいる）」ときだけ。
「`{Phase}Async` を書いたら必ず同期側から呼べ」という規約を押し付けず、実害があるケースに絞る立場を取る。
CodeFix は付けない（同期側の既存処理と `RunAsyncMethod` 呼び出しをどう合成するかの意図が一意に定まらない）。

**PSA1001 / PSA1003 は Generator が `StopProcessing` を生成する型では抑制する。** マーカー属性（`[AsyncCmdlet]` /
`[AsyncCmdletProvider]`）付き `partial` で手書き `StopProcessing` が無い型には Generator がオーバーライドを別ファイルに生成するため、
手書き断片だけを見て「オーバーライドが無い」と報告すると Generator と二重発火する。この抑制条件（[§9.2](#92-マーカー属性-asynccmdlet)）は
サンプル [TestProvider](../Sources/PSAsync2.SampleModule/TestProvider.cs) のドッグフーディングで PSA1003 が誤発火して判明した。

**型の検査は宣言（構文）単位ではなくシンボル単位で登録する。** `partial` 型は宣言が複数ファイルに分かれ得るので、
`RegisterSyntaxNodeAction(…, ClassDeclaration)` では宣言ごとにアクションが発火し、各宣言からは自分の直下のメンバしか
見えない。これは実害のある取りこぼしと誤発火を生む——別ファイルの `partial` に `StopProcessing` を正しく書いている型で
PSA1001 が誤発火し、逆に「`RunAsyncMethod` を呼ぶ宣言」と「`StopProcessing` の宣言」が別ファイルの型では PSA1002 を
取りこぼす。同じ診断が宣言の数だけ重複報告される問題も起きる。Generator 側は `typeSymbol.GetMembers()` で全宣言の
メンバを見るので、構文単位のままでは Generator と Analyzer で型の見え方が食い違い、上記の抑制条件も噛み合わない。

ただし素の `RegisterSymbolAction` からはメソッド本体（呼び出し式）が見えず、本体を見るために
`Compilation.GetSemanticModel` を呼ぶのは禁じ手（RS1030：解析対象外のツリーのモデルを作り直してキャッシュを無駄にし、
IDE の増分解析を壊す）。そこで **`RegisterSymbolStartAction` で型のスコープを開き、その中に入れ子で登録した構文
アクションに与えられた `SemanticModel` で呼び出しを観測して事実を蓄積し、`RegisterSymbolEndAction` で型ごとに一度だけ
報告する**（Roslyn の言う stateful analyzer）。`EnableConcurrentExecution` 下では同一型の複数宣言の観測が並行しうるため、
蓄積先は `ConcurrentDictionary`（`dotnet/roslyn-analyzers` 自身も同じ構造を取る）。

**構文上の型名は alias である可能性を疑い、シンボルの canonical name（メタデータ名）で判定する。** `using Ct = …;` や
利用者定義の同名型があるため、`CancellationToken` や `ConfigureAwait` の宣言型を単純名で判定してはならない
（判定は [CmdletSymbols](../Analyzers/PSAsync2.Analyzers/CmdletSymbols.cs) に集約）。誤判定の害は非対称で、特に
Generator のトリガ条件を単純名で見ると、`My.CancellationToken` を受けるメソッドを非同期フェーズと誤認してオーバーライドを生成し、
**利用者が書いていない生成ファイル上でコンパイルエラーを作る**。逆にエイリアス経由で正しい型を書いている場合は
生成しなければならない。例外は `partial` の検査で、これはキーワードでありエイリアスの影響を受けないため構文で判定する。

**層 1 が使えるかは TargetFramework 文字列ではなくメタデータの機能検出で判定する。** net10.0（PS 7.6+）は
`PipelineStopToken` 自動吸収で StopProcessing が不要になるが、これを「TFM が `net10.0` か」で判定するのは脆い
（TFM 表記の揺れ・将来の shim 追従不可）。代わりに **`Compilation.GetTypeByMetadataName("System.Management.Automation.Cmdlet")`
の型に `PipelineStopToken` プロパティが実在するか**を見て、無い環境でのみ StopProcessing 系診断を出す。層 1 の成立条件
（[§5](#5-キャンセルの現状) の「`PipelineStopToken` あり」）と診断ロジックが 1 対 1 で対応し、この判定は `Compilation` の
シンボル解決だけで完結するため `build/*.props`（`CompilerVisibleProperty` での TFM 受け渡し）を必要としない。

### 9.5 テスト

Roslyn コンポーネントのテストは `Tests/PSAsync2.Analyzers.Tests`（MSTest）で、`CSharpGeneratorDriver` と
`compilation.WithAnalyzers(...).GetAnalyzerDiagnosticsAsync()` を**手動で駆動**して自前アサートする
（`Microsoft.CodeAnalysis.*.Testing` の Verifier は使わない）。

---

## 付録 A. 参考メモ: PowerShell 本体のイベント機構との対比（未決）

> **ステータス: 判断保留。** これは設計判断ではなく、`Register-ObjectEvent` の仕組みを調べた際の
> 記録。PSAsync2 が「後追い出力」やイベント連携をどう扱うかは pros/cons をまだ比較していない。
> ここは結論ではなく、その検討の出発点として残す。

### 調べた事実（SMA `engine/EventManager.cs`）

`Register-ObjectEvent -Action { ... }` の scriptblock は「パイプラインが終わった後」でも実行でき、
出力もできる。その仕組みは 2 段構え:

1. **実行タイミング = Runspace のアイドル割り込み。** イベント発火時（任意のワーカースレッド）は
   `_actionQueue`（`Queue<EventAction>`）に**積むだけ**で、そこでは実行しない。積んだ後 `PulseEngine()`
   が Runspace を pulse し、**エンジンが実行の合間（`CheckForInterrupts`）にアイドルになった瞬間**、
   `ProcessPendingActions()` がパイプラインスレッド上でキューを捌く。登録したパイプラインは終了済みでも、
   **Runspace 自体は生きている**ので実行できる。
2. **出力先 = Job の出力ストリーム。** `PSEventJob.Invoke` は scriptblock の出力をローカル `List` に
   受け（`Pipe(results)`）、`LogErrorsAndOutput` が `this.WriteObject(...)`（`this` = `PSEventJob`）で
   **Job の Output ストリームへ流す**。元のパイプラインには書いていない。だから `Receive-Job` で拾え、
   対話ホストではホストがジョブ出力を拾って表示する。

### PSAsync2 との対比で見えた論点（結論は出していない）

- **ポンプの寿命が違う。** PSAsync2 のポンプは **パイプライン（`ProcessRecord`）寿命**に閉じ、
  `WriteObject` 元スレッド保証もその間だけ。エンジンのイベント機構は **Runspace 寿命**で回るので、
  パイプラインをまたいだ「後追い出力」ができる。→ PSAsync2 は現状 fire-and-forget な後追い出力を
  構造的に持たない。欲しくなったら「独自ポンプの延命」ではなく **`Job` を返す**のが PowerShell 流かも
  しれない（要検討）。
- **二重ポンプの競合懸念。** エンジンのイベント処理は「実行の合間」に走る。PSAsync2 の `pump.Run` が
  `ProcessRecord` スレッドを `BlockingCollection.Take` で**ブロッキング占有**している間、
  エンジンはその合間に到達しにくく、`Register-ObjectEvent` の Action がキューに溜まったまま捌かれない
  恐れがある。長時間 await する cmdlet と PowerShell イベントの相性問題として未検証。
- **cmdlet 内でイベントを await したい場合。** エンジンのイベントキューを経由するより、イベントハンドラ
  から直接 PSAsync2 のポンプへ `PostAsync`（= `TaskCompletionSource` パターン）する方が素直に見える。
  §8.4 のワーカー直出力と同じ基盤に乗る。ただしこれも pros/cons 未整理。

参照: [PowerShell/PowerShell `src/System.Management.Automation/engine/EventManager.cs`](https://github.com/PowerShell/PowerShell/blob/master/src/System.Management.Automation/engine/EventManager.cs)（`PSLocalEventManager` / `PSEventJob`）。
