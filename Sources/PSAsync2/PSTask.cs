using System;
using System.Runtime.CompilerServices;

using JetBrains.Annotations;

namespace PSAsync2;

#pragma warning disable CA1815

[AsyncMethodBuilder(typeof(PSTaskMethodBuilder))]
public readonly struct PSTask
{
    // 完了済みの状態は不変 (IsCompleted は true 固定、継続は保持しない) なので、単一インスタンスを
    // 共有しても安全。OnCompleted は継続を即実行するだけで状態を書き換えない。
    private static readonly PSTaskState<VoidResult> CompletedState = CreateCompletedState();

    internal PSTask(
        PSTaskState<VoidResult> state)
    {
        ArgumentNullException.ThrowIfNull(state);

        this.State = state;
    }

    /// <summary>
    /// 既に完了した <see cref="PSTask"/>。値を返さず追加の待機もない既定の非同期メソッド
    /// (基底クラスの未オーバーライドな <c>*Async</c> など) の戻り値として使える。
    /// </summary>
    public static PSTask CompletedTask => new(CompletedState);

    internal PSTaskState<VoidResult> State { get; }

    [PublicAPI]
    public bool IsCompleted => this.State.IsCompleted;

    public PSTaskAwaiter GetAwaiter()
    {
        return new(this.State);
    }

    internal void SetCompleted()
    {
        this.State.SetResult(default);
    }

    internal void SetException(Exception exception)
    {
        this.State.SetException(exception);
    }

    private static PSTaskState<VoidResult> CreateCompletedState()
    {
        var state = new PSTaskState<VoidResult>();
        state.SetResult(default);
        return state;
    }
}
