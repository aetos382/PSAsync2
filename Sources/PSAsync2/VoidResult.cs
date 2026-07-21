namespace PSAsync2;

/// <summary>
/// 値を返さない <see cref="PSTask"/> のための、意味を持たない結果型。
/// <see cref="PSTaskState{T}"/> をジェネリック・非ジェネリック双方で共有するためのプレースホルダー。
/// </summary>
internal readonly struct VoidResult;
