# Copyright (c) Erickson Lopez. MIT License.
$repoRoot = (Resolve-Path ".").Path
$files = Get-ChildItem -Path $repoRoot -Filter *.md -Recurse | Where-Object {
    $_.FullName -notmatch '[\\/](bin|obj|\.git|node_modules|StrykerOutput|BenchmarkDotNet\.Artifacts)[\\/]'
}

$brokenLinks = @()
$totalLinks = 0
$selfRepoUrlPattern = '^https://github\.com/ericksonlopezf/dotnet-multitenancy/(?:blob|tree)/main/(?<relPath>[^?#]+)'

foreach ($f in $files) {
    $content = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    $dir = $f.DirectoryName

    # Match markdown links: [text](target)
    $matches = [regex]::Matches($content, '\[([^\]]+)\]\(([^)]+)\)')

    foreach ($m in $matches) {
        $linkTarget = $m.Groups[2].Value.Trim()

        if ($linkTarget.StartsWith("mailto:") -or $linkTarget.StartsWith("#")) {
            continue
        }

        $baseDir = $dir
        $targetFilePart = $null

        if ($linkTarget -match $selfRepoUrlPattern) {
            $baseDir = $repoRoot
            $targetFilePart = [System.Uri]::UnescapeDataString($Matches['relPath'])
        } elseif ($linkTarget.StartsWith("http://") -or $linkTarget.StartsWith("https://")) {
            continue
        } else {
            $targetFilePart = (($linkTarget -split '#')[0] -split '\?')[0]
        }

        if ([string]::IsNullOrWhiteSpace($targetFilePart)) {
            continue
        }

        $totalLinks++

        # Resolve path relative to baseDir (current markdown directory or repository root for self-repo GitHub links)
        $resolvedPath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($baseDir, $targetFilePart))

        if (-not (Test-Path -LiteralPath $resolvedPath)) {
            $brokenLinks += [PSCustomObject]@{
                SourceFile   = $f.FullName.Substring($repoRoot.Length).TrimStart('\', '/')
                LinkText     = $m.Groups[1].Value
                Target       = $linkTarget
                ResolvedPath = $resolvedPath
                Reason       = "Target does not exist"
            }
        } else {
            # Cross-platform case-sensitivity verification (prevents Linux CI failures)
            $relSegments = $targetFilePart.Replace('/', '\').Split('\', [System.StringSplitOptions]::RemoveEmptyEntries)
            $curr = $baseDir
            foreach ($seg in $relSegments) {
                if ($seg -eq '.') { continue }
                if ($seg -eq '..') {
                    $curr = Split-Path $curr -Parent
                    continue
                }
                $exactMatch = Get-ChildItem -LiteralPath $curr -Force | Where-Object { $_.Name -ceq $seg }
                if (-not $exactMatch) {
                    $actualEntry = Get-ChildItem -LiteralPath $curr -Force | Where-Object { $_.Name -ieq $seg }
                    $actualName = if ($actualEntry) { $actualEntry.Name } else { "unknown" }
                    $brokenLinks += [PSCustomObject]@{
                        SourceFile   = $f.FullName.Substring($repoRoot.Length).TrimStart('\', '/')
                        LinkText     = $m.Groups[1].Value
                        Target       = $linkTarget
                        ResolvedPath = $resolvedPath
                        Reason       = "Casing mismatch: '$seg' vs actual disk entry '$actualName'"
                    }
                    break
                }
                $curr = [System.IO.Path]::Combine($curr, $seg)
            }
        }
    }
}

if ($brokenLinks.Count -gt 0) {
    Write-Error "Found $($brokenLinks.Count) broken internal links:"
    foreach ($b in $brokenLinks) {
        Write-Host "  - in $($b.SourceFile): [$($b.LinkText)]($($b.Target)) -> $($b.Reason) ('$($b.ResolvedPath)')" -ForegroundColor Red
    }
    exit 1
} else {
    Write-Host "[OK] All $totalLinks internal links validated successfully." -ForegroundColor Green
    exit 0
}
