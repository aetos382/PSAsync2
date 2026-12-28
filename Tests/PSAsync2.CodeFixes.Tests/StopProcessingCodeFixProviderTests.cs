using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// <see cref="StopProcessingCodeFixProvider" /> が停止処理の欠落診断 (PSA1001/1002/1003) に対して
/// <c>StopProcessing</c> → <c>StopAsyncMethods(this)</c> のオーバーライドを生成することを検証する。
/// </summary>
/// <remarks>
/// PowerShell や PSAsync2 本体の参照には依存せず、必要な型の最小定義をテストソースに埋め込む (設計文書 §9.5)。
/// 層 1 の機能検出 (<c>Cmdlet.PipelineStopToken</c> の有無) は埋め込む <c>Cmdlet</c> 定義で切り替える。
/// </remarks>
[TestClass]
public sealed class StopProcessingCodeFixProviderTests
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
                [AsyncMethodBuilder(typeof(PSTaskMethodBuilder))]
                public readonly struct PSTask
                {
                    public PSTaskAwaiter GetAwaiter() => default;
                }

                public readonly struct PSTaskAwaiter : INotifyCompletion
                {
                    public bool IsCompleted => true;
                    public void OnCompleted(Action continuation) { }
                    public void GetResult() { }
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

                public static class CmdletExtensions
                {
                    public static void RunAsyncMethod(this Cmdlet cmdlet, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this Cmdlet cmdlet) { }
                    public static void RunAsyncMethod(this CmdletProvider provider, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this CmdletProvider provider) { }
                }
            }
            """;
    }

    [TestMethod]
    public async Task PSA1001に対してStopProcessingオーバーライドを追加する()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        var fixedSource = await ApplyAsync(source, DiagnosticIds.StopProcessingNotWired).ConfigureAwait(false);

        Assert.Contains("protected override void StopProcessing() => this.StopAsyncMethods();", fixedSource, System.StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PSA1003に対してProviderにStopProcessingオーバーライドを追加する()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            class P : System.Management.Automation.Provider.CmdletProvider
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);
            }
            """;

        var fixedSource = await ApplyAsync(source, DiagnosticIds.ProviderStopProcessingRequired).ConfigureAwait(false);

        Assert.Contains("protected override void StopProcessing() => this.StopAsyncMethods();", fixedSource, System.StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PSA1002のブロック本体StopProcessingにStopAsyncMethods呼び出しを差し込む()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);

                public override void StopProcessing() { }
            }
            """;

        var fixedSource = await ApplyAsync(source, DiagnosticIds.StopAsyncMethodsNotCalled).ConfigureAwait(false);

        Assert.Contains("this.StopAsyncMethods();", fixedSource, System.StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PSA1002の式本体StopProcessingをブロック化してStopAsyncMethods呼び出しを差し込む()
    {
        // 式本体の StopProcessing は既存の式を保ったままブロック化し、先頭に停止処理の呼び出しを差し込む。
        var source = Framework(hasPipelineStopToken: false) + """

            class C : System.Management.Automation.Cmdlet
            {
                int _flag;

                PSAsync2.PSTask Work(System.Threading.CancellationToken ct) => default;

                void Run() => this.RunAsyncMethod(this.Work);

                public override void StopProcessing() => _flag = 1;
            }
            """;

        var fixedSource = await ApplyAsync(source, DiagnosticIds.StopAsyncMethodsNotCalled).ConfigureAwait(false);

        Assert.Contains("this.StopAsyncMethods();", fixedSource, System.StringComparison.Ordinal);
        // 既存の副作用は残す。
        Assert.Contains("_flag = 1;", fixedSource, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="source" /> を解析し、<paramref name="diagnosticId" /> に対する CodeFix を適用した結果を返す。
    /// </summary>
    private static Task<string> ApplyAsync(
        string source,
        string diagnosticId)
    {
        return CodeFixTestHost.ApplyCodeFixAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new StopProcessingCodeFixProvider(),
            diagnosticId);
    }
}
