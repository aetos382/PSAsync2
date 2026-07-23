using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PSAsync2.Analyzers;

/// <summary>
/// ある構文ノードを字句的に囲む async 関数 (メソッド・ラムダ・ローカル関数) の戻り値型を判定するヘルパー。
/// </summary>
/// <remarks>
/// PSAsync2 の <c>PSTaskMethodBuilder</c> は await した式の awaiter 型を問わず継続をポンプへ戻すため、
/// 「その await が PSAsync2 のメインスレッド復帰の恩恵を受けるか」は<b>await 式の型ではなく、それを囲む関数の
/// 戻り値型が <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> か</b>で決まる。CA2007 の抑制 (<see cref="AsyncMethodDiagnosticSuppressor"/>) と
/// 冗長な <c>ConfigureAwait</c> の検出 (<see cref="AsyncCmdletAnalyzer"/>) の双方がこの判定軸を共有する。
/// </remarks>
internal static class AsyncFunctionContext
{
    /// <summary>
    /// <paramref name="node"/> を字句的に囲む最も内側の async 関数 (メソッド・ラムダ・ローカル関数) の
    /// 戻り値型が <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> かどうかを判定する。
    /// </summary>
    public static bool IsInPSTaskReturningFunction(
        SyntaxNode node,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var ancestor in node.Ancestors())
        {
            switch (ancestor)
            {
                case AnonymousFunctionExpressionSyntax lambda:
                    return IsPSTaskReturningSymbol(semanticModel.GetSymbolInfo(lambda, cancellationToken).Symbol, compilation);

                case LocalFunctionStatementSyntax localFunction:
                    return IsPSTaskReturningSymbol(semanticModel.GetDeclaredSymbol(localFunction, cancellationToken), compilation);

                case MethodDeclarationSyntax method:
                    return IsPSTaskReturningSymbol(semanticModel.GetDeclaredSymbol(method, cancellationToken), compilation);

                default:
                    break;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="symbol"/> がメソッドで、その戻り値型が <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> かどうかを判定する。
    /// </summary>
    private static bool IsPSTaskReturningSymbol(
        ISymbol? symbol,
        Compilation compilation)
    {
        return symbol is IMethodSymbol method && CmdletSymbols.IsPSTaskType(method.ReturnType, compilation);
    }
}
