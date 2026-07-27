using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 の Roslyn コンポーネント (Analyzer / Suppressor) が共有する、型・シンボルの判定ヘルパー。
/// </summary>
/// <remarks>
/// <para>
/// 型の解決には一貫して複数形の <see cref="Compilation.GetTypesByMetadataName(string)"/> を使う。単数形の
/// <see cref="Compilation.GetTypeByMetadataName(string)"/> は、同名の型が複数アセンブリに定義されて曖昧になると
/// <b>不在の場合と区別できず</b> <c>null</c> を返す。<c>System.Management.Automation</c> のように SDK / 参照パックの
/// 構成次第で複数アセンブリに現れ得る型では、これが正しい PSAsync2 コードでの誤判定を招く。複数形は一致する
/// 全候補を返すため、そのいずれかと一致すれば真とすることで曖昧性による取りこぼしを防ぐ。
/// </para>
/// </remarks>
internal static class CmdletSymbols
{
    /// <summary>
    /// <paramref name="symbol"/> が、<paramref name="metadataName"/> のメタデータ名を持つ型のいずれかと一致するかを判定する。
    /// </summary>
    public static bool MatchesAnyWellKnownType(
        Compilation compilation,
        string metadataName,
        ISymbol? symbol)
    {
        if (symbol is null)
        {
            return false;
        }

        foreach (var candidate in compilation.GetTypesByMetadataName(metadataName))
        {
            if (SymbolEqualityComparer.Default.Equals(symbol, candidate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="type"/> が <c>PSTask</c> または <c>PSTask&lt;T&gt;</c> かどうかを判定する。
    /// </summary>
    public static bool IsPSTaskType(
        ITypeSymbol? type,
        Compilation compilation)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        return MatchesAnyWellKnownType(compilation, WellKnownTypeNames.PSTask, namedType)
            || MatchesAnyWellKnownType(compilation, WellKnownTypeNames.PSTaskOfT, namedType.OriginalDefinition);
    }

    /// <summary>
    /// <paramref name="type"/> が (ジェネリックでない) <c>PSTask</c> かどうかを判定する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 非同期フェーズ (<c>{Phase}Async</c>) のトリガ判定に使う。cmdlet の同期フェーズは <c>void</c> であり戻り値の
    /// 行き先が構造的に存在しないため、ここで <c>PSTask&lt;T&gt;</c> を受け付けてはならない。受け付けると生成される
    /// <c>void {Phase}() =&gt; RunAsyncMethod(this, this.{Phase}Async)</c> が <c>RunAsyncMethod&lt;T&gt;</c> に束縛され、
    /// 式本体の <c>void</c> メソッドに値を返す呼び出しを置くのは合法なのでコンパイルは通るが、<b>戻り値が黙って
    /// 捨てられる</b>。これは利用者が意図的に選ぶ余地のある書き方ではないので、認識しないシグネチャとして
    /// PSA1009 で報告する。
    /// </para>
    /// <para>
    /// 一方 <see cref="IsPSTaskType"/> (<c>PSTask&lt;T&gt;</c> も含む) は用途が別で、そちらを狭めてはならない。
    /// プロバイダーのフック (<c>ItemExists</c> / <c>IsValidPath</c> 等) では <c>PSTask&lt;T&gt;</c> が正当な戻り値型で、
    /// PSA1004 とそのサプレッサも「<c>PSTask</c> を返す async 関数」全般を対象にする必要がある。
    /// </para>
    /// </remarks>
    public static bool IsPSTaskVoidType(
        ITypeSymbol? type,
        Compilation compilation)
    {
        return MatchesAnyWellKnownType(compilation, WellKnownTypeNames.PSTask, type);
    }

    /// <summary>
    /// <paramref name="type"/> が BCL の <c>Task</c> / <c>Task&lt;T&gt;</c> / <c>ValueTask</c> /
    /// <c>ValueTask&lt;T&gt;</c> のいずれかかどうかを判定する。
    /// </summary>
    /// <remarks>
    /// <c>ConfigureAwait</c> の宣言型の判定に使う。名前が <c>ConfigureAwait</c> のメソッドは利用者が自作の
    /// awaitable にも定義できるため、宣言型を確かめずに「冗長」と決めつけてはならない。冗長と言えるのは
    /// 「継続の再開先の指定でしかない」と意味論が判っている BCL の 2 つのオーバーロードだけである
    /// (詳細は <see cref="AsyncCmdletAnalyzer"/> の PSA1004)。
    /// </remarks>
    public static bool IsBclTaskLikeType(
        ITypeSymbol? type,
        Compilation compilation)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        var definition = namedType.OriginalDefinition;

        return MatchesAnyWellKnownType(compilation, WellKnownTypeNames.Task, definition)
            || MatchesAnyWellKnownType(compilation, WellKnownTypeNames.TaskOfT, definition)
            || MatchesAnyWellKnownType(compilation, WellKnownTypeNames.ValueTask, definition)
            || MatchesAnyWellKnownType(compilation, WellKnownTypeNames.ValueTaskOfT, definition);
    }

    /// <summary>
    /// <paramref name="type"/> が <c>System.Threading.CancellationToken</c> かどうかを判定する。
    /// </summary>
    /// <remarks>
    /// 単純名 (<c>Name</c>) の一致で済ませてはならない。利用者が自作の同名型 (<c>My.Own.CancellationToken</c>) や
    /// <c>using CancellationToken = …;</c> のエイリアスを使っていると、非同期フェーズのトリガ条件を満たしたと
    /// 誤判定して <c>RunAsyncMethod(this, this.{Phase}Async)</c> を生成し、オーバーロード解決に失敗する
    /// コンパイルエラーを<b>利用者が書いていない生成ファイル上に</b>作ってしまう。
    /// </remarks>
    public static bool IsCancellationTokenType(
        ITypeSymbol? type,
        Compilation compilation)
    {
        return MatchesAnyWellKnownType(compilation, WellKnownTypeNames.CancellationToken, type);
    }

    /// <summary>
    /// <paramref name="type"/> が、<paramref name="metadataName"/> のメタデータ名を持つ型のいずれかと等しいか、
    /// もしくはそれを継承しているかを判定する。
    /// </summary>
    public static bool InheritsFromOrEquals(
        Compilation compilation,
        string metadataName,
        ITypeSymbol? type)
    {
        var candidates = compilation.GetTypesByMetadataName(metadataName);
        if (candidates.IsEmpty)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (candidates.Any(candidate => SymbolEqualityComparer.Default.Equals(current, candidate)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="typeSymbol"/> が <c>partial</c> として宣言されているかを判定する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// これは Analyzer / Generator を通じて<b>唯一、構文で判定してよい</b>条件である。<c>partial</c> はキーワードで
    /// あり <c>using</c> エイリアスの影響を受けないため、型名の判定 (canonical name を引く必要がある) と違って
    /// 構文上の見た目と意味が乖離しない。
    /// </para>
    /// <para>
    /// <c>partial</c> はすべての宣言に必要 (欠けていれば CS0260) なので、どれか 1 つの宣言に付いていれば
    /// その型は <c>partial</c> である。メタデータから来た型は宣言構文を持たないので <c>false</c> になる。
    /// </para>
    /// </remarks>
    public static bool IsPartial(
        INamedTypeSymbol typeSymbol)
    {
        foreach (var reference in typeSymbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is TypeDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// この <see cref="Compilation"/> が対象とする PowerShell が、パイプライン停止トークン
    /// (<c>Cmdlet.PipelineStopToken</c>) を公開しているか (= 層 1 が使えるか) を判定する。
    /// </summary>
    /// <remarks>
    /// TargetFramework 文字列ではなく<b>メタデータの機能検出</b>で判定する (設計文書 §9.4)。net10.0 (PS 7.6+) は
    /// <c>PipelineStopToken</c> の自動吸収で <c>StopProcessing</c> のオーバーライドが不要になるが、これを TFM で判定するのは
    /// 表記揺れ・将来の shim 追従に弱い。<c>Cmdlet</c> 型に <c>PipelineStopToken</c> プロパティが実在するかを見れば、
    /// 層 1 の成立条件と 1 対 1 で対応し、<see cref="Compilation"/> のシンボル解決だけで完結する。
    /// </remarks>
    public static bool HasPipelineStopToken(
        Compilation compilation)
    {
        foreach (var cmdlet in compilation.GetTypesByMetadataName(WellKnownTypeNames.Cmdlet))
        {
            if (cmdlet.GetMembers(WellKnownTypeNames.PipelineStopToken).OfType<IPropertySymbol>().Any())
            {
                return true;
            }
        }

        return false;
    }
}
