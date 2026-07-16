using System.Runtime.CompilerServices;

namespace PSAsync2;

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder))]
public readonly struct PSTask
{
    public PSTaskAwaiter GetAwaiter()
    {
        return new();
    }

    public void Wait()
    {
    }
}
