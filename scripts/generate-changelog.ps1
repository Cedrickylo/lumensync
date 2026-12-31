#Requires -Version 5.1
<#
.SYNOPSIS
    Generates Keep-a-Changelog Markdown release notes from Git commits between
    the previous merged v* tag and the target ref (default: HEAD).
.DESCRIPTION
    Zero-dependency script compatible with both Windows PowerShell 5.1 and PowerShell 7+.
    Supports both Conventional Commits (feat:, fix:, perf:, refactor:, etc.) and
    plain commit messages via keyword heuristics, skips merge/release-bump noise,
    deduplicates entries, and falls back to a clean maintenance note if empty.
.PARAMETER CurrentTag
    Current release tag being built (e.g. "v1.2.0"). Excluded when searching for
    the previous v* tag.
.PARAMETER FromRef
    Optional explicit start ref/tag override (e.g. "v1.0.0"). When omitted, the
    latest previous v* tag merged into ToRef is auto-detected.
.PARAMETER ToRef
    Target git ref to inspect up to (defaults to "HEAD").
.PARAMETER OutputPath
    Optional file path to write the generated Markdown (UTF-8 without BOM).
    When omitted, writes the Markdown to standard output.
.PARAMETER GitPath
    Optional explicit path to git.exe. When omitted, resolves git from PATH or
    standard Windows installation locations.
#>
param(
    [string]$CurrentTag = "",
    [string]$FromRef = "",
    [string]$ToRef = "HEAD",
    [string]$OutputPath = "",
    [string]$GitPath = ""
)

$ErrorActionPreference = "Stop"

function Resolve-GitExecutable {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath)) {
            throw "Specified Git executable not found: '$ExplicitPath'"
        }
        return $ExplicitPath
    }

    $cmd = Get-Command git -ErrorAction SilentlyContinue
    if ($cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        return $cmd.Source
    }

    $candidates = @(
        "$env:ProgramFiles\Git\cmd\git.exe",
        "$env:ProgramFiles\Git\bin\git.exe",
        "${env:ProgramFiles(x86)}\Git\cmd\git.exe",
        "$env:LOCALAPPDATA\Programs\Git\cmd\git.exe",
        "$env:LOCALAPPDATA\Atlassian\SourceTree\git_local\bin\git.exe",
        "$env:USERPROFILE\scoop\shims\git.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw "Git executable was not found on PATH or standard install locations. Pass -GitPath or install Git."
}

function Invoke-GitLines {
    param(
        [string]$GitExe,
        [string[]]$Arguments
    )

    $output = & $GitExe @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) {
        return @()
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($line in @($output)) {
        if ($null -ne $line) {
            $trimmed = $line.ToString().Trim()
            if ($trimmed.Length -gt 0) {
                $lines.Add($trimmed)
            }
        }
    }
    return $lines.ToArray()
}

function Find-PreviousReleaseTag {
    param(
        [string]$GitExe,
        [string]$TargetRef,
        [string]$ExcludeTag
    )

    $mergedTags = Invoke-GitLines -GitExe $GitExe -Arguments @("tag", "--merged", $TargetRef, "--list", "v*", "--sort=-version:refname")
    if ($mergedTags.Count -eq 0) {
        return ""
    }

    $targetCommitLines = Invoke-GitLines -GitExe $GitExe -Arguments @("rev-parse", "--verify", "$TargetRef^{commit}")
    $targetCommit = if ($targetCommitLines.Count -gt 0) { $targetCommitLines[0] } else { "" }

    $excludeClean = $ExcludeTag.Trim()
    foreach ($tag in $mergedTags) {
        if (-not [string]::IsNullOrWhiteSpace($excludeClean) -and $tag.Equals($excludeClean, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        # When running locally without -CurrentTag on a freshly tagged HEAD, skip tags pointing
        # directly at HEAD so the diff covers commits since the prior release tag.
        if ([string]::IsNullOrWhiteSpace($excludeClean) -and -not [string]::IsNullOrWhiteSpace($targetCommit)) {
            $tagCommitLines = Invoke-GitLines -GitExe $GitExe -Arguments @("rev-parse", "--verify", "$tag^{commit}")
            $tagCommit = if ($tagCommitLines.Count -gt 0) { $tagCommitLines[0] } else { "" }
            if ($tagCommit -eq $targetCommit) {
                continue
            }
        }

        return $tag
    }

    return ""
}

function Test-IsNoiseCommit {
    param([string]$Subject)

    if ([string]::IsNullOrWhiteSpace($Subject)) { return $true }

    $s = $Subject.Trim()
    $noisePatterns = @(
        '^Merge\s+(pull\s+request|branch|remote-tracking\s+branch|tag)\b',
        '^\[?(skip\s+ci|ci\s+skip)\]?',
        '^(?:chore|build|ci|release)(?:\([^)]+\))?!?:\s*(?:bump\s+version|version\s+bump|release\b|prepare\s+release|cut\s+release|update\s+(?:changelog|version)|v?\d+\.\d+\.\d+)',
        '^(?:bump\s+version|version\s+bump|prepare\s+release|cut\s+release|release\s+v?\d+\.\d+\.\d+|v?\d+\.\d+\.\d+)$',
        '^(?:update|sync|regenerate)\s+changelog\b'
    )

    foreach ($pattern in $noisePatterns) {
        if ($s -imatch $pattern) {
            return $true
        }
    }

    return $false
}

function Format-EntryText {
    param(
        [string]$Text,
        [string]$Scope = "",
        [bool]$IsBreaking = $false
    )

    $cleaned = $Text.Trim()
    # Collapse internal runs of whitespace
    $cleaned = [regex]::Replace($cleaned, '\s+', ' ')

    # Capitalize the first character when lowercase (preserving acronyms / code tokens)
    if ($cleaned.Length -gt 0 -and [char]::IsLower($cleaned[0])) {
        $cleaned = [char]::ToUpperInvariant($cleaned[0]) + $cleaned.Substring(1)
    }

    if (-not [string]::IsNullOrWhiteSpace($Scope)) {
        $cleaned = "**$($Scope.Trim()):** $cleaned"
    }

    if ($IsBreaking) {
        $cleaned = "**Breaking:** $cleaned"
    }

    return $cleaned
}

function Get-CommitCategoryAndText {
    param([string]$Subject)

    $s = $Subject.Trim()

    # 1. Conventional Commits: type(scope)!: description
    $convRegex = '^(?<type>[A-Za-z]+)(?:\((?<scope>[^)]+)\))?(?<breaking>!)?:\s*(?<desc>.+)$'
    if ($s -match $convRegex) {
        $type = $Matches['type'].ToLowerInvariant()
        $scope = if ($null -ne $Matches['scope']) { $Matches['scope'] } else { "" }
        $breaking = ($Matches['breaking'] -eq '!')
        $desc = $Matches['desc'].Trim()

        $category = switch ($type) {
            'feat'     { 'Added' }
            'feature'  { 'Added' }
            'add'      { 'Added' }
            'fix'      { 'Fixed' }
            'bugfix'   { 'Fixed' }
            'hotfix'   { 'Fixed' }
            'remove'   { 'Removed' }
            'drop'     { 'Removed' }
            'delete'   { 'Removed' }
            default    { 'Changed' }
        }

        return [PSCustomObject]@{
            Category = $category
            Text     = Format-EntryText -Text $desc -Scope $scope -IsBreaking $breaking
        }
    }

    # 2. Plain commit messages via keyword heuristics
    $category = 'Changed'
    if ($s -imatch '\b(fix|fixes|fixed|fixs|bugfix|bug\s*fix(?:es|s)?|hotfix|resolve|resolves|resolved|patch|patched|correct|corrects|corrected|repair|repairs|repaired)\b') {
        $category = 'Fixed'
    }
    elseif ($s -imatch '^(remove|removes|removed|drop|drops|dropped|delete|deletes|deleted|deprecate|deprecated|strip|stripped)\b') {
        $category = 'Removed'
    }
    elseif ($s -imatch '^(add|adds|added|implement|implements|implemented|introduce|introduces|introduced|create|creates|created|new|support|enable|enables|enabled)\b' -or $s -imatch '\bsupport\.?$') {
        $category = 'Added'
    }

    return [PSCustomObject]@{
        Category = $category
        Text     = Format-EntryText -Text $s
    }
}

$gitExe = Resolve-GitExecutable -ExplicitPath $GitPath

$prevTag = $FromRef.Trim()
if ([string]::IsNullOrWhiteSpace($prevTag)) {
    $prevTag = Find-PreviousReleaseTag -GitExe $gitExe -TargetRef $ToRef -ExcludeTag $CurrentTag
}

if (-not [string]::IsNullOrWhiteSpace($prevTag)) {
    $range = "$prevTag..$ToRef"
    $subjects = Invoke-GitLines -GitExe $gitExe -Arguments @("log", "--no-merges", "--format=%s", $range)
}
else {
    $subjects = Invoke-GitLines -GitExe $gitExe -Arguments @("log", "--no-merges", "--format=%s", $ToRef)
}

$sections = [ordered]@{
    'Added'   = [System.Collections.Generic.List[string]]::new()
    'Changed' = [System.Collections.Generic.List[string]]::new()
    'Fixed'   = [System.Collections.Generic.List[string]]::new()
    'Removed' = [System.Collections.Generic.List[string]]::new()
}
$seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

foreach ($subject in $subjects) {
    if (Test-IsNoiseCommit -Subject $subject) {
        continue
    }

    $classified = Get-CommitCategoryAndText -Subject $subject
    $entry = $classified.Text
    if ([string]::IsNullOrWhiteSpace($entry)) {
        continue
    }

    $dedupeKey = $entry.TrimEnd('.', '!', ' ')
    if ($seen.Add($dedupeKey)) {
        $sections[$classified.Category].Add($entry)
    }
}

$blocks = [System.Collections.Generic.List[string]]::new()
foreach ($key in $sections.Keys) {
    $items = $sections[$key]
    if ($items.Count -eq 0) {
        continue
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("### $key")
    foreach ($item in $items) {
        $lines.Add("- $item")
    }
    $blocks.Add(($lines -join "`n"))
}

if ($blocks.Count -eq 0) {
    $markdown = "- Maintenance and stability improvements."
}
else {
    $markdown = ($blocks -join "`n`n")
}

if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
    $parentDir = Split-Path -Parent $OutputPath
    if (-not [string]::IsNullOrWhiteSpace($parentDir) -and -not (Test-Path -LiteralPath $parentDir)) {
        New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($OutputPath, $markdown + "`n", $utf8NoBom)
}
else {
    Write-Output $markdown
}
