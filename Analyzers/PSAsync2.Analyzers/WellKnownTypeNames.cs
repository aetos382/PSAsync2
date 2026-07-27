namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 の Roslyn コンポーネントがメタデータ名で解決する型の名前を集約する。
/// </summary>
internal static class WellKnownTypeNames
{
    /// <summary>非ジェネリックの <c>PSAsync2.PSTask</c>。</summary>
    public const string PSTask = "PSAsync2.PSTask";

    /// <summary>ジェネリックの <c>PSAsync2.PSTask&lt;T&gt;</c>。</summary>
    public const string PSTaskOfT = "PSAsync2.PSTask`1";

    /// <summary><c>System.Threading.CancellationToken</c>。非同期フェーズの唯一の引数の型。</summary>
    public const string CancellationToken = "System.Threading.CancellationToken";

    /// <summary><c>System.Management.Automation.Cmdlet</c>。</summary>
    public const string Cmdlet = "System.Management.Automation.Cmdlet";

    /// <summary><c>System.Management.Automation.Provider.CmdletProvider</c>。</summary>
    public const string CmdletProvider = "System.Management.Automation.Provider.CmdletProvider";

    /// <summary>非同期メソッドのエントリポイント <c>PSAsync2.AsyncMethodRunner</c>。</summary>
    public const string AsyncMethodRunner = "PSAsync2.AsyncMethodRunner";

    /// <summary>糖衣拡張メソッドを提供する <c>PSAsync2.CmdletExtensions</c>。</summary>
    public const string CmdletExtensions = "PSAsync2.CmdletExtensions";

    /// <summary>Source Generator の起動条件となるマーカー属性 <c>PSAsync2.AsyncCmdletAttribute</c>。</summary>
    public const string AsyncCmdletAttribute = "PSAsync2.AsyncCmdletAttribute";

    /// <summary>プロバイダー向けの Source Generator の起動条件となるマーカー属性 <c>PSAsync2.AsyncCmdletProviderAttribute</c>。</summary>
    public const string AsyncCmdletProviderAttribute = "PSAsync2.AsyncCmdletProviderAttribute";

    /// <summary>オプションの <c>Cmdlet</c> 基底クラス <c>PSAsync2.AsyncCmdlet</c>。</summary>
    public const string AsyncCmdlet = "PSAsync2.AsyncCmdlet";

    /// <summary>オプションの <c>PSCmdlet</c> 基底クラス <c>PSAsync2.AsyncPSCmdlet</c>。</summary>
    public const string AsyncPSCmdlet = "PSAsync2.AsyncPSCmdlet";

    /// <summary><c>Cmdlet</c> がパイプライン停止トークンを公開するプロパティ名。層 1 の機能検出に使う。</summary>
    public const string PipelineStopToken = "PipelineStopToken";

    /// <summary>非同期メソッドを起動する糖衣・静的メソッド名。</summary>
    public const string RunAsyncMethod = "RunAsyncMethod";

    /// <summary>停止を非同期メソッドへ波及させるメソッド名。</summary>
    public const string StopAsyncMethods = "StopAsyncMethods";

    /// <summary>PowerShell のパイプライン停止フック名。</summary>
    public const string StopProcessing = "StopProcessing";

    /// <summary>同期フェーズ <c>BeginProcessing</c> のメソッド名。</summary>
    public const string BeginProcessing = "BeginProcessing";

    /// <summary>同期フェーズ <c>ProcessRecord</c> のメソッド名。</summary>
    public const string ProcessRecord = "ProcessRecord";

    /// <summary>同期フェーズ <c>EndProcessing</c> のメソッド名。</summary>
    public const string EndProcessing = "EndProcessing";

    /// <summary><c>BeginProcessing</c> の非同期版メソッド名。</summary>
    public const string BeginProcessingAsync = "BeginProcessingAsync";

    /// <summary><c>ProcessRecord</c> の非同期版メソッド名。</summary>
    public const string ProcessRecordAsync = "ProcessRecordAsync";

    /// <summary><c>EndProcessing</c> の非同期版メソッド名。</summary>
    public const string EndProcessingAsync = "EndProcessingAsync";

    /// <summary><c>System.Runtime.CompilerServices.ConfigureAwaitOptions</c> を受けるものも含む <c>ConfigureAwait</c> メソッド名。</summary>
    public const string ConfigureAwait = "ConfigureAwait";

    /// <summary><c>ConfigureAwait(ConfigureAwaitOptions)</c> の引数型 <c>System.Threading.Tasks.ConfigureAwaitOptions</c>。</summary>
    public const string ConfigureAwaitOptions = "System.Threading.Tasks.ConfigureAwaitOptions";

    /// <summary><c>System.Threading.Tasks.Task</c>。<c>ConfigureAwait</c> の宣言型の判定に使う。</summary>
    public const string Task = "System.Threading.Tasks.Task";

    /// <summary><c>System.Threading.Tasks.Task&lt;T&gt;</c>。</summary>
    public const string TaskOfT = "System.Threading.Tasks.Task`1";

    /// <summary><c>System.Threading.Tasks.ValueTask</c>。</summary>
    public const string ValueTask = "System.Threading.Tasks.ValueTask";

    /// <summary><c>System.Threading.Tasks.ValueTask&lt;T&gt;</c>。</summary>
    public const string ValueTaskOfT = "System.Threading.Tasks.ValueTask`1";
}
