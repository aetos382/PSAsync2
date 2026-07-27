using System;
using System.Management.Automation.Provider;

namespace PSAsync2;

/// <summary>
/// この <see cref="CmdletProvider"/> の同期メンバから、対応する <c>*Async</c> メソッドへの
/// <see cref="CmdletExtensions"/> の <c>RunAsyncMethod</c> の呼び出しを Source Generator に生成させる、マーカー属性。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AsyncCmdletAttribute"/> の <see cref="CmdletProvider"/> 版。付けた <c>partial</c> プロバイダーに
/// 対して Source Generator がコードを生成する。属性の付与は<b>必須ではなく</b>、静的メソッド直呼びのルートも残る。
/// </para>
/// <para>
/// <see cref="CmdletProvider"/> は <c>PipelineStopToken</c> を持たないため、非同期実行のキャンセルには
/// <c>StopProcessing</c> のオーバーライドが必須になる (PSA1003 が検証する)。この属性が生成するのはその
/// <c>StopProcessing</c> のオーバーライド<b>だけ</b>で、フェーズフック (<c>GetItem</c> など) は呼び出し位置も
/// シグネチャも一様でないため生成対象にしない (利用者が <c>RunAsyncMethod</c> を直接呼ぶ)。
/// </para>
/// <para>
/// 属性を付ける場合、以下の条件を満たす必要がある。いずれも満たさないと Generator は何も生成しない。
/// 条件は Analyzer が検証し、括弧内の診断で報告する。
/// </para>
/// <list type="bullet">
/// <item>
/// 対象クラスが <c>partial</c> であること。入れ子型の場合、生成ファイルは外側の型も開き直すため
/// <b>外側のすべての型も <c>partial</c></b> でなければならない (PSA1007)。
/// </item>
/// <item>
/// 対象クラス (と外側のすべての型) が<b>ジェネリックでない</b>こと。PowerShell はインスタンス化できる型からしか
/// プロバイダーを探索しないため、開いたジェネリック型はプロバイダーになれない (PSA1008)。
/// </item>
/// <item>
/// 対象クラスが <see cref="CmdletProvider"/> を継承していること (PSA1011)。
/// </item>
/// </list>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AsyncCmdletProviderAttribute :
    Attribute;
