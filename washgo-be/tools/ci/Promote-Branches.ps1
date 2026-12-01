param(
    [switch]$DryRun,
    [ValidateRange(1, 1440)]
    [int]$TimeoutMinutes = 60
)

$ErrorActionPreference = 'Stop'
$prFields = 'number,url,state,isDraft,isCrossRepository,headRefName,headRefOid,baseRefName,mergeStateStatus,reviewDecision'

function Invoke-Native([string]$Program, [string[]]$Arguments) {
    $output = & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Program $($Arguments[0]) failed (exit $LASTEXITCODE)."
    }
    $output
}

function Test-Ancestor([string]$Commit, [string]$Branch) {
    & git merge-base --is-ancestor $Commit $Branch
    if ($LASTEXITCODE -gt 1) { throw "Cannot compare $Commit with $Branch." }
    return $LASTEXITCODE -eq 0
}

function Get-RemoteBranches {
    Invoke-Native git @('fetch', 'origin',
        'refs/heads/develop:refs/remotes/origin/develop', 'refs/heads/main:refs/remotes/origin/main') | Out-Host
}

function Merge-Branch([string]$HeadBranch, [string]$BaseBranch, [string]$HeadCommit) {
    $open = Invoke-Native gh @('pr', 'list', '--repo', $repository, '--state', 'open',
        '--base', $BaseBranch, '--head', $HeadBranch, '--json', 'number,isCrossRepository') | ConvertFrom-Json
    $existing = @($open | Where-Object { $_ -and !$_.isCrossRepository })
    if ($existing.Count -gt 1) { throw "Multiple open PRs found for $HeadBranch -> $BaseBranch." }
    if ($existing.Count -eq 1) {
        $reference = [string]$existing[0].number
    } else {
        $reference = Invoke-Native gh @('pr', 'create', '--repo', $repository, '--base', $BaseBranch, '--head', $HeadBranch,
            '--title', "Merge $HeadBranch into $BaseBranch", '--body', "Promote commit $HeadCommit from $HeadBranch into $BaseBranch.")
    }

    $deadline = [DateTime]::UtcNow.AddMinutes($TimeoutMinutes)
    $lastStatus = ''
    do {
        $pr = Invoke-Native gh @('pr', 'view', [string]$reference, '--repo', $repository, '--json', $prFields) | ConvertFrom-Json
        if ($pr.isCrossRepository -or $pr.headRefName -ne $HeadBranch -or $pr.headRefOid -ne $HeadCommit -or
            $pr.baseRefName -ne $BaseBranch) {
            throw "$($pr.url) has a different source or target. Rerun after checking the PR."
        }
        if ($pr.state -eq 'MERGED') { return }
        if ($pr.state -ne 'OPEN' -or $pr.isDraft -or $pr.mergeStateStatus -in @('DIRTY', 'BEHIND') -or
            $pr.reviewDecision -eq 'CHANGES_REQUESTED') {
            throw "$($pr.url) needs attention ($($pr.state) / $($pr.mergeStateStatus) / $($pr.reviewDecision))."
        }

        $runs = Invoke-Native gh @('api',
            "repos/$repository/actions/workflows/backend-ci.yml/runs?event=pull_request&head_sha=$HeadCommit") | ConvertFrom-Json
        $run = $runs.workflow_runs | Where-Object {
            $_.pull_requests | Where-Object { $_.number -eq $pr.number -and $_.base.ref -eq $BaseBranch }
        } |
            Sort-Object -Property run_number -Descending | Select-Object -First 1
        if ($run.status -eq 'completed' -and $run.conclusion -ne 'success') {
            throw "Backend CI did not pass ($($run.conclusion)): $($run.html_url)."
        }
        if ($run.status -eq 'completed' -and $run.conclusion -eq 'success' -and $pr.mergeStateStatus -in @('CLEAN', 'HAS_HOOKS') -and
            $pr.reviewDecision -ne 'REVIEW_REQUIRED') {
            Invoke-Native gh @('pr', 'merge', [string]$pr.number, '--repo', $repository, '--merge',
                '--match-head-commit', $HeadCommit) | Out-Host
            $state = Invoke-Native gh @('pr', 'view', [string]$pr.number, '--repo', $repository, '--json', 'state', '--jq', '.state')
            if ($state -eq 'MERGED') { return }
        }

        $ciStatus = if ($run) { "$($run.status) $($run.conclusion)".Trim() } else { 'waiting for PR run' }
        $status = "$($pr.url) | Backend CI $ciStatus | $($pr.mergeStateStatus) $($pr.reviewDecision)"
        if ($status -ne $lastStatus) {
            Write-Host $status
            $lastStatus = $status
        }
        Start-Sleep -Seconds 15
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $($pr.url). Rerun this command to resume."
}

Push-Location $PSScriptRoot
try {
    $sourceBranch = Invoke-Native git @('branch', '--show-current')
    if (!$sourceBranch -or $sourceBranch -in @('develop', 'main')) {
        throw 'Run this script from a feature or fix branch.'
    }
    # The local helper can be used before it is added to the repository.
    $changes = Invoke-Native git @('status', '--porcelain', '--untracked-files=all') |
        Where-Object { $_ -ne '?? washgo-be/tools/ci/Promote-Branches.ps1' }
    if ($changes) {
        throw 'Commit the intended changes and leave the working tree clean before running this script.'
    }
    $sourceCommit = Invoke-Native git @('rev-parse', 'HEAD')
    $remote = Invoke-Native git @('remote', 'get-url', 'origin')
    if ($remote -notmatch '^(?:https://github\.com/|git@github\.com:)(?<repo>[^/]+/[^/]+?)(?:\.git)?$') {
        throw 'Origin must be a GitHub repository using an HTTPS or SSH URL.'
    }
    $repository = $Matches.repo

    if ($DryRun) {
        Write-Host "Repository: $repository"
        Write-Host "Source: $sourceBranch ($sourceCommit)"
        Write-Host "Plan: push the source branch if needed; merge $sourceBranch -> develop; merge develop -> main."
        Write-Host 'Both PRs require successful Backend CI checks and the repository merge requirements.'
        return
    }

    if (!(Get-Command gh -CommandType Application -ErrorAction SilentlyContinue)) {
        throw 'Install GitHub CLI and run gh auth login before promoting branches.'
    }
    Invoke-Native gh @('auth', 'status', '--hostname', 'github.com') | Out-Host
    Get-RemoteBranches
    if (!(Test-Ancestor $sourceCommit 'origin/develop')) {
        Invoke-Native git @('push', 'origin', "${sourceCommit}:refs/heads/$sourceBranch") | Out-Host
        Merge-Branch $sourceBranch 'develop' $sourceCommit
        Get-RemoteBranches
    }
    if (!(Test-Ancestor $sourceCommit 'origin/develop')) {
        throw 'The source commit is missing from develop after the merge.'
    }

    # Promote the current develop tip, including any other work already merged there.
    $developCommit = Invoke-Native git @('rev-parse', 'origin/develop')
    if (!(Test-Ancestor $developCommit 'origin/main')) {
        Merge-Branch 'develop' 'main' $developCommit
        Get-RemoteBranches
    }
    if (!(Test-Ancestor $developCommit 'origin/main')) {
        throw 'The promoted develop commit is missing from main after the merge.'
    }
    Write-Host "Done. $sourceCommit is on develop and main."
} finally {
    Pop-Location
}
