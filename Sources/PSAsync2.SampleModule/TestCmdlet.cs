using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.SampleModule;

[Cmdlet(VerbsDiagnostic.Test, "Cmdlet")]
public sealed class TestCmdlet : Cmdlet
{
    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        Task.Run(async () => await ProcessRecordAsync(default)).Wait();
    }

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.Zero);
        await Task.Delay(TimeSpan.Zero);
        await Task.Delay(TimeSpan.Zero);
    }
}
