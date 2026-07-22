using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace PSAsync2;

/// <summary>
/// <see cref="AsyncCmdlet"/> / <see cref="AsyncPSCmdlet"/> の派生型が、どのフェーズの <c>*Async</c> メソッドを
/// オーバーライドしているかの判定結果。オーバーライドされていないフェーズにメッセージポンプを立てないための材料。
/// </summary>
/// <remarks>
/// 判定はリフレクションで行うが結果は不変なので、派生型ごとに一度だけ算出して
/// <see cref="ConcurrentDictionary{TKey, TValue}"/> にキャッシュする。
/// </remarks>
internal sealed class AsyncCmdletOverrides
{
    private static readonly ConcurrentDictionary<Type, AsyncCmdletOverrides> Cache = new();

    private const BindingFlags Flags =
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private AsyncCmdletOverrides(
        bool beginProcessing,
        bool processRecord,
        bool endProcessing)
    {
        this.BeginProcessing = beginProcessing;
        this.ProcessRecord = processRecord;
        this.EndProcessing = endProcessing;
    }

    /// <summary><c>BeginProcessingAsync</c> がオーバーライドされているか。</summary>
    public bool BeginProcessing { get; }

    /// <summary><c>ProcessRecordAsync</c> がオーバーライドされているか。</summary>
    public bool ProcessRecord { get; }

    /// <summary><c>EndProcessingAsync</c> がオーバーライドされているか。</summary>
    public bool EndProcessing { get; }

    /// <summary>
    /// <paramref name="cmdletType"/> のオーバーライド状況を取得する (キャッシュ済みなら再利用する)。
    /// </summary>
    public static AsyncCmdletOverrides For(
        Type cmdletType)
    {
        ArgumentNullException.ThrowIfNull(cmdletType);

        return Cache.GetOrAdd(cmdletType, static type => new AsyncCmdletOverrides(
            IsOverridden(type, "BeginProcessingAsync"),
            IsOverridden(type, "ProcessRecordAsync"),
            IsOverridden(type, "EndProcessingAsync")));
    }

    /// <summary>
    /// <paramref name="cmdletType"/> で <paramref name="methodName"/> が、この基底クラスの既定実装より
    /// 下位の型で宣言され直しているか (= オーバーライドされているか) を判定する。
    /// </summary>
    private static bool IsOverridden(
        Type cmdletType,
        string methodName)
    {
        var method = cmdletType.GetMethod(methodName, Flags);

        // 既定実装は AsyncCmdlet / AsyncPSCmdlet が宣言している。派生型がオーバーライドすると
        // 実際に呼ばれる実装の DeclaringType がその派生型側になるため、宣言型が基底クラスでなければ
        // オーバーライドされていると判定できる。
        return method?.DeclaringType is { } declaringType &&
               declaringType != typeof(AsyncCmdlet) &&
               declaringType != typeof(AsyncPSCmdlet);
    }
}
