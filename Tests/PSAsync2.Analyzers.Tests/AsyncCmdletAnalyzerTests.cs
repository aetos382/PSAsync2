using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncCmdletAnalyzer" /> が停止配線 (PSA1001/1002/1003)・冗長な <c>ConfigureAwait</c> (PSA1004)・
/// 無意味な基底継承 (PSA1005) を検出することを検証する。
/// </summary>
/// <remarks>
/// <para>
/// PowerShell (<c>System.Management.Automation</c>) や PSAsync2 本体の参照には依存せず、必要な型の最小定義を
/// テストソースに埋め込む (設計文書 §9.5)。層 1 の機能検出 (<c>Cmdlet.PipelineStopToken</c> の有無) は、埋め込む
/// <c>Cmdlet</c> 定義にプロパティを足すかどうかで新旧環境を切り替える。
/// </para>
/// </remarks>
[TestClass]
public sealed class AsyncCmdletAnalyzerTests
{
    /// <summary>
    /// テストで使う最小の型定義一式を生成する。<paramref name="hasPipelineStopToken" /> が真なら
    /// <c>Cmdlet</c> に <c>PipelineStopToken</c> プロパティを持たせ、層 1 (PS 7.6+ 相当) の環境を模す。
    /// </summary>
    private static string Framework(
        bool hasPipelineStopToken)
    {
        var pipelineStopToken = hasPipelineStopToken
            ? "public System.Threading.CancellationToken PipelineStopToken => default;"
            : string.Empty;

        return $$"""
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Management.Automation;
            using System.Management.Automation.Provider;
            using PSAsync2;

            namespace System.Management.Automation
            {
                public class Cmdlet
                {
                    protected virtual void BeginProcessing() { }
                    protected virtual void ProcessRecord() { }
                    protected virtual void EndProcessing() { }
                    public virtual void StopProcessing() { }
                    {{pipelineStopToken}}
                }
            }

            namespace System.Management.Automation.Provider
            {
                public class CmdletProvider
                {
                    public virtual void StopProcessing() { }
                }
            }

            namespace PSAsync2
            {
                // async メソッドの戻り値型として使えるよう、最小の task-like 型として定義する
                // (PSA1004 は PSTask を返す async 関数内の await を対象にするため、実際に await できる必要がある)。
                [AsyncMethodBuilder(typeof(PSTaskMethodBuilder))]
                public readonly struct PSTask
                {
                    public PSTaskAwaiter GetAwaiter() => default;
                }

                [AsyncMethodBuilder(typeof(PSTaskMethodBuilder<>))]
                public readonly struct PSTask<T>
                {
                    public PSTaskAwaiter<T> GetAwaiter() => default;
                }

                public readonly struct PSTaskAwaiter : INotifyCompletion
                {
                    public bool IsCompleted => true;
                    public void OnCompleted(Action continuation) { }
                    public void GetResult() { }
                }

                public readonly struct PSTaskAwaiter<T> : INotifyCompletion
                {
                    public bool IsCompleted => true;
                    public void OnCompleted(Action continuation) { }
                    public T GetResult() => default!;
                }

                public sealed class PSTaskMethodBuilder
                {
                    public static PSTaskMethodBuilder Create() => new();
                    public PSTask Task => default;
                    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine => stateMachine.MoveNext();
                    public void SetStateMachine(IAsyncStateMachine stateMachine) { }
                    public void SetException(Exception exception) { }
                    public void SetResult() { }
                    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine) where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine { }
                    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine) where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine { }
                }

                public sealed class PSTaskMethodBuilder<T>
                {
                    public static PSTaskMethodBuilder<T> Create() => new();
                    public PSTask<T> Task => default;
                    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine => stateMachine.MoveNext();
                    public void SetStateMachine(IAsyncStateMachine stateMachine) { }
                    public void SetException(Exception exception) { }
                    public void SetResult(T result) { }
                    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine) where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine { }
                    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine) where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine { }
                }

                public static class CmdletExtensions
                {
                    public static void RunAsyncMethod(this Cmdlet cmdlet, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this Cmdlet cmdlet) { }
                    public static void RunAsyncMethod(this CmdletProvider provider, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this CmdletProvider provider) { }
                }

                public abstract class AsyncCmdlet : Cmdlet
                {
                    protected virtual PSTask BeginProcessingAsync(CancellationToken ct) => default;
                    protected virtual PSTask ProcessRecordAsync(CancellationToken ct) => default;
                    protected virtual PSTask EndProcessingAsync(CancellationToken ct) => default;
                }

                public abstract class AsyncPSCmdlet : Cmdlet
                {
                    protected virtual PSTask BeginProcessingAsync(CancellationToken ct) => default;
                    protected virtual PSTask ProcessRecordAsync(CancellationToken ct) => default;
                    protected virtual PSTask EndProcessingAsync(CancellationToken ct) => default;
                }

                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                public sealed class AsyncCmdletAttribute : Attribute { }

                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                public sealed class AsyncCmdletProviderAttribute : Attribute { }
            }
            """;
    }

    [TestMethod]
    public async Task 旧環境でRunAsyncMethodを使うがStopProcessingを配線しないCmdletにはPSA1001が出る()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.StopProcessingNotWired).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 旧環境でもStopProcessingでStopAsyncMethodsを呼ぶCmdletにはPSA1001もPSA1002も出ない()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);

                public override void StopProcessing() => this.StopAsyncMethods();
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 新環境ではStopProcessingを配線しなくてもPSA1001は出ない()
    {
        // PipelineStopToken が自動吸収される環境では停止配線は不要。TFM 文字列ではなくプロパティの実在で判定する。
        var source = Framework(hasPipelineStopToken: true) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task RunAsyncMethodを使わないCmdletにはPSA1001は出ない()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                void Run() { }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task StopProcessingはあるがStopAsyncMethodsを呼ばないCmdletにはPSA1002が出る()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);

                public override void StopProcessing() { }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.StopAsyncMethodsNotCalled).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task RunAsyncMethodを使うがStopProcessingをオーバーライドしないProviderにはPSA1003が出る()
    {
        // Provider は PipelineStopToken を持たず自動吸収も無いため、新環境相当の Framework でも配線は必須。
        var source = Framework(hasPipelineStopToken: true) + """

            class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.ProviderStopProcessingRequired).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task StopProcessingを配線したProviderにはPSA1003は出ない()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);

                public override void StopProcessing() => this.StopAsyncMethods();
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task StopProcessingをGeneratorが生成するProviderにはPSA1003は出ない()
    {
        // [AsyncCmdletProvider] 付き partial で手書き StopProcessing が無い型には、Source Generator が
        // StopProcessing 配線を別ファイルに生成する。手書き断片には現れないが配線はされるので、PSA1003 と
        // Generator が二重発火しないよう Analyzer 側で抑制する (ドッグフーディングで発見した相互作用)。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdletProvider]
            partial class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdletProvider属性があっても非partialならPSA1003が出る()
    {
        // 非 partial には Generator が配線を追記できない (生成しない) ので、抑制してはならない。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdletProvider]
            class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.ProviderStopProcessingRequired).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 旧環境でStopProcessingをGeneratorが生成するCmdletにはPSA1001は出ない()
    {
        // [AsyncCmdlet] 付き partial で手書き StopProcessing が無ければ、旧環境向けの StopProcessing 配線を
        // Generator が生成する。PSA1001 と二重発火しないよう抑制する。
        var source = Framework(hasPipelineStopToken: false) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSTaskを返す関数内のConfigureAwaitにはPSA1004が出る()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
                }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.RedundantConfigureAwait).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 標準Taskを返す関数内のConfigureAwaitにはPSA1004は出ない()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async System.Threading.Tasks.Task M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
                }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSTaskを返す関数内の継続先指定のみのConfigureAwaitOptionsにはPSA1004が出る()
    {
        // None / ContinueOnCapturedContext は継続先の指定でしかなく、PSTask 文脈では no-op。
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(System.Threading.Tasks.ConfigureAwaitOptions.ContinueOnCapturedContext);
                }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.RedundantConfigureAwait).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSTaskを返す関数内のContinueOnCapturedContext併記のConfigureAwaitOptionsにはPSA1004が出る()
    {
        // SuppressThrowing 等と併記されていても、ContinueOnCapturedContext ビット自体は冗長なので報告する。
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(
                        System.Threading.Tasks.ConfigureAwaitOptions.ContinueOnCapturedContext |
                        System.Threading.Tasks.ConfigureAwaitOptions.SuppressThrowing);
                }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.RedundantConfigureAwait).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSTaskを返す関数内のSuppressThrowingのみのConfigureAwaitOptionsにはPSA1004は出ない()
    {
        // SuppressThrowing は GetResult() の再スロー抑止という実効があり、ポンプの外側で効くので冗長ではない。
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(System.Threading.Tasks.ConfigureAwaitOptions.SuppressThrowing);
                }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSTaskを返す関数内のForceYieldingのみのConfigureAwaitOptionsにはPSA1004は出ない()
    {
        // ForceYielding は IsCompleted を常に false にして必ず継続経路を通す実効があるので冗長ではない。
        var source = Framework(hasPipelineStopToken: false) + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(System.Threading.Tasks.ConfigureAwaitOptions.ForceYielding);
                }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 自作awaitableのConfigureAwaitにはPSA1004は出ない()
    {
        // ConfigureAwait という名前のメソッドは利用者が自作の awaitable にも定義できる。その意味論は判らないので
        // 冗長と決めつけてはならない。冗長と言えるのは意味論が判っている BCL の 2 つのオーバーロードだけ。
        var source = Framework(hasPipelineStopToken: false) + """

            class MyAwaitable
            {
                public MyAwaitable ConfigureAwait(bool continueOnCapturedContext) => this;
                public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => default;
            }

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await new MyAwaitable().ConfigureAwait(false);
                }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性の型で別型のCancellationTokenを受けるメソッドにはPSA1006は出ない()
    {
        // PSA1006 の前提は「Generator がそのフェーズの配線を生成し得た」こと。System.Threading.CancellationToken
        // 以外を受けるメソッドは Generator のトリガ条件を満たさないので、判定を単純名で行って発火させてはならない。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace My
            {
                public readonly struct CancellationToken { }
            }

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(My.CancellationToken ct) => default;

                protected override void ProcessRecord() { }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdletを継承し非同期フェーズを1つもオーバーライドしない型にはPSA1005が出る()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : PSAsync2.AsyncCmdlet
            {
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.NoAsyncPhaseOverridden).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdletを継承し非同期フェーズをオーバーライドする型にはPSA1005は出ない()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : PSAsync2.AsyncCmdlet
            {
                protected override PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性の型で同期フェーズが手書きだが配線していないとPSA1006が出る()
    {
        // ProcessRecordAsync を書きつつ ProcessRecord を手書きし、その本体で RunAsyncMethod を呼んでいない。
        // Generator は手書き ProcessRecord があると生成をスキップするので、ProcessRecordAsync が死ぬ。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                protected override void ProcessRecord() { }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.AsyncPhaseNotWired).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性の型で手書き同期フェーズがRunAsyncMethodを配線していればPSA1006は出ない()
    {
        // 手書き ProcessRecord が RunAsyncMethod(this.ProcessRecordAsync) を呼んでいれば正しく配線されている。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                protected override void ProcessRecord() => this.RunAsyncMethod(this.ProcessRecordAsync);
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性の型で同期フェーズを手書きしなければPSA1006は出ない()
    {
        // 手書き ProcessRecord が無ければ Generator が配線を生成するので ProcessRecordAsync は死なない。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性が無ければ同期フェーズが手書きでもPSA1006は出ない()
    {
        // 属性が無ければ Generator は関与せず、手書き同期フェーズは利用者の意図した実装。診断の前提が成り立たない。
        var source = Framework(hasPipelineStopToken: true) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                protected override void ProcessRecord() { }
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性の型で別フェーズを手書きしていても対象フェーズが配線済みならPSA1006は出ない()
    {
        // BeginProcessingAsync は書かず同期 BeginProcessing のみ (フェーズ独立で対象外)、
        // ProcessRecord は正しく配線。どのフェーズにも死んだ *Async が無い。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                protected override void BeginProcessing() { }

                protected override void ProcessRecord() => this.RunAsyncMethod(this.ProcessRecordAsync);
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public void 診断は6つ宣言されている()
    {
        var analyzer = new AsyncCmdletAnalyzer();

        var ids = analyzer.SupportedDiagnostics
            .Select(static d => d.Id)
            .ToArray();

        string[] expected =
        [
            DiagnosticIds.StopProcessingNotWired,
            DiagnosticIds.StopAsyncMethodsNotCalled,
            DiagnosticIds.ProviderStopProcessingRequired,
            DiagnosticIds.RedundantConfigureAwait,
            DiagnosticIds.NoAsyncPhaseOverridden,
            DiagnosticIds.AsyncPhaseNotWired,
        ];

        Assert.AreSequenceEqual(expected, ids, Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public async Task 別ファイルのpartialにStopProcessingを書いていればPSA1001は出ない()
    {
        // 宣言単位で解析していると、RunAsyncMethod を呼ぶ側の宣言からは別ファイルの StopProcessing が見えず
        // PSA1001 を誤報告してしまう。シンボル単位なら partial の分割に関わらず型全体が見える。
        string[] sources =
        [
            Framework(hasPipelineStopToken: false) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """,
            """
            using PSAsync2;

            partial class C
            {
                public override void StopProcessing() => this.StopAsyncMethods();
            }
            """,
        ];

        await AssertNoneReportedAsync(sources).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task RunAsyncMethodと手書きStopProcessingが別ファイルでもPSA1002は出る()
    {
        // 逆方向の取りこぼし。StopProcessing を書いた宣言からは RunAsyncMethod の呼び出しが見えないため、
        // 宣言単位では「PSAsync2 を使っていない型」と判定され PSA1002 を見逃す。
        string[] sources =
        [
            Framework(hasPipelineStopToken: false) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """,
            """
            using PSAsync2;

            partial class C
            {
                public override void StopProcessing() { }
            }
            """,
        ];

        await AssertReportedAsync(sources, DiagnosticIds.StopAsyncMethodsNotCalled).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task partialが複数ファイルに分かれていてもPSA1001は重複報告されない()
    {
        // 宣言単位で解析すると、同じ型に対して宣言の数だけ同じ診断が報告されてしまう。
        // AssertReportedAsync は「ちょうど 1 件」を検証するので、重複すれば失敗する。
        string[] sources =
        [
            Framework(hasPipelineStopToken: false) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """,
            """
            using PSAsync2;

            partial class C
            {
                void Other() { }
            }
            """,
        ];

        await AssertReportedAsync(sources, DiagnosticIds.StopProcessingNotWired).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 別ファイルのpartialで同期フェーズが正しく配線されていればPSA1006は出ない()
    {
        // PSA1006 の判定 (手書き同期フェーズが RunAsyncMethod を呼んでいるか) も partial の分割をまたぐ。
        string[] sources =
        [
            Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """,
            """
            using PSAsync2;

            namespace App
            {
                partial class C
                {
                    protected override void ProcessRecord() => this.RunAsyncMethod(this.ProcessRecordAsync);
                }
            }
            """,
        ];

        await AssertNoneReportedAsync(sources).ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="source" /> を解析し、PSAsync2 の診断 (PSA1xxx) がちょうど 1 件、かつその ID が
    /// <paramref name="expectedId" /> であることを検証する。
    /// </summary>
    private static async Task AssertReportedAsync(
        string source,
        string expectedId)
    {
        await AssertReportedAsync([source], expectedId).ConfigureAwait(false);
    }

    /// <summary>
    /// 複数ファイルに分かれた <paramref name="sources" /> を解析し、PSAsync2 の診断がちょうど 1 件、かつその ID が
    /// <paramref name="expectedId" /> であることを検証する。<c>partial</c> 型で同じ診断が宣言ごとに重複報告されて
    /// いないことも、この「ちょうど 1 件」で担保される。
    /// </summary>
    private static async Task AssertReportedAsync(
        string[] sources,
        string expectedId)
    {
        var diagnostics = await RunAsync(sources).ConfigureAwait(false);

        var diagnostic = diagnostics.Single();

        Assert.AreEqual(expectedId, diagnostic.Id);
    }

    /// <summary>
    /// <paramref name="source" /> を解析し、PSAsync2 の診断 (PSA1xxx) が 1 件も報告されないことを検証する。
    /// </summary>
    private static async Task AssertNoneReportedAsync(
        string source)
    {
        await AssertNoneReportedAsync([source]).ConfigureAwait(false);
    }

    /// <summary>
    /// 複数ファイルに分かれた <paramref name="sources" /> を解析し、PSAsync2 の診断が 1 件も報告されないことを検証する。
    /// </summary>
    private static async Task AssertNoneReportedAsync(
        string[] sources)
    {
        var diagnostics = await RunAsync(sources).ConfigureAwait(false);

        Assert.IsEmpty(diagnostics, "PSAsync2 の診断は報告されないはず。");
    }

    /// <summary>
    /// <see cref="AsyncCmdletAnalyzer" /> を走らせ、PSAsync2 (PSA プレフィックス) の診断だけを返す。
    /// BCL 参照由来のコンパイルエラー等のノイズは除外する。
    /// </summary>
    private static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string[] sources)
    {
        var compilation = RoslynTestHost.CreateCompilation(sources);

        var compileErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();

        Assert.IsTrue(
            compileErrors.IsEmpty,
            "埋め込みソースにコンパイルエラーがある: " + string.Join("; ", compileErrors.Select(static d => d.ToString())));

        var diagnostics = await RoslynTestHost
            .RunAnalyzerAsync(new AsyncCmdletAnalyzer(), compilation)
            .ConfigureAwait(false);

        return diagnostics
            .Where(static d => d.Id.StartsWith(DiagnosticIds.Prefix, System.StringComparison.Ordinal))
            .ToImmutableArray();
    }
}
