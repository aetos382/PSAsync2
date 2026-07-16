using System;
using System.Threading;

namespace PSAsync2;

public static class AsyncMethodRunner
{
    public static void RunAsyncMethod(
        Func<CancellationToken, PSTask> method)
    {
        ArgumentNullException.ThrowIfNull(method);
    }
}
