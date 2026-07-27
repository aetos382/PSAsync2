using System.Linq;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncCmdletGenerator" /> が <c>[AsyncCmdlet]</c> 付き <c>partial</c> cmdlet に対して
/// 同期フェーズ配線 (と旧環境向けの <c>StopProcessing</c> 配線) を正しく生成することを検証する。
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

                public static class CmdletExtensions
                {
                    public static void RunAsyncMethod(this Cmdlet cmdlet, Func<CancellationToken, PSTask> method) { }
                    public static void StopAsyncMethods(this Cmdlet cmdlet) { }
                }

                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                public sealed class AsyncCmdletAttribute : Attribute { }
            }
            """;
    }

    [TestMethod]
    public void ProcessRecordAsyncを書いた新環境の型にはProcessRecord配線だけ生成される()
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
    public void 旧環境ではProcessRecord配線に加えてStopProcessing配線も生成される()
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
    public void 複数フェーズのAsyncを書けばそれぞれの配線が生成される()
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
            "partial でない型には配線を追記できないので生成しないはず。");
    }

    /// <summary>
    /// <c>[AsyncCmdletProvider]</c> 版のテストで使う最小の型定義一式を生成する。<c>CmdletProvider</c> と、
    /// それに対する <c>StopAsyncMethods</c> 拡張を埋め込む。
    /// </summary>
    /// <remarks>
    /// <c>CmdletProvider</c> は <c>PipelineStopToken</c> を持たないので、<paramref name="hasPipelineStopToken" /> は
    /// <c>Cmdlet</c> 側にだけ効かせる。プロバイダーの <c>StopProcessing</c> 配線が「環境に依らず生成される」ことを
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
    public void プロバイダーにはStopProcessing配線だけが生成される()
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

        // プロバイダーではフェーズフックの配線は生成しない。
        Assert.DoesNotContain("ProcessRecord", generated);
        Assert.DoesNotContain("RunAsyncMethod", generated);
    }

    [TestMethod]
    public void プロバイダーのStopProcessing配線は新環境でも生成される()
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
            "partial でないプロバイダーには配線を追記できないので生成しないはず。");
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
    /// 入れて <c>true</c> を返す。Generator が例外を投げたり診断を出したりしていないことも確認する。
    /// </summary>
    private static bool TryGetGeneratedSource(
        string source,
        out string generated)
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

        var generatedSources = generatorResult.GeneratedSources;

        if (generatedSources.IsEmpty)
        {
            generated = string.Empty;
            return false;
        }

        generated = generatedSources.Single().SourceText.ToString();
        return true;
    }
}
