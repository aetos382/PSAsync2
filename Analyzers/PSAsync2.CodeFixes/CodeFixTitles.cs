using Microsoft.CodeAnalysis;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes;

/// <summary>
/// 引数を埋め込む CodeFix のタイトル文言を、リソースから解決する。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Microsoft.CodeAnalysis.CodeActions.CodeAction"/> に渡すタイトルは <see cref="string"/> なので、生成した ResX の
/// プロパティ (<c>Messages.CodeFix…Title</c>) に <see cref="string.Format(System.IFormatProvider, string, object[])"/>
/// を掛けたくなるが、それには書式プロバイダーとして <c>CultureInfo.CurrentCulture</c> を渡す必要があり
/// RS1035 (アナライザーは文化に依存する文言を <see cref="LocalizableResourceString"/> で扱うべき) に触れる。
/// </para>
/// <para>
/// <see cref="LocalizableResourceString"/> は書式引数を受け取るコンストラクターを持ち、<c>ToString()</c> で
/// 現在の UI カルチャのリソースを引いて整形するので、文化の指定を自前で行わずに同じことができる。
/// 診断の文言 (<see cref="Analyzers.DiagnosticDescriptors"/>) と同じ仕組みに乗る形にもなる。
/// </para>
/// </remarks>
internal static class CodeFixTitles
{
    /// <summary>
    /// <paramref name="resourceName"/> のリソースを <paramref name="formatArguments"/> で整形した文言を返す。
    /// </summary>
    /// <remarks>
    /// <see cref="LocalizableString.ToString(System.IFormatProvider)"/> に <c>null</c> を渡すのは意図的である。
    /// <see cref="LocalizableResourceString"/> はこの引数を「どのカルチャのリソースを引くか」の指定として使い、
    /// <c>null</c> なら現在の UI カルチャ (= IDE の表示言語) にフォールバックする。これは診断の文言と同じ挙動で、
    /// ここで求めているものでもある。<c>CultureInfo.CurrentCulture</c> を渡すのは RS1035 で禁じられている。
    /// </remarks>
    public static string Format(
        string resourceName,
        params string[] formatArguments)
    {
        return new LocalizableResourceString(
            resourceName,
            Messages.ResourceManager,
            typeof(Messages),
            formatArguments).ToString(null);
    }
}
