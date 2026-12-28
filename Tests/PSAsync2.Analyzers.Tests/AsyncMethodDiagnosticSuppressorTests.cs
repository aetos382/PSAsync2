using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncMethodDiagnosticSuppressor" /> が CA2007 / CA1849 を <c>PSTask</c> 文脈でだけ抑制することを、
/// 本物の CA アナライザーの代役 (<see cref="StubConfigureAwaitAnalyzer" /> / <see cref="StubSyncApiAnalyzer" />) と
/// 組み合わせて検証する。
/// </summary>
/// <remarks>
/// <c>PSTask</c> / <c>Cmdlet</c> はテストソース内に最小定義を埋め込み、PowerShell や PSAsync2 本体の参照に
/// 依存しない決定論的なテストにする (設計文書 §9.5)。
/// </remarks>
[TestClass]
public sealed class AsyncMethodDiagnosticSuppressorTests
{
    /// <summary>最小の <c>PSAsync2.PSTask</c> / <c>PSAsync2.PSTask&lt;T&gt;</c> 定義。</summary>
    private const string PSTaskDefinition = """
        using System;
        using System.Runtime.CompilerServices;

        namespace PSAsync2
        {
            public readonly struct PSTask
            {
                public PSTaskAwaiter GetAwaiter() => default;
            }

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
        }
        """;

    /// <summary>最小の <c>System.Management.Automation.Cmdlet</c> 定義。</summary>
    private const string CmdletDefinition = """
        namespace System.Management.Automation
        {
            public class Cmdlet
            {
                public void WriteObject(object value) { }
            }
        }
        """;

    [TestMethod]
    public async Task PSTaskを返すメソッド内の標準Taskのawaitに対するCA2007は抑制される()
    {
        // ビルダーが awaiter 型を問わず継続をポンプへ戻すため、PSTask を返すメソッド内なら
        // 標準 Task の await でも ConfigureAwait は無意味。判定軸は await 式の型ではなく囲む関数の戻り値型。
        var source = PSTaskDefinition + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    await System.Threading.Tasks.Task.Delay(1);
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsTrue(diagnostic.IsSuppressed, "PSTask を返すメソッド内の await に対する CA2007 は抑制されるべき。");
    }

    [TestMethod]
    public async Task ジェネリックなPSTaskを返すメソッド内のawaitに対するCA2007は抑制される()
    {
        var source = PSTaskDefinition + """

            class C
            {
                async PSAsync2.PSTask<int> M()
                {
                    await System.Threading.Tasks.Task.Delay(1);
                    return 0;
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsTrue(diagnostic.IsSuppressed, "PSTask<T> を返すメソッド内の await に対する CA2007 は抑制されるべき。");
    }

    [TestMethod]
    public async Task PSTaskを返すローカル関数内のawaitに対するCA2007は抑制される()
    {
        var source = PSTaskDefinition + """

            class C
            {
                void M()
                {
                    async PSAsync2.PSTask Local()
                    {
                        await System.Threading.Tasks.Task.Delay(1);
                    }
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsTrue(diagnostic.IsSuppressed, "PSTask を返すローカル関数内の await に対する CA2007 は抑制されるべき。");
    }

    [TestMethod]
    public async Task 標準Taskを返すメソッド内のawaitに対するCA2007は抑制されない()
    {
        // 囲む関数が標準 Task を返す場合は通常の非同期メソッドなので、CA2007 は本来どおり有効。
        var source = PSTaskDefinition + """

            class C
            {
                async System.Threading.Tasks.Task M()
                {
                    await System.Threading.Tasks.Task.Delay(1);
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsFalse(diagnostic.IsSuppressed, "標準 Task を返すメソッド内の await に対する CA2007 は抑制されない。");
    }

    [TestMethod]
    public async Task PSTaskを返すラムダ内のawaitに対するCA2007は抑制される()
    {
        // ラムダの戻り値型は宣言ではなくターゲット型から推論されるため、Suppressor は GetDeclaredSymbol ではなく
        // GetSymbolInfo でシンボルを引く。メソッドとは別 API 経路になるのでラムダ単独でも検証する。
        // 併せて、囲むメソッドが標準 Task を返していても最も内側の関数 (PSTask ラムダ) で判定されることも確かめる。
        var source = PSTaskDefinition + """

            class C
            {
                System.Threading.Tasks.Task M()
                {
                    System.Func<PSAsync2.PSTask> f = async () => await System.Threading.Tasks.Task.Delay(1);
                    return System.Threading.Tasks.Task.CompletedTask;
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsTrue(diagnostic.IsSuppressed, "PSTask を返すラムダ内の await に対する CA2007 は抑制されるべき。");
    }

    [TestMethod]
    public async Task PSTaskを返すメソッド内の標準Taskラムダ内のawaitに対するCA2007は抑制されない()
    {
        // 判定は最も内側の囲む関数で行う。PSTask メソッドの中でも、標準 Task を返すラムダの本体はポンプ外で
        // 走る通常の非同期処理なので、その await の CA2007 は抑制されない。
        var source = PSTaskDefinition + """

            class C
            {
                async PSAsync2.PSTask M()
                {
                    System.Func<System.Threading.Tasks.Task> f = async () => await System.Threading.Tasks.Task.Delay(1);
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubConfigureAwaitAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA2007", diagnostic.Id);
        Assert.IsFalse(diagnostic.IsSuppressed, "PSTask メソッド内でも標準 Task ラムダ内の await に対する CA2007 は抑制されない。");
    }

    [TestMethod]
    public async Task Cmdletの同期メンバ呼び出しに対するCA1849は抑制される()
    {
        var source = CmdletDefinition + """

            class C : System.Management.Automation.Cmdlet
            {
                void M()
                {
                    this.WriteObject(null);
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubSyncApiAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA1849", diagnostic.Id);
        Assert.IsTrue(diagnostic.IsSuppressed, "Cmdlet の同期出力メンバ呼び出しに対する CA1849 は抑制されるべき。");
    }

    [TestMethod]
    public async Task Cmdlet以外の型のメンバ呼び出しに対するCA1849は抑制されない()
    {
        var source = CmdletDefinition + """

            class C
            {
                void Helper() { }

                void M()
                {
                    this.Helper();
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubSyncApiAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA1849", diagnostic.Id);
        Assert.IsFalse(diagnostic.IsSuppressed, "Cmdlet 以外の型のメンバ呼び出しに対する CA1849 は抑制されない。");
    }

    [TestMethod]
    public async Task Cmdlet派生型が自前定義した同期メソッド呼び出しに対するCA1849は抑制されない()
    {
        // 抑制対象は Cmdlet に「宣言された」同期メンバ (WriteObject 等) に限る。Cmdlet を継承した利用者クラスが
        // 独自に定義した同期メソッドは、元スレッド保証とは無関係なので抑制してはならない。
        // 宣言型判定を Cmdlet 完全一致から InheritsFromOrEquals へ緩めるとこのテストが落ちて契約違反を検出できる。
        var source = CmdletDefinition + """

            class C : System.Management.Automation.Cmdlet
            {
                void DoWork() { }

                void M()
                {
                    this.DoWork();
                }
            }
            """;

        var diagnostic = await RunSingleAsync(source, new StubSyncApiAnalyzer()).ConfigureAwait(false);

        Assert.AreEqual("CA1849", diagnostic.Id);
        Assert.IsFalse(diagnostic.IsSuppressed, "Cmdlet 派生型が自前定義した同期メソッド呼び出しに対する CA1849 は抑制されない。");
    }

    /// <summary>Suppressor が抑制対象として宣言すべき診断 ID。</summary>
    private static readonly string[] ExpectedSuppressedIds = ["CA2007", "CA1849"];

    [TestMethod]
    public void 両方の抑制が宣言されている()
    {
        var suppressor = new AsyncMethodDiagnosticSuppressor();

        var suppressedIds = suppressor.SupportedSuppressions
            .Select(static s => s.SuppressedDiagnosticId)
            .ToImmutableHashSet();

        Assert.AreSequenceEqual(
            ExpectedSuppressedIds, suppressedIds.ToArray(), Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder);
    }

    /// <summary>
    /// <paramref name="stubAnalyzer" /> と <see cref="AsyncMethodDiagnosticSuppressor" /> を同時に走らせ、
    /// 報告された唯一の診断を返す。
    /// </summary>
    private static async Task<Diagnostic> RunSingleAsync(
        string source,
        DiagnosticAnalyzer stubAnalyzer)
    {
        var compilation = RoslynTestHost.CreateCompilation(source);

        var analyzers = ImmutableArray.Create(
            stubAnalyzer,
            new AsyncMethodDiagnosticSuppressor());

        var diagnostics = await RoslynTestHost.RunAnalyzersAsync(compilation, analyzers).ConfigureAwait(false);

        return diagnostics.Single();
    }
}
