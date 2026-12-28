using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// マーカー属性 (<c>[AsyncCmdlet]</c> / <c>[AsyncCmdletProvider]</c>) を使う CodeFix のテストで共有する、
/// 最小の型定義一式。
/// </summary>
/// <remarks>
/// <para>
/// PowerShell や PSAsync2 本体の参照には依存せず、必要な型の最小定義をテストソースに埋め込む (設計文書 §9.5)。
/// PSA1007〜PSA1012 の CodeFix (<see cref="MakePartialCodeFixProvider" /> /
/// <see cref="RemoveMarkerAttributeCodeFixProvider" /> / <see cref="AddAsyncPhaseCodeFixProvider" />) は 3 つとも
/// 同じ土台を必要とするため、<c>StopProcessingCodeFixProviderTests</c> のように各クラスへ持たせず共有する。
/// 停止の伝播に関する診断 (PSA1001〜1003) を巻き込まないよう <c>Cmdlet.PipelineStopToken</c> は常に持たせる (層 1 相当)。
/// </para>
/// <para>
/// <b><c>using</c> はファイル先頭ではなく各名前空間の本体に書く。</b> テスト対象のコードはこの定義一式の後ろに
/// 連結されるので、ファイル先頭に <c>using</c> があるとテスト側で「<c>using</c> が無い状態」を作れない
/// (<c>using</c> は名前空間宣言より前にしか書けない。CS1529)。<see cref="AddAsyncPhaseCodeFixProvider" /> が
/// 追加する雛形は <c>Simplifier</c> の後処理で <c>using</c> の有無に応じて短縮されるため、両方の状態を
/// 検証できる必要がある。
/// </para>
/// </remarks>
internal static class MarkerAttributeFramework
{
    /// <summary>
    /// 埋め込む型定義一式のソーステキスト。
    /// </summary>
    public const string Source = """
        namespace System.Management.Automation
        {
            public class Cmdlet
            {
                protected virtual void BeginProcessing() { }
                protected virtual void ProcessRecord() { }
                protected virtual void EndProcessing() { }
                public virtual void StopProcessing() { }
                public System.Threading.CancellationToken PipelineStopToken => default;
            }

            [AttributeUsage(AttributeTargets.Class)]
            public sealed class CmdletAttribute : Attribute
            {
                public CmdletAttribute(string verbName, string nounName) { }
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
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Management.Automation;
            using System.Management.Automation.Provider;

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

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class AsyncCmdletAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class AsyncCmdletProviderAttribute : Attribute { }
        }

        // 以降がテスト対象のコード (TargetOf の境界)。

        """;

    /// <summary>
    /// 型定義一式とテスト対象のコードの境界に置く目印。
    /// </summary>
    private const string TargetMarker = "// 以降がテスト対象のコード";

    /// <summary>
    /// <paramref name="source" /> から <see cref="Source" /> の部分を除いた、テスト対象のコードだけを返す。
    /// </summary>
    /// <remarks>
    /// 「マーカー属性が消えたこと」を <c>Assert.DoesNotContain</c> で確かめたいが、<see cref="Source" /> には
    /// 属性クラスの宣言 (<c>AsyncCmdletAttribute</c>) 自体が含まれるので、ソース全体を相手にすると常に一致してしまう。
    /// 対象コードだけに絞ってから検証する。
    /// </remarks>
    public static string TargetOf(
        string source)
    {
        var index = source.IndexOf(TargetMarker, System.StringComparison.Ordinal);

        Assert.IsGreaterThanOrEqualTo(0, index, "ソースに型定義一式との境界の目印が無い。");

        return source[(index + TargetMarker.Length)..];
    }
}
