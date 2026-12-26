# Copyright (c) Erickson Lopez. MIT License.
# Unit tests for verify-benchmark-gate.ps1

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptPath = Join-Path $PSScriptRoot "verify-benchmark-gate.ps1"
$psExecutable = (Get-Process -Id $PID).Path
$testTempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("elmt-bench-gate-test-" + [Guid]::NewGuid().ToString("N"))

New-Item -ItemType Directory -Path (Join-Path $testTempDir "reports") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $testTempDir "baseline") -Force | Out-Null

$reportsDir = Join-Path $testTempDir "reports"
$baselineDir = Join-Path $testTempDir "baseline"
$baselineFile = Join-Path $baselineDir "baseline.json"

function Invoke-Gate(
    [string]$repDir,
    [string]$baseFile,
    [double]$threshold = 5.0,
    [double]$minAbsNs = 3.0,
    [switch]$failOnMissing
) {
    $failFlag = if ($failOnMissing) { " -FailOnMissingReports" } else { "" }
    $pinfo = New-Object System.Diagnostics.ProcessStartInfo
    $pinfo.FileName = $psExecutable
    $pinfo.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$scriptPath`" -ReportDir `"$repDir`" -BaselinePath `"$baseFile`" -MaxLatencyRegressionPercent $threshold -MinAbsoluteLatencyRegressionNs $minAbsNs$failFlag"
    $pinfo.RedirectStandardOutput = $true
    $pinfo.RedirectStandardError = $true
    $pinfo.UseShellExecute = $false

    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $pinfo
    $p.Start() | Out-Null
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    return [PSCustomObject]@{
        ExitCode = $p.ExitCode
        Stdout   = $stdout
        Stderr   = $stderr
    }
}

Write-Host "Running tests for verify-benchmark-gate.ps1 (using $psExecutable)...`n" -ForegroundColor Cyan

try {
    # Test 1: No reports found -> exits 0 without flag, exits 1 with -FailOnMissingReports
    & {
        $emptyDir = Join-Path $testTempDir "empty"
        New-Item -ItemType Directory -Path $emptyDir -Force | Out-Null
        $resWarn = Invoke-Gate $emptyDir $baselineFile
        if ($resWarn.ExitCode -ne 0 -or $resWarn.Stdout -notmatch "No BenchmarkDotNet JSON reports") {
            throw "[FAIL] Test 1a Failed: Expected exit 0 with warning, got exit $($resWarn.ExitCode)"
        }

        $resFail = Invoke-Gate $emptyDir $baselineFile -failOnMissing
        if ($resFail.ExitCode -ne 1) {
            throw "[FAIL] Test 1b Failed: Expected exit 1 with -FailOnMissingReports, got exit $($resFail.ExitCode)"
        }
        Write-Host "[PASS] Test 1 Passed: Missing reports behavior verified (default warn vs -FailOnMissingReports exit 1)." -ForegroundColor Green
    }

    # Test 2: Clean 0B, sub-3ns jitter floor tolerance, and FullName deduplication across two classes
    & {
        $baselineData = @{
            Benchmarks = @{
                "TenantId_Create_FromGuid"      = @{ MeanNs = 1.0;   AllocatedBytes = 0;  ZeroAlloc = $true }
                "ContextAccessor_GetContext"    = @{ MeanNs = 2.0;   AllocatedBytes = 0;  ZeroAlloc = $true }
                "Dapper_CreateTenantParameters" = @{ MeanNs = 100.0; AllocatedBytes = 64; ZeroAlloc = $false }
            }
        } | ConvertTo-Json -Depth 5
        Set-Content -Path $baselineFile -Value $baselineData -Encoding utf8

        $reportData = @{
            Title = "CleanReport"
            Benchmarks = @(
                @{
                    FullName = "SuiteA.TenantId_Create_FromGuid"
                    Method = "TenantId_Create_FromGuid"
                    Statistics = @{ Mean = 1.25 } # +25% percentage, but only +0.25 ns (< 3.0 ns noise floor -> PASS!)
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                },
                @{
                    FullName = "SuiteB.TenantId_Create_FromGuid"
                    Method = "TenantId_Create_FromGuid"
                    Statistics = @{ Mean = 1.10 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                },
                @{
                    FullName = "SuiteA.ContextAccessor_GetContext"
                    Method = "ContextAccessor_GetContext"
                    Statistics = @{ Mean = 1.95 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                },
                @{
                    FullName = "SuiteA.Dapper_CreateTenantParameters"
                    Method = "Dapper_CreateTenantParameters"
                    Statistics = @{ Mean = 102.0 } # +2% (<= 5%)
                    Memory = @{ BytesAllocatedPerOperation = 64 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $reportData -Encoding utf8

        $res = Invoke-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 0 -and $res.Stdout -match "Parsed 4 distinct benchmark operation" -and $res.Stdout -match "BENCHMARK GATE PASSED") {
            Write-Host "[PASS] Test 2 Passed: Clean 0 B, sub-3ns jitter floor, and FullName deduplication (4 operations) pass gate." -ForegroundColor Green
        } else {
            throw "[FAIL] Test 2 Failed: Expected pass with 4 operations, got exit $($res.ExitCode). Stdout: $($res.Stdout)"
        }
    }

    # Test 3: Zero-Allocation violation (AllocatedBytes > 0 on multi-tenancy hot path)
    & {
        $badAllocReport = @{
            Title = "BadAllocReport"
            Benchmarks = @(
                @{
                    FullName = "SuiteA.TenantId_Create_FromGuid"
                    Method = "TenantId_Create_FromGuid"
                    Statistics = @{ Mean = 1.0 }
                    Memory = @{ BytesAllocatedPerOperation = 24 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $badAllocReport -Encoding utf8

        $res = Invoke-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Zero-allocation invariant VIOLATED") {
            Write-Host "[PASS] Test 3 Passed: Multi-tenancy hot-path allocation (> 0 B) triggers gate failure." -ForegroundColor Green
        } else {
            throw "[FAIL] Test 3 Failed: Expected failure on allocation > 0, got exit $($res.ExitCode)"
        }
    }

    # Test 4: Missing MemoryDiagnoser ($null AllocatedBytes) on ZeroAlloc method fails closed
    & {
        $missingMemoryReport = @{
            Title = "MissingMemoryReport"
            Benchmarks = @(
                @{
                    FullName = "SuiteA.ContextAccessor_GetContext"
                    Method = "ContextAccessor_GetContext"
                    Statistics = @{ Mean = 2.0 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $missingMemoryReport -Encoding utf8

        $res = Invoke-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "missing MemoryDiagnoser telemetry") {
            Write-Host "[PASS] Test 4 Passed: Missing MemoryDiagnoser on zero-alloc method fails closed." -ForegroundColor Green
        } else {
            throw "[FAIL] Test 4 Failed: Expected failure when MemoryDiagnoser is missing, got exit $($res.ExitCode)"
        }
    }

    # Test 5: Latency regression violation (> +5% AND > +3.0 ns slower than baseline)
    & {
        $badLatencyReport = @{
            Title = "BadLatencyReport"
            Benchmarks = @(
                @{
                    FullName = "SuiteA.Dapper_CreateTenantParameters"
                    Method = "Dapper_CreateTenantParameters"
                    Statistics = @{ Mean = 115.0 } # +15.0 ns (> 3.0 ns) and +15% (> 5%)
                    Memory = @{ BytesAllocatedPerOperation = 64 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $badLatencyReport -Encoding utf8

        $res = Invoke-Gate $reportsDir $baselineFile -threshold 5.0 -minAbsNs 3.0
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Latency regressed") {
            Write-Host "[PASS] Test 5 Passed: Latency regression (+15 ns / +15% > +5%) triggers gate failure." -ForegroundColor Green
        } else {
            throw "[FAIL] Test 5 Failed: Expected failure on latency regression, got exit $($res.ExitCode)"
        }
    }

    # Test 6: Non-zero allocation regression (> +10% heap bytes over baseline)
    & {
        $badNonZeroAllocReport = @{
            Title = "BadNonZeroAllocReport"
            Benchmarks = @(
                @{
                    FullName = "SuiteA.Dapper_CreateTenantParameters"
                    Method = "Dapper_CreateTenantParameters"
                    Statistics = @{ Mean = 100.0 }
                    Memory = @{ BytesAllocatedPerOperation = 128 } # 64 B -> 128 B (+100% > +10%)
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $badNonZeroAllocReport -Encoding utf8

        $res = Invoke-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Allocation regressed") {
            Write-Host "[PASS] Test 6 Passed: Non-zero allocation regression (+100% > +10%) triggers gate failure." -ForegroundColor Green
        } else {
            throw "[FAIL] Test 6 Failed: Expected failure on non-zero allocation regression, got exit $($res.ExitCode)"
        }
    }

    Write-Host "`nAll verify-benchmark-gate tests passed successfully!" -ForegroundColor Green
} finally {
    if (Test-Path $testTempDir) {
        Remove-Item -Path $testTempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
