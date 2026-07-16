using System.Management.Automation.Provider;

namespace PSAsync2.SampleModule;

[CmdletProvider("Test", ProviderCapabilities.None)]
public sealed class TestProvider :
    CmdletProvider
{
}
