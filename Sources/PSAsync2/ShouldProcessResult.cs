using System;
using System.Management.Automation;

namespace PSAsync2;

/// <summary>
/// <see cref="CmdletOutputExtensions.ShouldProcessAsync(Cmdlet, string, string, string, System.Threading.CancellationToken)"/>
/// の結果。<see cref="Cmdlet.ShouldProcess(string, string, string, out ShouldProcessReason)"/> が返す
/// 真偽値と <see cref="System.Management.Automation.ShouldProcessReason"/> をまとめて保持する。
/// </summary>
/// <remarks>
/// <para>
/// 同期版は <c>out ShouldProcessReason</c> で理由を返すが、<c>async</c> メソッドのラムダは
/// <c>out</c> 引数を捕捉できない。そこで戻り値をこの型に束ねて返す。
/// <c>if (await cmdlet.ShouldProcessAsync(...))</c> のように真偽値として直接使えるよう、
/// <see cref="bool"/> への暗黙変換を持つ。
/// </para>
/// </remarks>
public readonly struct ShouldProcessResult :
    IEquatable<ShouldProcessResult>
{
    /// <param name="shouldProcess">操作を続行すべきか。</param>
    /// <param name="reason">続行可否の理由。</param>
    public ShouldProcessResult(
        bool shouldProcess,
        ShouldProcessReason reason)
    {
        this.ShouldProcess = shouldProcess;
        this.Reason = reason;
    }

    /// <summary>
    /// 操作を続行すべきなら <c>true</c>。<see cref="Cmdlet.ShouldProcess(string, string, string, out ShouldProcessReason)"/>
    /// の戻り値に対応する。
    /// </summary>
    public bool ShouldProcess { get; }

    /// <summary>
    /// 続行可否の理由。<c>-WhatIf</c> により拒否された場合は <see cref="ShouldProcessReason.WhatIf"/> になる。
    /// </summary>
    public ShouldProcessReason Reason { get; }

    /// <summary>
    /// <see cref="ShouldProcess"/> をそのまま真偽値として取り出す。
    /// </summary>
    /// <param name="result">変換元の結果。</param>
    public static implicit operator bool(
        ShouldProcessResult result)
    {
        return result.ShouldProcess;
    }

    /// <summary>
    /// <see cref="op_Implicit(ShouldProcessResult)"/> の代替となる名前付きメソッド。
    /// </summary>
    /// <returns><see cref="ShouldProcess"/> の値。</returns>
    public bool ToBoolean()
    {
        return this.ShouldProcess;
    }

    /// <inheritdoc />
    public bool Equals(
        ShouldProcessResult other)
    {
        return this.ShouldProcess == other.ShouldProcess && this.Reason == other.Reason;
    }

    /// <inheritdoc />
    public override bool Equals(
        object? obj)
    {
        return obj is ShouldProcessResult other && this.Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return (this.ShouldProcess.GetHashCode() * 397) ^ (int)this.Reason;
    }

    /// <summary>
    /// 2 つの <see cref="ShouldProcessResult"/> が等しいか判定する。
    /// </summary>
    public static bool operator ==(
        ShouldProcessResult left,
        ShouldProcessResult right)
    {
        return left.Equals(right);
    }

    /// <summary>
    /// 2 つの <see cref="ShouldProcessResult"/> が等しくないか判定する。
    /// </summary>
    public static bool operator !=(
        ShouldProcessResult left,
        ShouldProcessResult right)
    {
        return !left.Equals(right);
    }
}
