param([Parameter(Mandatory)][string]$ResultsDirectory)
$ErrorActionPreference = 'Stop'
# Reports overall Backend coverage and the payment/cancellation rules targeted first by the unit suite.
$file = Get-ChildItem $ResultsDirectory -Recurse -Filter 'coverage.cobertura.xml' | Sort-Object LastWriteTime | Select-Object -Last 1
if (!$file) { throw 'No coverage report was produced.' }
[xml]$report = Get-Content -Raw $file.FullName
$root = $report.coverage
'Backend business assemblies: lines {0}/{1} ({2:P2}), branches {3}/{4} ({5:P2})' -f `
    $root.'lines-covered', $root.'lines-valid', [double]$root.'line-rate', $root.'branches-covered', $root.'branches-valid', [double]$root.'branch-rate'
$targets = 'OrderCancellationPolicy', 'OverdueFeeCalculator', 'PaymentOutcomeRules', 'PaymentSessionRules', 'PaymentGatewayStatusRules'
$lines = @{}; $branches = @{}
foreach ($class in $report.SelectNodes('//class')) {
    $name = ($class.name -split '\.')[-1] -replace '/.*$', ''
    if ($name -notin $targets) { continue }
    foreach ($line in $class.lines.line) {
        $key = "$($class.filename):$($line.number)"
        $lines[$key] = [Math]::Max([int]$lines[$key], [int]$line.hits)
        if ($line.'condition-coverage' -match '\((\d+)/(\d+)\)') { $branches[$key] = @([int]$Matches[1], [int]$Matches[2]) }
    }
}
if ($lines.Count -eq 0) { throw 'Target payment and cancellation classes were not found in the report.' }
$coveredLines = @($lines.Values | Where-Object { $_ -gt 0 }).Count
$coveredBranches = ($branches.Values | ForEach-Object { $_[0] } | Measure-Object -Sum).Sum
$validBranches = ($branches.Values | ForEach-Object { $_[1] } | Measure-Object -Sum).Sum
'Payment and cancellation rules: lines {0}/{1} ({2:P2}), branches {3}/{4} ({5:P2})' -f `
    $coveredLines, $lines.Count, ($coveredLines / $lines.Count), $coveredBranches, $validBranches, ($coveredBranches / [Math]::Max(1, $validBranches))
