using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2;

/// <summary>
/// ワーカースレッドの真っ只中から、<c>WriteObject</c> などの出力 API を安全に呼ぶための拡張。
/// </summary>
/// <remarks>
/// <para>
/// <c>await</c> の継続経由でメインスレッドに戻ってから同期 <c>WriteObject</c> を呼ぶ「素朴なケース」は、
/// メインスレッドへの継続戻し (元スレッド保証) でそのまま安全に動くため、これらの API は要らない。
/// これらが要るのは <b>await の継続ではなく、ワーカースレッドの真っ只中から出力したいケース</b>
/// (例: 複数ワーカーを立てて並行に進捗を実況する) である。
/// </para>
/// <para>
/// 各メソッドは cmdlet 寿命の <see cref="AsyncOperationContext"/> から現在アクティブなポンプを引き、
/// <see cref="PSTaskPump.PostAsync"/> で出力アクションをメインスレッドへ渡してその完了を待つ。
/// ポンプが動いていない (フェーズ外) 場合は <see cref="InvalidOperationException"/> を投げる。
/// </para>
/// </remarks>
public static class CmdletOutputExtensions
{
    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteObject(object)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="value">出力するオブジェクト。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteObjectAsync(
        this Cmdlet cmdlet,
        object? value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return PostToPump(cmdlet, () => cmdlet.WriteObject(value), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteObject(object, bool)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="value">出力するオブジェクト。</param>
    /// <param name="enumerateCollection">コレクションを列挙して出力するか。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteObjectAsync(
        this Cmdlet cmdlet,
        object? value,
        bool enumerateCollection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return PostToPump(cmdlet, () => cmdlet.WriteObject(value, enumerateCollection), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteProgress(ProgressRecord)"/> を実行し、その完了を待つ。
    /// 並行ワーカーからの進捗実況の主用途。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="progressRecord">進捗レコード。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteProgressAsync(
        this Cmdlet cmdlet,
        ProgressRecord progressRecord,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(progressRecord);

        return PostToPump(cmdlet, () => cmdlet.WriteProgress(progressRecord), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteWarning(string)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="message">警告メッセージ。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteWarningAsync(
        this Cmdlet cmdlet,
        string message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return PostToPump(cmdlet, () => cmdlet.WriteWarning(message), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteVerbose(string)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="message">詳細メッセージ。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteVerboseAsync(
        this Cmdlet cmdlet,
        string message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return PostToPump(cmdlet, () => cmdlet.WriteVerbose(message), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteDebug(string)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="message">デバッグメッセージ。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteDebugAsync(
        this Cmdlet cmdlet,
        string message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return PostToPump(cmdlet, () => cmdlet.WriteDebug(message), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteError(ErrorRecord)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="errorRecord">エラーレコード。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteErrorAsync(
        this Cmdlet cmdlet,
        ErrorRecord errorRecord,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(errorRecord);

        return PostToPump(cmdlet, () => cmdlet.WriteError(errorRecord), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteInformation(InformationRecord)"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="informationRecord">情報レコード。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteInformationAsync(
        this Cmdlet cmdlet,
        InformationRecord informationRecord,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(informationRecord);

        return PostToPump(cmdlet, () => cmdlet.WriteInformation(informationRecord), cancellationToken);
    }

    /// <summary>
    /// メインスレッドで <see cref="Cmdlet.WriteInformation(object, string[])"/> を実行し、その完了を待つ。
    /// </summary>
    /// <param name="cmdlet">出力元の cmdlet。</param>
    /// <param name="messageData">情報ストリームに書き込むデータ。</param>
    /// <param name="tags">情報レコードに付与するタグの配列。</param>
    /// <param name="cancellationToken">出力をキャンセルするトークン。</param>
    public static Task WriteInformationAsync(
        this Cmdlet cmdlet,
        object? messageData,
        string[] tags,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(tags);

        return PostToPump(cmdlet, () => cmdlet.WriteInformation(messageData, tags), cancellationToken);
    }

    /// <summary>
    /// <paramref name="owner"/> に紐づく現在アクティブなポンプへ <paramref name="action"/> を渡し、
    /// その完了を待つタスクを返す。ポンプが動いていなければ <see cref="InvalidOperationException"/> を投げる。
    /// </summary>
    private static Task PostToPump(
        object owner,
        Action action,
        CancellationToken cancellationToken)
    {
        if (!AsyncOperationContext.TryGet(owner, out var context) || !context.TryGetActivePump(out var pump))
        {
            throw new InvalidOperationException(
                "非同期の出力 API は RunAsyncMethod の実行中 (ポンプが動作中) にのみ呼び出せます。");
        }

        return pump.PostAsync(action, cancellationToken);
    }
}
