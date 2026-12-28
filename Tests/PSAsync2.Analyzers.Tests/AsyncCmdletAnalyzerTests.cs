using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncCmdletAnalyzer" /> が停止処理の欠落 (PSA1001/1002/1003)・冗長な <c>ConfigureAwait</c> (PSA1004)・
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
    public async Task 旧環境でRunAsyncMethodを使うがStopProcessingをオーバーライドしないCmdletにはPSA1001が出る()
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
    public async Task 新環境ではStopProcessingをオーバーライドしなくてもPSA1001は出ない()
    {
        // PipelineStopToken が自動吸収される環境では停止処理のオーバーライドは不要。TFM 文字列ではなくプロパティの実在で判定する。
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
        // Provider は PipelineStopToken を持たず自動吸収も無いため、新環境相当の Framework でもオーバーライドは必須。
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
    public async Task StopProcessingをオーバーライドしたProviderにはPSA1003は出ない()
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
        // StopProcessing のオーバーライドを別ファイルに生成する。手書き断片には現れないが生成はされるので、PSA1003 と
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
        // 非 partial には Generator がメンバを追記できない (生成しない) ので、抑制してはならない。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdletProvider]
            class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        // 非 partial なので PSA1007 も併せて出る (そちらが真因を直接指す診断)。
        await AssertReportedAsync(
            source,
            [DiagnosticIds.ProviderStopProcessingRequired, DiagnosticIds.MissingPartialModifier]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 旧環境でStopProcessingをGeneratorが生成するCmdletにはPSA1001は出ない()
    {
        // [AsyncCmdlet] 付き partial で手書き StopProcessing が無ければ、旧環境向けの StopProcessing のオーバーライドを
        // Generator が生成する。PSA1001 と二重発火しないよう抑制する。
        var source = Framework(hasPipelineStopToken: false) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        // 非同期フェーズは 1 つも宣言していないので PSA1010 (この属性は何も生成していない) は出る。
        // ここで検証したいのは PSA1001 が出ないことなので、それ以外は固定しておくに留める。
        await AssertReportedAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false);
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
        // PSA1006 の前提は「Generator がそのフェーズのオーバーライドを生成し得た」こと。System.Threading.CancellationToken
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

        // PSA1006 は出ないが、{Phase}Async という予約名を認識されないシグネチャで使っているので PSA1009 が、
        // 有効な非同期フェーズが 1 つも無いので PSA1010 が出る (どちらもこのテストの主題ではないが、
        // 報告される診断の全体を固定しておく)。
        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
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
    public async Task AsyncCmdlet属性の型で同期フェーズが手書きだが非同期メソッドを呼び出していないとPSA1006が出る()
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
    public async Task AsyncCmdlet属性の型で手書き同期フェーズがRunAsyncMethodを呼び出していればPSA1006は出ない()
    {
        // 手書き ProcessRecord が RunAsyncMethod(this.ProcessRecordAsync) を呼んでいれば非同期側は実行される。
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
        // 手書き ProcessRecord が無ければ Generator がオーバーライドを生成するので ProcessRecordAsync は死なない。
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
    public async Task AsyncCmdlet属性の型で別フェーズを手書きしていても対象フェーズが呼び出されていればPSA1006は出ない()
    {
        // BeginProcessingAsync は書かず同期 BeginProcessing のみ (フェーズ独立で対象外)、
        // ProcessRecord は正しく呼び出している。どのフェーズにも死んだ *Async が無い。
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
    public void 診断は12個宣言されている()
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
            DiagnosticIds.MissingPartialModifier,
            DiagnosticIds.GenericCmdletType,
            DiagnosticIds.InvalidAsyncPhaseSignature,
            DiagnosticIds.NoValidAsyncPhaseDeclared,
            DiagnosticIds.MarkerAttributeOnNonCmdletType,
            DiagnosticIds.AsyncPhaseNotDeclared,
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
    public async Task 別ファイルのpartialで同期フェーズが正しく呼び出していればPSA1006は出ない()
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

    [TestMethod]
    public async Task 非partialなAsyncCmdlet属性の型にはPSA1007が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.MissingPartialModifier).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task partialなAsyncCmdlet属性の型にはPSA1007は出ない()
    {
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
    public async Task 入れ子で外側と内側の両方が非partialならPSA1007は2件出る()
    {
        // partial を欠く段ごとに 1 件ずつ独立して報告する仕様の固定。CodeFix が 1 件 1 宣言で完結し、
        // FixAll で同じ宣言への編集が重ならないための前提になっている。
        var source = Framework(hasPipelineStopToken: true) + """

            class Outer
            {
                [PSAsync2.AsyncCmdlet]
                class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.MissingPartialModifier, DiagnosticIds.MissingPartialModifier]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 外側だけが非partialならPSA1007は1件出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            class Outer
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.MissingPartialModifier).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task ジェネリックなAsyncCmdlet属性の型にはPSA1008が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C<T> : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.GenericCmdletType).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 外側の型がジェネリックならPSA1008が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            partial class Outer<T>
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.GenericCmdletType).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 戻り値がTaskのProcessRecordAsyncにはPSA1009が出る()
    {
        // 洗い出した中で最もありがちな誤り。{Phase}Async は [AsyncCmdlet] 型では予約名なので、
        // Task 返しは「別流儀」ではなく誤りと断じる。有効なフェーズが 1 つも無いので PSA1010 も同時に出る。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                System.Threading.Tasks.Task ProcessRecordAsync(System.Threading.CancellationToken ct) => null;
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 戻り値がPSTaskOfTのProcessRecordAsyncにはPSA1009が出る()
    {
        // 生成物は RunAsyncMethod<T> に束縛されてコンパイルは通るが、同期フェーズは void で戻り値の行き先が
        // 構造的に無いため値は黙って捨てられる。よって認識しないシグネチャとして扱う。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask<int> ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task CancellationTokenを受けないProcessRecordAsyncにはPSA1009が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync() => default;
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 引数が2つのProcessRecordAsyncにはPSA1009が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct, int extra) => default;
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 有効なオーバーロードが併存すればPSA1009は出ない()
    {
        // 判定は「名前があるか」ではなく「有効なオーバーロードが 1 つでもあるか」。あるならオーバーライドは生成される。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct, int extra) => default;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 属性が無ければシグネチャ不正なProcessRecordAsyncでもPSA1009は出ない()
    {
        // 名前の予約は属性の内側だけで効く。自分の流儀で Task ProcessRecordAsync を書いている型には干渉しない。
        var source = Framework(hasPipelineStopToken: true) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                System.Threading.Tasks.Task ProcessRecordAsync(System.Threading.CancellationToken ct) => null;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 同期フェーズを手書きしていてもシグネチャ不正ならPSA1009は出る()
    {
        // 名前を予約する方針の帰結。呼び出しが利用者の手中にあっても {Phase}Async という名前は使わせない
        // (その流儀をやりたければ ProcessRecordCore 等に改名すれば通る)。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                System.Threading.Tasks.Task ProcessRecordAsync(System.Threading.CancellationToken ct) => null;

                protected override void ProcessRecord() { }
            }
            """;

        await AssertReportedAsync(
            source,
            [DiagnosticIds.InvalidAsyncPhaseSignature, DiagnosticIds.NoValidAsyncPhaseDeclared]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task AsyncCmdlet属性だけ付けて非同期フェーズが無ければPSA1010が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                protected override void BeginProcessing() { }

                protected override void ProcessRecord() { }

                protected override void EndProcessing() { }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 綴りを誤った非同期フェーズしか無ければPSA1010が出る()
    {
        // ProcessRecordsAsync は {Phase}Async のどれにも一致しないので PSA1009 の対象にもならない
        // (予約名を使っていない = 利用者の自由な名前)。属性が何も生んでいないことだけを PSA1010 が言う。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordsAsync(System.Threading.CancellationToken ct) => default;

                protected override void BeginProcessing() { }

                protected override void ProcessRecord() { }

                protected override void EndProcessing() { }
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 有効な非同期フェーズが1つでもあればPSA1010は出ない()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task Cmdlet派生でない型のAsyncCmdlet属性にはPSA1011が出る()
    {
        // AttributeUsage は AttributeTargets.Class までしか縛れないので、基底型の要求は診断で埋める。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task CmdletProvider派生でない型のAsyncCmdletProvider属性にはPSA1011が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdletProvider]
            partial class P
            {
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSA1011の報告位置は属性そのものを指す()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C
            {
            }
            """;

        await AssertReportedAtAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType, "PSAsync2.AsyncCmdlet")
            .ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSA1011の報告位置はエイリアス経由の属性でも正しい()
    {
        // 報告位置は AttributeData.ApplicationSyntaxReference から作るので、名前の照合に頼らず
        // 実際に書かれた AttributeSyntax に到達できる (属性を消す CodeFix がこの位置を使う)。
        // using は名前空間宣言より前に置けないため、エイリアスは名前空間の内側で宣言する。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                using AC = PSAsync2.AsyncCmdletAttribute;

                [AC]
                partial class C
                {
                }
            }
            """;

        await AssertReportedAtAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType, "AC")
            .ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSA1010の報告位置は属性そのものを指す()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                protected override void BeginProcessing() { }

                protected override void ProcessRecord() { }

                protected override void EndProcessing() { }
            }
            """;

        await AssertReportedAtAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared, "PSAsync2.AsyncCmdlet")
            .ConfigureAwait(false);
    }

    [TestMethod]
    public async Task ProcessRecordAsyncだけの型では残り2フェーズにPSA1012が出る()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertHiddenPhasesReportedAsync(
            source,
            [WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.EndProcessingAsync]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 同期フェーズを手書きしているフェーズにはPSA1012は出ない()
    {
        // 同期側を手書きしているのは「このフェーズは非同期にしない」意図の表明なので、雛形を勧めない
        // (Generator もこのフェーズは生成しない)。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                protected override void EndProcessing() { }
            }
            """;

        await AssertHiddenPhasesReportedAsync(
            source,
            [WellKnownTypeNames.BeginProcessingAsync]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task シグネチャ不正なProcessRecordAsyncがあるフェーズにはPSA1012は出ない()
    {
        // PSA1009 と PSA1012 は名前の有無で排他に分かれる。名前があるフェーズは「直すべきメソッドが既にある」
        // ので雛形追加を勧めない。この排他により CodeFix 適用で CS0111 になる経路が構造的に存在しない。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                System.Threading.Tasks.Task ProcessRecordAsync(System.Threading.CancellationToken ct) => null;
            }
            """;

        await AssertHiddenPhasesReportedAsync(
            source,
            [WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.EndProcessingAsync]).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 属性が無い型にはPSA1012は出ない()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertHiddenPhasesReportedAsync(source, []).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task PSA1012はHiddenなので既定のヘルパーからは見えない()
    {
        // 「診断は見せず CodeFix だけを電球に出す」設計の固定。Hidden 除外ヘルパー経由では 1 件も見えない。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdlet]
            partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        await AssertNoneReportedAsync(source).ConfigureAwait(false);

        var all = await RunIncludingHiddenAsync([source]).ConfigureAwait(false);

        var hidden = all
            .Where(static d => d.Id == DiagnosticIds.AsyncPhaseNotDeclared)
            .ToImmutableArray();

        Assert.HasCount(2, hidden, "PSA1012 自体は Hidden として報告されているはず。");

        foreach (var diagnostic in hidden)
        {
            Assert.AreEqual(DiagnosticSeverity.Hidden, diagnostic.Severity);
        }
    }

    [TestMethod]
    public async Task 有効な非同期フェーズと手書き同期のケースではPSA1006だけが出る()
    {
        // PSA1006 と PSA1009/PSA1010 の非重複。有効な宣言があるので PSA1009/PSA1010 の条件は満たさない。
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
    public async Task 非partialなAsyncCmdletProvider属性の型にはPSA1007だけが出る()
    {
        // PSA1007/PSA1008 は両 Generator の CanGenerateFor に効くのでプロバイダーにも出るが、
        // プロバイダーはフェーズフックの呼び出しを生成しないので PSA1009/PSA1010/PSA1012 の管轄外。
        var source = Framework(hasPipelineStopToken: true) + """

            [PSAsync2.AsyncCmdletProvider]
            class P : System.Management.Automation.Provider.CmdletProvider
            {
                public override void StopProcessing() => this.StopAsyncMethods();
            }
            """;

        await AssertReportedAsync(source, DiagnosticIds.MissingPartialModifier).ConfigureAwait(false);

        var all = await RunIncludingHiddenAsync([source]).ConfigureAwait(false);

        Assert.IsFalse(
            all.Any(static d => d.Id == DiagnosticIds.AsyncPhaseNotDeclared),
            "プロバイダーには {Phase}Async の規約が無いので PSA1012 は出ないはず。");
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
    /// <paramref name="source" /> を解析し、報告された PSAsync2 の診断の ID が (報告順に依存せず)
    /// <paramref name="expectedIds" /> と一致することを検証する。
    /// </summary>
    /// <remarks>
    /// 1 つのソースから複数件出るのが仕様であるケース (入れ子で外側と内側の両方が非 <c>partial</c> なときの
    /// PSA1007 が 2 件、シグネチャ不正な <c>{Phase}Async</c> による PSA1009 と PSA1010 の同時報告など) を
    /// 固定するために使う。<see cref="AssertReportedAsync(string, string)" /> は「ちょうど 1 件」を要求するので
    /// これらには使えない。
    /// </remarks>
    private static async Task AssertReportedAsync(
        string source,
        string[] expectedIds)
    {
        var diagnostics = await RunAsync([source]).ConfigureAwait(false);

        var actualIds = diagnostics
            .Select(static d => d.Id)
            .ToArray();

        Assert.AreSequenceEqual(
            expectedIds,
            actualIds,
            Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder,
            "報告された診断は: " + string.Join("; ", diagnostics.Select(static d => d.ToString())));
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
    /// <paramref name="source" /> を解析し、<paramref name="expectedId" /> の診断がちょうど 1 件、かつその位置が
    /// 指すソーステキストが <paramref name="expectedText" /> であることを検証する。
    /// </summary>
    /// <remarks>
    /// 属性位置に報告する診断 (PSA1010 / PSA1011) が、型ではなく属性そのものを指していることを固定するために使う。
    /// 属性を消す CodeFix はこの位置から <c>AttributeSyntax</c> を辿るので、位置が型に落ちていると機能しない。
    /// </remarks>
    private static async Task AssertReportedAtAsync(
        string source,
        string expectedId,
        string expectedText)
    {
        var diagnostics = await RunIncludingHiddenAsync([source]).ConfigureAwait(false);

        var diagnostic = diagnostics.Single(d => d.Id == expectedId);

        var location = diagnostic.Location;

        var text = await location.SourceTree!
            .GetTextAsync()
            .ConfigureAwait(false);

        var actualText = text.ToString(location.SourceSpan);

        Assert.AreEqual(expectedText, actualText);
    }

    /// <summary>
    /// <paramref name="source" /> を解析し、報告された PSA1012 が指す非同期フェーズ名の集合が
    /// <paramref name="expectedAsyncMethodNames" /> と一致することを検証する。
    /// </summary>
    /// <remarks>
    /// PSA1012 は Hidden なので既定のヘルパー (<see cref="RunAsync" />) からは見えない。フェーズ名は
    /// <see cref="Diagnostic.Properties" /> から取り、CodeFix がどのフェーズの修正かを判別する経路
    /// (ローカライズで変わるメッセージ文字列の解析ではない) もここで固定する。
    /// </remarks>
    private static async Task AssertHiddenPhasesReportedAsync(
        string source,
        string[] expectedAsyncMethodNames)
    {
        var diagnostics = await RunIncludingHiddenAsync([source]).ConfigureAwait(false);

        var actual = diagnostics
            .Where(static d => d.Id == DiagnosticIds.AsyncPhaseNotDeclared)
            .Select(static d => d.Properties["AsyncMethodName"])
            .ToArray();

        Assert.AreSequenceEqual(
            expectedAsyncMethodNames,
            actual,
            Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder);
    }

    /// <summary>
    /// <see cref="AsyncCmdletAnalyzer" /> を走らせ、PSAsync2 (PSA プレフィックス) の診断のうち
    /// <b>利用者に見えるもの</b>だけを返す。BCL 参照由来のコンパイルエラー等のノイズは除外する。
    /// </summary>
    /// <remarks>
    /// <see cref="DiagnosticSeverity.Hidden" /> (= <c>.editorconfig</c> の <c>silent</c>) の診断を母集団から外している。
    /// PSA1012 は既定で Hidden で、<c>[AsyncCmdlet]</c> を使うテストのほとんどに 1〜2 件混ざるため、除かないと
    /// <see cref="AssertReportedAsync(string[], string)" /> の「ちょうど 1 件」と
    /// <see cref="AssertNoneReportedAsync(string[])" /> の「1 件も無い」が一斉に破れる。これらのヘルパーは
    /// 「利用者に見せる診断が意図どおりか」を検証するものなので、見えない診断を除くのは意味的にも正しい。
    /// Hidden の診断そのものを検証するときは <see cref="RunIncludingHiddenAsync" /> を使う。
    /// </remarks>
    private static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string[] sources)
    {
        var diagnostics = await RunIncludingHiddenAsync(sources).ConfigureAwait(false);

        return diagnostics
            .Where(static d => d.Severity != DiagnosticSeverity.Hidden)
            .ToImmutableArray();
    }

    /// <summary>
    /// <see cref="AsyncCmdletAnalyzer" /> を走らせ、PSAsync2 の診断を <see cref="DiagnosticSeverity.Hidden" /> の
    /// ものも含めて返す。
    /// </summary>
    private static async Task<ImmutableArray<Diagnostic>> RunIncludingHiddenAsync(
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
