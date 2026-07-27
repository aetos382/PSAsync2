; Unshipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
PSA1001 | Reliability | Warning | AsyncCmdletAnalyzer, Cmdlet using RunAsyncMethod does not wire up StopProcessing
PSA1002 | Reliability | Warning | AsyncCmdletAnalyzer, StopProcessing does not call StopAsyncMethods
PSA1003 | Reliability | Warning | AsyncCmdletAnalyzer, CmdletProvider using RunAsyncMethod must override StopProcessing
PSA1004 | Usage | Info | AsyncCmdletAnalyzer, Redundant ConfigureAwait in a PSTask-returning function
PSA1005 | Usage | Info | AsyncCmdletAnalyzer, Async base class is inherited but no async phase is overridden
PSA1006 | Reliability | Warning | AsyncCmdletAnalyzer, Async phase method is declared but never wired up
PSA1007 | Reliability | Warning | AsyncCmdletAnalyzer, Type marked for async wiring is not partial
PSA1008 | Reliability | Warning | AsyncCmdletAnalyzer, Type marked for async wiring is generic
PSA1009 | Reliability | Warning | AsyncCmdletAnalyzer, Async phase method has an unrecognized signature
PSA1010 | Usage | Warning | AsyncCmdletAnalyzer, [AsyncCmdlet] declares no recognized async phase method
PSA1011 | Usage | Warning | AsyncCmdletAnalyzer, Marker attribute applied to a type that is not a Cmdlet or CmdletProvider
PSA1012 | Usage | Hidden | AsyncCmdletAnalyzer, Phase is not made asynchronous
