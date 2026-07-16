using System.Runtime.CompilerServices;

namespace PSAsync2;

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder<>))]
public readonly struct PSTask<T>
{
}
