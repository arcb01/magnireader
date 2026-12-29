# Prints the version the Release workflow should build, e.g. 0.1.6.
#
#   -Version 2.0.0   use exactly this version (it must be newer than the last release)
#   no -Version      last release + a bump. The bump is the biggest one asked for by the
#                    labels of the pull requests merged since the last release:
#                    "major" 0.1.5 -> 1.0.0, "minor" 0.1.5 -> 0.2.0, neither 0.1.5 -> 0.1.6
#
# "Last release" is the highest vX.Y.Z tag; betas such as v1.0.0-beta are ignored.
# Needs the full git history with tags, and gh signed in (GH_TOKEN) to read the labels.
param(
    [string]$Version = '',
    [Parameter(Mandatory)][string]$Repo   # owner/name
)

$ErrorActionPreference = 'Stop'

$last = git tag --list 'v*' |
    Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } |
    ForEach-Object { [version]$_.Substring(1) } |
    Sort-Object -Descending | Select-Object -First 1
if ($LASTEXITCODE -ne 0) { throw 'Could not list the git tags.' }
if (-not $last) { $last = [version]'0.0.0' }
$lastTag = "v$last"
$hasTag = $last -ne [version]'0.0.0'

$head = git rev-parse HEAD
$lastCommit = if ($hasTag) { git rev-list -n 1 $lastTag } else { '' }

# Re-running an old run must not ship old code as if it were the newest version.
if ($hasTag -and $head -ne $lastCommit) {
    git merge-base --is-ancestor $head $lastTag
    if ($LASTEXITCODE -eq 0) { throw "Commit $head is older than $lastTag; refusing to release it as a newer version." }
    $global:LASTEXITCODE = 0   # 1 only meant "not older"; left set, it would fail the workflow step
}

$Version = $Version.Trim().TrimStart('v')
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not a version like 1.2.0" }
    if ([version]($Version -split '-')[0] -le $last) { throw "$Version is not newer than the last release, $last." }
    return $Version
}

if ($head -eq $lastCommit) { throw "Nothing new to release: this commit is already $lastTag." }

$range = if ($hasTag) { "$lastTag..HEAD" } else { 'HEAD' }
$labels = foreach ($sha in git rev-list --first-parent $range) {
    gh api "repos/$Repo/commits/$sha/pulls" --jq '.[] | select(.merged_at != null and .base.ref == "main") | .labels[].name'
    # Stop rather than guess: a missed "major" label can't be corrected once published.
    if ($LASTEXITCODE -ne 0) { throw "Could not read the pull request labels for $sha." }
}

if ($labels -contains 'major') { "$($last.Major + 1).0.0" }
elseif ($labels -contains 'minor') { "$($last.Major).$($last.Minor + 1).0" }
else { "$($last.Major).$($last.Minor).$($last.Build + 1)" }
