# Lists the slowest tests and classes of a test run from its TRX report (see docs/testing.md).
# Without a path it reads the last report iPath.Api.Tests wrote.
param(
    [string]$Report = (Join-Path $PSScriptRoot 'iPath.Api.Tests\bin\Debug\net10.0\TestResults\iPath.Api.Tests.trx'),
    [int]$Top = 30
)

$xml = [xml](Get-Content -LiteralPath $Report -Raw)
$ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
$ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')

$tests = $xml.SelectNodes('//t:UnitTestResult', $ns) | ForEach-Object {
    $name = $_.testName -replace '\(.*$', ''
    [pscustomobject]@{
        Class   = $name -replace '\.[^.]+$', ''
        Test    = $_.testName
        Seconds = [math]::Round([timespan]::Parse($_.duration).TotalSeconds, 1)
        Outcome = $_.outcome
    }
}

"Tests: $($tests.Count); sum of test durations: $([math]::Round(($tests | Measure-Object Seconds -Sum).Sum / 60, 1)) min (tests run in parallel, so this is more than the wall time; fixture start-up is not in a test's duration)"
''
"Slowest $Top classes (sum of their tests' durations):"
$tests | Group-Object Class | ForEach-Object {
    [pscustomobject]@{ Seconds = [math]::Round(($_.Group | Measure-Object Seconds -Sum).Sum, 1); Tests = $_.Count; Class = $_.Name }
} | Sort-Object Seconds -Descending | Select-Object -First $Top | Format-Table -AutoSize
"Slowest $Top tests:"
$tests | Sort-Object Seconds -Descending | Select-Object -First $Top | Format-Table Seconds, Test -AutoSize -Wrap
