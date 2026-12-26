# Copyright (c) Erickson Lopez. MIT License.
# -----------------------------------------------------------------------------
# Automated Benchmark Regression Quality Gate
# Validates BenchmarkDotNet JSON reports against strict ecosystem invariants:
#   1. Heap Invariant (Zero-Allocation & Non-Zero Regression):
#      - Zero-alloc hot paths must capture MemoryDiagnoser and allocate 0 B.
#      - Non-zero baseline operations must not regress allocations > +MaxAllocRegressionPercent%.
#   2. Latency Threshold:
#      - Mean latency must not regress > +MaxLatencyRegressionPercent% AND > +MinAbsoluteLatencyRegressionNs ns vs baseline.json.
# -----------------------------------------------------------------------------

[CmdletBinding()]
param (
    [Parameter(Mandatory = $false)]
    [string]$ReportDir = "benchmarks/pr-results",

    [Parameter(Mandatory = $false)]
    [string]$BaselinePath = "benchmarks/results/baseline.json",

    [Parameter(Mandatory = $false)]
    [double]$MaxLatencyRegressionPercent = 5.0,

    [Parameter(Mandatory = $false)]
    [double]$MinAbsoluteLatencyRegressionNs = 3.0,

    [Parameter(Mandatory = $false)]
    [double]$MaxAllocRegressionPercent = 10.0,

    [Parameter(Mandatory = $false)]
    [string]$ZeroAllocPattern = "^(TenantId_(Create|TryCreate|Equality)|ContextAccessor_|EricksonLopez_|ZeroAlloc)",

    [Parameter(Mandatory = $false)]
    [switch]$FailOnMissingReports
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "============================================================" -ForegroundColor Magenta
Write-Host "  AUTOMATED BENCHMARK REGRESSION QUALITY GATE" -ForegroundColor Magenta
Write-Host "============================================================" -ForegroundColor Magenta
Write-Host "Report Directory            : $ReportDir"
Write-Host "Baseline File               : $BaselinePath"
Write-Host "Max Latency Regression      : +$MaxLatencyRegressionPercent% (noise floor: +$MinAbsoluteLatencyRegressionNs ns)"
Write-Host "Max Allocation Regression   : +$MaxAllocRegressionPercent%"
Write-Host "Zero-Allocation Pattern     : $ZeroAllocPattern"
Write-Host "============================================================`n"

function Get-PropValue($obj, [string]$propName, $defaultValue = $null) {
    if ($null -eq $obj) { return $defaultValue }
    if ($obj.PSObject.Properties[$propName]) {
        return $obj.$propName
    }
    return $defaultValue
}

# 1. Locate Report JSON Files
if (-not (Test-Path $ReportDir)) {
    if (-not $FailOnMissingReports -and (Test-Path "benchmarks/results")) {
        Write-Host "[INFO] ReportDir '$ReportDir' not found, falling back to 'benchmarks/results'." -ForegroundColor Cyan
        $ReportDir = "benchmarks/results"
    }
}

$reportFiles = @()
if (Test-Path $ReportDir) {
    $reportFiles = @(Get-ChildItem -Path $ReportDir -Filter "*report*.json" -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch "baseline\.json$" })
}

if ($reportFiles.Count -eq 0) {
    $msg = "No BenchmarkDotNet JSON reports (*report*.json) found in '$ReportDir'."
    if ($FailOnMissingReports) {
        Write-Host "::error::$msg"
        Write-Host "[FAIL] $msg" -ForegroundColor Red
        exit 1
    } else {
        Write-Host "::warning::$msg Skipping benchmark assertion (no reports generated)." -ForegroundColor Yellow
        exit 0
    }
}

Write-Host "[INFO] Found $($reportFiles.Count) benchmark report file(s)." -ForegroundColor Cyan

# 2. Parse Current Benchmark Results (deduplicated strictly by FullName)
$entriesByFullName = [ordered]@{}

foreach ($file in $reportFiles) {
    try {
        $json = Get-Content $file.FullName -Raw -Encoding utf8 | ConvertFrom-Json
        $benchList = Get-PropValue $json "Benchmarks"
        if ($null -eq $benchList) { continue }

        foreach ($b in $benchList) {
            $method = Get-PropValue $b "Method" (Get-PropValue $b "MethodTitle" "")
            if ([string]::IsNullOrWhiteSpace($method)) { continue }

            $typeName = Get-PropValue $b "Type" ""
            $defaultFullName = if (-not [string]::IsNullOrWhiteSpace($typeName)) { "$typeName.$method" } else { "$($file.BaseName).$method" }
            $fullName = Get-PropValue $b "FullName" $defaultFullName
            if ([string]::IsNullOrWhiteSpace($fullName)) { $fullName = $defaultFullName }

            $stats = Get-PropValue $b "Statistics"
            $mean = $null
            if ($null -ne $stats) {
                $mean = Get-PropValue $stats "Mean"
            }

            $memory = Get-PropValue $b "Memory"
            $allocBytes = $null
            if ($null -ne $memory) {
                $allocBytes = Get-PropValue $memory "BytesAllocatedPerOperation"
            }

            $entriesByFullName[$fullName] = [PSCustomObject]@{
                Method         = $method
                FullName       = $fullName
                MeanNs         = if ($null -ne $mean) { [double]$mean } else { $null }
                AllocatedBytes = if ($null -ne $allocBytes) { [int64]$allocBytes } else { $null }
                File           = $file.Name
            }
        }
    } catch {
        Write-Host "::warning::Failed to parse $($file.FullName): $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

$uniqueEntries = @($entriesByFullName.Values)
if ($uniqueEntries.Count -eq 0) {
    $emptyParseMsg = "Benchmark report file(s) existed in '$ReportDir', but 0 valid benchmark operations were parsed."
    Write-Host "::error::$emptyParseMsg"
    Write-Host "[FAIL] $emptyParseMsg" -ForegroundColor Red
    exit 1
}

Write-Host "[INFO] Parsed $($uniqueEntries.Count) distinct benchmark operation(s).`n" -ForegroundColor Cyan

# 3. Load Baseline if present
$baseline = @{}
$hasBaseline = $false

if (Test-Path $BaselinePath) {
    try {
        $baseJson = Get-Content $BaselinePath -Raw -Encoding utf8 | ConvertFrom-Json
        $baseZeroAllocPattern = Get-PropValue $baseJson "ZeroAllocPattern"
        if ($null -ne $baseZeroAllocPattern -and -not [string]::IsNullOrWhiteSpace($baseZeroAllocPattern) -and $baseZeroAllocPattern -notmatch '^\^\(Bind\|Map\|Tap') {
            $ZeroAllocPattern = "$ZeroAllocPattern|$baseZeroAllocPattern"
        }
        $baseBench = Get-PropValue $baseJson "Benchmarks"
        if ($null -ne $baseBench) {
            if ($baseBench -is [System.Collections.IDictionary] -or $baseBench -is [System.Management.Automation.PSCustomObject]) {
                foreach ($prop in $baseBench.PSObject.Properties) {
                    $bObj = $prop.Value
                    $baseline[$prop.Name] = [PSCustomObject]@{
                        MeanNs         = Get-PropValue $bObj "MeanNs" (Get-PropValue $bObj "Mean")
                        AllocatedBytes = Get-PropValue $bObj "AllocatedBytes"
                        ZeroAlloc      = Get-PropValue $bObj "ZeroAlloc"
                    }
                }
            } elseif ($baseBench -is [System.Collections.IEnumerable]) {
                foreach ($b in $baseBench) {
                    $m = Get-PropValue $b "Method" (Get-PropValue $b "MethodTitle" "")
                    $fn = Get-PropValue $b "FullName" $m
                    $stats = Get-PropValue $b "Statistics"
                    $mean = if ($null -ne $stats) { Get-PropValue $stats "Mean" } else { Get-PropValue $b "MeanNs" }
                    $mem = Get-PropValue $b "Memory"
                    $bytes = if ($null -ne $mem) { Get-PropValue $mem "BytesAllocatedPerOperation" } else { Get-PropValue $b "AllocatedBytes" }
                    $zeroAlloc = Get-PropValue $b "ZeroAlloc"

                    $record = [PSCustomObject]@{
                        MeanNs         = if ($null -ne $mean) { [double]$mean } else { $null }
                        AllocatedBytes = if ($null -ne $bytes) { [int64]$bytes } else { $null }
                        ZeroAlloc      = $zeroAlloc
                    }
                    if (-not [string]::IsNullOrWhiteSpace($fn)) { $baseline[$fn] = $record }
                    if (-not [string]::IsNullOrWhiteSpace($m) -and -not $baseline.ContainsKey($m)) { $baseline[$m] = $record }
                }
            }
            $hasBaseline = ($baseline.Keys.Count -gt 0)
        }
    } catch {
        Write-Host "::warning::Could not parse baseline file ${BaselinePath}: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

if ($hasBaseline) {
    Write-Host "[INFO] Loaded baseline with $($baseline.Keys.Count) benchmark records." -ForegroundColor Green
} else {
    Write-Host "[INFO] No baseline found at '$BaselinePath'. Latency regression comparison will be skipped (zero-allocation invariants are still enforced)." -ForegroundColor Yellow
}

# 4. Evaluate Invariants & Assertions
$violations = [System.Collections.Generic.List[string]]::new()
$evaluatedResults = [System.Collections.Generic.List[PSCustomObject]]::new()

$methodNameCounts = @{}
foreach ($e in $uniqueEntries) {
    if ($methodNameCounts.ContainsKey($e.Method)) {
        $methodNameCounts[$e.Method]++
    } else {
        $methodNameCounts[$e.Method] = 1
    }
}

foreach ($item in $uniqueEntries) {
    $methodName = $item.Method
    $displayLabel = if ($methodNameCounts[$methodName] -gt 1) { $item.FullName } else { $methodName }
    $allocBytes = $item.AllocatedBytes
    $meanNs = $item.MeanNs
    $baseRecord = if ($baseline.ContainsKey($item.FullName)) { $baseline[$item.FullName] } elseif ($baseline.ContainsKey($methodName)) { $baseline[$methodName] } else { $null }

    $isZeroAllocRequired = ($methodName -match $ZeroAllocPattern) -or
                           ($null -ne $baseRecord -and ($baseRecord.AllocatedBytes -eq 0 -or $baseRecord.ZeroAlloc -eq $true)) -or
                           ($methodName -match '(?i)(ZeroAlloc|Stackalloc|Span|TryFormat)')

    $status = "PASS"
    $details = ""

    # Rule 1: Heap Invariant (Zero-Allocation on Hot Path & Non-Zero Allocation Regression)
    if ($isZeroAllocRequired) {
        if ($null -eq $allocBytes) {
            $violMsg = "[FAIL] Zero-allocation invariant VIOLATED: Method '$displayLabel' is missing MemoryDiagnoser telemetry (Expected: 0 B)."
            $violations.Add($violMsg)
            $status = "FAIL (Missing MemoryDiagnoser)"
            $details += "MemoryDiagnoser missing (Expected: 0 B). "
        } elseif ($allocBytes -gt 0) {
            $violMsg = "[FAIL] Zero-allocation invariant VIOLATED: Method '$displayLabel' allocated $allocBytes B (Expected: 0 B)."
            $violations.Add($violMsg)
            $status = "FAIL (Allocations > 0B)"
            $details += "Allocated: $allocBytes B (Expected: 0 B). "
        } else {
            $details += "Allocations: 0 B (PASS). "
        }
    } elseif ($null -ne $baseRecord) {
        $baseAlloc = Get-PropValue $baseRecord "AllocatedBytes"
        if ($null -ne $baseAlloc -and [double]$baseAlloc -gt 0 -and $null -ne $allocBytes) {
            $allocDeltaPct = (($allocBytes - [double]$baseAlloc) / [double]$baseAlloc) * 100.0
            if ($allocDeltaPct -gt $MaxAllocRegressionPercent) {
                $allocMsg = "[FAIL] Allocation regressed: '$displayLabel' allocated $allocBytes B vs baseline $baseAlloc B (+$($allocDeltaPct.ToString('F1'))% > +$MaxAllocRegressionPercent%)."
                $violations.Add($allocMsg)
                $status = "FAIL (Allocation Regression)"
                $details += "Allocated: $allocBytes B (+$($allocDeltaPct.ToString('F1'))% > +$MaxAllocRegressionPercent%). "
            } else {
                $details += "Allocated: $allocBytes B. "
            }
        } elseif ($null -ne $allocBytes) {
            $details += "Allocated: $allocBytes B. "
        }
    } elseif ($null -ne $allocBytes) {
        $details += "Allocated: $allocBytes B. "
    }

    # Rule 2: Latency Regression vs Baseline (with absolute nanosecond jitter floor)
    if ($hasBaseline -and $null -ne $baseRecord) {
        $baseMean = Get-PropValue $baseRecord "MeanNs"

        if ($null -ne $baseMean -and $null -ne $meanNs -and [double]$baseMean -gt 0) {
            $absDeltaNs = $meanNs - [double]$baseMean
            $deltaPct = ($absDeltaNs / [double]$baseMean) * 100.0

            if (($absDeltaNs -gt $MinAbsoluteLatencyRegressionNs) -and ($deltaPct -gt $MaxLatencyRegressionPercent)) {
                $regMsg = "[WARN] Latency regressed: '$displayLabel' took $($meanNs.ToString('F2')) ns vs baseline $([double]$baseMean | ForEach-Object { $_.ToString('F2') }) ns (+$($absDeltaNs.ToString('F2')) ns / +$($deltaPct.ToString('F1'))% > +$MaxLatencyRegressionPercent%)."
                $violations.Add($regMsg)
                if ($status -eq "PASS") {
                    $status = "FAIL (Latency Regression)"
                }
                $details += "Latency: +$($deltaPct.ToString('F1'))% (+$MaxLatencyRegressionPercent% limit). "
            } else {
                $details += "Latency delta: $($deltaPct.ToString('+0.0;-0.0;0.0'))% vs baseline. "
            }
        }
    }

    $evaluatedResults.Add([PSCustomObject]@{
        Method         = $displayLabel
        ZeroAllocReq   = if ($isZeroAllocRequired) { "Yes (0 B)" } else { "No" }
        AllocatedBytes = if ($null -ne $allocBytes) { "$allocBytes B" } else { "N/A" }
        MeanNs         = if ($null -ne $meanNs) { "$($meanNs.ToString('F2')) ns" } else { "N/A" }
        Status         = $status
        Details        = $details.Trim()
    })
}

# 5. Output Console Table
Write-Host "`n============================================================" -ForegroundColor Magenta
Write-Host "  BENCHMARK QUALITY GATE EVALUATION REPORT" -ForegroundColor Magenta
Write-Host "============================================================" -ForegroundColor Magenta

$evaluatedResults | Format-Table -Property Method, ZeroAllocReq, AllocatedBytes, MeanNs, Status -AutoSize

# 6. Generate GitHub Step Summary if applicable
$summaryFile = $env:GITHUB_STEP_SUMMARY
if (-not [string]::IsNullOrWhiteSpace($summaryFile) -and (Test-Path (Split-Path -Parent $summaryFile) -ErrorAction SilentlyContinue)) {
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("## Benchmark Regression Quality Gate Report")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| Rule | Invariant | Policy | Result |")
    [void]$sb.AppendLine("|---|---|---|---|")
    [void]$sb.AppendLine("| **Rule 1 (Heap)** | Zero-Allocation (`$ZeroAllocPattern`) & Heap Regression | **0 B** hot-path / max **+$MaxAllocRegressionPercent%** | $(if ($violations | Where-Object { $_ -match 'Zero-allocation|Allocation regressed' }) { '**FAILED**' } else { '**PASSED**' }) |")
    [void]$sb.AppendLine("| **Rule 2 (Latency)** | Nanosecond Regression vs Baseline | Max **+$MaxLatencyRegressionPercent%** (floor **+$MinAbsoluteLatencyRegressionNs ns**) | $(if ($violations | Where-Object { $_ -match 'Latency' }) { '**FAILED**' } else { '**PASSED**' }) |")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("### Evaluated Benchmark Results ($($evaluatedResults.Count) operations)")
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| Method | Zero-Alloc Expected | Allocated | Mean Latency | Gate Status |")
    [void]$sb.AppendLine("|---|:---:|:---:|:---:|:---:|")

    foreach ($res in $evaluatedResults) {
        $statusIcon = if ($res.Status -eq "PASS") { "PASS" } else { "FAIL ($($res.Status))" }
        [void]$sb.AppendLine("| `$($res.Method)` | $($res.ZeroAllocReq) | $($res.AllocatedBytes) | $($res.MeanNs) | $statusIcon |")
    }

    if ($violations.Count -gt 0) {
        [void]$sb.AppendLine("")
        [void]$sb.AppendLine("### Violations Detected")
        foreach ($v in $violations) {
            [void]$sb.AppendLine("- $v")
        }
    }

    [System.IO.File]::AppendAllText($summaryFile, $sb.ToString(), [System.Text.Encoding]::UTF8)
}

# 7. Final Verdict and Exit Code
Write-Host "============================================================" -ForegroundColor Magenta
if ($violations.Count -gt 0) {
    Write-Host "[FAIL] BENCHMARK GATE FAILED: $($violations.Count) violation(s) detected:`n" -ForegroundColor Red
    foreach ($v in $violations) {
        Write-Host "  $v" -ForegroundColor Red
        Write-Host "::error::$v"
    }
    exit 1
} else {
    Write-Host "[PASS] BENCHMARK GATE PASSED: All zero-allocation invariants and latency thresholds verified successfully." -ForegroundColor Green
    exit 0
}
