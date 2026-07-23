using System;
using System.Management.Automation.Provider;

namespace PSAsync2;

/// <summary>
/// この <see cref="CmdletProvider"/> の同期メンバから、対応する <c>*Async</c> メソッドへの
/// <see cref="CmdletExtensions"/> の <c>RunAsyncMethod</c> 配線を Source Generator に生成させる、マーカー属性。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AsyncCmdletAttribute"/> の <see cref="CmdletProvider"/> 版。付けた <c>partial</c> プロバイダーに
/// 対して Source Generator が配線を生成する。属性の付与は<b>必須ではなく</b>、静的メソッド直呼びのルートも残る。
/// </para>
/// <para>
/// <see cref="CmdletProvider"/> は <c>PipelineStopToken</c> を持たないため、非同期実行のキャンセルには
/// <c>StopProcessing</c> のオーバーライドが必須になる (Analyzer が検証する)。
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AsyncCmdletProviderAttribute :
    Attribute;
