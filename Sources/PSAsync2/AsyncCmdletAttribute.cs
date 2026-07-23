using System;
using System.Management.Automation;

namespace PSAsync2;

/// <summary>
/// この <see cref="Cmdlet"/> の同期フェーズ (<c>BeginProcessing</c> / <c>ProcessRecord</c> /
/// <c>EndProcessing</c>) から、対応する <c>*Async</c> メソッドへの
/// <see cref="CmdletExtensions.RunAsyncMethod(Cmdlet, System.Func{System.Threading.CancellationToken, PSTask}, System.Threading.CancellationToken)"/>
/// 配線を Source Generator に生成させる、マーカー属性。
/// </summary>
/// <remarks>
/// <para>
/// この属性を付けた <c>partial</c> cmdlet に対して、Source Generator が同期フェーズの配線を生成する。
/// 属性の付与は<b>必須ではない</b> — <see cref="CmdletExtensions.RunAsyncMethod(Cmdlet, System.Func{System.Threading.CancellationToken, PSTask}, System.Threading.CancellationToken)"/>
/// を直接呼ぶルート (継承も属性も強いない、という設計目標) は従来どおり動作し、その場合 Generator は関与しない。
/// </para>
/// <para>
/// 属性を付ける場合、対象クラスは <c>partial</c> でなければならず、少なくとも 1 つの非同期フェーズを
/// 定義している必要がある (Analyzer が検証する)。
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AsyncCmdletAttribute :
    Attribute;
