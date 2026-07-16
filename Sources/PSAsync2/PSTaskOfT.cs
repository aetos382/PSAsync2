using System.Runtime.CompilerServices;

namespace PSAsync2;

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder<>))]
public readonly struct PSTask<T>
{
    public PSTaskAwaiter<T> GetAwaiter()
    {
        return new();
    }
}
