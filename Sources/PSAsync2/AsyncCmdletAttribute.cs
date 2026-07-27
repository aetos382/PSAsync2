using System;
using System.Management.Automation;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// この <see cref="Cmdlet"/> の同期フェーズ (<c>BeginProcessing</c> / <c>ProcessRecord</c> /
/// <c>EndProcessing</c>) から、対応する <c>*Async</c> メソッドへの
/// <see cref="CmdletExtensions.RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
/// 呼び出しを Source Generator に生成させる、マーカー属性。
/// </summary>
/// <remarks>
/// <para>
/// この属性を付けた <c>partial</c> cmdlet に対して、Source Generator が同期フェーズのオーバーライドを生成する。
/// 属性の付与は<b>必須ではない</b> — <see cref="CmdletExtensions.RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
/// を直接呼ぶルート (継承も属性も強いない、という設計目標) は従来どおり動作し、その場合 Generator は関与しない。
/// </para>
/// <para>
/// 属性を付ける場合、以下の条件を満たす必要がある。いずれも満たさないと Generator は何も生成せず、
/// 非同期フェーズメソッドはどこからも呼び出されない。条件は Analyzer が検証し、括弧内の診断で報告する。
/// </para>
/// <list type="bullet">
/// <item>
/// 対象クラスが <c>partial</c> であること。入れ子型の場合、生成ファイルは外側の型も開き直すため
/// <b>外側のすべての型も <c>partial</c></b> でなければならない (PSA1007)。
/// </item>
/// <item>
/// 対象クラス (と外側のすべての型) が<b>ジェネリックでない</b>こと。PowerShell はインスタンス化できる型からしか
/// cmdlet を探索しないため、開いたジェネリック型は cmdlet になれない (PSA1008)。
/// </item>
/// <item>
/// 対象クラスが <see cref="Cmdlet"/> を継承していること (PSA1011)。
/// </item>
/// <item>
/// <c>CancellationToken</c> を 1 つ受け取って <see cref="PSTask"/> を返す非同期フェーズメソッドを
/// 少なくとも 1 つ定義していること (PSA1010)。名前が一致するのにシグネチャが違う場合は PSA1009 が報告する。
/// </item>
/// </list>
/// <para>
/// <c>BeginProcessingAsync</c> / <c>ProcessRecordAsync</c> / <c>EndProcessingAsync</c> という名前は、
/// この属性を付けた型において PSAsync2 が<b>予約している</b>。別の用途でこれらの名前を使うことはできず、
/// <c>PSTask {Phase}Async(CancellationToken)</c> 以外の形は PSA1009 で報告される (名前を変えれば干渉しない)。
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AsyncCmdletAttribute :
    Attribute;
