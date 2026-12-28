using System.Collections.Immutable;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncCmdletGenerator" /> が <c>[AsyncCmdlet]</c> 付き <c>partial</c> cmdlet に対して
/// 同期フェーズのオーバーライド (と旧環境向けの <c>StopProcessing</c> のオーバーライド) を正しく生成することを検証する。
/// </summary>
/// <remarks>
/// PowerShell / PSAsync2 本体の参照には依存せず、必要な型の最小定義をテストソースに埋め込む (設計文書 §9.5)。
/// 層 1 の機能検出 (<c>Cmdlet.PipelineStopToken</c> の有無) は、埋め込む <c>Cmdlet</c> 定義にプロパティを足すか
/// どうかで新旧環境を切り替える。
/// </remarks>
[TestClass]
public sealed class AsyncCmdletGeneratorTests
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
            using System.Threading;
            using System.Management.Automation;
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

            namespace PSAsync2
            {
                public readonly struct PSTask { }

                // PSTask<T> を返すフェーズを生成対象外にすることの検証に要る。定義が無いとエラー型として解決され、
                // 「トリガ判定が PSTask 限定である」ことではなく「型が見つからない」ことをテストしてしまう。
                public readonly struct PSTask<T> { }

                public static class CmdletExtensions
                {
                    public static void RunAsyncMethod(this Cmdlet cmdlet, Func<CancellationToken, PSTask> method) { }
                    public static void RunAsyncMethod<T>(this Cmdlet cmdlet, Func<CancellationToken, PSTask<T>> method) { }
                    public static void StopAsyncMethods(this Cmdlet cmdlet) { }
                }

                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                public sealed class AsyncCmdletAttribute : Attribute { }
            }
            """;
    }

    [TestMethod]
    public void ProcessRecordAsyncを書いた新環境の型にはProcessRecordのオーバーライドだけ生成される()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void ProcessRecord() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.ProcessRecordAsync);",
            generated);

        // 新環境では PipelineStopToken が自動吸収されるので StopProcessing は生成しない。
        Assert.DoesNotContain("StopProcessing", generated);

        // 書いていないフェーズは生成しない (フェーズ独立)。
        Assert.DoesNotContain("BeginProcessing", generated);
        Assert.DoesNotContain("EndProcessing", generated);
    }

    [TestMethod]
    public void 旧環境ではProcessRecordのオーバーライドに加えてStopProcessingのオーバーライドも生成される()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void ProcessRecord() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.ProcessRecordAsync);",
            generated);

        Assert.Contains(
            "protected override void StopProcessing() => global::PSAsync2.CmdletExtensions.StopAsyncMethods(this);",
            generated);
    }

    [TestMethod]
    public void 複数フェーズのAsyncを書けばそれぞれのオーバーライドが生成される()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken ct) => default;
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    PSAsync2.PSTask EndProcessingAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void BeginProcessing() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.BeginProcessingAsync);",
            generated);
        Assert.Contains(
            "protected override void ProcessRecord() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.ProcessRecordAsync);",
            generated);
        Assert.Contains(
            "protected override void EndProcessing() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.EndProcessingAsync);",
            generated);
    }

    [TestMethod]
    public void 手書きの同期フェーズがあるフェーズは生成をスキップする()
    {
        // ProcessRecordAsync も書いているが、同期 ProcessRecord を自分でオーバーライドしている。
        // CS0111 (重複定義) を避けるため、そのフェーズは生成しない (カスタム同期実装を尊重)。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                    protected override void ProcessRecord() { }
                }
            }
            """;

        // このフェーズの生成がスキップされる結果、生成ファイル自体が出ない (他に生成すべきものが無いため)。
        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "手書き同期フェーズがある唯一のフェーズはスキップされ、生成ファイルは出ないはず。");
    }

    [TestMethod]
    public void 利用者がStopProcessingを手書きしていれば旧環境でもStopProcessingは生成しない()
    {
        var source = Framework(hasPipelineStopToken: false) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                    public override void StopProcessing() { }
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("protected override void ProcessRecord()", generated);
        Assert.DoesNotContain("StopProcessing", generated);
    }

    [TestMethod]
    public void 引数が同名の別のCancellationToken型なら生成しない()
    {
        // トリガ判定を単純名で行うと、自作の同名型を受けるメソッドまで非同期フェーズと誤判定してしまう。
        // その場合 RunAsyncMethod へのオーバーロード解決に失敗し、利用者が書いていない生成ファイル上で
        // コンパイルエラーになる。判定はメタデータ名 (canonical) で行うため、ここでは生成しない。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace My
            {
                public readonly struct CancellationToken { }
            }

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(My.CancellationToken ct) => default;
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "System.Threading.CancellationToken 以外を受けるメソッドは非同期フェーズではないので生成しないはず。");
    }

    [TestMethod]
    public void CancellationTokenをエイリアスで書いても生成する()
    {
        // 逆に、エイリアス経由で正しい型を書いている場合は生成しなければならない
        // (判定はシンボルで行うため、構文上の名前がどうであれ結果は変わらない)。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                using Ct = System.Threading.CancellationToken;

                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(Ct ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void ProcessRecord() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.ProcessRecordAsync);",
            generated);
    }

    [TestMethod]
    public void 戻り値がPSTaskOfTのフェーズには生成しない()
    {
        // 生成すると RunAsyncMethod<T> に束縛される。式本体の void メソッドに値を返す呼び出しを置くのは合法なので
        // コンパイルは通るが、cmdlet の同期フェーズは void で戻り値の行き先が構造的に存在せず、値は黙って捨てられる。
        // よってトリガ判定は PSTask 限定にしてある (認識しないシグネチャとして PSA1009 が報告する)。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask<int> ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "PSTask<T> を返すメソッドは非同期フェーズとして認識しないので生成しないはず。");
    }

    [TestMethod]
    public void PSTaskOfTのフェーズと併存するPSTaskのフェーズだけが生成される()
    {
        // フェーズごとの独立判定が壊れていないことの確認。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask<int> ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                    PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void BeginProcessing() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.BeginProcessingAsync);",
            generated);
        Assert.DoesNotContain("ProcessRecord", generated);
    }

    [TestMethod]
    public void 非partialな型には生成しない()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "partial でない型にはメンバを追記できないので生成しないはず。");
    }

    /// <summary>
    /// <c>[AsyncCmdletProvider]</c> 版のテストで使う最小の型定義一式を生成する。<c>CmdletProvider</c> と、
    /// それに対する <c>StopAsyncMethods</c> 拡張を埋め込む。
    /// </summary>
    /// <remarks>
    /// <c>CmdletProvider</c> は <c>PipelineStopToken</c> を持たないので、<paramref name="hasPipelineStopToken" /> は
    /// <c>Cmdlet</c> 側にだけ効かせる。プロバイダーの <c>StopProcessing</c> のオーバーライドが「環境に依らず生成される」ことを
    /// 検証するため、新環境 (Cmdlet が PipelineStopToken を持つ) でも呼び分けられるようにしてある。
    /// </remarks>
    private static string ProviderFramework(
        bool hasPipelineStopToken)
    {
        var pipelineStopToken = hasPipelineStopToken
            ? "public System.Threading.CancellationToken PipelineStopToken => default;"
            : string.Empty;

        return $$"""
            using System;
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
                public abstract class CmdletProvider
                {
                    protected virtual void StopProcessing() { }
                }
            }

            namespace PSAsync2
            {
                public readonly struct PSTask { }

                public static class CmdletExtensions
                {
                    public static void RunAsyncMethod(this CmdletProvider provider, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this CmdletProvider provider) { }
                }

                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                public sealed class AsyncCmdletProviderAttribute : Attribute { }
            }
            """;
    }

    [TestMethod]
    public void プロバイダーにはStopProcessingのオーバーライドだけが生成される()
    {
        var source = ProviderFramework(hasPipelineStopToken: false) + """

            namespace App
            {
                [PSAsync2.AsyncCmdletProvider]
                partial class P : System.Management.Automation.Provider.CmdletProvider
                {
                    PSAsync2.PSTask GetItemAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void StopProcessing() => global::PSAsync2.CmdletExtensions.StopAsyncMethods(this);",
            generated);

        // プロバイダーではフェーズフックの呼び出しは生成しない。
        Assert.DoesNotContain("ProcessRecord", generated);
        Assert.DoesNotContain("RunAsyncMethod", generated);
    }

    [TestMethod]
    public void プロバイダーのStopProcessingのオーバーライドは新環境でも生成される()
    {
        // CmdletProvider には PipelineStopToken 自動吸収の経路が無いため、StopProcessing は全環境で必須。
        var source = ProviderFramework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdletProvider]
                partial class P : System.Management.Automation.Provider.CmdletProvider
                {
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains(
            "protected override void StopProcessing() => global::PSAsync2.CmdletExtensions.StopAsyncMethods(this);",
            generated);
    }

    [TestMethod]
    public void 利用者がStopProcessingを手書きしていればプロバイダーでも生成しない()
    {
        var source = ProviderFramework(hasPipelineStopToken: false) + """

            namespace App
            {
                [PSAsync2.AsyncCmdletProvider]
                partial class P : System.Management.Automation.Provider.CmdletProvider
                {
                    protected override void StopProcessing() { }
                }
            }
            """;

        // 生成すべきものが StopProcessing だけで、それを手書きされたので生成ファイルは出ない。
        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "手書き StopProcessing があればプロバイダーの生成物は出ないはず。");
    }

    [TestMethod]
    public void 非partialなプロバイダーには生成しない()
    {
        var source = ProviderFramework(hasPipelineStopToken: false) + """

            namespace App
            {
                [PSAsync2.AsyncCmdletProvider]
                class P : System.Management.Automation.Provider.CmdletProvider
                {
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "partial でないプロバイダーにはメンバを追記できないので生成しないはず。");
    }

    [TestMethod]
    public void 入れ子の型には外側のpartialごと生成してコンパイルできる()
    {
        // PowerShell の型探索 (InitialSessionState) は公開された入れ子型も cmdlet として受け付けるので、
        // 入れ子型は正当な cmdlet 宣言。対象の型だけを書き出しても外側の型の中に置けないため、
        // 外側の型も partial の入れ物として生成する必要がある。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial class Outer
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("partial class Outer", generated);
        Assert.Contains(
            "protected override void ProcessRecord() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.ProcessRecordAsync);",
            generated);

        // 生成物を元のソースと一緒にコンパイルしてエラーが出ないこと (入れ物の開閉が対応していること) を確認する。
        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void 二重に入れ子になった型でも生成できる()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial class Outer
                {
                    public partial class Middle
                    {
                        [PSAsync2.AsyncCmdlet]
                        public partial class C : System.Management.Automation.Cmdlet
                        {
                            PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                        }
                    }
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("partial class Outer", generated);
        Assert.Contains("partial class Middle", generated);

        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void 外側の型がclassでなくても同じ種類のキーワードで入れ物を生成する()
    {
        // 入れ子型を持てるのは class だけではない。partial 宣言では型の種類が一致していなければ CS0261 になるので、
        // 入れ物は元の宣言と同じキーワードで書き出す必要がある。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial struct Outer
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("partial struct Outer", generated);

        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void 外側の型がrecordでも同じ種類のキーワードで入れ物を生成する()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial record Outer
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("partial record Outer", generated);

        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void 外側の型がpartialでなければ生成しない()
    {
        // partial 宣言は外側の型にも必要 (欠けていると CS0260)。外側を partial として生成しても、
        // 利用者側の外側宣言に partial が無ければコンパイルできないので、生成そのものを見送る。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public class Outer
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "外側が partial でなければ生成物はコンパイルできないので生成しないはず。");
    }

    [TestMethod]
    public void ジェネリック型には生成しない()
    {
        // 開いたジェネリック型はインスタンス化できないので PowerShell は cmdlet として受け付けない。
        // オーバーライドを生成しても無意味なので対象外にする。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                [PSAsync2.AsyncCmdlet]
                public partial class C<T> : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "ジェネリック型は cmdlet になれないので生成しないはず。");
    }

    [TestMethod]
    public void 外側がジェネリックな入れ子の型には生成しない()
    {
        // 外側が開いたジェネリックなら、内側も具体化されない限りインスタンス化できない。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial class Outer<T>
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        Assert.IsFalse(
            TryGetGeneratedSource(source, out _),
            "外側がジェネリックなら cmdlet になれないので生成しないはず。");
    }

    [TestMethod]
    public void 別々の外側の型にある同名の入れ子型でもヒント名が衝突しない()
    {
        // ヒント名に外側の型を含めないと A.C と B.C で衝突し、Generator が例外を投げる。
        var source = Framework(hasPipelineStopToken: true) + """

            namespace App
            {
                public partial class A
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }

                public partial class B
                {
                    [PSAsync2.AsyncCmdlet]
                    public partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        var generatedSources = GetGeneratedSources(source);

        Assert.HasCount(2, generatedSources);

        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void グローバル名前空間の入れ子の型にも生成できる()
    {
        var source = Framework(hasPipelineStopToken: true) + """

            public partial class Outer
            {
                [PSAsync2.AsyncCmdlet]
                public partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var generated = GetGeneratedSource(source);

        Assert.Contains("partial class Outer", generated);

        AssertGeneratedSourceCompiles(source);
    }

    [TestMethod]
    public void Generator_runs_without_errors_on_empty_source()
    {
        var compilation = RoslynTestHost.CreateCompilation("// empty");

        var result = RoslynTestHost.RunGenerator(
            new AsyncCmdletGenerator(),
            compilation);

        var generatorResult = result.Results.Single();

        Assert.IsNull(generatorResult.Exception);
        Assert.IsTrue(generatorResult.Diagnostics.IsEmpty);
    }

    /// <summary>
    /// <paramref name="source" /> に Generator を走らせ、生成された唯一のソースの本文を返す。
    /// 生成ファイルが無ければアサーションで失敗する。
    /// </summary>
    private static string GetGeneratedSource(
        string source)
    {
        Assert.IsTrue(
            TryGetGeneratedSource(source, out var generated),
            "生成ソースが 1 件も無い。");

        return generated;
    }

    /// <summary>
    /// <paramref name="source" /> に Generator を走らせ、生成されたソースがあればその本文を <paramref name="generated" /> に
    /// 入れて <c>true</c> を返す。生成物が複数ある場合はアサーションで失敗する。
    /// </summary>
    private static bool TryGetGeneratedSource(
        string source,
        out string generated)
    {
        var generatedSources = GetGeneratedSources(source);

        if (generatedSources.IsEmpty)
        {
            generated = string.Empty;
            return false;
        }

        generated = generatedSources.Single();
        return true;
    }

    /// <summary>
    /// <paramref name="source" /> に Generator を走らせ、生成されたすべてのソースの本文を返す。
    /// Generator が例外を投げたり診断を出したりしていないことも確認する。
    /// </summary>
    private static ImmutableArray<string> GetGeneratedSources(
        string source)
    {
        var compilation = RoslynTestHost.CreateCompilation(source);

        var result = RoslynTestHost.RunGenerator(
            new AsyncCmdletGenerator(),
            compilation);

        var generatorResult = result.Results.Single();

        Assert.IsNull(generatorResult.Exception, "Generator が例外を投げた。");
        Assert.IsTrue(
            generatorResult.Diagnostics.IsEmpty,
            "Generator が診断を出した: " + string.Join("; ", generatorResult.Diagnostics.Select(static d => d.ToString())));

        return generatorResult.GeneratedSources
            .Select(static generatedSource => generatedSource.SourceText.ToString())
            .ToImmutableArray();
    }

    /// <summary>
    /// <paramref name="source" /> に Generator を走らせ、生成物を含めたコンパイルにエラーが出ないことを確認する。
    /// </summary>
    /// <remarks>
    /// 生成された文字列を照合するだけでは、入れ子の <c>partial</c> の入れ物の開閉が対応しているか、
    /// 生成したメンバが実際に基底のメソッドをオーバーライドできているかを確かめられない。
    /// </remarks>
    private static void AssertGeneratedSourceCompiles(
        string source)
    {
        var compilation = RoslynTestHost.CreateCompilation(source);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new AsyncCmdletGenerator());

        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var updatedCompilation,
            out var generatorDiagnostics);

        Assert.IsTrue(
            generatorDiagnostics.IsEmpty,
            "Generator が診断を出した: " + string.Join("; ", generatorDiagnostics.Select(static d => d.ToString())));

        var errors = updatedCompilation
            .GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();

        Assert.IsTrue(
            errors.IsEmpty,
            "生成物を含めたコンパイルがエラーになった: " + string.Join("; ", errors.Select(static d => d.ToString())));
    }
}
