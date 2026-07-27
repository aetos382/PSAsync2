using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace PSAsync2.Analyzers;

/// <summary>
/// 要素の値で等価比較できる不変配列。インクリメンタルジェネレーター
/// (<see cref="AsyncCmdletGenerator"/>) のパイプラインを流れるモデルの一部として使う。
/// </summary>
/// <remarks>
/// <see cref="ImmutableArray{T}"/> の等価性は<b>内部配列の参照</b>で決まるため、内容が同じでも別インスタンスなら
/// 不一致になる。それをそのままモデルに含めると、実質何も変わっていない編集でもキャッシュが毎回ミスして
/// 生成が走り直す。要素ごとの比較に置き換えることでキャッシュが効くようにする。
/// </remarks>
/// <typeparam name="T">要素の型。</typeparam>
internal readonly struct EquatableArray<T> :
    IEquatable<EquatableArray<T>>,
    IReadOnlyList<T>
    where T : IEquatable<T>
{
    private readonly ImmutableArray<T> _values;

    /// <summary>
    /// <paramref name="values"/> をラップする。
    /// </summary>
    public EquatableArray(
        ImmutableArray<T> values)
    {
        this._values = values;
    }

    /// <inheritdoc />
    public int Count =>
        this._values.IsDefault ? 0 : this._values.Length;

    /// <inheritdoc />
    public T this[int index] =>
        this._values[index];

    /// <inheritdoc />
    public bool Equals(
        EquatableArray<T> other)
    {
        if (this.Count != other.Count)
        {
            return false;
        }

        for (var i = 0; i < this.Count; ++i)
        {
            if (!EqualityComparer<T>.Default.Equals(this[i], other[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(
        object? obj)
    {
        return obj is EquatableArray<T> other && this.Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = 17;

        for (var i = 0; i < this.Count; ++i)
        {
            hash = (hash * 31) + (this[i]?.GetHashCode() ?? 0);
        }

        return hash;
    }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator()
    {
        if (this._values.IsDefault)
        {
            yield break;
        }

        foreach (var value in this._values)
        {
            yield return value;
        }
    }

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator()
    {
        return this.GetEnumerator();
    }
}
