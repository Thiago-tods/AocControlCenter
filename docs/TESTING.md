# Testing and test diagnostics

All automated tests use fakes. They never write to a monitor or change the display configuration. The opt-in physical tests (`AOC_HARDWARE_TESTS`, `AOC_PHYSICAL_DISPLAY_TESTS`, `AOC_HARDWARE_CONTRAST_TEST`) are not part of a normal run.

## Run the tests

```powershell
dotnet test
```

## Run the App tests with a TRX log

A TRX file records every test with its outcome, duration, error message and stack trace, so a failure can be examined after the console output is gone.

```powershell
dotnet test tests\AocControlCenter.App.Tests --logger "trx;LogFileName=AocControlCenter.App.Tests.trx" --results-directory TestResults
```

The file is written to `TestResults\AocControlCenter.App.Tests.trx` under the folder you ran the command from (the repository root in the example). The console prints a `Results File:` line with the full path. `TestResults/` and `*.trx` are ignored by `.gitignore`. The same pattern works for `tests\AocControlCenter.Core.Tests` and `tests\AocControlCenter.Hardware.Tests`; use a different file name for each project.

The CI workflow (`.github/workflows/ci.yml`) does the same for every test project and writes `TestResults/<project>.trx` on the runner. CI does not upload the files anywhere.

## Inspect failures

List the failed tests with their messages:

```powershell
[xml]$trx = Get-Content TestResults\AocControlCenter.App.Tests.trx
$ns = New-Object Xml.XmlNamespaceManager $trx.NameTable
$ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')

# Totals
$trx.TestRun.ResultSummary.Counters

# Failed tests: name, duration, message
$trx.SelectNodes("//t:UnitTestResult[@outcome='Failed']", $ns) |
  ForEach-Object { [pscustomobject]@{ Test = $_.testName; Duration = $_.duration; Message = $_.Output.ErrorInfo.Message } }

# Stack trace of the first failure
($trx.SelectNodes("//t:UnitTestResult[@outcome='Failed']", $ns) | Select-Object -First 1).Output.ErrorInfo.StackTrace
```

For a passing run the failed-test query prints nothing. `outcome` can also be `NotExecuted` (skipped). A new run overwrites a TRX file of the same name, so copy the file of a failing run somewhere else before running the tests again.

Reports are local files; do not attach one to a public issue without checking that it holds no user name, machine name or local path.
